using System.Collections.Frozen;
using OrqentraApi.Connectors.Framework;
using OrqentraApi.Connectors.Framework.Execution;

namespace OrqentraApi.Connectors.Dynamics365BusinessCentral;

/// <summary>
/// The Microsoft Dynamics 365 Business Central adapter — S2: identity, registration metadata and
/// Test Connection.
///
/// CAPABILITIES ARE THE TRUTH, AND ONLY TEST-CONNECTION IS TRUE TODAY. Discovery, Sync,
/// IncrementalSync, Backfill, Polling, Webhook and GrpcStreaming stay undeclared, so
/// <see cref="ConnectorAdapterBase"/> refuses each of them with
/// <see cref="ConnectorOperationNotSupportedException"/> before any override could run. Each capability
/// is declared in the slice that actually implements it, never to get past registration.
///
/// REGISTRATION METADATA IS SEPARATE FROM CAPABILITIES. Business Central authenticates with Microsoft
/// Entra OAuth 2.0 and its data arrives by pull, so registration accepts exactly auth_method
/// <c>oauth2</c> and transport_mode <c>polling</c> — while the Polling CAPABILITY, which means
/// scheduled execution exists, stays undeclared because no scheduler runs this connector.
///
/// THE ADAPTER REACHES NOTHING ITSELF. It holds one dependency — the generic test-connection
/// orchestrator — and contains no Vault access, no HTTP client, no health writer and no verification
/// compare-and-set. Admission, the captured verification candidate, the compare-and-set and the
/// mandatory audit pair all belong to the orchestrator, which owns them for every connector.
/// </summary>
public sealed class BusinessCentralConnectorAdapter(
    IConnectorTestConnectionOrchestrator<BusinessCentralRuntimeConfiguration> testConnection)
    : ConnectorAdapterBase
{
    public override ConnectorAdapterDescriptor Descriptor { get; } = new()
    {
        SourceSystem = BusinessCentralSourceIdentity.SourceSystem,
        ConnectorType = "erp",
        Capabilities = ConnectorCapabilities.TestConnection,
        SupportedAuthMethods = new[] { "oauth2" }.ToFrozenSet(StringComparer.Ordinal),
        SupportedTransportModes = new[] { "polling" }.ToFrozenSet(StringComparer.Ordinal),
    };

    /// <summary>
    /// A THIN TRANSLATION AND NOTHING ELSE: hand the trusted execution context to the orchestrator and
    /// project its outcome onto the generic wire shape.
    ///
    /// The context is passed WHOLE rather than reduced to (organization, connector): it already carries
    /// the actor and the request's own provenance that the audit trail depends on.
    /// </summary>
    protected override async Task<ConnectorTestOutcome> TestConnectionCoreAsync(
        ConnectorExecutionContext context, CancellationToken ct)
    {
        var startedAt = DateTimeOffset.UtcNow;

        var outcome = await testConnection.TestAsync(context, ct);

        return new ConnectorTestOutcome
        {
            Operation = ConnectorOperation.TestConnection,
            Status = MapStatus(outcome.Status),
            StartedAt = startedAt,
            CompletedAt = DateTimeOffset.UtcNow,
            Message = outcome.Message,
            SourceVersion = outcome.SourceVersion,
            Warnings = Warnings(outcome),
        };
    }

    /// <summary>
    /// SUCCEEDED MEANS THE SOURCE ANSWERED — IT NEVER MEANS "VERIFIED".
    ///
    /// Verified and SucceededWithoutVerification both map to <c>succeeded</c>: from the caller's point
    /// of view the connection test succeeded, and whether an epoch was certified is a separate fact the
    /// configuration endpoint owns. The three verification-rejected states map to
    /// <c>partially_succeeded</c> — <c>succeeded</c> would imply the current configuration is certified,
    /// which this response must never claim, and <c>failed</c> would be untrue and would contradict the
    /// health the source test just wrote.
    ///
    /// A DELIBERATE, DOCUMENTED DUPLICATE of the Odoo adapter's projection. Extracting a shared mapper
    /// would touch generic framework files for a second connector's convenience; with two connectors
    /// the duplication is recorded as low-priority debt, and a third is the point at which extraction
    /// earns its place. Odoo's local-development mock branch is deliberately NOT inherited.
    /// </summary>
    private static ConnectorOperationStatus MapStatus(ConnectorTestConnectionStatus status) => status switch
    {
        ConnectorTestConnectionStatus.Verified => ConnectorOperationStatus.Succeeded,
        ConnectorTestConnectionStatus.SucceededWithoutVerification => ConnectorOperationStatus.Succeeded,

        ConnectorTestConnectionStatus.VerificationStale => ConnectorOperationStatus.PartiallySucceeded,
        ConnectorTestConnectionStatus.VerificationBlockedByMutation => ConnectorOperationStatus.PartiallySucceeded,
        ConnectorTestConnectionStatus.VerificationConnectorMissing => ConnectorOperationStatus.PartiallySucceeded,

        // EligibilityBlocked and SourceTestFailed. Blocked-by-state surfaces as a failed test carrying
        // the gate's own safe reason, exactly as it does for the first connector.
        _ => ConnectorOperationStatus.Failed,
    };

    /// <summary>
    /// The operator-facing explanation for a discarded verification. Safe by construction: it names no
    /// revision, no mutation id, no credential reference and no coordination token — only what happened
    /// and what to do next.
    /// </summary>
    private static IReadOnlyList<string> Warnings(ConnectorTestConnectionOutcome outcome)
        => outcome.Status switch
        {
            ConnectorTestConnectionStatus.VerificationStale =>
                [.. outcome.Warnings, BusinessCentralSourceMessages.VerificationStaleWarning],

            ConnectorTestConnectionStatus.VerificationBlockedByMutation =>
                [.. outcome.Warnings, BusinessCentralSourceMessages.VerificationBlockedWarning],

            ConnectorTestConnectionStatus.VerificationConnectorMissing =>
                [.. outcome.Warnings, BusinessCentralSourceMessages.VerificationConnectorMissingWarning],

            _ => outcome.Warnings,
        };
}
