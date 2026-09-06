using System.ComponentModel.DataAnnotations;
using OrqentraApi.Connectors.Dto;
using OrqentraApi.Connectors.Framework;
using OrqentraApi.Connectors.Models;
using OrqentraApi.Secrets;

namespace OrqentraApi.Connectors;

public sealed class ConnectorService(
    IConnectorRepository repository,
    IConnectorAdapterResolver adapters,
    IConfiguration configuration,
    ILogger<ConnectorService> logger) : IConnectorService
{
    public async Task<ConnectorRecord> RegisterAsync(
        string organizationId, RegisterConnectorRequest req, CancellationToken ct = default)
    {
        // FIRST: identity. A connector whose source system has no adapter can never be executed,
        // so it must not reach the database at all. This is the single normal write path —
        // ConnectorService.RegisterAsync is the ONLY caller of repository.CreateAsync anywhere in
        // the service — so validating here covers every ordinary application write, not just the
        // HTTP controller.
        AssertSupportedSourceSystem(req.SourceSystem);
        AssertNoReservedMetadataKeys(req.UesMapping);
        AssertCredentialRefNotSupplied(req.CredentialRef);
        AssertPollingInterval(req.TransportMode, req.PollingIntervalSec);
        AssertEventTypeDefinitions(req.EventTypeDefinitions);

        var now = DateTimeOffset.UtcNow;
        var connectorId = Guid.NewGuid();

        // THE CREDENTIAL REFERENCE IS DERIVED, NOT ACCEPTED. It is a pure function of three
        // immutable values — deployment environment, organization, connector — so it can only be
        // minted here, after the id exists. Deriving it at registration is what finally makes
        // "credential_ref is immutable" true from birth rather than from first configuration.
        //
        // ZERO Vault contact: this creates a PATH, not a secret. Nothing is stored until a secret
        // mutation actually writes one.
        var credentialRef = CredentialReference.Create(
            VaultEnvironmentSegment.Resolve(configuration), Guid.Parse(organizationId), connectorId);

        var record = new ConnectorRecord
        {
            ConnectorId              = connectorId,
            OrganizationId           = organizationId,
            ConnectorType            = req.ConnectorType,
            SourceSystem             = req.SourceSystem,
            AuthMethod               = req.AuthMethod,
            CredentialRef            = credentialRef.ToString(),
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

        // CREDENTIAL_REF IS IMMUTABLE AFTER REGISTRATION.
        //
        // It is not an ordinary editable attribute — it is an IDENTITY property. The canonical
        // reference is a pure function of three immutable values (deployment environment,
        // organization_id, connector_id), so the only reference this connector can ever legitimately
        // carry is the one it already has, and CredentialReference.Parse re-derives exactly that on
        // every resolve.
        //
        // Allowing a write also breaks secret-mutation recovery: a pending mutation is fenced
        // against a specific Vault path, and a reference edited between the baseline read and the
        // fence would send recovery to the wrong document. Blocking it only while a marker exists
        // still leaves that race, so it is blocked outright.
        //
        // An IDENTICAL value is accepted, so an ordinary read-modify-write PUT that echoes the
        // connector back is not gratuitously rejected. A DIFFERENT value is refused loudly rather
        // than silently ignored — a caller that believed it repointed a credential must find out.
        if (req.CredentialRef is not null)
        {
            // No shape check any more: since D5-B the stored value is server-derived, so the only
            // acceptable submitted value is that exact string. A prefix check would be strictly
            // weaker than the equality below.
            if (!string.Equals(req.CredentialRef, record.CredentialRef, StringComparison.Ordinal))
                throw new ValidationException(
                    "credential_ref is immutable after registration. It is derived from the " +
                    "connector's environment, organization and id, so it cannot be repointed; " +
                    "omit it, or send the connector's existing value unchanged.");
        }

        if (req.TransportMode is not null || req.PollingIntervalSec is not null)
            AssertPollingInterval(
                req.TransportMode ?? record.TransportMode,
                req.PollingIntervalSec ?? record.PollingIntervalSec);

        if (req.EventTypeDefinitions is not null)
            AssertEventTypeDefinitions(req.EventTypeDefinitions);

        if (req.UesMapping is not null)
            AssertNoReservedMetadataKeys(req.UesMapping);

        if (req.AuthMethod           is not null) record.AuthMethod           = req.AuthMethod;
        if (req.TransportMode        is not null) record.TransportMode        = req.TransportMode;
        if (req.PollingIntervalSec   is not null) record.PollingIntervalSec   = req.PollingIntervalSec;
        if (req.EventTypeDefinitions is not null) record.EventTypeDefinitions = req.EventTypeDefinitions;
        // ues_mapping keeps its documented semantics — null means "no change", and a supplied map
        // fully REPLACES the previous one (so {} clears the event mappings). The only change here
        // is that server-owned reserved entries survive that replacement: they are not UES
        // mappings, the caller neither sent nor owns them, and before this an ordinary event-mapping
        // edit silently deleted the connector's Odoo configuration.
        if (req.UesMapping is not null)
            record.UesMapping = MergePreservingReservedEntries(record.UesMapping, req.UesMapping);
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

    /// <summary>
    /// Rejects any source_system that is not an EXACT registered adapter identity.
    ///
    /// Deliberately rejects rather than repairs. "Odoo", "ODOO", "odoo " and " odoo" are all
    /// invalid and stay invalid: silently trimming or lower-casing would store a value the caller
    /// did not send, and — worse — would let a record be created that
    /// OdooConnectorService/OdooBackfillService/OdooSchedulerService could not find, since all
    /// three match with <c>SourceSystem == "odoo"</c>. A rejected registration is recoverable; a
    /// silently rewritten identity is a connector that looks registered and never runs.
    ///
    /// No names are reserved for future adapters. A source system becomes valid at the moment its
    /// adapter is actually registered, and not before.
    /// </summary>
    private void AssertSupportedSourceSystem(string sourceSystem)
    {
        if (adapters.Supports(sourceSystem)) return;

        // Registered identities are application capability metadata — no tenant data, no secret —
        // so naming them here helps the caller without disclosing anything.
        var supported = adapters.RegisteredIdentities.Count == 0
            ? "(none registered)"
            : string.Join(", ", adapters.RegisteredIdentities);

        throw new ValidationException(
            $"source_system '{sourceSystem}' is not supported: no connector adapter is registered " +
            $"for that exact identity. Supported: {supported}. Matching is exact and " +
            "case-sensitive; values are never trimmed, lower-cased, or aliased.");
    }

    /// <summary>
    /// Rejects a client-supplied <c>ues_mapping</c> that contains a server-owned reserved entry.
    ///
    /// Rejecting rather than stripping is deliberate. Silently dropping the entry would accept a
    /// request the caller believed had taken effect, and the caller would have no way to learn that
    /// part of its payload was discarded. A reserved key in the request means the caller is
    /// confused about what <c>ues_mapping</c> is for, and saying so is more useful than quietly
    /// half-applying it.
    /// </summary>
    private static void AssertNoReservedMetadataKeys(
        IReadOnlyDictionary<string, Dictionary<string, string>>? uesMapping)
    {
        var reserved = ReservedConnectorMetadataKeys.FindIn(uesMapping);
        if (reserved.Count == 0) return;

        throw new ValidationException(
            $"ues_mapping must not contain the server-owned entr{(reserved.Count == 1 ? "y" : "ies")} " +
            $"{string.Join(", ", reserved.Select(k => $"'{k}'"))}. " +
            "These are connector configuration managed by the connector's own configuration " +
            "endpoint, not UES event mappings, and they are preserved automatically across updates.");
    }

    /// <summary>
    /// Applies the caller's replacement map while carrying forward server-owned reserved entries
    /// from the record. The caller's own keys are untouched, so normal UES mapping management —
    /// including clearing every mapping with <c>{}</c> — behaves exactly as documented.
    ///
    /// Reserved entries are taken from the EXISTING record only; the request has already been
    /// rejected if it tried to supply one, so a client can never influence their value here.
    /// </summary>
    private static Dictionary<string, Dictionary<string, string>> MergePreservingReservedEntries(
        Dictionary<string, Dictionary<string, string>> existing,
        Dictionary<string, Dictionary<string, string>> replacement)
    {
        var merged = new Dictionary<string, Dictionary<string, string>>(replacement, StringComparer.Ordinal);

        foreach (var key in ReservedConnectorMetadataKeys.All)
        {
            if (existing.TryGetValue(key, out var serverOwned))
                merged[key] = serverOwned;
        }

        return merged;
    }

    /// <summary>
    /// Registration derives the credential reference; a caller must not supply one.
    ///
    /// This replaces AssertVaultRef, which only checked a PREFIX — it would have accepted
    /// <c>vault:secret/orqentra/anything</c>, including a path belonging to another tenant's
    /// connector. Refusing the field outright is strictly stronger than validating its shape.
    /// </summary>
    private static void AssertCredentialRefNotSupplied(string? credentialRef)
    {
        if (!string.IsNullOrWhiteSpace(credentialRef))
            throw new ValidationException(
                "credential_ref is derived by the server from the connector's identity and must " +
                "not be supplied. Omit it.");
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
