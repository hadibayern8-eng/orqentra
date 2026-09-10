namespace OrqentraApi.Connectors.Framework.Execution;

/// <summary>
/// ONE source system's real connection test, and nothing else.
///
/// THIS INTERFACE OWNS NO ELIGIBILITY AND NO VERIFICATION. It is invoked only after
/// <see cref="IConnectorExecutionEligibilityService{TConfiguration}"/> has satisfied the generic
/// invariant, it receives an already-approved typed runtime configuration rather than a connector
/// id, and it holds no configuration repository — so it cannot re-open the eligibility decision and
/// cannot reach the verification compare-and-set. An implementation that wanted to certify an epoch
/// has nothing to certify it WITH.
///
/// WHAT IT LEGITIMATELY OWNS: resolving the secret from Vault using the reference on the approved
/// configuration, performing the source's own connection/authentication check, persisting
/// source-owned runtime detection hints, and updating that source's health. Those are exactly the
/// things only the source knows how to do.
///
/// <c>Succeeded == true</c> HAS ONE MEANING: THE REAL CONNECTION AND AUTHENTICATION TEST SUCCEEDED
/// AGAINST THE LIVE SOURCE INSTANCE. There is deliberately no mock-mode, dry-run or
/// "would-have-worked" success on this contract. A non-network success reaching the orchestrator
/// would certify an epoch nobody proved, so a source with a local-development mock affordance must
/// keep it OUTSIDE the tester, above this boundary, where it cannot be mistaken for evidence.
///
/// NOT A CONSUMER-FACING TYPE. A source execution service injects
/// <c>IConnectorTestConnectionOrchestrator&lt;TConfiguration&gt;</c>, never a tester: holding one is
/// what would let it run a test and then decide for itself what that proves.
/// </summary>
public interface IConnectorConnectionTester<TConfiguration>
    where TConfiguration : class
{
    /// <summary>
    /// The adapter identity this tester serves. Registered as one closed generic pair with the
    /// matching runtime-configuration builder, and asserted to agree with it at composition time.
    /// </summary>
    string SourceSystem { get; }

    /// <summary>
    /// Performs the real connection test against the source instance described by
    /// <paramref name="configuration"/>.
    ///
    /// The context is carried for tenant-scoped side effects the source legitimately owns (health,
    /// runtime hints, logging) and for nothing else — it must not be used to re-resolve which
    /// connector this is, and never to infer a tenant's sole instance for a source system.
    /// </summary>
    Task<ConnectorConnectionTestResult> TestAsync(
        ConnectorExecutionContext context,
        TConfiguration configuration,
        CancellationToken ct = default);
}

/// <summary>
/// What a source's real connection test proved, in the smallest vocabulary that covers current
/// behaviour.
///
/// Deliberately NOT a source-metadata bag. There is no dictionary, no <c>object</c>, no
/// <c>dynamic</c> and no <c>JsonElement</c> here: a generic carrier for arbitrary source fields
/// would be a place for source-specific vocabulary to accumulate in the framework, and every field
/// below exists because the CURRENT generic test-connection response already surfaces it.
/// </summary>
public sealed record ConnectorConnectionTestResult
{
    private ConnectorConnectionTestResult() { }

    /// <summary>
    /// True ONLY when the real source connection and authentication succeeded. See the interface
    /// note: this value is what a verification is allowed to rest on, so it must never be true for
    /// a mock, a skipped test, or a merely-absent error.
    /// </summary>
    public required bool Succeeded { get; init; }

    /// <summary>Safe operator-facing summary or failure reason. Never credential material.</summary>
    public string? Message { get; private init; }

    /// <summary>Version reported by the source, when it reports one. Already on the generic wire.</summary>
    public string? SourceVersion { get; private init; }

    /// <summary>Non-fatal diagnostics. Empty when there is nothing to report.</summary>
    public IReadOnlyList<string> Warnings { get; private init; } = [];

    public static ConnectorConnectionTestResult Success(
        string? message = null, string? sourceVersion = null, IReadOnlyList<string>? warnings = null)
        => new()
        {
            Succeeded = true,
            Message = message,
            SourceVersion = sourceVersion,
            Warnings = warnings ?? [],
        };

    public static ConnectorConnectionTestResult Failure(
        string message, IReadOnlyList<string>? warnings = null)
        => new() { Succeeded = false, Message = message, Warnings = warnings ?? [] };
}
