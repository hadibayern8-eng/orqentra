using OrqentraApi.Connectors.Framework.EventTypeFence;
using OrqentraApi.Connectors.Framework.EventTypeCoverage;

namespace OrqentraApi.Connectors.Framework.Execution;

/// <summary>Whether generic execution may proceed for one connector, right now.</summary>
public enum ConnectorExecutionEligibility
{
    /// <summary>The generic invariant is satisfied and the source builder produced a configuration.</summary>
    Eligible,

    /// <summary>Connector STATE refuses execution. Not a failure — see the reason.</summary>
    Blocked,

    /// <summary>Missing, or another tenant's. Deliberately the same answer.</summary>
    NotFound,
}

/// <summary>
/// Why connector STATE refused execution. INTERNAL — this is not a wire contract.
///
/// Every member maps 1:1 onto a meaning that already exists in
/// <c>OdooExecutionResolutionStatus</c> / <c>OdooBlockedReason</c>. No category is invented, and
/// nothing here is exposed on any HTTP response: <c>ConnectorOperationOutcome</c> is unchanged,
/// <c>docs/05_API_SPEC.md</c> is unchanged, and <c>contracts/error-codes.md</c> is unchanged. The
/// vocabulary exists so that, when consumers are eventually switched, they can reproduce today's
/// <c>blocked_reason</c> values exactly rather than re-deriving them from prose.
///
///   Unconfigured      ← Unconfigured      → "unconfigured"
///   NotVerified       ← BlockedUnverified → "not_verified"
///   RecoveryRequired  ← BlockedRecovery   → "recovery_required"
///   SchemaUnsupported ← SchemaUnsupported → "schema_unsupported"
///   CredentialInvalid ← Invalid           → "credential_invalid"
/// </summary>
public enum ConnectorExecutionBlockedReason
{
    Unconfigured,
    NotVerified,
    RecoveryRequired,
    SchemaUnsupported,
    CredentialInvalid,
}

/// <summary>
/// The result of one generic execution-eligibility resolution.
///
/// MINIMAL BY CONSTRUCTION. Persistence values are carried only where a concrete consumer needs
/// them: <see cref="ConfigurationRevision"/> and <see cref="ConfigurationSchemaVersion"/> are the
/// exact two arguments <c>TryMarkConfigurationVerifiedAsync</c> takes, so a future generic
/// test-connection can certify the revision it actually tested rather than whatever is current when
/// the write runs. <c>verified_configuration_revision</c> is deliberately NOT carried: the generic
/// layer consumed it to make this decision and no consumer reads it afterwards.
///
/// <c>ConnectorOwnershipState</c> is never exposed. A caller that could see it could act on the
/// two Odoo migration states, which is exactly what must not spread.
/// </summary>
public sealed record ConnectorExecutionResolution<TConfiguration>
    where TConfiguration : class
{
    private ConnectorExecutionResolution() { }

    public required ConnectorExecutionEligibility Eligibility { get; init; }

    /// <summary>Populated only when <see cref="Eligibility"/> is Eligible.</summary>
    public TConfiguration? Configuration { get; private init; }

    /// <summary>Populated only when Blocked.</summary>
    public ConnectorExecutionBlockedReason? BlockedReason { get; private init; }

    /// <summary>Safe human diagnostic. Never a configuration value, never internal exception text.</summary>
    public string? Reason { get; private init; }

    public long ConfigurationRevision { get; private init; }
    public int? ConfigurationSchemaVersion { get; private init; }

    /// <summary>
    /// The connector's PERSISTED adapter identity, taken from the same ownership row that produced
    /// this resolution. Populated only when eligible.
    ///
    /// It exists so a downstream source-specific collaborator can be checked against the row it is
    /// about to act on WITHOUT re-reading anything. Never client input, never inferred from
    /// TConfiguration, and never normalised: comparisons against it are ordinal and exact, which is
    /// the same identity rule every other connector registry uses.
    /// </summary>
    public string? SourceSystem { get; private init; }

    /// <summary>
    /// Whether a successful external test against THIS resolution may later record verification.
    ///
    /// False for a source-managed fallback, which has no epoch to verify — the property that stops
    /// an ordinary test from silently transferring ownership away from that fallback. Carried now so
    /// the eventual verification slice inherits the rule rather than reinventing it.
    ///
    /// NOTHING IN THIS SLICE WRITES VERIFICATION. See the workstream's recorded blocker.
    /// </summary>
    public bool CanVerify { get; private init; }

    /// <summary>
    /// RUNTIME EVENT-TYPE H1b — the connector's stored <c>event_type_definitions</c>, strictly parsed, from the SAME
    /// ownership-row read as every other fact here. Populated only when eligible. INTERNAL: consumed by the
    /// orchestrator's coverage admission and by nothing outside this assembly; it never reaches a run result,
    /// a response or a log.
    /// </summary>
    internal StrictEventTypeDeclaration? Declaration { get; private init; }

    /// <summary>
    /// RUNTIME EVENT-TYPE H1c-F3 — the run's event-type fence, from the SAME ownership-row read as
    /// <see cref="Declaration"/>. Populated only when eligible. INTERNAL: the orchestrator hands it to the executor,
    /// and from there it reaches only the ingest dispatch header — never a run result, a response or a log.
    /// </summary>
    internal ConnectorEventTypeFence? EventTypeFence { get; private init; }

    /// <summary>
    /// D-SI-1 — whether the connector is ENABLED, from the SAME ownership-row read as <see cref="Declaration"/>. Populated
    /// only when eligible; an absent value is false (fail closed). INTERNAL: consumed only by the orchestrator, which
    /// refuses an EMITTING plan of a disabled connector — non-emitting operations never consult it.
    /// </summary>
    internal bool Enabled { get; private init; }

    public bool IsEligible => Eligibility == ConnectorExecutionEligibility.Eligible;

    internal static ConnectorExecutionResolution<TConfiguration> NotFound() =>
        new() { Eligibility = ConnectorExecutionEligibility.NotFound };

    internal static ConnectorExecutionResolution<TConfiguration> Blocked(
        ConnectorExecutionBlockedReason reason, string diagnostic) =>
        new()
        {
            Eligibility = ConnectorExecutionEligibility.Blocked,
            BlockedReason = reason,
            Reason = diagnostic,
        };

    internal static ConnectorExecutionResolution<TConfiguration> Eligible(
        TConfiguration configuration, long revision, int? schemaVersion, bool canVerify,
        string sourceSystem, StrictEventTypeDeclaration declaration, ConnectorEventTypeFence eventTypeFence,
        bool enabled) =>
        new()
        {
            Eligibility = ConnectorExecutionEligibility.Eligible,
            Configuration = configuration,
            ConfigurationRevision = revision,
            ConfigurationSchemaVersion = schemaVersion,
            CanVerify = canVerify,
            SourceSystem = sourceSystem,
            Declaration = declaration,
            EventTypeFence = eventTypeFence,
            Enabled = enabled,
        };
}
