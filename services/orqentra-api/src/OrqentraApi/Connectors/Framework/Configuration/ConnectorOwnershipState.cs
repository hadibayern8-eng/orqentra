namespace OrqentraApi.Connectors.Framework.Configuration;

/// <summary>
/// WHO OWNS A CONNECTOR'S OPERATIONAL CONFIGURATION, right now.
///
/// Seven states, DERIVED from four durable values and nothing else. There is no ownership column
/// and no activation flag — adding one would create a fourth thing that must agree with
/// <c>configuration_revision</c>, <c>verified_configuration_revision</c> and the pending marker,
/// which is a new class of inconsistency for a distinction the existing data already draws.
///
/// THE LATCH. <c>verified_configuration_revision IS NOT NULL</c> means "generic ownership has
/// activated at least once", and it is a ONE-WAY latch: the only writer of that column anywhere in
/// the codebase is <c>TryMarkConfigurationVerifiedAsync</c>, which can only ever assign an epoch
/// above zero. Nothing resets it — not a configuration write, not a secret mutation, not recovery,
/// not adoption. That is what makes "this connector may never fall back to legacy again" a fact
/// about the data rather than a rule someone has to remember.
///
/// PRECEDENCE IS STRICT AND TOP-DOWN, and one ordering decision is load-bearing: the latch
/// DOMINATES the presence of <c>_odoo_config</c>. If activation commits and a later snapshot
/// deletion has not run — or crashed — the row reads (verified=N, _odoo_config present), which is
/// <see cref="GenericActive"/>, never legacy. Without that rule the deletion would open a crash
/// window the columns cannot describe, and a durable ownership flag WOULD become necessary.
/// </summary>
public enum ConnectorOwnershipState
{
    /// <summary>
    /// 1. A secret mutation owns the marker. Highest precedence: mid-mutation the credential is
    /// legitimately ambiguous, so no configuration — legacy or generic — may be acted on.
    /// </summary>
    RecoveryRequired,

    /// <summary>
    /// 2. Generic configuration owns execution AND the current epoch is verified. The only state in
    /// which generic configuration may be consumed operationally.
    /// </summary>
    GenericActive,

    /// <summary>
    /// 3. Generic ownership activated previously, then the configuration changed. Execution is
    /// BLOCKED — never a fallback to legacy, because the latch proves this connector already
    /// surrendered legacy ownership. Test-connection is the way forward.
    /// </summary>
    GenericUnverifiedUpdate,

    /// <summary>
    /// 4. A legacy connector whose configuration has been projected into the generic model but has
    /// NEVER been verified. Frozen legacy execution continues; the candidate is IMMUTABLE until
    /// activation, because legacy fallback and generic configuration share one credential.
    /// </summary>
    LegacyAdoptionCandidate,

    /// <summary>
    /// 5. A never-legacy connector that has generic configuration but has never verified it.
    /// Looks identical to <see cref="LegacyAdoptionCandidate"/> in the columns, and is
    /// operationally its opposite: there is NO fallback, so execution is blocked — and the
    /// configuration is freely editable, because there is no frozen legacy state to protect.
    /// </summary>
    GenericInitialUnverified,

    /// <summary>
    /// 6. The original state of every Odoo connector that existed before D5. Legacy owns
    /// everything; generic persistence is empty. Requires explicit adoption.
    /// </summary>
    LegacyManaged,

    /// <summary>
    /// 7. Registered, nothing configured, no legacy history. Revision 0 says where configuration
    /// LIVES, not whether it EXISTS — which is exactly why this and <see cref="LegacyManaged"/>
    /// need the snapshot's presence to tell them apart.
    /// </summary>
    UnconfiguredGeneric,
}

/// <summary>
/// The four durable values ownership is derived from, plus the identity needed to act on the
/// result — all read from ONE row version.
///
/// Reading them as two statements (a configuration snapshot plus a connector lookup) would give two
/// row versions, and ownership derived across a version boundary can describe a state the database
/// was never in: a marker that appeared between the reads, or a snapshot deleted between them.
/// </summary>
public sealed record ConnectorOwnershipRow
{
    public required Guid ConnectorId { get; init; }
    public required string OrganizationId { get; init; }
    public required string SourceSystem { get; init; }

    /// <summary>May be absent or non-canonical; validated at the point of use, never here.</summary>
    public required string? CredentialRef { get; init; }

    /// <summary>The stored non-secret document. Empty is a legitimate configured value.</summary>
    public required ConnectorConfigurationDocument Configuration { get; init; }

    /// <summary>Definition version the stored document conforms to; NULL when unadopted.</summary>
    public required int? ConfigurationSchemaVersion { get; init; }

    /// <summary>The monotonic epoch. Gaps are expected and are not corruption.</summary>
    public required long ConfigurationRevision { get; init; }

    /// <summary>THE LATCH. Never 0; NULL means generic ownership has never activated.</summary>
    public required long? VerifiedConfigurationRevision { get; init; }

    public required Guid? PendingSecretMutationId { get; init; }

    /// <summary>Diagnostic only. Age is never evidence that anything is safe to clear.</summary>
    public required DateTimeOffset? PendingSecretMutationStartedAt { get; init; }

    /// <summary>
    /// The frozen legacy configuration snapshot, or null. PRESENCE is what separates states 4/5 and
    /// 6/7; the contents are read only when legacy owns execution or during adoption projection.
    /// </summary>
    public required IReadOnlyDictionary<string, string>? LegacySnapshot { get; init; }

    /// <summary>Runtime detection observed under legacy ownership. Never configuration.</summary>
    public required IReadOnlyDictionary<string, string>? LegacyRuntimeHint { get; init; }

    /// <summary>
    /// Runtime detection observed under generic ownership, stamped with the revision it was
    /// observed for. Usable only when that stamp equals <see cref="ConfigurationRevision"/>.
    /// </summary>
    public required IReadOnlyDictionary<string, string>? GenericRuntimeHint { get; init; }

    /// <summary>
    /// RUNTIME EVENT-TYPE H1b — the stored <c>event_type_definitions</c> column text, read in this SAME statement
    /// so coverage is decided on the same row version as eligibility. Untrusted persisted state: it is only ever
    /// parsed by <c>StrictEventTypeDeclaration</c>, never returned to a caller.
    ///
    /// FAIL-CLOSED WHEN ABSENT. The production repository always sets it. A row built for another purpose (the
    /// operator tools derive ownership only) may leave it null, which parses as an UNUSABLE declaration — so such a
    /// row can never be admitted to an emitting run.
    /// </summary>
    public string? EventTypeDefinitionsJson { get; init; }

    /// <summary>
    /// RUNTIME EVENT-TYPE H1c-F3 — the connector's V042 fence generation column, read in the SAME statement as
    /// <see cref="EventTypeDefinitionsJson"/>, so a run's fence and the declaration it was admitted against are one
    /// row observation.
    ///
    /// FAIL-CLOSED WHEN ABSENT. Null here is never "generation 1": the execution eligibility service turns it into
    /// a fence only through <c>ConnectorEventTypeFence.FromPersisted</c>, which refuses null and non-positive values.
    /// </summary>
    public long? EventTypeFenceGeneration { get; init; }

    /// <summary>
    /// D-SI-1 — the connector's <c>enabled</c> flag, read in this SAME statement, so the disabled-connector kill-switch
    /// is decided on the same row observation as every other admission fact. No second read exists for it.
    ///
    /// FAIL-CLOSED WHEN ABSENT. The production repository always sets it. A row built for another purpose may leave it
    /// null, which admission treats as DISABLED — such a row can never begin an emitting run.
    /// </summary>
    public bool? Enabled { get; init; }

    public bool HasLegacySnapshot => LegacySnapshot is not null;

    /// <summary>
    /// THE derivation. Every ownership decision in the system routes through this one expression.
    ///
    /// Order is not stylistic. Each arm excludes everything below it, and the latch is checked
    /// before the snapshot for the crash-window reason in the type comment above.
    /// </summary>
    public ConnectorOwnershipState Ownership
    {
        get
        {
            if (PendingSecretMutationId is not null)
                return ConnectorOwnershipState.RecoveryRequired;

            if (VerifiedConfigurationRevision is { } verified)
            {
                // The latch is set. Legacy is out of the picture permanently, whatever else the
                // row holds. V035 guarantees verified <= revision, so these two arms are total.
                return verified == ConfigurationRevision
                    ? ConnectorOwnershipState.GenericActive
                    : ConnectorOwnershipState.GenericUnverifiedUpdate;
            }

            if (ConfigurationRevision > 0)
            {
                // Same columns, opposite operational meaning. The snapshot is the only thing that
                // distinguishes "has a working fallback" from "has nothing to fall back to".
                return HasLegacySnapshot
                    ? ConnectorOwnershipState.LegacyAdoptionCandidate
                    : ConnectorOwnershipState.GenericInitialUnverified;
            }

            return HasLegacySnapshot
                ? ConnectorOwnershipState.LegacyManaged
                : ConnectorOwnershipState.UnconfiguredGeneric;
        }
    }

    /// <summary>
    /// Whether generic configuration may be consumed OPERATIONALLY — the binding D4 → D5 rule,
    /// expressed once.
    ///
    /// The schema clause is not decoration: a verification certifies a document against the
    /// contract it was tested under, so a provider version bump must block execution rather than
    /// silently reinterpret a stored document. It is already enforced by the verification CAS's own
    /// predicate; repeating it here keeps read and write agreeing.
    /// </summary>
    public bool IsOperationallyEligible(int providerSchemaVersion)
        => PendingSecretMutationId is null
           && VerifiedConfigurationRevision is not null
           && VerifiedConfigurationRevision == ConfigurationRevision
           && ConfigurationSchemaVersion == providerSchemaVersion;

    /// <summary>
    /// Whether FROZEN LEGACY execution is still permitted.
    ///
    /// Every clause is load-bearing. Drop the marker clause and a connector executes mid-mutation.
    /// Drop the LATCH and a post-activation stale revision silently reverts to legacy — the exact
    /// failure the one-way latch exists to prevent. Drop the snapshot clause and there is nothing
    /// to fall back TO.
    ///
    /// Note this is true for BOTH <see cref="ConnectorOwnershipState.LegacyManaged"/> and
    /// <see cref="ConnectorOwnershipState.LegacyAdoptionCandidate"/>: adopting does not stop the
    /// connector working, which is the entire point of the candidate window.
    /// </summary>
    public bool IsLegacyExecutionPermitted
        => PendingSecretMutationId is null
           && VerifiedConfigurationRevision is null
           && HasLegacySnapshot;
}

/// <summary>
/// Stable wire values for <c>adoption_state</c>.
///
/// This REPLACES the D4 three-value vocabulary rather than sitting beside it. Two fields that must
/// always agree is a second source of truth inside a response contract, which is the defect this
/// programme keeps removing; <c>adoption_state</c> already answers "who owns this configuration"
/// and only needed to answer it accurately.
///
/// <c>recovery_required</c> stays a SEPARATE boolean. A connector can be generic-active AND in
/// recovery, and an operator needs to see both — collapsing them would discard the underlying
/// ownership at precisely the moment it matters.
/// </summary>
public static class ConnectorAdoptionState
{
    public const string LegacyManaged = "legacy_managed";
    public const string LegacyAdoptionCandidate = "legacy_adoption_candidate";
    public const string GenericInitialUnverified = "generic_initial_unverified";
    public const string GenericUnverifiedUpdate = "generic_unverified_update";
    public const string GenericActive = "generic_active";
    public const string Unconfigured = "unconfigured";

    /// <summary>
    /// ONE derivation for every response that exposes adoption_state.
    ///
    /// RecoveryRequired has no value of its own here: it is reported through the existing
    /// <c>recovery_required</c> boolean, so the ownership underneath stays visible. Callers that
    /// want the full seven-state picture read <see cref="ConnectorOwnershipRow.Ownership"/>.
    /// </summary>
    public static string From(ConnectorOwnershipRow row) => row.Ownership switch
    {
        ConnectorOwnershipState.GenericActive => GenericActive,
        ConnectorOwnershipState.GenericUnverifiedUpdate => GenericUnverifiedUpdate,
        ConnectorOwnershipState.LegacyAdoptionCandidate => LegacyAdoptionCandidate,
        ConnectorOwnershipState.GenericInitialUnverified => GenericInitialUnverified,
        ConnectorOwnershipState.LegacyManaged => LegacyManaged,
        ConnectorOwnershipState.UnconfiguredGeneric => Unconfigured,

        // Recovery overlays ownership rather than replacing it, so re-derive what the row would say
        // with the marker set aside. This is the only place the marker is deliberately ignored.
        ConnectorOwnershipState.RecoveryRequired => FromWithoutMarker(row),
        _ => Unconfigured,
    };

    private static string FromWithoutMarker(ConnectorOwnershipRow row)
    {
        if (row.VerifiedConfigurationRevision is { } verified)
            return verified == row.ConfigurationRevision ? GenericActive : GenericUnverifiedUpdate;
        if (row.ConfigurationRevision > 0)
            return row.HasLegacySnapshot ? LegacyAdoptionCandidate : GenericInitialUnverified;
        return row.HasLegacySnapshot ? LegacyManaged : Unconfigured;
    }
}
