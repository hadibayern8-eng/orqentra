namespace OrqentraApi.Connectors.Framework.Execution;

/// <summary>
/// The audit contract for the generic Test Connection surface.
///
/// AN INTERFACE RATHER THAN THE CONCRETE WRITER so the ORDERING — request audit before any Vault or
/// network contact, outcome audit after every terminal state — lives inside the orchestrator and
/// cannot be got wrong by a caller, while remaining drivable without a database. Same shape and same
/// reasoning as <c>IConnectorConfigurationAudit</c>.
///
/// SOURCE-NEUTRAL. Nothing here names a source system, a configuration type, Vault, a URL or a
/// credential. A second connector reuses this writer unchanged.
/// </summary>
public interface IConnectorTestConnectionAudit
{
    /// <summary>
    /// Records that a Test Connection was REQUESTED, before any side effect exists.
    ///
    /// Throws <see cref="OrqentraApi.Connectors.Odoo.AuditLogWriteException"/> on failure; the
    /// orchestrator MUST abort without resolving eligibility, without contacting Vault, without
    /// touching the source and without attempting verification. That is safe precisely because it
    /// precedes every side effect: nothing has happened yet, so aborting costs nothing and no test
    /// can ever run unrecorded.
    ///
    /// It records the ACTION THE USER ASKED FOR — a connection test — and deliberately not "a
    /// verification was attempted", which would be false for every connector that can never verify:
    /// a recovery-blocked one, an unconfigured one, and both source-managed fallback states.
    /// </summary>
    Task WriteRequestedAsync(ConnectorExecutionContext context, CancellationToken ct);

    /// <summary>
    /// Records what the Test Connection actually achieved. NEVER THROWS.
    ///
    /// Best effort, and it cannot be otherwise: by the time it runs a credential has been spent, an
    /// external system has been contacted and an epoch may already be certified. There is no
    /// rollback, and reporting failure would push a client to REPLAY an operation that already
    /// applied — on the strength of an audit-database problem.
    ///
    /// It is attempted for EVERY terminal outcome once the request record exists, including the
    /// unglamorous ones: a blocked connector, a failed source test, a discarded verification, an
    /// unreachable Vault and an unexpected exception. Without that, a routine failure is
    /// indistinguishable in the trail from an operation that crashed mid-flight — and the second
    /// needs an operator while the first does not.
    /// </summary>
    Task WriteCompletedBestEffortAsync(
        ConnectorExecutionContext context,
        ConnectorTestConnectionAuditFacts facts,
        CancellationToken ct);
}

/// <summary>
/// The BOUNDED terminal facts an audit row may carry. Closed enumerations and numbers only.
///
/// WHY THERE IS NO FREE TEXT HERE. An audit writer must never be handed arbitrary remote or
/// source-derived strings to sanitise — sanitising is a losing game, and the audit trail is exactly
/// the wrong place to lose it. So the orchestrator projects its outcome onto this, and everything
/// unbounded is dropped at that boundary rather than filtered later:
///
///   Message        — may embed the configured URL and remote error text
///   Warnings       — operator-facing prose, not evidence
///   SourceVersion  — remote-controlled free text with no security value
///
/// What survives is enough to answer the questions an auditor actually asks: was a test requested,
/// did the source answer, was anything certified, and against which epoch.
/// </summary>
public readonly record struct ConnectorTestConnectionAuditFacts(
    ConnectorTestConnectionStatus? Status,
    ConnectorExecutionBlockedReason? BlockedReason,
    long? TestedConfigurationRevision,
    int? TestedSchemaVersion)
{
    /// <summary>
    /// Facts for a terminal path that produced no outcome at all — an unreachable Vault, an
    /// unexpected tester fault, a cancellation. Null status is what "we never got an answer" looks
    /// like, and the writer renders it as <c>not_attempted</c> rather than guessing.
    /// </summary>
    public static ConnectorTestConnectionAuditFacts Unknown => default;
}
