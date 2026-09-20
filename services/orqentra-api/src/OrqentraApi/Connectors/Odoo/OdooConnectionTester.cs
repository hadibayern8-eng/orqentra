using Microsoft.Extensions.Logging;
using OrqentraApi.Connectors.Framework;
using OrqentraApi.Connectors.Framework.Execution;
using OrqentraApi.Connectors.Models;
using OrqentraApi.Connectors.Odoo.Outbound;
using OrqentraApi.Secrets;

namespace OrqentraApi.Connectors.Odoo;

/// <summary>
/// Odoo's real connection test: Vault secret, authentication against the live instance, detected
/// dialect, health. Nothing else.
///
/// ONE COPY, SHARED WITH THE LIVE PATH. This is an EXTRACTION of the tail of
/// <c>OdooConnectorService.RunTestAsync</c>, not a second implementation of it — the live service
/// now delegates here, so ordinary test-connection and first legacy activation still prove the same
/// thing in the same way. Two copies that agree today is the duplication pattern this programme
/// keeps removing, and an ownership transition is the worst place for a divergence to hide.
///
/// NO ELIGIBILITY, NO VERIFICATION, AND NO CONNECTOR READ. It receives an already-approved
/// <see cref="OdooRuntimeConfiguration"/> and holds no configuration repository, so it cannot
/// re-open the eligibility decision and cannot reach <c>TryMarkConfigurationVerifiedAsync</c>.
/// Runtime-hint persistence arrives as the narrow <see cref="IOdooRuntimeHintStore"/> capability
/// precisely so the verification CAS is not sitting on the same interface, and health persistence
/// arrives as the equally narrow <see cref="IConnectorHealthWriter"/>. Health is written here
/// because health is a SOURCE fact — whether Odoo answered — and it stays deliberately independent
/// of whether any epoch was later certified.
///
/// IT NO LONGER LOADS THE CONNECTOR ROW. It used to, for one reason only: the old health write
/// mutated a <c>ConnectorRecord</c> and saved the whole row back, so it needed a record to mutate.
/// That mechanism ERASED the runtime hint this same method had just patched, because the record it
/// rewrote predated the patch. With health persisted by (organization, connector) there is nothing
/// left to read, so the read is gone rather than left behind as a redundant round trip.
///
/// <c>Success == true</c> MEANS ODOO AUTHENTICATED. The local-development mock-success branch for an
/// unconfigured connector stays OUTSIDE this type, above it in the live service, exactly where it is
/// today: a mock success reaching the generic orchestrator would certify an epoch nobody proved, and
/// a future connector must not inherit Odoo's compatibility affordance.
/// </summary>
public sealed class OdooConnectionTester(
    IConnectorHealthWriter health,
    ISecretStore secretStore,
    IOdooApiClientFactory apiClientFactory,
    IOdooRuntimeHintStore runtimeHints,
    ILogger<OdooConnectionTester> logger) : IConnectorConnectionTester<OdooRuntimeConfiguration>
{
    // Deliberately describes the operator action without naming the backing store implementation
    // (PostgreSQL/Vault) to the caller. Internal because the sync path reports the same condition.
    //
    // O2c MOVED THE TEXT, NOT THE MEANING. The sentence now lives in the one Odoo failure catalog with every
    // other fixed sentence, and this stays as the name the tester and the sync path already call it by — an
    // alias, so there is exactly one string and no second copy to drift.
    internal const string MissingCredentialMessage = OdooFailureMessages.CredentialMissing;

    public string SourceSystem => OdooConnectorAdapter.OdooSourceSystem;

    /// <summary>
    /// The generic contract. Adapts the Odoo result onto the source-neutral shape, and reads nothing.
    ///
    /// WHAT THE REMOVED READ USED TO PROVIDE IS ALREADY PROVIDED UPSTREAM. The orchestrator resolved
    /// eligibility from ONE ownership row read before calling this, and then compared this tester's
    /// <see cref="SourceSystem"/> against that row's PERSISTED source system, ordinally, before handing
    /// over the configuration — one read and one check, not a second read. A non-existent or
    /// cross-tenant connector never gets this far: eligibility reports it not-found and no tester runs.
    /// Re-reading the row here would add a second row version to a flow whose single-version discipline
    /// is the point, and would prove nothing the gate has not already proven.
    /// </summary>
    public async Task<ConnectorConnectionTestResult> TestAsync(
        ConnectorExecutionContext context,
        OdooRuntimeConfiguration configuration,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(configuration);

        if (context.ConnectorId is not { } connectorId)
        {
            throw new ArgumentException(
                "An Odoo connection test requires an explicit connector id; it never infers a " +
                "tenant's sole instance for a source system.",
                nameof(context));
        }

        var result = await RunAsync(connectorId, context.OrganizationId, configuration, ct);

        return result.Success
            ? ConnectorConnectionTestResult.Success(result.Message, result.OdooVersion)
            : ConnectorConnectionTestResult.Failure(result.Message);
    }

    /// <summary>
    /// The Odoo-typed test, called by the live service and by first legacy activation.
    ///
    /// IT TAKES A CONNECTOR ID, NOT A RECORD. The record used to be required only so the health
    /// write had something to mutate; health is now addressed by (organization, connector), and an
    /// id is the whole of what remains needed. Passing the record would keep a configuration-bearing
    /// object on a path that must not consult one.
    /// </summary>
    public async Task<OdooTestResult> RunAsync(
        Guid connectorId,
        string organizationId,
        OdooRuntimeConfiguration configuration,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(configuration);

        var reference = configuration.CredentialReference;
        var hasKey = await secretStore.HasSecretAsync(reference, "api_key", ct);

        // A configured connector whose required secret is absent is a hard credential failure. It
        // must never be reported as a successful mock connection.
        //
        // A CONFIGURATION FAULT, NOT A REACHABILITY FAILURE. Nothing was dialled, so the source
        // reachability streak is untouched — but the connector is definitively unusable, so it is
        // marked failed immediately rather than after three retries that could not learn anything.
        if (!hasKey)
        {
            logger.LogError(
                "Odoo test connection aborted — credential missing connector_id={ConnectorId} org={OrgId}",
                connectorId, organizationId);
            await health.RecordConfigurationFaultAsync(
                organizationId, connectorId, MissingCredentialMessage, ct);
            return new OdooTestResult(
                Success:   false,
                Message:   MissingCredentialMessage,
                CheckedAt: DateTimeOffset.UtcNow,
                MockMode:  false);
        }

        var apiKey = (await secretStore.GetSecretAsync(reference, "api_key", ct))!;

        return configuration.ApiMode == OdooApiMode.Auto
            ? await TestWithAutoDetectAsync(
                connectorId, organizationId, configuration, configuration.Url, configuration.Database,
                configuration.Username, apiKey, ct)
            : await TestWithExplicitModeAsync(
                connectorId, organizationId, configuration, configuration.Url, configuration.Database,
                configuration.Username, apiKey, configuration.ApiMode, ct);
    }

    private async Task<OdooTestResult> TestWithAutoDetectAsync(
        Guid connectorId, string organizationId, OdooRuntimeConfiguration runtime,
        string url, string db, string username, string apiKey,
        CancellationToken ct)
    {
        var xmlClient = apiClientFactory.Create(url, OdooApiMode.XmlRpc);
        var xmlAuth   = await xmlClient.AuthenticateAsync(db, username, apiKey, ct);

        if (xmlAuth.Success)
        {
            // HINT FIRST, THEN HEALTH — AND THE HINT NOW SURVIVES IT. Both writes are
            // column-scoped: the hint patches one ues_mapping key, health writes health columns.
            // Neither statement can see or rewrite the other's columns, so the order is a
            // preference rather than a hazard. It used to be the hazard.
            await SaveDetectedApiModeAsync(
                connectorId, organizationId, runtime, OdooApiMode.XmlRpc, xmlAuth.OdooVersion, ct);
            await health.RecordSourceReachableAsync(organizationId, connectorId, ct);
            return new OdooTestResult(
                Success:  true,
                Message:  BuildSuccessMessage(OdooApiMode.XmlRpc, xmlAuth.OdooVersion),
                CheckedAt: DateTimeOffset.UtcNow,
                MockMode:  false,
                DetectedApiMode: OdooApiMode.XmlRpc,
                OdooVersion: xmlAuth.OdooVersion);
        }

        var j2Client = apiClientFactory.Create(url, OdooApiMode.Json2);
        var j2Auth   = await j2Client.AuthenticateAsync(db, username, apiKey, ct);

        if (j2Auth.Success)
        {
            await SaveDetectedApiModeAsync(
                connectorId, organizationId, runtime, OdooApiMode.Json2, j2Auth.OdooVersion, ct);
            await health.RecordSourceReachableAsync(organizationId, connectorId, ct);
            return new OdooTestResult(
                Success:  true,
                Message:  BuildSuccessMessage(OdooApiMode.Json2, j2Auth.OdooVersion),
                CheckedAt: DateTimeOffset.UtcNow,
                MockMode:  false,
                DetectedApiMode: OdooApiMode.Json2,
                OdooVersion: j2Auth.OdooVersion);
        }

        // BOTH DIALECTS REFUSED — a source reachability failure, so it feeds the streak and the
        // status follows the threshold rather than jumping straight to failed. One refused test does
        // not make a connector broken; ten do.
        var errorMsg = AuthFailureMessage(xmlAuth.Error, j2Auth.Error);
        await health.RecordSourceUnreachableAsync(organizationId, connectorId, errorMsg, ct);
        return new OdooTestResult(
            Success: false, Message: errorMsg,
            CheckedAt: DateTimeOffset.UtcNow, MockMode: false);
    }

    private async Task<OdooTestResult> TestWithExplicitModeAsync(
        Guid connectorId, string organizationId, OdooRuntimeConfiguration runtime,
        string url, string db, string username, string apiKey,
        string apiMode, CancellationToken ct)
    {
        var client = apiClientFactory.Create(url, apiMode);
        var auth   = await client.AuthenticateAsync(db, username, apiKey, ct);

        if (auth.Success)
        {
            await SaveDetectedApiModeAsync(
                connectorId, organizationId, runtime, apiMode, auth.OdooVersion, ct);
            await health.RecordSourceReachableAsync(organizationId, connectorId, ct);
            return new OdooTestResult(
                Success:  true,
                Message:  BuildSuccessMessage(apiMode, auth.OdooVersion),
                CheckedAt: DateTimeOffset.UtcNow,
                MockMode:  false,
                DetectedApiMode: apiMode,
                OdooVersion: auth.OdooVersion);
        }

        var err = auth.Error ?? OdooFailureMessages.SourceUnreachable;
        await health.RecordSourceUnreachableAsync(organizationId, connectorId, err, ct);
        return new OdooTestResult(
            Success: false, Message: err,
            CheckedAt: DateTimeOffset.UtcNow, MockMode: false);
    }

    /// <summary>Delegates to the ONE copy of the hint rules, shared with the sync path.</summary>
    private Task SaveDetectedApiModeAsync(
        Guid connectorId, string organizationId, OdooRuntimeConfiguration runtime,
        string apiMode, string? odooVersion, CancellationToken ct)
        => runtimeHints.SaveDetectedAsync(
            organizationId, connectorId, runtime, apiMode, odooVersion, ct);

    private static string BuildSuccessMessage(string apiMode, string? version)
    {
        var modeLabel = apiMode switch
        {
            OdooApiMode.XmlRpc        => "XML-RPC",
            OdooApiMode.Json2         => "JSON-2 (REST)",
            OdooApiMode.LegacyJsonRpc => "Legacy JSON-RPC",
            _                         => apiMode,
        };
        var versionPart = version is not null ? $" · Odoo {version}" : "";
        return $"Connected using {modeLabel}{versionPart}";
    }

    /// <summary>
    /// ITEM 11, O2c — THE AUTO-DETECT FAILURE, AS ONE FIXED SENTENCE. Shared with the sync path's client
    /// resolution, which reports the same failure.
    ///
    /// It REPLACES <c>BuildDiagnosticError</c>, which built "Cannot connect to Odoo at {url}. XML-RPC: {vendor}
    /// JSON-2: {vendor}" and sent it to the Test Connection response, to <c>connectors.last_error</c> and to
    /// <c>odoo_sync_runs.error_message</c> — the tenant's instance URL and two vendor strings, persisted and
    /// rendered. Note the SIGNATURE: there is no url parameter any more, so the leak is unexpressible here
    /// rather than merely absent.
    ///
    /// It CHOOSES, it never concatenates. Both inputs are already fixed sentences from the catalog, and the
    /// more specific one is the one an operator can act on: "Odoo rejected the connector credentials" beats
    /// "Odoo could not be reached", and XML-RPC is preferred on a tie because it is the dialect auto-detect
    /// tries first and the only one paged extraction is verified for.
    /// </summary>
    internal static string AuthFailureMessage(string? xmlRpcError, string? json2Error)
        => Specific(xmlRpcError)
           ?? Specific(json2Error)
           ?? OdooFailureMessages.SourceUnreachable;

    /// <summary>Null for a sentence that says only "something went wrong", so the other dialect can speak.</summary>
    private static string? Specific(string? message)
        => string.IsNullOrEmpty(message)
           || message == OdooFailureMessages.SourceUnreachable
           || message == OdooFailureMessages.Unclassified
            ? null
            : message;
}
