using System.ComponentModel.DataAnnotations;
using OrqentraApi.Connectors.Dto;
using OrqentraApi.Connectors.Models;

namespace OrqentraApi.Connectors;

public sealed class ConnectorService(
    IConnectorRepository repository,
    ILogger<ConnectorService> logger) : IConnectorService
{
    public async Task<ConnectorRecord> RegisterAsync(
        string organizationId, RegisterConnectorRequest req, CancellationToken ct = default)
    {
        AssertVaultRef(req.CredentialRef);
        AssertPollingInterval(req.TransportMode, req.PollingIntervalSec);
        AssertEventTypeDefinitions(req.EventTypeDefinitions);

        var now = DateTimeOffset.UtcNow;
        var record = new ConnectorRecord
        {
            ConnectorId              = Guid.NewGuid(),
            OrganizationId           = organizationId,
            ConnectorType            = req.ConnectorType,
            SourceSystem             = req.SourceSystem,
            AuthMethod               = req.AuthMethod,
            CredentialRef            = req.CredentialRef,
            TransportMode            = req.TransportMode,
            PollingIntervalSec       = req.PollingIntervalSec,
            EventTypeDefinitions     = req.EventTypeDefinitions,
            UesMapping               = req.UesMapping,
            RetryPolicy              = req.RetryPolicy,
            RateLimitPolicy          = req.RateLimitPolicy,
            Version                  = req.Version,
            Enabled                  = true,
            BackfillSupported        = req.BackfillSupported,
            IncrementalSyncSupported = req.IncrementalSyncSupported,
            DataRetentionPolicy      = req.DataRetentionPolicy,
            SyncLogRetentionDays     = req.SyncLogRetentionDays,
            CreatedAt                = now,
            UpdatedAt                = now,
        };

        var created = await repository.CreateAsync(record, ct);

        logger.LogInformation(
            "Connector registered connector_id={ConnectorId} type={ConnectorType} source={SourceSystem} org={OrganizationId}",
            created.ConnectorId, created.ConnectorType, created.SourceSystem, created.OrganizationId);

        return created;
    }

    public Task<ConnectorRecord?> GetByIdAsync(Guid connectorId, string organizationId, CancellationToken ct = default)
        => repository.FindAsync(connectorId, organizationId, ct);

    public Task<IReadOnlyList<ConnectorRecord>> ListAsync(string organizationId, CancellationToken ct = default)
        => repository.ListByOrgAsync(organizationId, ct);

    public async Task<ConnectorRecord> UpdateAsync(
        Guid connectorId, string organizationId, UpdateConnectorRequest req, CancellationToken ct = default)
    {
        var record = await RequireOwnedAsync(connectorId, organizationId, ct);

        if (req.CredentialRef is not null)
            AssertVaultRef(req.CredentialRef);

        if (req.TransportMode is not null || req.PollingIntervalSec is not null)
            AssertPollingInterval(
                req.TransportMode ?? record.TransportMode,
                req.PollingIntervalSec ?? record.PollingIntervalSec);

        if (req.EventTypeDefinitions is not null)
            AssertEventTypeDefinitions(req.EventTypeDefinitions);

        if (req.AuthMethod           is not null) record.AuthMethod           = req.AuthMethod;
        if (req.CredentialRef        is not null) record.CredentialRef        = req.CredentialRef;
        if (req.TransportMode        is not null) record.TransportMode        = req.TransportMode;
        if (req.PollingIntervalSec   is not null) record.PollingIntervalSec   = req.PollingIntervalSec;
        if (req.EventTypeDefinitions is not null) record.EventTypeDefinitions = req.EventTypeDefinitions;
        if (req.UesMapping           is not null) record.UesMapping           = req.UesMapping;
        if (req.RetryPolicy          is not null) record.RetryPolicy          = req.RetryPolicy;
        if (req.RateLimitPolicy      is not null) record.RateLimitPolicy      = req.RateLimitPolicy;
        if (req.Version              is not null) record.Version              = req.Version;
        if (req.BackfillSupported        is not null) record.BackfillSupported        = req.BackfillSupported;
        if (req.IncrementalSyncSupported is not null) record.IncrementalSyncSupported = req.IncrementalSyncSupported;
        if (req.DataRetentionPolicy      is not null) record.DataRetentionPolicy      = req.DataRetentionPolicy;
        if (req.SyncLogRetentionDays     is not null) record.SyncLogRetentionDays     = req.SyncLogRetentionDays;
        record.UpdatedAt = DateTimeOffset.UtcNow;

        logger.LogInformation(
            "Connector updated connector_id={ConnectorId} org={OrganizationId}", connectorId, organizationId);

        return await repository.UpdateAsync(record, ct);
    }

    public async Task<ConnectorRecord> EnableAsync(Guid connectorId, string organizationId, CancellationToken ct = default)
    {
        var record = await RequireOwnedAsync(connectorId, organizationId, ct);
        record.Enabled = true;
        record.Health.HealthStatus = "healthy";
        record.UpdatedAt = DateTimeOffset.UtcNow;
        return await repository.UpdateAsync(record, ct);
    }

    public async Task<ConnectorRecord> DisableAsync(Guid connectorId, string organizationId, CancellationToken ct = default)
    {
        var record = await RequireOwnedAsync(connectorId, organizationId, ct);
        record.Enabled = false;
        record.Health.HealthStatus = "disabled";
        record.UpdatedAt = DateTimeOffset.UtcNow;
        return await repository.UpdateAsync(record, ct);
    }

    public async Task<ConnectorHealth> GetHealthAsync(Guid connectorId, string organizationId, CancellationToken ct = default)
    {
        var record = await RequireOwnedAsync(connectorId, organizationId, ct);
        return record.Health;
    }

    public async Task<IReadOnlyList<ConnectorSyncLogEntry>> GetLogsAsync(
        Guid connectorId, string organizationId, int limit = 50, CancellationToken ct = default)
    {
        // Verify ownership — preserves 404 for cross-org access.
        await RequireOwnedAsync(connectorId, organizationId, ct);
        // Sync logs table not yet implemented (no connector_sync_logs migration).
        return [];
    }

    public async Task<ConnectorTestResult> TestConnectionAsync(
        Guid connectorId, string organizationId, CancellationToken ct = default)
    {
        await RequireOwnedAsync(connectorId, organizationId, ct);
        // Placeholder — per-connector test logic is implemented in the connector packages.
        return new ConnectorTestResult(
            Success: false,
            Message: "Test connection is not yet implemented for this connector type",
            CheckedAt: DateTimeOffset.UtcNow);
    }

    // ── Private ───────────────────────────────────────────────────────────────

    private async Task<ConnectorRecord> RequireOwnedAsync(Guid connectorId, string organizationId, CancellationToken ct)
    {
        var record = await repository.FindAsync(connectorId, organizationId, ct);
        if (record is null)
            throw new KeyNotFoundException($"Connector {connectorId} not found");
        return record;
    }

    private static void AssertVaultRef(string credentialRef)
    {
        if (!credentialRef.StartsWith("vault:secret/orqentra/", StringComparison.OrdinalIgnoreCase))
            throw new ValidationException(
                "credential_ref must be a Vault path starting with 'vault:secret/orqentra/'. Actual credentials must never be stored directly.");
    }

    private static void AssertPollingInterval(string transportMode, int? pollingIntervalSec)
    {
        if (transportMode == "polling" && pollingIntervalSec is null)
            throw new ValidationException("polling_interval_sec is required when transport_mode is 'polling'");
    }

    private static void AssertEventTypeDefinitions(IReadOnlyList<EventTypeDefinition> defs)
    {
        if (defs.Count == 0)
            throw new ValidationException("event_type_definitions must contain at least one event type");

        foreach (var d in defs)
        {
            if (string.IsNullOrWhiteSpace(d.EventType))
                throw new ValidationException("Each event_type_definition must have a non-empty event_type");
        }
    }
}
