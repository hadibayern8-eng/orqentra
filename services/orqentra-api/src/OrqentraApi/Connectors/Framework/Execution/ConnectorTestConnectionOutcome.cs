namespace OrqentraApi.Connectors.Framework.Execution;

/// <summary>
/// What one generic test-connection actually achieved.
///
/// SEVEN DISTINCT MEANINGS, AND THEY MUST STAY DISTINCT. The dangerous collapse is between "the
/// source test succeeded" and "the configuration is now verified": they are different facts, they
/// disagree whenever anything changed during the network call, and an API that reports the first as
/// though it were the second tells an operator their configuration is certified when it is not.
///
/// NOTHING HERE REACHES HTTP IN THIS SLICE. <c>ConnectorOperationOutcome</c>,
/// <c>ConnectorTestConnectionResponse</c>, <c>docs/05_API_SPEC.md</c> and
/// <c>contracts/error-codes.md</c> are all unchanged, and no live route can reach this type — the
/// orchestrator has no production consumer yet. The vocabulary exists so the live cutover maps a
/// decided meaning rather than re-deriving one.
/// </summary>
public enum ConnectorTestConnectionStatus
{
    /// <summary>Connector STATE refused the test. The tester was never invoked.</summary>
    EligibilityBlocked,

    /// <summary>The real source test ran and failed. No verification was attempted.</summary>
    SourceTestFailed,

    /// <summary>
    /// The source test succeeded, and no verification was attempted BY DESIGN — a source-managed
    /// fallback has no epoch to certify. This is what stops an ordinary test surrendering legacy
    /// ownership; it is a success, not a degradation.
    /// </summary>
    SucceededWithoutVerification,

    /// <summary>The source test succeeded and the tested epoch is now recorded as verified.</summary>
    Verified,

    /// <summary>
    /// The source test succeeded, but the configuration changed while it was running, so the result
    /// certifies an epoch that is no longer current. DISCARDED — never retried against the newer
    /// epoch, which nobody tested.
    /// </summary>
    VerificationStale,

    /// <summary>
    /// The source test succeeded, but a secret mutation claimed the marker while it was running, so
    /// the secret behind that epoch is not known to be stable. DISCARDED, and reported separately
    /// from stale because a stuck mutation needs an operator and a concurrent edit does not.
    /// </summary>
    VerificationBlockedByMutation,

    /// <summary>
    /// The source test succeeded, but the connector was gone by the time the write ran. Nothing was
    /// certified and nothing is wrong.
    /// </summary>
    VerificationConnectorMissing,
}

/// <summary>
/// The result of one generic test-connection, carrying the source result and what became of the
/// verification separately — because they are separate facts.
/// </summary>
public sealed record ConnectorTestConnectionOutcome
{
    private ConnectorTestConnectionOutcome() { }

    public required ConnectorTestConnectionStatus Status { get; init; }

    /// <summary>Populated only when <see cref="Status"/> is EligibilityBlocked.</summary>
    public ConnectorExecutionBlockedReason? BlockedReason { get; private init; }

    /// <summary>Safe operator-facing message. Never credential material, never an operation id.</summary>
    public string? Message { get; private init; }

    public string? SourceVersion { get; private init; }

    public IReadOnlyList<string> Warnings { get; private init; } = [];

    /// <summary>
    /// The epoch the source test was performed against, when one was captured. Zero when the test
    /// was blocked, and zero for a source-managed fallback, which has no epoch.
    /// </summary>
    public long TestedRevision { get; private init; }

    /// <summary>
    /// The schema version the tested epoch was written for. Non-null EXACTLY when a verification
    /// candidate existed, which is what makes it the reliable discriminator for "was anything
    /// certifiable here" — a source-managed fallback and a blocked connector both report null.
    /// </summary>
    public int? TestedSchemaVersion { get; private init; }

    /// <summary>The epoch now recorded as verified. Set on <see cref="ConnectorTestConnectionStatus.Verified"/> only.</summary>
    public long? VerifiedRevision { get; private init; }

    /// <summary>Whether the REAL source connection test succeeded. Independent of verification.</summary>
    public bool SourceTestSucceeded =>
        Status is not (ConnectorTestConnectionStatus.EligibilityBlocked
                    or ConnectorTestConnectionStatus.SourceTestFailed);

    /// <summary>Whether this test actually certified the configuration it tested.</summary>
    public bool VerificationApplied => Status == ConnectorTestConnectionStatus.Verified;

    internal static ConnectorTestConnectionOutcome EligibilityBlocked(
        ConnectorExecutionBlockedReason? reason, string? message) => new()
    {
        Status = ConnectorTestConnectionStatus.EligibilityBlocked,
        BlockedReason = reason,
        Message = message,
    };

    internal static ConnectorTestConnectionOutcome FromSourceResult(
        ConnectorTestConnectionStatus status,
        ConnectorConnectionTestResult test,
        long testedRevision,
        int? testedSchemaVersion = null,
        long? verifiedRevision = null) => new()
    {
        Status = status,
        Message = test.Message,
        SourceVersion = test.SourceVersion,
        Warnings = test.Warnings,
        TestedRevision = testedRevision,
        TestedSchemaVersion = testedSchemaVersion,
        VerifiedRevision = verifiedRevision,
    };
}
