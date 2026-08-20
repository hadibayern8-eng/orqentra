using System.Collections.Concurrent;
using Microsoft.Extensions.Options;
using OrqentraApi.Secrets;

namespace OrqentraApi.Connectors.Odoo;

/// <summary>
/// Background service that polls enabled Odoo connectors on a fixed interval.
/// Uses trigger="scheduled" so sync history distinguishes automated runs from manual ones.
///
/// Overlap prevention: each connector has a slot in _activeSyncs. If the previous
/// run for a connector is still in progress when the next tick fires, that tick is skipped.
///
/// Mock polling: when a connector has no API key, the sync falls back to mock data.
/// Mock polling only runs when Odoo:EnableMockPolling = true (off by default).
/// Production should never generate mock events automatically.
/// </summary>
public sealed class OdooSchedulerService(
    IServiceScopeFactory scopeFactory,
    IOptions<OdooPollingOptions> options,
    ILogger<OdooSchedulerService> logger) : BackgroundService
{
    public readonly ConcurrentDictionary<Guid, byte> ActiveSyncs = new();

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var opts = options.Value;
        if (!opts.PollingEnabled)
        {
            logger.LogInformation(
                "Odoo scheduler disabled (Odoo:PollingEnabled = false). " +
                "Set to true and restart to enable automatic polling.");
            return;
        }

        var interval = TimeSpan.FromMinutes(opts.PollingIntervalMinutes);
        logger.LogInformation(
            "Odoo scheduler started — interval={Interval} mock_polling={MockPolling}",
            interval, opts.EnableMockPolling);

        // Brief startup delay so the API is fully initialized before first tick.
        await Task.Delay(TimeSpan.FromSeconds(15), stoppingToken);

        while (!stoppingToken.IsCancellationRequested)
        {
            await TickAsync(stoppingToken);

            try { await Task.Delay(interval, stoppingToken); }
            catch (OperationCanceledException) { break; }
        }
    }

    public async Task TickAsync(CancellationToken ct)
    {
        using var scope = scopeFactory.CreateScope();
        var repo = scope.ServiceProvider.GetRequiredService<IConnectorRepository>();

        IReadOnlyList<OrqentraApi.Connectors.Models.ConnectorRecord> connectors;
        try
        {
            connectors = await repo.ListAllEnabledBySourceSystemAsync("odoo", ct);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Odoo scheduler: failed to list connectors — skipping tick");
            return;
        }

        if (connectors.Count == 0)
        {
            logger.LogDebug("Odoo scheduler: no enabled Odoo connectors found");
            return;
        }

        logger.LogInformation(
            "Odoo scheduler tick: {Count} enabled Odoo connector(s)", connectors.Count);

        var tasks = connectors.Select(c => SyncConnectorAsync(c, ct)).ToList();
        await Task.WhenAll(tasks);
    }

    private async Task SyncConnectorAsync(
        OrqentraApi.Connectors.Models.ConnectorRecord connector, CancellationToken ct)
    {
        var connectorId = connector.ConnectorId;

        // Prevent overlapping runs for the same connector.
        if (!ActiveSyncs.TryAdd(connectorId, 0))
        {
            logger.LogInformation(
                "Odoo scheduler: connector_id={ConnectorId} is already syncing — skipping this tick",
                connectorId);
            return;
        }

        try
        {
            using var scope = scopeFactory.CreateScope();
            var secretStore   = scope.ServiceProvider.GetRequiredService<ISecretStore>();
            var configuration = scope.ServiceProvider.GetRequiredService<IConfiguration>();
            var reference     = CredentialReferenceResolver.TryResolve(
                connector, configuration, connector.OrganizationId);
            var hasKey = reference is not null
                && await secretStore.HasSecretAsync(reference, "api_key", ct);

            if (!hasKey && !options.Value.EnableMockPolling)
            {
                logger.LogDebug(
                    "Odoo scheduler: connector_id={ConnectorId} has no API key and " +
                    "EnableMockPolling=false — skipping",
                    connectorId);
                return;
            }

            var svc = scope.ServiceProvider.GetRequiredService<IOdooConnectorService>();

            logger.LogInformation(
                "Odoo scheduler: syncing connector_id={ConnectorId} org={OrgId} mode={Mode}",
                connectorId, connector.OrganizationId, hasKey ? "real" : "mock");

            // connectorId is passed EXPLICITLY. This line previously called
            // SyncNowAsync(organizationId, "scheduled") and threw the instance away, even though
            // the scheduler had already selected it, keyed its overlap guard on it, and checked
            // THAT instance's credential. For an organization owning two Odoo connectors the
            // result was that both loop iterations re-resolved to whichever row came back first:
            // one instance synced twice, the other never synced at all — while the log lines below
            // still reported the connector id from the loop, so the logs actively described work
            // that had not happened.
            var result = await svc.SyncNowAsync(
                connector.OrganizationId, connectorId, "scheduled", ct);

            logger.LogInformation(
                "Odoo scheduler: connector_id={ConnectorId} status={Status} " +
                "dispatched={Dispatched} skipped={Skipped} failed={Failed}",
                connectorId, result.Status,
                result.EventsDispatched, result.DuplicatesSkipped, result.FailedRecords);
        }
        catch (Exception ex)
        {
            logger.LogError(ex,
                "Odoo scheduler: unhandled error for connector_id={ConnectorId}", connectorId);
        }
        finally
        {
            ActiveSyncs.TryRemove(connectorId, out _);
        }
    }
}
