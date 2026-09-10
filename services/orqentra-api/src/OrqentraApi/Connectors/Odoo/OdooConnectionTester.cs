using Microsoft.Extensions.Logging;
using OrqentraApi.Connectors.Framework;
using OrqentraApi.Connectors.Framework.Execution;
using OrqentraApi.Connectors.Models;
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
/// NO ELIGIBILITY, NO VERIFICATION. It receives an already-approved
/// <see cref="OdooRuntimeConfiguration"/> and holds no configuration repository, so it cannot
/// re-open the eligibility decision and cannot reach <c>TryMarkConfigurationVerifiedAsync</c>.
/// Runtime-hint persistence arrives as the narrow <see cref="IOdooRuntimeHintStore"/> capability
/// precisely so the verification CAS is not sitting on the same interface. Health is written here
/// because health is a SOURCE fact — whether Odoo answered — and it stays deliberately independent
/// of whether any epoch was later certified.
///
/// <c>Success == true</c> MEANS ODOO AUTHENTICATED. The local-development mock-success branch for an
/// unconfigured connector stays OUTSIDE this type, above it in the live service, exactly where it is
/// today: a mock success reaching the generic orchestrator would certify an epoch nobody proved, and
/// a future connector must not inherit Odoo's compatibility affordance.
/// </summary>
public sealed class OdooConnectionTester(
    IConnectorRepository repository,
    ISecretStore secretStore,
    IOdooApiClientFactory apiClientFactory,
    IOdooRuntimeHintStore runtimeHints,
    ILogger<OdooConnectionTester> logger) : IConnectorConnectionTester<OdooRuntimeConfiguration>
{
    // Deliberately describes the operator action without naming the backing store implementation
    // (PostgreSQL/Vault) to the caller. Internal because the sync path reports the same condition.
    internal const string MissingCredentialMessage =
        "Odoo connector credential is missing from the secret store. " +
        "Reconfigure the connector with a valid API key.";

    public string SourceSystem => OdooConnectorAdapter.OdooSourceSystem;

    /// <summary>
    /// The generic contract. Loads the addressed connector record for health persistence only — by
    /// EXACT (connector id, organization), never by sole-instance inference — and adapts the Odoo
    /// result onto the source-neutral shape.
    ///
    /// This record read is NOT a second ownership read: it carries no configuration document, no
    /// revision and no pending marker, and it takes part in no eligibility or verification decision.
    /// The epoch that may be certified was captured by the orchestrator before this method was
    /// called, and nothing read here can change it.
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

        var connector = await OdooConnectorInstance.RequireAsync(
            repository, context.OrganizationId, connectorId, ct);

        var result = await RunAsync(connector, context.OrganizationId, configuration, ct);

        return result.Success
            ? ConnectorConnectionTestResult.Success(result.Message, result.OdooVersion)
            : ConnectorConnectionTestResult.Failure(result.Message);
    }

    /// <summary>
    /// The Odoo-typed test, called by the live service and by first legacy activation. Behaviour is
    /// exactly what those paths performed before the extraction: secret presence, secret retrieval,
    /// auto-detect or explicit mode, hint patch, health, and the same messages.
    /// </summary>
    public async Task<OdooTestResult> RunAsync(
        ConnectorRecord connector,
        string organizationId,
        OdooRuntimeConfiguration configuration,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(connector);
        ArgumentNullException.ThrowIfNull(configuration);

        var reference = configuration.CredentialReference;
        var hasKey = await secretStore.HasSecretAsync(reference, "api_key", ct);

        // A configured connector whose required secret is absent is a hard credential failure. It
        // must never be reported as a successful mock connection.
        if (!hasKey)
        {
            logger.LogError(
                "Odoo test connection aborted — credential missing connector_id={ConnectorId} org={OrgId}",
                connector.ConnectorId, organizationId);
            await UpdateHealthAsync(connector, organizationId, "failed", ct, MissingCredentialMessage);
            return new OdooTestResult(
                Success:   false,
                Message:   MissingCredentialMessage,
                CheckedAt: DateTimeOffset.UtcNow,
                MockMode:  false);
        }

        var apiKey = (await secretStore.GetSecretAsync(reference, "api_key", ct))!;

        return configuration.ApiMode == OdooApiMode.Auto
            ? await TestWithAutoDetectAsync(
                connector, organizationId, configuration, configuration.Url, configuration.Database,
                configuration.Username, apiKey, ct)
            : await TestWithExplicitModeAsync(
                connector, organizationId, configuration, configuration.Url, configuration.Database,
                configuration.Username, apiKey, configuration.ApiMode, ct);
    }

    private async Task<OdooTestResult> TestWithAutoDetectAsync(
        ConnectorRecord connector, string organizationId, OdooRuntimeConfiguration runtime,
        string url, string db, string username, string apiKey,
        CancellationToken ct)
    {
        var xmlClient = apiClientFactory.Create(url, OdooApiMode.XmlRpc);
        var xmlAuth   = await xmlClient.AuthenticateAsync(db, username, apiKey, ct);

        if (xmlAuth.Success)
        {
            await SaveDetectedApiModeAsync(
                connector, organizationId, runtime, OdooApiMode.XmlRpc, xmlAuth.OdooVersion, ct);
            await UpdateHealthAsync(connector, organizationId, "healthy", ct);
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
                connector, organizationId, runtime, OdooApiMode.Json2, j2Auth.OdooVersion, ct);
            await UpdateHealthAsync(connector, organizationId, "healthy", ct);
            return new OdooTestResult(
                Success:  true,
                Message:  BuildSuccessMessage(OdooApiMode.Json2, j2Auth.OdooVersion),
                CheckedAt: DateTimeOffset.UtcNow,
                MockMode:  false,
                DetectedApiMode: OdooApiMode.Json2,
                OdooVersion: j2Auth.OdooVersion);
        }

        var errorMsg = BuildDiagnosticError(url, xmlAuth.Error, j2Auth.Error);
        await UpdateHealthAsync(connector, organizationId, "failed", ct, errorMsg);
        return new OdooTestResult(
            Success: false, Message: errorMsg,
            CheckedAt: DateTimeOffset.UtcNow, MockMode: false);
    }

    private async Task<OdooTestResult> TestWithExplicitModeAsync(
        ConnectorRecord connector, string organizationId, OdooRuntimeConfiguration runtime,
        string url, string db, string username, string apiKey,
        string apiMode, CancellationToken ct)
    {
        var client = apiClientFactory.Create(url, apiMode);
        var auth   = await client.AuthenticateAsync(db, username, apiKey, ct);

        if (auth.Success)
        {
            await SaveDetectedApiModeAsync(
                connector, organizationId, runtime, apiMode, auth.OdooVersion, ct);
            await UpdateHealthAsync(connector, organizationId, "healthy", ct);
            return new OdooTestResult(
                Success:  true,
                Message:  BuildSuccessMessage(apiMode, auth.OdooVersion),
                CheckedAt: DateTimeOffset.UtcNow,
                MockMode:  false,
                DetectedApiMode: apiMode,
                OdooVersion: auth.OdooVersion);
        }

        var err = auth.Error ?? "Connection failed";
        await UpdateHealthAsync(connector, organizationId, "failed", ct, err);
        return new OdooTestResult(
            Success: false, Message: err,
            CheckedAt: DateTimeOffset.UtcNow, MockMode: false);
    }

    /// <summary>Delegates to the ONE copy of the hint rules, shared with the sync path.</summary>
    private Task SaveDetectedApiModeAsync(
        ConnectorRecord connector, string organizationId, OdooRuntimeConfiguration runtime,
        string apiMode, string? odooVersion, CancellationToken ct)
        => runtimeHints.SaveDetectedAsync(
            organizationId, connector.ConnectorId, runtime, apiMode, odooVersion, ct);

    /// <summary>Delegates to the ONE copy of the health write, shared with the sync path.</summary>
    private Task UpdateHealthAsync(
        ConnectorRecord connector, string orgId, string status,
        CancellationToken ct, string? errorMessage = null)
        => OdooConnectorHealth.ApplyAsync(repository, connector, status, ct, errorMessage);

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

    /// <summary>Shared with the sync path's client resolution, which reports the same failure.</summary>
    internal static string BuildDiagnosticError(
        string url, string? xmlRpcError, string? json2Error)
    {
        var parts = new List<string> { $"Cannot connect to Odoo at {url}." };
        if (!string.IsNullOrEmpty(xmlRpcError))
            parts.Add($"XML-RPC: {xmlRpcError}");
        if (!string.IsNullOrEmpty(json2Error))
            parts.Add($"JSON-2: {json2Error}");
        return string.Join(" ", parts);
    }
}
