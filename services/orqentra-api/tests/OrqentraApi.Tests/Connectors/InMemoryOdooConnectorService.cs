using OrqentraApi.Connectors.Framework;
using OrqentraApi.Connectors.Models;
using OrqentraApi.Connectors.Odoo;

namespace OrqentraApi.Tests.Connectors;

/// <summary>
/// In-memory test double for IOdooConnectorService.
/// Returns deterministic mock responses without making HTTP calls.
/// </summary>
public sealed class InMemoryOdooConnectorService : IOdooConnectorService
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

    private static readonly Guid StubRunId =
        new("bb000000-0000-0000-0000-000000000001");

    private ConnectorRecord? _connector;
    private bool _configured;

    public Task<ConnectorRecord> GetConnectorAsync(
        string organizationId, Guid connectorId, CancellationToken ct = default)
        => Task.FromResult(_connector);

    public Task<ConnectorRecord> ConfigureAsync(
        string organizationId, Guid connectorId, OdooConfigureRequest req,
        CancellationToken ct = default)
    {
        _configured = true;
        var record = MakeRecord(organizationId);
        record.CredentialRef = $"vault:secret/orqentra/{organizationId}/connectors/odoo";
        _connector = record;
        return Task.FromResult(record);
    }

    public Task<OdooTestResult> TestConnectionAsync(
        string organizationId, Guid connectorId, CancellationToken ct = default)
    {
        var result = new OdooTestResult(
            Success: true,
            Message: _configured
                ? "Connection successful (test double)"
                : "[LOCAL DEV MOCK] No API key configured.",
            CheckedAt: DateTimeOffset.UtcNow,
            MockMode: !_configured);
        return Task.FromResult(result);
    }

    // Tracks every call to SyncNowAsync for assertion in scheduler tests. The trigger is the CLOSED
    // enum now, so a test asserting "the scheduler minted Scheduled" is checking a value no caller
    // could have spelled differently.
    public List<(string OrgId, ConnectorSyncTrigger Trigger)> SyncCalls { get; } = new();

    /// <summary>connectorId supplied per SyncNowAsync call, index-aligned with SyncCalls.</summary>
    public List<Guid> SyncConnectorIds { get; } = new();

    /// <summary>The FULL context each call carried, so attribution loss is observable.</summary>
    public List<ConnectorExecutionContext> SyncContexts { get; } = new();

    // A connector ROW is modelled as always present — in production it is created by
    // POST /v1/connectors before Odoo configure ever runs. Whether it has been CONFIGURED is a
    // separate thing, tracked by _connector, so routes that report "not configured" / "not found"
    // keep behaving exactly as they did.
    private static readonly Guid StubConnectorId = new("a1b2c3d4-e5f6-7890-abcd-ef1234567890");

    public Task<Guid> RequireSoleConnectorIdAsync(
        string organizationId, CancellationToken ct = default)
        => Task.FromResult(_connector?.ConnectorId ?? StubConnectorId);

    /// <summary>
    /// SI-3 scheduler tests: what the shared funnel does for a given connector — throw (a D-SI-1 refusal, a
    /// disappeared connector, a source fault) or answer a specific result. Null = the ordinary success below.
    /// </summary>
    public Func<ConnectorExecutionContext, OdooSyncResult?>? SyncBehavior { get; set; }

    public Task<OdooSyncResult> SyncNowAsync(
        ConnectorExecutionContext context, ConnectorSyncRequest request,
        CancellationToken ct = default)
    {
        SyncContexts.Add(context);
        SyncCalls.Add((context.OrganizationId, request.Trigger));
        SyncConnectorIds.Add(context.ConnectorId ?? Guid.Empty);
        if (SyncBehavior?.Invoke(context) is { } scripted)
            return Task.FromResult(scripted);
        var result = new OdooSyncResult(
            SyncRunId:         StubRunId,
            EventsDispatched:  3,
            SyncMode:          _configured ? "real" : "mock",
            Status:            "success",
            CompletedAt:       DateTimeOffset.UtcNow,
            RecordsFetched:    3,
            DuplicatesSkipped: 0,
            FailedRecords:     0);
        return Task.FromResult(result);
    }

    public Task<OdooConfigResponse?> GetConfigAsync(
        string organizationId, Guid connectorId, CancellationToken ct = default)
        => Task.FromResult<OdooConfigResponse?>(
            _configured ? new OdooConfigResponse(
                Url:                  "https://odoo.example.com",
                Database:             "testdb",
                Username:             "admin",
                ApiMode:              OdooApiMode.Auto,
                DetectedApiMode:      null,
                DetectedOdooVersion:  null) : null);

    // ── helpers ───────────────────────────────────────────────────────────────

    private static ConnectorRecord MakeRecord(string orgId) => new()
    {
        ConnectorId    = new Guid("a1b2c3d4-e5f6-7890-abcd-ef1234567890"),
        OrganizationId = orgId,
        ConnectorType  = "erp",
        SourceSystem   = "odoo",
        CredentialRef  = "",
        AuthMethod     = "api_key",
        TransportMode  = "polling",
        PollingIntervalSec = 300,
        Version  = "17.0",
        Enabled  = true,
        UpdatedAt = DateTimeOffset.UtcNow,
        CreatedAt = DateTimeOffset.UtcNow,
        Health = new ConnectorHealth { HealthStatus = "healthy" },
    };
}
