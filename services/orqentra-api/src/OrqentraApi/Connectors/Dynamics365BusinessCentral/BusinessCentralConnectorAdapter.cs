using System.Collections.Frozen;
using OrqentraApi.Connectors.Framework;
using OrqentraApi.Connectors.Framework.Execution;

namespace OrqentraApi.Connectors.Dynamics365BusinessCentral;

/// <summary>
/// The Microsoft Dynamics 365 Business Central adapter — identity, registration metadata, Test
/// Connection (S2) and Discovery (S4).
///
/// CAPABILITIES ARE THE TRUTH: TEST-CONNECTION AND DISCOVERY. Sync, IncrementalSync, Backfill, Polling,
/// Webhook and GrpcStreaming stay undeclared, so <see cref="ConnectorAdapterBase"/> refuses each of them
/// with <see cref="ConnectorOperationNotSupportedException"/> before any override could run. Each
/// capability is declared in the slice that actually implements it, never to get past registration.
///
/// REGISTRATION METADATA IS SEPARATE FROM CAPABILITIES. Business Central authenticates with Microsoft
/// Entra OAuth 2.0 and its data arrives by pull, so registration accepts exactly auth_method
/// <c>oauth2</c> and transport_mode <c>polling</c> — while the Polling CAPABILITY, which means
/// scheduled execution exists, stays undeclared because no scheduler runs this connector.
///
/// THE ADAPTER REACHES NOTHING ITSELF. It holds two dependencies — the generic test-connection
/// orchestrator and the generic operational orchestrator closed over Business Central discovery — and
/// contains no Vault access, no HTTP client, no snapshot store, no health writer and no verification
/// compare-and-set. Admission, execution and persistence all belong below those two boundaries.
/// </summary>
public sealed class BusinessCentralConnectorAdapter(
    IConnectorTestConnectionOrchestrator<BusinessCentralRuntimeConfiguration> testConnection,
    IConnectorOperationOrchestrator<
        BusinessCentralRuntimeConfiguration, BusinessCentralDiscoveryRequest, ConnectorDiscoveryOutcome> discovery)
    : ConnectorAdapterBase
{
    public override ConnectorAdapterDescriptor Descriptor { get; } = new()
    {
        SourceSystem = BusinessCentralSourceIdentity.SourceSystem,
        ConnectorType = "erp",
        Capabilities = ConnectorCapabilities.TestConnection | ConnectorCapabilities.Discovery,
        SupportedAuthMethods = new[] { "oauth2" }.ToFrozenSet(StringComparer.Ordinal),
        SupportedTransportModes = new[] { "polling" }.ToFrozenSet(StringComparer.Ordinal),
        // The event families Business Central execution will emit. Declaring them here is what makes
        // "an event type is declared before events of that type are accepted" provable at registration
        // instead of hoped for downstream, where both contract checks are currently permissive stubs.
        // It is a REGISTRATION rule, not a capability: it says nothing about which operations have
        // shipped, and sync remains undeclared.
        RequiredEventTypes = BusinessCentralEventTypes.Required,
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
    /// A THIN FACADE OVER THE GENERIC OPERATIONAL BOUNDARY, and nothing else.
    ///
    /// Discovery acts on the source, so it is admitted by the OPERATIONAL intent: an unverified epoch, a
    /// pending secret mutation, a schema mismatch, a missing configuration or an unusable credential
    /// reference is refused before Vault or Microsoft is reached. The executor owns everything that
    /// happens after admission, including the snapshot.
    ///
    /// The three answers mirror the first connector exactly: connector missing (only reachable if it was
    /// deleted after the controller found it) is 404; refused by state is a failed discovery carrying the
    /// gate's own safe reason and no entities; otherwise the executor's outcome, stamped with the time the
    /// request entered the adapter.
    /// </summary>
    protected override async Task<ConnectorDiscoveryOutcome> DiscoverCoreAsync(
        ConnectorExecutionContext context, CancellationToken ct)
    {
        var startedAt = DateTimeOffset.UtcNow;

        var run = await discovery.RunAsync(context, default, ct);

        if (run.Eligibility == ConnectorExecutionEligibility.NotFound)
            throw new KeyNotFoundException($"Connector {context.ConnectorId} not found");

        if (!run.Ran)
        {
            return new ConnectorDiscoveryOutcome
            {
                Operation = ConnectorOperation.Discovery,
                Status = ConnectorOperationStatus.Failed,
                StartedAt = startedAt,
                CompletedAt = DateTimeOffset.UtcNow,
                Message = run.Reason ?? "Configuration is not eligible for execution.",
            };
        }

        return run.Result! with { StartedAt = startedAt };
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
