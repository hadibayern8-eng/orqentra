using OrqentraApi.Connectors.Models;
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
    public List<string> TestConnectionOrgs { get; } = [];
    public List<string> GetConnectorOrgs { get; } = [];
    public List<(string OrgId, string Trigger)> SyncCalls { get; } = [];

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

    public Task<ConnectorRecord?> GetConnectorAsync(string organizationId, CancellationToken ct = default)
    {
        GetConnectorOrgs.Add(organizationId);
        return Task.FromResult(Connector);
    }

    public Task<OdooTestResult> TestConnectionAsync(string organizationId, CancellationToken ct = default)
    {
        TestConnectionOrgs.Add(organizationId);
        return Task.FromResult(TestResult);
    }

    public Task<OdooSyncResult> SyncNowAsync(
        string organizationId, string trigger = "manual", CancellationToken ct = default)
    {
        SyncCalls.Add((organizationId, trigger));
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
        string organizationId, OdooConfigureRequest req, CancellationToken ct = default)
        => throw new NotSupportedException(
            "Configure is not part of the Phase A generic execution contract — see the phase notes.");

    public Task<OdooConfigResponse?> GetConfigAsync(string organizationId, CancellationToken ct = default)
        => Task.FromResult<OdooConfigResponse?>(null);

    public Task<IReadOnlyList<OdooSyncRun>> GetSyncHistoryAsync(
        string organizationId, CancellationToken ct = default)
        => Task.FromResult<IReadOnlyList<OdooSyncRun>>([]);
}

public sealed class RecordingOdooDiscoveryService : IOdooDiscoveryService
{
    public List<string> RunDiscoveryOrgs { get; } = [];

    public Task<OdooDiscoverySnapshot> RunDiscoveryAsync(
        string organizationId, CancellationToken ct = default)
    {
        RunDiscoveryOrgs.Add(organizationId);
        return Task.FromResult(MakeSnapshot(organizationId));
    }

    public Task<OdooDiscoverySnapshot?> GetLatestSnapshotAsync(
        string organizationId, CancellationToken ct = default)
        => Task.FromResult<OdooDiscoverySnapshot?>(MakeSnapshot(organizationId));

    public Task<OdooSyncPlanResponse?> GetSyncPlanAsync(
        string organizationId, CancellationToken ct = default)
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
    public List<(string OrgId, OdooBackfillRequest Request, string? ActorUserId)> Calls { get; } = [];

    public Task<OdooBackfillResult> RunBackfillAsync(
        string organizationId,
        OdooBackfillRequest request,
        string? actorUserId = null,
        CancellationToken ct = default)
    {
        Calls.Add((organizationId, request, actorUserId));

        return Task.FromResult(new OdooBackfillResult
        {
            Mode = request.Mode,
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
