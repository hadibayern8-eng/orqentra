using OrqentraApi.Connectors.Models;
using OrqentraApi.Connectors.Framework;
using OrqentraApi.Connectors.Odoo;

namespace OrqentraApi.Tests.Connectors;

/// <summary>
/// Test-only convenience that mirrors EXACTLY what the legacy /v1/connectors/odoo/* routes do:
/// resolve the organization's sole Odoo connector, then call the instance-safe core method with a
/// concrete id.
///
/// WHY THIS EXISTS RATHER THAN A NULLABLE PARAMETER
/// Phase C1 made connectorId mandatory on every core execution method precisely so no production
/// caller can drift into sole-instance behaviour by omitting an argument. That change left a large
/// body of pre-existing tests calling e.g. <c>TestConnectionAsync(orgId)</c> — tests whose intent
/// really is "the organization's one Odoo connector", because that is the scenario they set up.
///
/// Rewriting each call site to fetch an id first would have churned dozens of assertions without
/// changing what any of them proves. These extensions preserve that intent exactly while keeping
/// the production contract strict: they are visible only to tests, they resolve through the same
/// explicitly named legacy helpers the controller uses, and they therefore inherit the same
/// behaviour — including throwing AmbiguousConnectorInstanceException when an organization owns
/// several Odoo connectors.
///
/// New tests for instance-addressed behaviour must NOT use these. Call the core methods with an
/// explicit id (see OdooInstanceAddressingTests).
/// </summary>
internal static class LegacySoleInstanceTestExtensions
{
    /// <summary>
    /// The tenant's sole Odoo connector, or null when it owns none. Resolved through the one
    /// surviving legacy resolver; the tolerant "null when none" production variant retired with the
    /// source-wide reads (C+1), so the tolerance lives here, visible only to tests.
    /// </summary>
    public static async Task<ConnectorRecord?> GetConnectorAsync(
        this IOdooConnectorService service, string organizationId, CancellationToken ct = default)
    {
        Guid connectorId;
        try
        {
            connectorId = await service.RequireSoleConnectorIdAsync(organizationId, ct);
        }
        catch (KeyNotFoundException)
        {
            return null;
        }

        return await service.GetConnectorAsync(organizationId, connectorId, ct);
    }

    // ConfigureAsync wrapper REMOVED in D5-B — the underlying member is retired.

    public static async Task<OdooTestResult> TestConnectionAsync(
        this IOdooConnectorService service, string organizationId, CancellationToken ct = default)
        => await service.TestConnectionAsync(
            organizationId, await service.RequireSoleConnectorIdAsync(organizationId, ct), ct);

    /// <summary>
    /// The sole-instance Sync shim. It now builds the same trusted context shape a production caller
    /// builds — resolved instance, closed trigger — so a test exercising "the tenant's only connector"
    /// still goes through the typed funnel rather than a signature that no longer exists.
    ///
    /// Provenance is deliberately System here: this helper stands in for a NON-HTTP caller. The tests
    /// that assert HTTP provenance drive the real controller instead.
    /// </summary>
    public static async Task<OdooSyncResult> SyncNowAsync(
        this IOdooConnectorService service, string organizationId,
        ConnectorSyncTrigger trigger = ConnectorSyncTrigger.Manual, CancellationToken ct = default)
        => await service.SyncNowAsync(
            ConnectorExecutionContext.ForOrganization(
                organizationId,
                await service.RequireSoleConnectorIdAsync(organizationId, ct)),
            new ConnectorSyncRequest { Trigger = trigger },
            ct);

    // GetConfigAsync wrapper REMOVED in D5-B — the underlying member is retired.

    // GetSyncHistoryAsync wrapper REMOVED in C+1 — the underlying member is retired. Tests observe
    // recorded runs through IOdooSyncHistoryRepository.GetHistoryPageAsync instead.

    // ── Discovery and backfill ────────────────────────────────────────────────
    // These services have no sole-instance resolver of their own — deliberately, since only the
    // legacy routes need one and they already resolve through IOdooConnectorService. Tests supply
    // the id the same way, which is why these overloads take the connector service too.

    public static async Task<OdooDiscoverySnapshot> RunDiscoveryAsync(
        this IOdooDiscoveryService discovery, IOdooConnectorService connectors,
        string organizationId, CancellationToken ct = default)
        => await discovery.RunDiscoveryAsync(
            ConnectorExecutionContext.ForOrganization(
                organizationId,
                await connectors.RequireSoleConnectorIdAsync(organizationId, ct)),
            ct);

    // GetLatestSnapshotAsync and GetSyncPlanAsync wrappers REMOVED in C+1 — the underlying
    // discovery-service reads are retired. Persisted snapshots are read from the repository.

    /// <summary>
    /// The sole-instance Backfill shim. It now builds the same trusted context shape a production caller
    /// builds and converts the legacy wire mode exactly once, so a test exercising "the tenant's only
    /// connector" still goes through the typed funnel.
    ///
    /// Provenance is System here: this helper stands in for a NON-HTTP caller. Tests that assert HTTP
    /// provenance drive the real controller instead.
    /// </summary>
    public static async Task<OdooBackfillResult> RunBackfillAsync(
        this IOdooBackfillService backfill, IOdooConnectorService connectors,
        string organizationId, OdooBackfillRequest request,
        string? actorUserId = null, CancellationToken ct = default)
        => await backfill.RunBackfillAsync(
            ConnectorExecutionContext.ForOrganization(
                organizationId,
                await connectors.RequireSoleConnectorIdAsync(organizationId, ct),
                actorUserId),
            new ConnectorBackfillRequest
            {
                Mode = OdooBackfillModes.FromWire(request.Mode),
                Entities = request.Models,
                From = string.IsNullOrWhiteSpace(request.From)
                    ? null : DateTimeOffset.Parse(request.From),
                To = string.IsNullOrWhiteSpace(request.To)
                    ? null : DateTimeOffset.Parse(request.To),
                DryRun = request.DryRun,
                ConfirmForceRepublish = request.ConfirmForceRepublish,
            },
            ct);
}
