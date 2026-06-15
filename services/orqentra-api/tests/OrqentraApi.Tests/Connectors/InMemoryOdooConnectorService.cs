using OrqentraApi.Connectors.Models;
using OrqentraApi.Connectors.Odoo;

namespace OrqentraApi.Tests.Connectors;

/// <summary>
/// In-memory test double for IOdooConnectorService.
/// Returns deterministic mock responses without making HTTP calls.
/// </summary>
public sealed class InMemoryOdooConnectorService : IOdooConnectorService
{
    private static readonly Guid StubRunId =
        new("bb000000-0000-0000-0000-000000000001");

    private ConnectorRecord? _connector;
    private bool _configured;

    public Task<ConnectorRecord?> GetConnectorAsync(string organizationId, CancellationToken ct = default)
        => Task.FromResult(_connector);

    public Task<ConnectorRecord> ConfigureAsync(
        string organizationId, OdooConfigureRequest req, CancellationToken ct = default)
    {
        _configured = true;
        var record = MakeRecord(organizationId);
        record.CredentialRef = $"vault:secret/orqentra/{organizationId}/connectors/odoo";
        _connector = record;
        return Task.FromResult(record);
    }

    public Task<OdooTestResult> TestConnectionAsync(
        string organizationId, CancellationToken ct = default)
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

    // Tracks every call to SyncNowAsync for assertion in scheduler tests.
    public List<(string OrgId, string Trigger)> SyncCalls { get; } = new();

    public Task<OdooSyncResult> SyncNowAsync(
        string organizationId, string trigger = "manual", CancellationToken ct = default)
    {
        SyncCalls.Add((organizationId, trigger));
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
        string organizationId, CancellationToken ct = default)
        => Task.FromResult<OdooConfigResponse?>(
            _configured ? new OdooConfigResponse(
                Url:                  "https://odoo.example.com",
                Database:             "testdb",
                Username:             "admin",
                ApiMode:              OdooApiMode.Auto,
                DetectedApiMode:      null,
                DetectedOdooVersion:  null) : null);

    public Task<IReadOnlyList<OdooSyncRun>> GetSyncHistoryAsync(
        string organizationId, CancellationToken ct = default)
        => Task.FromResult<IReadOnlyList<OdooSyncRun>>([]);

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
