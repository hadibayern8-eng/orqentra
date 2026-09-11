using OrqentraApi.Connectors.Models;
using OrqentraApi.Connectors.Framework;
using OrqentraApi.Connectors.Odoo;

namespace OrqentraApi.Tests.Connectors;

/// <summary>
/// Recording test doubles for the three Odoo services the generic adapter delegates to.
///
/// Separate from the existing InMemoryOdoo* doubles on purpose: those return fixed responses and
/// are shared by controller/scheduler suites, whereas these let a test set the exact result to be
/// projected AND assert the exact arguments that arrived. Reusing the shared doubles would have
/// meant either weakening their fixed responses (affecting unrelated suites) or asserting less.
/// </summary>
public sealed class RecordingOdooConnectorService : IOdooConnectorService
{
    /// <summary>
    /// D5: not modelled by this double. The suites using it exercise routing and authorization, not
    /// external Odoo verification — throwing keeps that honest rather than letting a future test
    /// appear to prove activation behaviour against a double that performs none.
    /// </summary>
    public Task<OdooTestResult> RunTestAsync(
        OrqentraApi.Connectors.Models.ConnectorRecord connector, string organizationId,
        OdooExecutionResolution resolution, CancellationToken ct = default)
        => throw new NotSupportedException("This double does not model external Odoo verification.");

    public List<(string OrgId, Guid ConnectorId)> TestConnectionCalls { get; } = [];
    public List<(string OrgId, Guid ConnectorId)> GetConnectorCalls { get; } = [];
    public List<(string OrgId, Guid ConnectorId, ConnectorSyncTrigger Trigger)> SyncCalls { get; } = [];

    /// <summary>The FULL context each Sync call carried, so attribution loss is observable.</summary>
    public List<ConnectorExecutionContext> SyncContexts { get; } = [];

    // Convenience views kept so existing assertions stay readable.
    public List<string> TestConnectionOrgs => TestConnectionCalls.Select(c => c.OrgId).ToList();
    public List<string> GetConnectorOrgs => GetConnectorCalls.Select(c => c.OrgId).ToList();

    /// <summary>Overridable result for TestConnectionAsync.</summary>
    public OdooTestResult TestResult { get; init; } = new(
        Success: true, Message: "ok", CheckedAt: DateTimeOffset.UtcNow, MockMode: false);

    /// <summary>Status string SyncNowAsync reports, for exercising the status projection.</summary>
    public string SyncStatus { get; init; } = "success";

    /// <summary>Connector returned by GetConnectorAsync. Null models "tenant has no connector".</summary>
    public ConnectorRecord? Connector { get; init; } = new()
    {
        ConnectorId = new Guid("a1b2c3d4-e5f6-7890-abcd-ef1234567890"),
        OrganizationId = "00000000-0000-0000-0000-000000000001",
        ConnectorType = "erp",
        SourceSystem = "odoo",
        TransportMode = "polling",
        Health = new ConnectorHealth
        {
            HealthStatus = "degraded",
            ConsecutiveFailures = 4,
            EventsIngestedToday = 42,
            LastSuccessfulSyncAt = DateTimeOffset.UtcNow.AddHours(-2),
            LastError = new ConnectorLastError("upstream timeout", DateTimeOffset.UtcNow.AddMinutes(-5)),
        },
    };

    public Task<ConnectorRecord> GetConnectorAsync(
        string organizationId, Guid connectorId, CancellationToken ct = default)
    {
        GetConnectorCalls.Add((organizationId, connectorId));
        return Task.FromResult(Connector ?? throw new KeyNotFoundException(
            $"Connector {connectorId} not found"));
    }

    public Task<Guid?> TryResolveSoleConnectorIdAsync(
        string organizationId, CancellationToken ct = default)
        => Task.FromResult(Connector?.ConnectorId);

    public Task<Guid> RequireSoleConnectorIdAsync(
        string organizationId, CancellationToken ct = default)
        => Task.FromResult(Connector?.ConnectorId ?? throw new KeyNotFoundException(
            $"No Odoo connector registered for organization {organizationId}"));

    public Task<OdooTestResult> TestConnectionAsync(
        string organizationId, Guid connectorId, CancellationToken ct = default)
    {
        TestConnectionCalls.Add((organizationId, connectorId));
        return Task.FromResult(TestResult);
    }

    public Task<OdooSyncResult> SyncNowAsync(
        ConnectorExecutionContext context, ConnectorSyncRequest request,
        CancellationToken ct = default)
    {
        SyncContexts.Add(context);
        SyncCalls.Add((context.OrganizationId, context.ConnectorId ?? Guid.Empty, request.Trigger));
        return Task.FromResult(new OdooSyncResult(
            SyncRunId: new Guid("bb000000-0000-0000-0000-000000000001"),
            EventsDispatched: 7,
            SyncMode: "real",
            Status: SyncStatus,
            CompletedAt: DateTimeOffset.UtcNow,
            RecordsFetched: 10,
            DuplicatesSkipped: 2,
            FailedRecords: 1));
    }

    public Task<ConnectorRecord> ConfigureAsync(
        string organizationId, Guid connectorId, OdooConfigureRequest req,
        CancellationToken ct = default)
        => throw new NotSupportedException(
            "Configure is not part of the Phase A generic execution contract — see the phase notes.");

    public Task<OdooConfigResponse?> GetConfigAsync(
        string organizationId, Guid connectorId, CancellationToken ct = default)
        => Task.FromResult<OdooConfigResponse?>(null);

    public Task<IReadOnlyList<OdooSyncRun>> GetSyncHistoryAsync(
        string organizationId, Guid connectorId, CancellationToken ct = default)
        => Task.FromResult<IReadOnlyList<OdooSyncRun>>([]);
}

public sealed class RecordingOdooDiscoveryService : IOdooDiscoveryService
{
    public List<(string OrgId, Guid ConnectorId)> RunDiscoveryCalls { get; } = [];
    public List<string> RunDiscoveryOrgs => RunDiscoveryCalls.Select(c => c.OrgId).ToList();

    public Task<OdooDiscoverySnapshot> RunDiscoveryAsync(
        ConnectorExecutionContext context, CancellationToken ct = default)
    {
        // The recorded id is the one the CONTEXT names — the same instance the generic gate will
        // read ownership for. A null here would mean a caller reached discovery without naming an
        // instance, which the service itself refuses.
        RunDiscoveryCalls.Add((context.OrganizationId, context.ConnectorId ?? Guid.Empty));
        return Task.FromResult(MakeSnapshot(context.OrganizationId));
    }

    public Task<OdooDiscoverySnapshot?> GetLatestSnapshotAsync(
        string organizationId, Guid connectorId, CancellationToken ct = default)
        => Task.FromResult<OdooDiscoverySnapshot?>(MakeSnapshot(organizationId));

    public Task<OdooSyncPlanResponse?> GetSyncPlanAsync(
        string organizationId, Guid connectorId, CancellationToken ct = default)
        => Task.FromResult<OdooSyncPlanResponse?>(MakeSnapshot(organizationId).SyncPlan);

    // Two models across one domain: one recommended for sync, one not — so the generic projection's
    // counts and grouping are both observable.
    private static OdooDiscoverySnapshot MakeSnapshot(string orgId) => new()
    {
        SnapshotId = new Guid("cc000000-0000-0000-0000-000000000001"),
        OrganizationId = orgId,
        ConnectorId = "a1b2c3d4-e5f6-7890-abcd-ef1234567890",
        OdooVersion = "17.0",
        ApiMode = "xmlrpc",
        Status = "success",
        DiscoveredAt = DateTimeOffset.UtcNow,
        SyncPlan = new OdooSyncPlanResponse
        {
            OrganizationId = orgId,
            OdooVersion = "17.0",
            Domains =
            [
                new OdooDiscoveryDomain
                {
                    Domain = "sales",
                    Status = "available",
                    Models =
                    [
                        new OdooDiscoveryModelResult
                        {
                            Model = "sale.order",
                            Available = true,
                            Accessible = true,
                            SyncEnabledRecommended = true,
                            AvailableFields = ["name", "write_date", "amount_total"],
                        },
                        new OdooDiscoveryModelResult
                        {
                            Model = "crm.lead",
                            Available = true,
                            Accessible = false,
                            SyncEnabledRecommended = false,
                            AvailableFields = ["name"],
                        },
                    ],
                },
            ],
        },
    };
}

public sealed class RecordingOdooBackfillService : IOdooBackfillService
{
    public List<(string OrgId, ConnectorBackfillRequest Request, Guid ConnectorId, string? ActorUserId)>
        Calls { get; } = [];

    /// <summary>The FULL context each call carried, so attribution loss is observable.</summary>
    public List<ConnectorExecutionContext> Contexts { get; } = [];

    public Task<OdooBackfillResult> RunBackfillAsync(
        ConnectorExecutionContext context,
        ConnectorBackfillRequest request,
        CancellationToken ct = default)
    {
        Contexts.Add(context);
        Calls.Add((context.OrganizationId, request,
                   context.ConnectorId ?? Guid.Empty, context.ActorUserId));

        return Task.FromResult(new OdooBackfillResult
        {
            Mode = OdooBackfillModes.ToWire(request.Mode),
            DryRun = request.DryRun,
            Models = [],
            TotalRecordsScanned = 20,
            TotalEventsMissing = 5,
            TotalEventsRepublished = 4,
            TotalEventsAlreadyPresent = 15,
            TotalFailedRecords = 1,
            Status = "success",
            StartedAt = DateTimeOffset.UtcNow.AddSeconds(-5),
            CompletedAt = DateTimeOffset.UtcNow,
            Warnings = ["fallback to sale.order"],
        });
    }
}
