using System.ComponentModel.DataAnnotations;
using OrqentraApi.Connectors.Dto;
using OrqentraApi.Connectors.Framework;
using OrqentraApi.Connectors.Framework.EventTypeCoverage;
using OrqentraApi.Connectors.Models;
using OrqentraApi.Secrets;

namespace OrqentraApi.Connectors;

public sealed class ConnectorService(
    IConnectorRepository repository,
    IConnectorAdapterResolver adapters,
    IConfiguration configuration,
    ILogger<ConnectorService> logger,
    IConnectorDeclarationReplacement declarations) : IConnectorService
{
    /// <summary>
    /// The shared registration contract vocabulary for <c>auth_method</c>. Identical — pinned by a
    /// test — to the [AllowedValues] on <see cref="RegisterConnectorRequest"/> and to the enum in
    /// contracts/connector-contract.schema.json.
    /// </summary>
    public static IReadOnlyList<string> ContractAuthMethods { get; } =
        ["oauth2", "api_key", "basic", "mtls", "saml"];

    /// <summary>
    /// The shared registration contract vocabulary for <c>transport_mode</c>. Identical — pinned by a
    /// test — to the [AllowedValues] on <see cref="RegisterConnectorRequest"/> and to the database
    /// CHECK on connectors.transport_mode.
    /// </summary>
    public static IReadOnlyList<string> ContractTransportModes { get; } =
        ["polling", "webhook", "grpc_stream"];

    public async Task<ConnectorRecord> RegisterAsync(
        string organizationId, RegisterConnectorRequest req, CancellationToken ct = default)
    {
        // FIRST: identity. A connector whose source system has no adapter can never be executed,
        // so it must not reach the database at all. This is the single normal write path —
        // ConnectorService.RegisterAsync is the ONLY caller of repository.CreateAsync anywhere in
        // the service — so validating here covers every ordinary application write, not just the
        // HTTP controller.
        AssertSupportedSourceSystem(req.SourceSystem);

        // SECOND: consistency with the adapter that identity selects. Every client-supplied field
        // that DESCRIBES the connector — its type, how it authenticates, how its data arrives, and the
        // two capability booleans — must agree with the adapter's own declaration. Driven entirely by
        // the descriptor: no source system is named here, so every connector gets exactly this rule.
        var descriptor = DescriptorFor(req.SourceSystem)
            ?? throw new InvalidOperationException(
                "The adapter registry reported a source system as supported but resolved no adapter for it.");

        AssertConsistentWithAdapter(
            req.SourceSystem, descriptor,
            req.ConnectorType, req.AuthMethod, req.TransportMode,
            req.BackfillSupported, req.IncrementalSyncSupported);

        AssertNoReservedMetadataKeys(req.UesMapping);
        AssertCredentialRefNotSupplied(req.CredentialRef);
        AssertPollingInterval(req.TransportMode, req.PollingIntervalSec);
        AssertEventTypeDefinitions(req.EventTypeDefinitions);
        AssertDeclaresOnlyDeclarableEventTypes(req.SourceSystem, descriptor, req.EventTypeDefinitions);
        AssertDeclaresRequiredEventTypes(req.SourceSystem, descriptor, req.EventTypeDefinitions);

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
        => await UpdateAsync(connectorId, organizationId, req, new ConnectorDeclarationActor(null, string.Empty), ct);

    public async Task<ConnectorRecord> UpdateAsync(
        Guid connectorId, string organizationId, UpdateConnectorRequest req,
        ConnectorDeclarationActor actor, CancellationToken ct = default)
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

        // SUPPLIED FIELDS ONLY. A value this request does not carry is not re-judged: a connector
        // registered before these rules existed must stay editable for every OTHER field, and refusing
        // an unrelated version edit because of a stored auth_method would turn a validation rule into a
        // lock.
        //
        // The contract vocabulary comes FIRST and applies to every source. UpdateConnectorRequest
        // cannot carry [AllowedValues] — the attribute rejects null, which is how a partial update says
        // "unchanged" — so without this an unknown transport_mode reached the database CHECK and
        // surfaced as a 500, and an unknown auth_method was stored silently.
        AssertContractVocabulary(req.AuthMethod, req.TransportMode);

        // Then the adapter's own declaration, when the persisted source still has one. A row whose
        // source has no registered adapter has nothing to be consistent WITH; the capability and
        // execution routes already report it as unsupported.
        var descriptor = DescriptorFor(record.SourceSystem);

        if (descriptor is not null)
        {
            AssertConsistentWithAdapter(
                record.SourceSystem, descriptor,
                connectorType: null,   // not updatable: UpdateConnectorRequest has no connector_type
                req.AuthMethod, req.TransportMode,
                req.BackfillSupported, req.IncrementalSyncSupported);
        }

        if (req.TransportMode is not null || req.PollingIntervalSec is not null)
            AssertPollingInterval(
                req.TransportMode ?? record.TransportMode,
                req.PollingIntervalSec ?? record.PollingIntervalSec);

        // SUPPLIED-FIELDS-ONLY APPLIES HERE TOO. An update that does not carry event_type_definitions
        // leaves the stored declarations untouched and is not re-judged against them. An update that DOES
        // carry them REPLACES the set, so the replacement must declare only what the adapter permits and
        // still declare everything the adapter requires — otherwise an ordinary edit could quietly retire a
        // declaration while execution kept emitting that family. Nothing is merged or repaired on the
        // caller's behalf.
        if (req.EventTypeDefinitions is not null)
        {
            AssertEventTypeDefinitions(req.EventTypeDefinitions);

            if (descriptor is not null)
            {
                AssertDeclaresOnlyDeclarableEventTypes(record.SourceSystem, descriptor, req.EventTypeDefinitions);
                AssertDeclaresRequiredEventTypes(record.SourceSystem, descriptor, req.EventTypeDefinitions);
            }
        }

        if (req.UesMapping is not null)
            AssertNoReservedMetadataKeys(req.UesMapping);

        // ── RUNTIME EVENT-TYPE H1c: A SUPPLIED DECLARATION TAKES THE GUARDED PATH ─────────────────────────────
        // Everything above (vocabulary, adapter consistency, catalog, required types, shape) has already refused
        // with 422. What remains is what only the current plan and the database can decide: does the candidate still
        // cover what the connector's CURRENT NORMAL plan can emit (409 CONNECTOR_EVENT_TYPE_COVERAGE_INCOMPLETE), and
        // is the replacement lost-update safe and audited in one transaction (409 CONFLICT on a race). The other
        // supplied fields are written in that same statement — never through the whole-row UpdateAsync, which would
        // carry this request's stale health, enabled and reserved-mapping values over concurrent writers.
        if (req.EventTypeDefinitions is not null)
        {
            await declarations.ReplaceAsync(organizationId, connectorId, req.EventTypeDefinitions, new ConnectorSuppliedFieldUpdate
            {
                AuthMethod = req.AuthMethod,
                TransportMode = req.TransportMode,
                PollingIntervalSec = req.PollingIntervalSec,
                UesMapping = req.UesMapping,
                RetryPolicy = req.RetryPolicy,
                RateLimitPolicy = req.RateLimitPolicy,
                Version = req.Version,
                BackfillSupported = req.BackfillSupported,
                IncrementalSyncSupported = req.IncrementalSyncSupported,
                DataRetentionPolicy = req.DataRetentionPolicy,
                SyncLogRetentionDays = req.SyncLogRetentionDays,
            }, actor, ct);

            logger.LogInformation(
                "Connector updated connector_id={ConnectorId} org={OrganizationId}", connectorId, organizationId);

            return await RequireOwnedAsync(connectorId, organizationId, ct);
        }

        // Below: event_type_definitions was NOT supplied (the guarded path returned above), so the stored declaration is
        // untouched — no coverage check, no fence effect, no declaration audit. Unchanged pre-H1c behaviour.
        if (req.AuthMethod           is not null) record.AuthMethod           = req.AuthMethod;
        if (req.TransportMode        is not null) record.TransportMode        = req.TransportMode;
        if (req.PollingIntervalSec   is not null) record.PollingIntervalSec   = req.PollingIntervalSec;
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

    /// <summary>The descriptor of the adapter registered for this EXACT identity, or null.</summary>
    private ConnectorAdapterDescriptor? DescriptorFor(string sourceSystem)
        => adapters.TryResolve(sourceSystem, out var adapter) && adapter is not null
            ? adapter.Descriptor
            : null;

    /// <summary>
    /// The shared contract vocabulary for the two update-path fields that have one. Null means the
    /// field was not supplied, and is never judged.
    ///
    /// The messages name the field and the permitted values, never the submitted value: on the update
    /// path these strings are unconstrained caller input.
    /// </summary>
    private static void AssertContractVocabulary(string? authMethod, string? transportMode)
    {
        if (authMethod is not null && !ContractAuthMethods.Contains(authMethod, StringComparer.Ordinal))
            throw new ValidationException(
                $"auth_method must be one of: {string.Join(", ", ContractAuthMethods)}.");

        if (transportMode is not null && !ContractTransportModes.Contains(transportMode, StringComparer.Ordinal))
            throw new ValidationException(
                $"transport_mode must be one of: {string.Join(", ", ContractTransportModes)}.");
    }

    /// <summary>
    /// THE REGISTRATION CONSISTENCY INVARIANT. Every argument that is non-null is checked against the
    /// adapter's descriptor; null means "not supplied" and is not judged.
    ///
    /// Descriptor-driven and nothing else: this method never names a source system, so the rule a
    /// second connector obeys is literally the rule the first one obeys. What each check means:
    ///
    ///   connector_type             must EQUAL the adapter's type (registration only; not updatable)
    ///   auth_method                must be one the adapter declares (unchecked when it declares none)
    ///   transport_mode             must be one the adapter declares (unchecked when it declares none)
    ///   backfill_supported         true requires the LIVE Backfill capability
    ///   incremental_sync_supported true requires the LIVE IncrementalSync capability
    ///
    /// The two booleans may under-claim (false/null is always accepted) but never over-claim: a
    /// persisted "true" would be a promise about behaviour the adapter cannot deliver.
    /// </summary>
    private static void AssertConsistentWithAdapter(
        string sourceSystem,
        ConnectorAdapterDescriptor descriptor,
        string? connectorType,
        string? authMethod,
        string? transportMode,
        bool? backfillSupported,
        bool? incrementalSyncSupported)
    {
        if (connectorType is not null
            && !string.Equals(connectorType, descriptor.ConnectorType, StringComparison.Ordinal))
        {
            throw new ValidationException(
                $"connector_type does not match the adapter registered for source_system " +
                $"'{sourceSystem}': that adapter's connector_type is '{descriptor.ConnectorType}'. " +
                "Matching is exact; the value is never normalized.");
        }

        if (authMethod is not null && !descriptor.AcceptsAuthMethod(authMethod))
        {
            throw new ValidationException(
                $"auth_method is not supported by the adapter registered for source_system " +
                $"'{sourceSystem}'. Supported: {Sorted(descriptor.SupportedAuthMethods)}.");
        }

        if (transportMode is not null && !descriptor.AcceptsTransportMode(transportMode))
        {
            throw new ValidationException(
                $"transport_mode is not supported by the adapter registered for source_system " +
                $"'{sourceSystem}'. Supported: {Sorted(descriptor.SupportedTransportModes)}.");
        }

        if (backfillSupported == true && !descriptor.Supports(ConnectorCapabilities.Backfill))
        {
            throw new ValidationException(
                $"backfill_supported cannot be true: the adapter registered for source_system " +
                $"'{sourceSystem}' does not implement backfill.");
        }

        if (incrementalSyncSupported == true && !descriptor.Supports(ConnectorCapabilities.IncrementalSync))
        {
            throw new ValidationException(
                $"incremental_sync_supported cannot be true: the adapter registered for source_system " +
                $"'{sourceSystem}' does not implement incremental sync.");
        }
    }

    /// <summary>
    /// Refuses a declaration naming an event type outside the adapter's declarable catalog.
    ///
    /// DESCRIPTOR-DRIVEN. The catalog is read from the descriptor the source system selected; no source is
    /// named here. An adapter that publishes no catalog is unaffected. A SUBSET of the catalog is accepted —
    /// the catalog is what may be declared, not what must be (that is the separate required minimum).
    /// Membership is ORDINAL with no trimming, case folding or normalization, and only event_type is
    /// constrained: the caller's default_* metadata stays configurable.
    ///
    /// The message names the FIELD, a COUNT and the PERMITTED values — all server-owned — and never echoes a
    /// submitted event type, which on this path is unconstrained caller input.
    /// </summary>
    private static void AssertDeclaresOnlyDeclarableEventTypes(
        string sourceSystem,
        ConnectorAdapterDescriptor descriptor,
        IReadOnlyList<EventTypeDefinition> defs)
    {
        var undeclarable = descriptor.CountUndeclarableEventTypes(defs.Select(d => d.EventType));
        if (undeclarable == 0) return;

        throw new ValidationException(
            $"event_type_definitions contains {undeclarable} event type(s) the adapter registered for " +
            $"source_system '{sourceSystem}' does not permit. Permitted: " +
            $"{string.Join(", ", descriptor.DeclarableEventTypeIdentifiers())}. " +
            "Matching is exact; the value is never normalized.");
    }

    /// <summary>
    /// Refuses a declaration that omits an event type the adapter's own execution emits.
    ///
    /// DESCRIPTOR-DRIVEN, LIKE EVERY OTHER RULE ON THIS PATH. The required set is read from the
    /// descriptor the source system selected; no source is named here, so a second connector with a
    /// fixed emitted vocabulary gets this rule for free and an adapter that declares none is unaffected.
    ///
    /// The message names the FIELD and the REQUIRED values — both server-owned — and never echoes a
    /// submitted event type, which on this path is unconstrained caller input.
    /// </summary>
    private static void AssertDeclaresRequiredEventTypes(
        string sourceSystem,
        ConnectorAdapterDescriptor descriptor,
        IReadOnlyList<EventTypeDefinition> defs)
    {
        var missing = descriptor.MissingRequiredEventTypes(defs.Select(d => d.EventType));
        if (missing.Count == 0) return;

        throw new ValidationException(
            $"event_type_definitions must declare every event type the adapter registered for " +
            $"source_system '{sourceSystem}' emits. Missing: {string.Join(", ", missing)}. " +
            "Matching is exact; the value is never normalized.");
    }

    private static string Sorted(IReadOnlySet<string>? values)
        => values is null ? "(any)" : string.Join(", ", values.Order(StringComparer.Ordinal));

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
