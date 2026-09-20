using System.Collections.Concurrent;
using Microsoft.Extensions.Options;
using OrqentraApi.Connectors.Framework;
using OrqentraApi.Connectors.Odoo.Outbound;

namespace OrqentraApi.Connectors.Odoo;

/// <summary>
/// Background service that polls enabled Odoo connectors on a fixed interval.
///
/// IT RESOLVES IDENTITY AND NOTHING ELSE. Its whole job is to decide WHICH connectors to sync and
/// then call the shared funnel. It holds no secret store, no credential resolver, no eligibility
/// service, no execution resolver and no executor — so there is no path here that can read a
/// credential, decide a connector is runnable, or execute one.
///
/// THE PRE-EXECUTION VAULT CHECK IS GONE (B-3). It used to resolve a credential reference and call
/// <c>HasSecretAsync</c> for every enumerated connector on every tick, BEFORE anything had decided
/// the connector was eligible. That inverted the ordering the platform enforces everywhere else: a
/// connector blocked by a pending secret mutation, an unverified epoch or an unsupported schema had
/// its secret read anyway, once per tick, forever. Vault is now reached only AFTER the generic gate
/// admits the run and the overlap lock is held.
///
/// It also decided policy it had no business deciding. "No API key and mock polling disabled" meant
/// SKIP, which duplicated — and could disagree with — the eligibility gate's own CredentialInvalid
/// answer, and the mock branch it guarded has been unreachable dead code all along.
///
/// SCHEDULED EXECUTION IS GENUINELY NON-HTTP, so it records
/// <see cref="ConnectorRequestProvenance.System"/> and a null actor. That is the truthful value: there
/// is no request to describe. No <c>IHttpContextAccessor</c>, no <c>HttpContext</c>, no invented
/// request metadata.
///
/// ENUMERATION REMAINS FENCED. <c>ListAllEnabledBySourceSystemAsync</c> throws
/// <see cref="NotSupportedException"/> because cross-tenant enumeration still has no scheduler
/// identity, and <c>Odoo:PollingEnabled</c> is off by default. This slice corrects execution BELOW
/// enumeration; it does not open the fence.
///
/// Overlap prevention is two-layered and deliberately so: <see cref="ActiveSyncs"/> suppresses
/// duplicate ticks within this service, and the executor's own process-wide lock is what actually
/// serialises a scheduled run against a concurrent HTTP one.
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
        // EnableMockPolling is deliberately NOT reported: the scheduler no longer consults it, and the
        // mock path it used to gate is unreachable dead code. Advertising a mode that cannot occur
        // would be the log describing work the service does not do.
        logger.LogInformation("Odoo scheduler started — interval={Interval}", interval);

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
        // O2c: NO EXCEPTION OBJECT. A repository failure here is a database exception whose text and
        // inner detail belong to Npgsql, not to this connector.
        catch (Exception ex)
        {
            logger.LogError(
                "Odoo scheduler: failed to list connectors — skipping tick kind={Kind}",
                OdooFailure.FromException(ex).Kind);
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
            var svc = scope.ServiceProvider.GetRequiredService<IOdooConnectorService>();

            // THE TRUTHFUL NON-HTTP CONTEXT. No actor, because no user asked for this; System
            // provenance, because there is no request to describe. connectorId is passed EXPLICITLY:
            // this call previously discarded the instance the scheduler had already selected and
            // keyed its overlap guard on, so for an organization owning two Odoo connectors both
            // loop iterations re-resolved to whichever row came back first — one instance synced
            // twice, the other never, while the log lines still reported the loop's connector id.
            var context = ConnectorExecutionContext.ForOrganization(
                connector.OrganizationId,
                connectorId,
                actorUserId: null,
                provenance: ConnectorRequestProvenance.System);

            logger.LogInformation(
                "Odoo scheduler: syncing connector_id={ConnectorId} org={OrgId}",
                connectorId, connector.OrganizationId);

            // Scheduled is minted HERE and is the only trigger this service can produce. Eligibility,
            // the overlap lock and Vault all happen below this call, in that order.
            var result = await svc.SyncNowAsync(
                context,
                new ConnectorSyncRequest { Trigger = ConnectorSyncTrigger.Scheduled },
                ct);

            logger.LogInformation(
                "Odoo scheduler: connector_id={ConnectorId} status={Status} " +
                "dispatched={Dispatched} skipped={Skipped} failed={Failed}",
                connectorId, result.Status,
                result.EventsDispatched, result.DuplicatesSkipped, result.FailedRecords);
        }
        catch (KeyNotFoundException)
        {
            // THE CONNECTOR DISAPPEARED between enumeration and execution. Deliberately NOT logged as
            // an ordinary eligibility block: a deleted connector is a different fact from a connector
            // waiting for an operator, and collapsing the two would hide a deletion race inside the
            // routine "skipped" noise of every tick.
            logger.LogWarning(
                "Odoo scheduler: connector_id={ConnectorId} org={OrgId} disappeared between "
                + "enumeration and execution — nothing was run for it",
                connectorId, connector.OrganizationId);
        }
        // O2c: NO EXCEPTION OBJECT, AND THIS IS THE WIDEST OF THE SEVEN. It wraps the ENTIRE per-connector
        // execution — eligibility, Vault, the Odoo clients, ingest dispatch and every repository write — so it
        // can receive literally any exception the sync path produces. Proving that set safe would mean proving
        // every current and future exception in it safe, which is the opposite of a structural argument.
        catch (Exception ex)
        {
            logger.LogError(
                "Odoo scheduler: unhandled error for connector_id={ConnectorId} kind={Kind}",
                connectorId, OdooFailure.FromException(ex).Kind);
        }
        finally
        {
            ActiveSyncs.TryRemove(connectorId, out _);
        }
    }
}
