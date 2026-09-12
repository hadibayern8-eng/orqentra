using OrqentraApi.Connectors.Framework;
using OrqentraApi.Connectors.Framework.Execution;
using OrqentraApi.Secrets;

namespace OrqentraApi.Connectors.Dynamics365BusinessCentral;

/// <summary>
/// Business Central's real connection test: Vault secret, Microsoft Entra token, one company probe,
/// health. Nothing else.
///
/// IT OWNS NO ELIGIBILITY AND NO VERIFICATION. It receives an ALREADY-APPROVED
/// <see cref="BusinessCentralRuntimeConfiguration"/> from the generic gate and holds no configuration
/// repository, no connector repository, no eligibility service and no runtime builder — so it cannot
/// re-open the admission decision and has nothing to reach the verification compare-and-set WITH.
/// The orchestrator certifies the epoch it captured before this method was called.
///
/// EXACTLY THREE EXTERNAL ACTS, IN THIS ORDER, EACH AT MOST ONCE:
///   1. one Vault read for the client secret
///   2. one Microsoft Entra client-credentials token request
///   3. one Business Central company probe
/// There is no retry, no backoff and no sleep anywhere on this path. A connection test is an
/// operator-initiated diagnostic: Microsoft's cooldown guidance is written for sustained integration
/// traffic, and a Business Central request can queue for eight minutes before answering 503, so
/// holding an interactive request open to retry would be worse than reporting the condition.
///
/// Succeeded == true MEANS THE LIVE SOURCE ANSWERED AND AUTHENTICATED. There is no mock mode, no
/// dry-run and no "would have worked" success — such a result would certify an epoch nobody proved.
/// </summary>
public sealed class BusinessCentralConnectionTester(
    ISecretStore secrets,
    BusinessCentralTokenClient tokenClient,
    BusinessCentralApiClient apiClient,
    IConnectorHealthWriter health,
    ILogger<BusinessCentralConnectionTester> logger)
    : IConnectorConnectionTester<BusinessCentralRuntimeConfiguration>
{
    public string SourceSystem => BusinessCentralSourceIdentity.SourceSystem;

    public async Task<ConnectorConnectionTestResult> TestAsync(
        ConnectorExecutionContext context,
        BusinessCentralRuntimeConfiguration configuration,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(configuration);

        if (context.ConnectorId is not { } connectorId)
        {
            throw new ArgumentException(
                "A Business Central connection test requires an explicit connector id; it never infers " +
                "a tenant's sole instance for a source system.",
                nameof(context));
        }

        var organizationId = context.OrganizationId;

        // ── 1. ONE AUTHORITATIVE SECRET READ ──────────────────────────────────
        // Not HasSecretAsync-then-GetSecretAsync: that is two Vault round trips for one decision, with
        // a window between them in which the document can change. One read already distinguishes the
        // two outcomes that matter, because a Vault transport failure surfaces as an exception rather
        // than as null.
        //
        // A VaultSecretStoreException propagates untouched: an unreachable credential store says
        // nothing about this connector, so it must not write health and must not be reported as a
        // source failure. OperationCanceledException propagates for the same reason.
        var clientSecret = await secrets.GetSecretAsync(
            configuration.CredentialReference, BusinessCentralConfigurationProvider.Keys.ClientSecret, ct);

        if (clientSecret is null)
        {
            // A CONFIGURATION FAULT, NOT A REACHABILITY FAILURE. Nothing was dialled, so the source
            // failure streak is untouched — but the connector is definitively unusable, so it is
            // marked failed immediately rather than after three retries that could learn nothing.
            logger.LogError(
                "Business Central test connection aborted - client secret missing " +
                "connector_id={ConnectorId} org={OrgId}", connectorId, organizationId);

            await health.RecordConfigurationFaultAsync(
                organizationId, connectorId, BusinessCentralSourceMessages.MissingClientSecret, ct);

            return ConnectorConnectionTestResult.Failure(BusinessCentralSourceMessages.MissingClientSecret);
        }

        // ── 2. ONE TOKEN REQUEST ──────────────────────────────────────────────
        // The secret is a local, passed as an argument and never stored on this instance, never
        // written anywhere, never logged and never returned.
        var token = await tokenClient.AcquireAsync(
            configuration.EntraTenantId, configuration.ClientId, clientSecret, ct);

        if (!token.Succeeded)
            return await SourceUnreachableAsync(organizationId, connectorId, token.Message, ct);

        // ── 3. ONE COMPANY PROBE ──────────────────────────────────────────────
        var probe = await apiClient.ProbeCompanyAsync(
            configuration.EnvironmentName, configuration.CompanyId, token.Token, ct);

        if (!probe.Succeeded)
            return await SourceUnreachableAsync(organizationId, connectorId, probe.Message, ct);

        // THE SOURCE ANSWERED AND AUTHENTICATED. Health records reachability and nothing else: a test
        // connection never advances last_successful_sync_at, because reaching a source is not
        // completing a sync and the dashboard must not claim data moved.
        await health.RecordSourceReachableAsync(organizationId, connectorId, ct);

        return ConnectorConnectionTestResult.Success(BusinessCentralSourceMessages.Connected);
    }

    /// <summary>
    /// Every genuine source refusal — Entra rejecting credentials, Business Central refusing the app,
    /// an unresolvable company, a throttle, a timeout — is one fact: the source did not answer
    /// usefully. It feeds the reachability streak, so the status follows the shared threshold rather
    /// than jumping to failed. One refused test does not make a connector broken; ten do.
    ///
    /// The message is always a fixed server-authored constant, which is what makes it safe to persist
    /// into last_error and display to an operator.
    /// </summary>
    private async Task<ConnectorConnectionTestResult> SourceUnreachableAsync(
        string organizationId, Guid connectorId, string message, CancellationToken ct)
    {
        await health.RecordSourceUnreachableAsync(organizationId, connectorId, message, ct);
        return ConnectorConnectionTestResult.Failure(message);
    }
}
