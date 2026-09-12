using System.Text.Json;
using OrqentraApi.Connectors.Odoo;
using OrqentraApi.Secrets;

namespace OrqentraApi.Connectors.Framework.Configuration;

// ── Vocabularies ─────────────────────────────────────────────────────────────
// Small, explicit and stable. Every one of these is a CLOSED set whose members mean exactly one
// thing, because a client branches on them.

// ConnectorAdoptionState moved to ConnectorOwnershipState.cs in D5-B: it is now derived from
// the seven-state ownership model rather than from source_system membership.

/// <summary>
/// What a read was able to determine about stored secret material — never anything ABOUT the
/// material itself.
/// </summary>
public static class ConnectorSecretsStatus
{
    /// <summary>Vault answered; the per-field booleans are accurate.</summary>
    public const string Available = "available";

    /// <summary>No credential reference exists yet, so nothing can be stored.</summary>
    public const string NotConfigured = "not_configured";

    /// <summary>Vault could not be reached. Not an assertion that nothing is configured.</summary>
    public const string Unavailable = "unavailable";

    /// <summary>
    /// A credential reference IS present but does not parse, is non-canonical, or addresses another
    /// environment/organization/connector. Deliberately NOT reported as not_configured: that would
    /// tell an operator "you never set this up" when the truth is "your reference is corrupt", and
    /// send them to reconfigure instead of to investigate.
    /// </summary>
    public const string CredentialReferenceInvalid = "credential_reference_invalid";

    /// <summary>
    /// A secret mutation is pending, so Vault was NOT contacted at all. Mid-mutation the stored
    /// state is legitimately ambiguous, and a configured true/false computed then would be a fact
    /// about a moment with no operational meaning.
    /// </summary>
    public const string RecoveryRequired = "recovery_required";
}

/// <summary>
/// What a write knows about the SECRET half of its outcome. Only ever <see cref="Applied"/> when
/// that is actually known.
/// </summary>
public static class ConnectorSecretApplicationStatus
{
    /// <summary>The request changed no secret material, so Vault was never contacted.</summary>
    public const string NotAttempted = "not_attempted";

    /// <summary>Vault provably applied nothing.</summary>
    public const string NotApplied = "not_applied";

    /// <summary>Vault confirmed the change.</summary>
    public const string Applied = "applied";

    /// <summary>
    /// The outcome is genuinely unknown: the request may or may not have been applied. The pending
    /// marker is retained and the connector is blocked until recovery settles it.
    /// </summary>
    public const string Unknown = "unknown";
}

// ── Results ──────────────────────────────────────────────────────────────────

public enum ConnectorConfigurationReadStatus
{
    Success,

    /// <summary>Missing OR another tenant's — indistinguishable by design.</summary>
    NotFound,

    /// <summary>The persisted source system declares no configuration provider.</summary>
    SourceUnsupported,

    /// <summary>Stored schema version is NEWER than this deployment understands.</summary>
    SchemaUnsupported,
}

/// <summary>
/// A configuration read. Carries no secret value, no credential reference, no Vault coordinate and
/// no pending operation id — there is no property for one to hide in.
/// </summary>
public sealed record ConnectorConfigurationReadResult
{
    public required ConnectorConfigurationReadStatus Status { get; init; }
    public IConnectorConfigurationProvider? Provider { get; init; }
    public ConnectorConfigurationSnapshot? Snapshot { get; init; }
    public string SourceSystem { get; init; } = string.Empty;
    public string AdoptionState { get; init; } = ConnectorAdoptionState.Unconfigured;
    public string SecretsStatus { get; init; } = ConnectorSecretsStatus.NotConfigured;

    /// <summary>
    /// The single-row ownership view this read was derived from. Present on every Success.
    ///
    /// Carried so that a caller needing the full seven-state picture — the frontend state gate, the
    /// activation route — does not re-read and risk deriving ownership from a different row
    /// version than the one it is reporting.
    /// </summary>
    public ConnectorOwnershipRow? Ownership { get; init; }

    /// <summary>Per-declared-secret-field booleans, or null when the state could not be determined.</summary>
    public IReadOnlyList<ConnectorSecretFieldState>? Secrets { get; init; }
}

/// <summary>
/// How a configuration WRITE REQUEST ended, in the vocabulary the HTTP contract reports.
///
/// Deliberately distinct from <see cref="ConnectorConfigurationWriteStatus"/>, which describes how
/// a single compare-and-set statement ended. One request can fail in ways no CAS has a name for —
/// an unwritable audit record, an unreachable credential store, a rejected credential — and
/// collapsing the two vocabularies would force those into "conflict".
/// </summary>
public enum ConnectorConfigurationRequestStatus
{
    /// <summary>Applied; the epoch advanced.</summary>
    Success,

    /// <summary>Nothing to do; the epoch did NOT advance and Vault was not contacted.</summary>
    NoOp,

    NotFound,

    /// <summary>
    /// LEGACY_MANAGED: configuration still lives in the legacy snapshot and has never been
    /// projected into the generic model. An ordinary write must not perform that projection — the
    /// ownership transition is an explicit, audited, Manage-gated act.
    /// </summary>
    LegacyManaged,

    /// <summary>
    /// LEGACY_ADOPTION_CANDIDATE: adopted but never verified, and therefore FROZEN.
    ///
    /// Legacy fallback and generic configuration share one credential_ref and one Vault api_key, so
    /// a secret write here would swap the credential underneath the frozen legacy configuration
    /// that is still executing — silently, and with nothing inconsistent for PostgreSQL to notice.
    /// The only way out is activation.
    /// </summary>
    AdoptionVerificationRequired,

    /// <summary>The connector is not in a state this action can act on (adopt/activate).</summary>
    AdoptionNotCandidate,

    /// <summary>Vault answered, and the required secret is not there. Adoption refuses.</summary>
    AdoptionCredentialMissing,

    /// <summary>The frozen legacy snapshot will not project into the current D1 schema.</summary>
    AdoptionLegacyConfigurationInvalid,

    SourceUnsupported,

    /// <summary>If-Match absent — 428.</summary>
    PreconditionRequired,

    /// <summary>If-Match present but not one strong tag in the configuration namespace — 400.</summary>
    PreconditionMalformed,

    /// <summary>If-Match named an epoch that is no longer current — 412.</summary>
    PreconditionFailed,

    /// <summary>The request declared a schema version that is not the provider's current one.</summary>
    SchemaVersionMismatch,

    /// <summary>Stored schema is OLDER than the provider's; the stored document must be upgraded first.</summary>
    SchemaUpgradeRequired,

    /// <summary>Stored schema is NEWER than this deployment understands.</summary>
    SchemaUnsupported,

    /// <summary>The document or secret actions failed validation. Nothing was contacted.</summary>
    ValidationFailed,

    /// <summary>A secret mutation owns the pending marker. No force, no override.</summary>
    SecretMutationPending,

    /// <summary>A secret write was requested for a connector that has no credential reference.</summary>
    CredentialReferenceMissing,

    /// <summary>The stored credential reference does not parse or does not belong to this connector.</summary>
    CredentialReferenceInvalid,

    /// <summary>The mandatory pre-action audit record could not be written. Nothing was attempted.</summary>
    AuditUnavailable,

    /// <summary>CASE A — Vault could not be read BEFORE any write. Nothing changed at all.</summary>
    SecretStoreUnavailable,

    /// <summary>CASE C — Vault provably applied nothing. The document MAY have been persisted.</summary>
    SecretRejected,

    /// <summary>CASE B — Vault's outcome is unknown. The marker is retained; recovery is required.</summary>
    SecretOutcomeUnknown,
}

/// <summary>
/// The outcome of a configuration write, in the shape the HTTP contract reports.
///
/// <see cref="ConfigurationApplied"/> and <see cref="SecretApplicationStatus"/> are SEPARATE and
/// stable-typed on purpose. A secret-bearing write can fail AFTER PostgreSQL persisted the new
/// document and advanced the epoch, so "did it fail?" has two answers and a single boolean would
/// have to lie about one of them.
/// </summary>
public sealed record ConnectorConfigurationWriteResult
{
    public required ConnectorConfigurationRequestStatus Status { get; init; }

    /// <summary>The epoch now stored, where known.</summary>
    public long? ConfigurationRevision { get; init; }

    /// <summary>Whether the non-secret document and epoch were persisted.</summary>
    public bool ConfigurationApplied { get; init; }

    public string SecretApplicationStatus { get; init; } = ConnectorSecretApplicationStatus.NotAttempted;

    /// <summary>True when a pending marker remains and only the recovery surface can settle it.</summary>
    public bool RecoveryRequired { get; init; }

    public IReadOnlyList<ConnectorConfigurationError> Errors { get; init; } = [];

    public bool IsSuccess => Status is ConnectorConfigurationRequestStatus.Success
                                     or ConnectorConfigurationRequestStatus.NoOp;
}

/// <summary>
/// The generic connector configuration surface: describe, read, replace.
///
/// THE BINDING MODEL — READ THIS BEFORE CHANGING THE ORDER OF ANYTHING BELOW
///
/// Persisted generic configuration is DESIRED configuration. It is NOT automatically an
/// operationally usable configuration. It may be consumed operationally only when
/// <c>verified_configuration_revision == configuration_revision</c> AND no secret mutation is
/// pending. D4 has no generic execution consumer, so that rule is recorded and structurally guarded
/// rather than enforced here; D5 must implement the gate before generic execution exists.
///
/// That model is what makes the following ACCEPTABLE rather than a defect:
///
///     a secret-bearing write can fail AFTER PostgreSQL has persisted the new document and advanced
///     the epoch, leaving NEW document + OLD credential at an unverified epoch
///
/// It is accepted because the same state is reachable through ordinary SUCCESS — two writes, the
/// first non-secret and the second credential-bearing, pass through it — so no write-shaping rule
/// can eliminate it. Prohibiting mixed writes would cost one-request atomicity and would NOT remove
/// the state. Making the state SAFE is the only thing that closes it, and that is verification
/// gating execution.
///
/// THE ORDER OF OPERATIONS IS THE DESIGN
///
///   1. tenant-scoped connector lookup            -> 404, indistinguishable from cross-tenant
///   2. LEGACY SOURCE FENCE                       -> 409, before anything about the request matters
///   3. If-Match / schema version / body          -> 428 / 400 / 409 / 422
///   4. PostgreSQL state validation               -> 409
///   5. no-op determination                       -> 200, and nothing else happens
///   6. PRE-ACTION AUDIT, FAIL CLOSED             -> 500
///   7. Vault BASELINE read, only if secrets move -> 503 (CASE A: nothing changed)
///   8. ONE compare-and-set: document + epoch [+ marker + baseline]  -> 412 / 409
///   9. ONE Vault mutation, CAS-bound             -> 502 (CASE C) / 503 (CASE B)
///  10. marker completion
///  11. BEST-EFFORT completion audit, for EVERY terminal outcome after step 6
///
/// Step 6 precedes step 7, so the durable record of who authorised a credential change exists
/// before ANY contact with the credential store — including the baseline read, not merely the
/// mutation.
/// </summary>
public sealed class ConnectorConfigurationService(
    IConnectorRepository connectors,
    IConnectorConfigurationRepository configuration,
    IConnectorConfigurationProviderResolver providers,
    ISecretStore secrets,
    IConnectorSecretCoordinationStore coordination,
    IConnectorConfigurationAudit audit,
    IConfiguration appConfiguration,
    ILogger<ConnectorConfigurationService> logger)
{
    // D4's source-wide LegacyManagedSourceSystems fence was REPLACED in D5-B by the per-instance
    // ownership fence in OwnershipWriteFence. It was unconditional for a race reason, not a policy
    // one: the legacy configure route could create an _odoo_config between a check and a write.
    // That route now writes nothing, so the race it guarded against no longer exists.

    // ── Schema ────────────────────────────────────────────────────────────────

    /// <summary>
    /// The connector's configuration CONTRACT. Reads PostgreSQL for the connector row (to resolve
    /// the persisted source system and prove tenancy) and nothing else — no Vault, no state.
    /// </summary>
    public async Task<ConnectorConfigurationReadResult> GetSchemaAsync(
        string organizationId, Guid connectorId, CancellationToken ct = default)
    {
        // ONE row read. Tenancy, source system, ownership and state all come from the same row
        // version - see IConnectorConfigurationRepository.GetOwnershipRowAsync for why composing
        // two reads here would be wrong rather than merely slower.
        var row = await configuration.GetOwnershipRowAsync(organizationId, connectorId, ct);
        if (row is null)
            return new ConnectorConfigurationReadResult { Status = ConnectorConfigurationReadStatus.NotFound };

        // The provider comes from the PERSISTED source system. A client cannot name one.
        if (!providers.TryResolve(row.SourceSystem, out var provider) || provider is null)
            return new ConnectorConfigurationReadResult
            {
                Status = ConnectorConfigurationReadStatus.SourceUnsupported,
                SourceSystem = row.SourceSystem,
            };

        return new ConnectorConfigurationReadResult
        {
            Status = ConnectorConfigurationReadStatus.Success,
            Provider = provider,
            Snapshot = SnapshotOf(row),
            SourceSystem = row.SourceSystem,
            AdoptionState = ConnectorAdoptionState.From(row),
            Ownership = row,
        };
    }

    /// <summary>
    /// The D2/D3-shaped snapshot view of an ownership row, so existing response projection keeps
    /// working unchanged. Both come from the SAME row version — this is a re-shaping, not a read.
    /// </summary>
    private static ConnectorConfigurationSnapshot SnapshotOf(ConnectorOwnershipRow row)
        => new()
        {
            State = new ConnectorConfigurationState
            {
                Configuration    = row.Configuration,
                SchemaVersion    = row.ConfigurationSchemaVersion,
                Revision         = row.ConfigurationRevision,
                VerifiedRevision = row.VerifiedConfigurationRevision,
            },
            HasPendingSecretMutation = row.PendingSecretMutationId is not null,
            PendingSince = row.PendingSecretMutationStartedAt,
        };

    // ── Configuration read ────────────────────────────────────────────────────

    public async Task<ConnectorConfigurationReadResult> GetConfigurationAsync(
        string organizationId, Guid connectorId, CancellationToken ct = default)
    {
        var row = await configuration.GetOwnershipRowAsync(organizationId, connectorId, ct);
        if (row is null)
            return new ConnectorConfigurationReadResult { Status = ConnectorConfigurationReadStatus.NotFound };

        if (!providers.TryResolve(row.SourceSystem, out var provider) || provider is null)
            return new ConnectorConfigurationReadResult
            {
                Status = ConnectorConfigurationReadStatus.SourceUnsupported,
                SourceSystem = row.SourceSystem,
            };

        var snapshot = SnapshotOf(row);

        // A document written by a NEWER definition than this deployment holds cannot be interpreted:
        // a key this build does not know might be required, typed differently, or secret. Refusing is
        // the only honest answer; rendering it against the older schema would silently drop fields.
        if (row.ConfigurationSchemaVersion is { } stored && stored > provider.Definition.SchemaVersion)
            return new ConnectorConfigurationReadResult
            {
                Status = ConnectorConfigurationReadStatus.SchemaUnsupported,
                Provider = provider,
                Snapshot = snapshot,
                SourceSystem = row.SourceSystem,
                Ownership = row,
            };

        var (status, states) = await ReadSecretStateAsync(row, provider, organizationId, connectorId, ct);

        return new ConnectorConfigurationReadResult
        {
            Status = ConnectorConfigurationReadStatus.Success,
            Provider = provider,
            Snapshot = snapshot,
            SourceSystem = row.SourceSystem,
            AdoptionState = ConnectorAdoptionState.From(row),
            SecretsStatus = status,
            Secrets = states,
            Ownership = row,
        };
    }

    /// <summary>
    /// The secret-status contract, in the order the conditions must be checked.
    ///
    /// A PENDING MUTATION SHORT-CIRCUITS EVERYTHING, before the credential reference is even
    /// resolved: while a mutation is in flight, Vault's contents are legitimately ambiguous, and
    /// this read makes ZERO Vault calls for such a connector. The recovery surface is the single
    /// source of truth for that state.
    /// </summary>
    private async Task<(string Status, IReadOnlyList<ConnectorSecretFieldState>? States)> ReadSecretStateAsync(
        ConnectorOwnershipRow row,
        IConnectorConfigurationProvider provider,
        string organizationId,
        Guid connectorId,
        CancellationToken ct)
    {
        if (row.PendingSecretMutationId is not null)
            return (ConnectorSecretsStatus.RecoveryRequired, null);

        var declaredSecretKeys = provider.Definition.Fields
            .Where(f => f.Secret)
            .Select(f => f.Key)
            .ToList();

        CredentialReference? reference;
        try
        {
            reference = CredentialReferenceResolver.TryResolve(
                row.CredentialRef, appConfiguration, organizationId, connectorId);
        }
        catch (CredentialReferenceException ex)
        {
            // A reference that is PRESENT and unusable is a real fault an operator must see. It is
            // deliberately not collapsed into not_configured — see ConnectorSecretsStatus.
            logger.LogWarning(ex,
                "Connector credential reference is unusable connector_id={ConnectorId} org={OrgId}",
                connectorId, organizationId);
            return (ConnectorSecretsStatus.CredentialReferenceInvalid, null);
        }

        if (reference is null)
        {
            // Never configured. Every DECLARED secret field is reported as configured:false, rather
            // than an empty list — an empty list would say "this connector has no secrets", which is
            // a different and false statement.
            return (ConnectorSecretsStatus.NotConfigured,
                declaredSecretKeys
                    .Select(k => new ConnectorSecretFieldState { Key = k, Configured = false })
                    .ToList());
        }

        try
        {
            var configured = await secrets.GetConfiguredSecretKeysAsync(reference, ct);
            var states = declaredSecretKeys
                .Select(k => new ConnectorSecretFieldState
                {
                    Key = k,
                    Configured = configured.Contains(k),
                })
                .ToList();

            // D5: a credential REFERENCE is no longer evidence of a stored SECRET.
            //
            // Since registration derives a canonical reference from the connector's own identity,
            // every connector has one from birth — so the "reference is null" arm above now only
            // ever fires for rows created before that change. Without this, two connectors in
            // IDENTICAL states would report differently depending on WHEN they were registered:
            // an old one not_configured, a new one available-with-everything-false.
            //
            // Vault answering with none of the declared keys present IS "nothing is stored", which
            // is exactly what not_configured has always meant. Deriving it from the answer rather
            // than from the reference makes the vocabulary independent of registration date.
            return states.Any(state => state.Configured)
                ? (ConnectorSecretsStatus.Available, states)
                : (ConnectorSecretsStatus.NotConfigured, states);
        }
        catch (Exception ex)
        {
            // 200 with an explicit "we do not know", never a false "not configured" and never a 5xx:
            // the configuration itself was read successfully, and only this one field of the answer
            // is unavailable.
            logger.LogWarning(ex,
                "Could not read configured secret keys connector_id={ConnectorId} org={OrgId}",
                connectorId, organizationId);
            return (ConnectorSecretsStatus.Unavailable, null);
        }
    }

    // ── Configuration write ───────────────────────────────────────────────────

    public async Task<ConnectorConfigurationWriteResult> ReplaceConfigurationAsync(
        string organizationId,
        Guid connectorId,
        string? ifMatchHeader,
        JsonElement body,
        ConnectorConfigurationActor actor,
        CancellationToken ct = default)
    {
        // ── 1. Tenant-scoped lookup FIRST.
        var connector = await connectors.FindAsync(connectorId, organizationId, ct);
        if (connector is null)
            return Failed(ConnectorConfigurationRequestStatus.NotFound);

        var ownership = await configuration.GetOwnershipRowAsync(organizationId, connectorId, ct);
        if (ownership is null)
            return Failed(ConnectorConfigurationRequestStatus.NotFound);

        // ── 2. OWNERSHIP FENCE. Before the precondition, before the body: this is a property of
        //       the TARGET, and the answer must not depend on how well-formed the request was.
        //
        //       This REPLACES D4's source-wide fence. That fence was unconditional because the
        //       legacy configure route could create an _odoo_config between a check and a write,
        //       having no epoch, marker or compare-and-set to coordinate with. That route is now a
        //       tombstone that writes nothing, and detection output has moved to its own reserved
        //       key — so there is no longer a writer to race, and ownership can be decided
        //       per-instance from the row itself.
        var fence = OwnershipWriteFence(ownership.Ownership);
        if (fence is { } refusal)
            return Failed(refusal);

        if (!providers.TryResolve(connector.SourceSystem, out var provider) || provider is null)
            return Failed(ConnectorConfigurationRequestStatus.SourceUnsupported);

        // ── 3. Precondition. Mandatory: its absence is 428, never "apply to whatever is current".
        var precondition = ConnectorConfigurationETag.Parse(ifMatchHeader);
        switch (precondition.Parse)
        {
            case RevisionPreconditionParse.Missing:
                return Failed(ConnectorConfigurationRequestStatus.PreconditionRequired);
            case RevisionPreconditionParse.Malformed:
                return Failed(ConnectorConfigurationRequestStatus.PreconditionMalformed);
        }

        if (!ConnectorConfigurationWriteRequestParser.TryParse(body, out var parsed, out var parseErrors))
            return Failed(ConnectorConfigurationRequestStatus.ValidationFailed, parseErrors);

        // The request must declare the CURRENT contract version. A stale client writing against an
        // older shape would otherwise store a document that validates today and is wrong tomorrow.
        if (parsed!.SchemaVersion != provider.Definition.SchemaVersion)
            return Failed(ConnectorConfigurationRequestStatus.SchemaVersionMismatch);

        // ── 4. PostgreSQL state.
        var snapshot = await configuration.GetConfigurationSnapshotAsync(organizationId, connectorId, ct);
        if (snapshot is null)
            return Failed(ConnectorConfigurationRequestStatus.NotFound);

        var state = snapshot.State;

        if (state.SchemaVersion is { } storedSchema)
        {
            if (storedSchema > provider.Definition.SchemaVersion)
                return Failed(ConnectorConfigurationRequestStatus.SchemaUnsupported);

            if (storedSchema < provider.Definition.SchemaVersion)
                // No automatic migration. Rewriting an older document into a newer shape without
                // being asked is how a field acquires a value nobody chose.
                return Failed(ConnectorConfigurationRequestStatus.SchemaUpgradeRequired);
        }

        if (snapshot.HasPendingSecretMutation)
            return Failed(ConnectorConfigurationRequestStatus.SecretMutationPending,
                revision: state.Revision, recoveryRequired: true);

        // The precondition is checked against the CURRENT epoch here, before validation costs
        // anything, and again inside the compare-and-set. This one produces the honest 412; the SQL
        // predicate is what actually makes the write safe.
        if (precondition.ExpectedRevision != state.Revision)
            return Failed(ConnectorConfigurationRequestStatus.PreconditionFailed, revision: state.Revision);

        // On CREATE a required secret must be supplied: there is nothing stored to retain.
        var mode = state.Revision == 0
            ? ConnectorConfigurationValidationMode.Create
            : ConnectorConfigurationValidationMode.Update;

        ConnectorConfigurationDocument effective;
        try
        {
            effective = ConnectorConfigurationValidator
                .Validate(provider, parsed.Document, parsed.Secrets, mode).Document;
        }
        catch (ConnectorConfigurationValidationException ex)
        {
            return Failed(ConnectorConfigurationRequestStatus.ValidationFailed, ex.Errors,
                revision: state.Revision);
        }

        // IMMUTABLE FIELDS. An UPDATE may not change the effective value of a field its definition
        // declares immutable — including adding or removing it. Checked against the stored document
        // read above, and before the no-op check, the audit or any epoch: a refused change must cost
        // nothing. The compare-and-set below still pins the revision, so the stored document compared
        // here is the one the write would replace. CREATE (revision 0) sets these fields freely.
        if (mode == ConnectorConfigurationValidationMode.Update)
        {
            var immutabilityErrors = ImmutableFieldChanges(provider.Definition, state.Configuration, effective);
            if (immutabilityErrors.Count > 0)
                return Failed(ConnectorConfigurationRequestStatus.ValidationFailed, immutabilityErrors,
                    revision: state.Revision);
        }

        var secretChanges = parsed.Secrets
            .Where(s => s.Action != ConnectorSecretAction.Retain)
            .ToList();

        // ── 5. No-op. Nothing changes, so nothing is spent: no epoch, no Vault call, no audit row.
        //
        //       ADOPTION IS EXCLUDED. At revision 0 there is by definition a change to make — the
        //       connector is not yet adopted — so returning 200 without adopting would report
        //       success for a request that did nothing anybody asked for.
        var storedJson = ConnectorConfigurationJson.Serialize(state.Configuration);
        var proposedJson = ConnectorConfigurationJson.Serialize(effective);

        if (state.Revision > 0 && secretChanges.Count == 0 && storedJson == proposedJson)
        {
            return new ConnectorConfigurationWriteResult
            {
                Status = ConnectorConfigurationRequestStatus.NoOp,
                ConfigurationRevision = state.Revision,
                ConfigurationApplied = false,
                SecretApplicationStatus = ConnectorSecretApplicationStatus.NotAttempted,
            };
        }

        // A secret-bearing write needs a usable credential reference before anything else happens.
        // Resolving it here also means an unusable one is reported BEFORE an epoch is spent.
        CredentialReference? reference = null;
        if (secretChanges.Count > 0)
        {
            try
            {
                reference = CredentialReferenceResolver.TryResolve(connector, appConfiguration, organizationId);
            }
            catch (CredentialReferenceException ex)
            {
                logger.LogWarning(ex,
                    "Refusing a secret write: credential reference is unusable " +
                    "connector_id={ConnectorId} org={OrgId}", connectorId, organizationId);
                return Failed(ConnectorConfigurationRequestStatus.CredentialReferenceInvalid,
                    revision: state.Revision);
            }

            if (reference is null)
                // Deliberately NOT repaired by synthesising the canonical path. Writing a credential
                // to a location this connector's row does not point at would leave the secret
                // somewhere nothing reads.
                return Failed(ConnectorConfigurationRequestStatus.CredentialReferenceMissing,
                    revision: state.Revision);
        }

        // ── 6. PRE-ACTION AUDIT. FAIL CLOSED, and before ANY Vault contact.
        var changedValueKeys = ChangedValueKeys(state.Configuration, effective);
        var secretOperations = secretChanges
            .Select(s => new ConnectorSecretAuditOperation(s.Key, s.Action.ToString().ToLowerInvariant()))
            .OrderBy(o => o.Key, StringComparer.Ordinal)
            .ToList();

        try
        {
            await audit.WriteRequestedAsync(
                organizationId, connectorId, actor, connector.SourceSystem,
                state.Revision, provider.Definition.SchemaVersion,
                changedValueKeys, secretOperations, ct);
        }
        catch (Exception ex)
        {
            logger.LogError(ex,
                "Refusing the configuration write: the mandatory pre-action audit record could not " +
                "be written connector_id={ConnectorId} org={OrgId}", connectorId, organizationId);
            return Failed(ConnectorConfigurationRequestStatus.AuditUnavailable, revision: state.Revision);
        }

        return secretChanges.Count == 0
            ? await WriteDocumentOnlyAsync(
                organizationId, connectorId, actor, provider, state, effective, ct)
            : await WriteWithSecretsAsync(
                organizationId, connectorId, actor, provider, state, effective,
                secretChanges, reference!, ct);
    }

    /// <summary>
    /// A write that changes no secret material. Uses the SAME combined primitive with no marker, so
    /// there is exactly one statement in the system that advances a configuration epoch on this
    /// path, and no Vault contact is even possible.
    /// </summary>
    private async Task<ConnectorConfigurationWriteResult> WriteDocumentOnlyAsync(
        string organizationId, Guid connectorId, ConnectorConfigurationActor actor,
        IConnectorConfigurationProvider provider, ConnectorConfigurationState state,
        ConnectorConfigurationDocument effective, CancellationToken ct)
    {
        var outcome = await configuration.TryReplaceConfigurationAndBeginSecretMutationAsync(
            organizationId, connectorId, state.Revision, provider.Definition.SchemaVersion,
            effective, secretMutationOperationId: null, vaultBaseVersion: null, ct);

        if (!outcome.IsSuccess)
            return await ReportCasFailureAsync(
                organizationId, connectorId, actor, state.Revision, outcome,
                ConnectorSecretApplicationStatus.NotAttempted, ct);

        var result = new ConnectorConfigurationWriteResult
        {
            Status = ConnectorConfigurationRequestStatus.Success,
            ConfigurationRevision = outcome.NewRevision,
            ConfigurationApplied = true,
            SecretApplicationStatus = ConnectorSecretApplicationStatus.NotAttempted,
        };

        await AuditCompletedAsync(
            organizationId, connectorId, actor, state.Revision, outcome.NewRevision,
            nameof(ConnectorConfigurationRequestStatus.Success), true,
            ConnectorSecretApplicationStatus.NotAttempted, markerCleared: null, ct);

        return result;
    }

    /// <summary>
    /// A write that also changes secret material: baseline, ONE compare-and-set carrying document
    /// AND marker, ONE Vault mutation, completion.
    /// </summary>
    private async Task<ConnectorConfigurationWriteResult> WriteWithSecretsAsync(
        string organizationId, Guid connectorId, ConnectorConfigurationActor actor,
        IConnectorConfigurationProvider provider, ConnectorConfigurationState state,
        ConnectorConfigurationDocument effective,
        IReadOnlyList<ConnectorSecretFieldInput> secretChanges,
        CredentialReference reference, CancellationToken ct)
    {
        // ── 7. CASE A boundary. The baseline read happens BEFORE the epoch is spent, so a failure
        //       here is PROVABLY "nothing changed" — not by classifying an exception, but by
        //       position in the sequence. Nothing has been written yet, at either store.
        ConnectorSecretMutationBaseline baseline;
        try
        {
            baseline = await coordination.ReadMutationBaselineAsync(reference, ct);
        }
        catch (Exception ex)
        {
            logger.LogError(ex,
                "Could not read the Vault baseline; refusing before consuming an epoch " +
                "connector_id={ConnectorId} org={OrgId}", connectorId, organizationId);

            await AuditCompletedAsync(
                organizationId, connectorId, actor, state.Revision, state.Revision,
                nameof(ConnectorConfigurationRequestStatus.SecretStoreUnavailable),
                configurationApplied: false, ConnectorSecretApplicationStatus.NotAttempted,
                markerCleared: null, ct);

            return Failed(ConnectorConfigurationRequestStatus.SecretStoreUnavailable,
                revision: state.Revision);
        }

        // ── 8. ONE statement: document + schema version + epoch+1 + marker + baseline.
        var operationId = Guid.NewGuid();
        var outcome = await configuration.TryReplaceConfigurationAndBeginSecretMutationAsync(
            organizationId, connectorId, state.Revision, provider.Definition.SchemaVersion,
            effective, operationId, baseline.Version, ct);

        if (!outcome.IsSuccess)
            return await ReportCasFailureAsync(
                organizationId, connectorId, actor, state.Revision, outcome,
                ConnectorSecretApplicationStatus.NotAttempted, ct);

        var revision = outcome.NewRevision!.Value;

        logger.LogInformation(
            "Configuration write opened connector_id={ConnectorId} org={OrgId} " +
            "epoch={Previous}->{New} operation={OperationId} fields={FieldKeys}",
            connectorId, organizationId, outcome.PreviousRevision, revision, operationId,
            string.Join(",", secretChanges.Select(s => s.Key).OrderBy(k => k, StringComparer.Ordinal)));

        // ── 9. ONE Vault operation, CAS-bound to the baseline the marker was bound to.
        try
        {
            await coordination.ApplyConditionalSecretChangesAsync(
                reference, baseline, ToVaultChanges(secretChanges),
                ReservedSecretKeys.MutationToken(operationId), ct);
        }
        catch (SecretMutationException ex) when (ex.IsDefinitelyRejected)
        {
            // CASE C. Vault provably applied nothing, so this attempt may release its OWN marker.
            // The epoch stays consumed and the DOCUMENT STAYS PERSISTED — the accepted
            // desired-configuration failure state.
            var released = await configuration.TryCompleteSecretMutationAsync(
                organizationId, connectorId, revision, operationId, ct);

            logger.LogWarning(
                "Configuration secret change rejected by the credential store " +
                "connector_id={ConnectorId} org={OrgId} epoch={Revision} marker_released={Released}",
                connectorId, organizationId, revision, released.IsSuccess);

            await AuditCompletedAsync(
                organizationId, connectorId, actor, state.Revision, revision,
                nameof(ConnectorConfigurationRequestStatus.SecretRejected),
                configurationApplied: true, ConnectorSecretApplicationStatus.NotApplied,
                released.IsSuccess, ct);

            return new ConnectorConfigurationWriteResult
            {
                Status = ConnectorConfigurationRequestStatus.SecretRejected,
                ConfigurationRevision = revision,
                ConfigurationApplied = true,
                SecretApplicationStatus = ConnectorSecretApplicationStatus.NotApplied,
                RecoveryRequired = !released.IsSuccess,
            };
        }
        catch (Exception ex)
        {
            // CASE B. UNKNOWN OUTCOME. The marker STAYS SET, on purpose: a timeout, a reset
            // connection or a 5xx is not evidence that the server did not apply the write, and
            // clearing on that basis is exactly how a connector gets unblocked with credential
            // material nobody can account for.
            logger.LogError(ex,
                "Configuration secret change outcome UNKNOWN - pending marker deliberately retained " +
                "connector_id={ConnectorId} org={OrgId} epoch={Revision}",
                connectorId, organizationId, revision);

            await AuditCompletedAsync(
                organizationId, connectorId, actor, state.Revision, revision,
                nameof(ConnectorConfigurationRequestStatus.SecretOutcomeUnknown),
                configurationApplied: true, ConnectorSecretApplicationStatus.Unknown,
                markerCleared: false, ct);

            return new ConnectorConfigurationWriteResult
            {
                Status = ConnectorConfigurationRequestStatus.SecretOutcomeUnknown,
                ConfigurationRevision = revision,
                ConfigurationApplied = true,
                SecretApplicationStatus = ConnectorSecretApplicationStatus.Unknown,
                RecoveryRequired = true,
            };
        }

        // ── 10. Vault holds the new material. Success is reported ONLY if the marker also cleared:
        //        a connector that is still blocked must never be described as successfully written.
        var completion = await configuration.TryCompleteSecretMutationAsync(
            organizationId, connectorId, revision, operationId, ct);

        if (!completion.IsSuccess)
        {
            logger.LogError(
                "Configuration secret change applied at the credential store but the marker could " +
                "not be released connector_id={ConnectorId} org={OrgId} epoch={Revision} " +
                "completion={Status}",
                connectorId, organizationId, revision, completion.Status);

            await AuditCompletedAsync(
                organizationId, connectorId, actor, state.Revision, revision,
                nameof(ConnectorConfigurationRequestStatus.SecretOutcomeUnknown),
                configurationApplied: true, ConnectorSecretApplicationStatus.Applied,
                markerCleared: false, ct);

            return new ConnectorConfigurationWriteResult
            {
                Status = ConnectorConfigurationRequestStatus.SecretOutcomeUnknown,
                ConfigurationRevision = revision,
                ConfigurationApplied = true,
                // Honest: the SECRET is known to have applied. What failed is the unblocking, which
                // is why recovery is still required.
                SecretApplicationStatus = ConnectorSecretApplicationStatus.Applied,
                RecoveryRequired = true,
            };
        }

        await AuditCompletedAsync(
            organizationId, connectorId, actor, state.Revision, revision,
            nameof(ConnectorConfigurationRequestStatus.Success),
            configurationApplied: true, ConnectorSecretApplicationStatus.Applied,
            markerCleared: true, ct);

        return new ConnectorConfigurationWriteResult
        {
            Status = ConnectorConfigurationRequestStatus.Success,
            ConfigurationRevision = revision,
            ConfigurationApplied = true,
            SecretApplicationStatus = ConnectorSecretApplicationStatus.Applied,
        };
    }

    /// <summary>
    /// The completion audit, which CANNOT propagate a failure.
    ///
    /// <see cref="IConnectorConfigurationAudit"/> already documents that this write never throws,
    /// and the production writer honours it. This does not rely on that promise. By the time it
    /// runs the epoch has advanced and the credential store may hold new material; there is no
    /// rollback, so an exception escaping here would report failure for work that ACTUALLY APPLIED
    /// and push a client to replay a credential change on the strength of an audit-database
    /// problem. A missing outcome row is a gap in the trail. A false failure is a second credential
    /// write.
    /// </summary>
    private async Task AuditCompletedAsync(
        string organizationId, Guid connectorId, ConnectorConfigurationActor actor,
        long expectedRevision, long? resultingRevision, string outcome, bool configurationApplied,
        string secretApplicationStatus, bool? markerCleared, CancellationToken ct)
    {
        try
        {
            await audit.WriteCompletedBestEffortAsync(
                organizationId, connectorId, actor, expectedRevision, resultingRevision, outcome,
                configurationApplied, secretApplicationStatus, markerCleared, ct);
        }
        catch (Exception ex)
        {
            logger.LogError(ex,
                "Configuration outcome audit threw despite its best-effort contract " +
                "connector_id={ConnectorId} org={OrgId} epoch={Revision} outcome={Outcome} - the " +
                "configuration write is NOT reversed and its true result is reported",
                connectorId, organizationId, resultingRevision, outcome);
        }
    }

    /// <summary>
    /// A compare-and-set that did not apply, AFTER the request audit exists. The completion record
    /// is still written: without it a routine lost race is indistinguishable in the trail from an
    /// operation that crashed mid-flight, and only one of those needs an operator.
    /// </summary>
    private async Task<ConnectorConfigurationWriteResult> ReportCasFailureAsync(
        string organizationId, Guid connectorId, ConnectorConfigurationActor actor,
        long expectedRevision, ConnectorConfigurationWriteOutcome outcome,
        string secretApplicationStatus, CancellationToken ct)
    {
        var status = outcome.Status switch
        {
            ConnectorConfigurationWriteStatus.NotFound =>
                ConnectorConfigurationRequestStatus.NotFound,
            ConnectorConfigurationWriteStatus.SecretMutationInProgress =>
                ConnectorConfigurationRequestStatus.SecretMutationPending,
            _ => ConnectorConfigurationRequestStatus.PreconditionFailed,
        };

        await AuditCompletedAsync(
            organizationId, connectorId, actor, expectedRevision, outcome.ObservedRevision,
            status.ToString(), configurationApplied: false, secretApplicationStatus,
            markerCleared: null, ct);

        return Failed(status, revision: outcome.ObservedRevision,
            recoveryRequired: status == ConnectorConfigurationRequestStatus.SecretMutationPending);
    }

    // ── Helpers ───────────────────────────────────────────────────────────────

    /// <summary>
    /// Which NON-SECRET field keys this write changes. Keys only, never values — a field name is
    /// schema-level information any reader of the schema already has, whereas a value is tenant
    /// data that has no business in an audit row.
    /// </summary>
    private static List<string> ChangedValueKeys(
        ConnectorConfigurationDocument stored, ConnectorConfigurationDocument proposed)
    {
        var keys = new SortedSet<string>(StringComparer.Ordinal);

        foreach (var (key, value) in proposed.Values)
        {
            if (!stored.TryGetValue(key, out var existing) || existing is null || !existing.Equals(value))
                keys.Add(key);
        }

        foreach (var key in stored.Values.Keys)
        {
            if (!proposed.Values.ContainsKey(key)) keys.Add(key);
        }

        return [.. keys];
    }

    /// <summary>
    /// Maps caller INTENT to Vault WORK. Retain is dropped rather than carried down, so a retained
    /// field structurally cannot reach Vault.
    /// </summary>
    private static List<SecretFieldChange> ToVaultChanges(IReadOnlyList<ConnectorSecretFieldInput> inputs)
    {
        var changes = new List<SecretFieldChange>();
        foreach (var input in inputs)
        {
            switch (input.Action)
            {
                case ConnectorSecretAction.Set:
                    changes.Add(SecretFieldChange.Set(input.Key, input.Value!));
                    break;
                case ConnectorSecretAction.Clear:
                    changes.Add(SecretFieldChange.Clear(input.Key));
                    break;
                case ConnectorSecretAction.Retain:
                default:
                    break;   // no work
            }
        }
        return changes;
    }

    /// <summary>
    /// Which ownership states refuse an ORDINARY generic write, and with what.
    ///
    /// All seven are named explicitly, including the ones that allow the write. A switch that
    /// listed only refusals would silently permit any state added later, and "which states may be
    /// written" is precisely the question this phase exists to answer.
    ///
    /// RECOVERY_REQUIRED is deliberately NOT refused here: the pending marker is enforced further
    /// down by the D3 compare-and-set, which reports SecretMutationPending with the recovery
    /// guidance attached. Refusing it early would replace a precise answer with a coarser one.
    /// </summary>
    private static ConnectorConfigurationRequestStatus? OwnershipWriteFence(
        ConnectorOwnershipState state) => state switch
    {
        // Ownership transitions are explicit, audited and Manage-gated. An ordinary PUT must never
        // perform one, however well-formed it is.
        ConnectorOwnershipState.LegacyManaged =>
            ConnectorConfigurationRequestStatus.LegacyManaged,

        // Frozen until activation. See the status comment for why a secret write here is unsafe
        // rather than merely premature.
        ConnectorOwnershipState.LegacyAdoptionCandidate =>
            ConnectorConfigurationRequestStatus.AdoptionVerificationRequired,

        // No legacy state to protect: these are freely editable. GENERIC_INITIAL_UNVERIFIED looks
        // identical to a candidate in the columns and is its operational opposite.
        ConnectorOwnershipState.GenericInitialUnverified => null,
        ConnectorOwnershipState.GenericUnverifiedUpdate  => null,
        ConnectorOwnershipState.GenericActive            => null,
        ConnectorOwnershipState.UnconfiguredGeneric      => null,

        // Left to the CAS, which distinguishes it precisely.
        ConnectorOwnershipState.RecoveryRequired => null,

        _ => null,
    };

    /// <summary>
    /// Every immutable, non-secret field whose EFFECTIVE value would change — absent-to-present and
    /// present-to-absent included. Value equality over the typed representation, so a Boolean
    /// <c>true</c> never equals the String "true". Messages name the key, never either value.
    /// </summary>
    private static List<ConnectorConfigurationError> ImmutableFieldChanges(
        ConnectorConfigurationDefinition definition,
        ConnectorConfigurationDocument stored,
        ConnectorConfigurationDocument proposed)
    {
        var errors = new List<ConnectorConfigurationError>();

        foreach (var field in definition.Fields)
        {
            if (!field.Immutable || field.Secret) continue;

            stored.TryGetValue(field.Key, out var before);
            proposed.TryGetValue(field.Key, out var after);

            if (!Equals(before, after))
            {
                errors.Add(new ConnectorConfigurationError(field.Key,
                    $"Configuration field '{field.Key}' is immutable: it cannot change once the " +
                    "connector is configured. Register a new connector to use a different value."));
            }
        }

        return errors;
    }

    private static ConnectorConfigurationWriteResult Failed(
        ConnectorConfigurationRequestStatus status,
        IReadOnlyList<ConnectorConfigurationError>? errors = null,
        long? revision = null,
        bool recoveryRequired = false)
        => new()
        {
            Status = status,
            ConfigurationRevision = revision,
            ConfigurationApplied = false,
            SecretApplicationStatus = ConnectorSecretApplicationStatus.NotAttempted,
            RecoveryRequired = recoveryRequired,
            Errors = errors ?? [],
        };
}
