using Microsoft.AspNetCore.WebUtilities;

namespace OrqentraApi.Connectors.Dynamics365BusinessCentral;

/// <summary>
/// EVERY Microsoft destination this connector may reach, and the only code that builds one.
///
/// THE ORIGINS ARE CODE CONSTANTS, NOT CONFIGURATION. The Business Central configuration schema has
/// no url, host, base_url or endpoint field and never will: an operator supplies IDENTIFIERS — tenant,
/// application, environment, company — and this type turns them into path segments of two fixed
/// vendor origins. That is what makes an operator-supplied redirect target unexpressible rather than
/// merely validated. It is deliberately NOT the "never hardcode service URLs" case from
/// docs/03_BACKEND_RULES.md, which is about internal Orqentra service discovery: here the vendor's
/// identity IS the endpoint, and pinning it is the security control.
///
/// NO NATIONAL CLOUD, NO ON-PREMISES, NO DATAVERSE, NO GRAPH, NO AUTOMATION API. Microsoft documents
/// no alternate origin for the Business Central standard API, and each of the others is a different
/// service with a different contract. A future slice that genuinely needs one adds it here, visibly.
///
/// THE TENANT IS NOT IN THE BUSINESS CENTRAL PATH. Microsoft documents the tenant segment as
/// OPTIONAL, its own service-to-service sample uses the environment-only form, and two Learn pages
/// disagree about whether the tenant or the environment comes first. The environment-only form is
/// unambiguous across every page, and the tenant is already bound by the token. It remains mandatory
/// for the token endpoint, where it is the path.
/// </summary>
public static class BusinessCentralEndpointPolicy
{
    // ── Origins and hosts ─────────────────────────────────────────────────────
    public const string TokenOrigin = "https://login.microsoftonline.com";
    public const string ApiOrigin   = "https://api.businesscentral.dynamics.com";

    public const string TokenHost = "login.microsoftonline.com";
    public const string ApiHost   = "api.businesscentral.dynamics.com";

    /// <summary>The all-or-nothing resource scope. Least privilege lives in the app registration.</summary>
    public const string Scope = "https://api.businesscentral.dynamics.com/.default";

    // ── Named HttpClient identities. Two, because their policies differ. ──────
    public const string TokenClientName = "bc-token";
    public const string ApiClientName   = "bc-api";

    public const int TokenResponseMaxBytes = 64 * 1024;
    public const int ApiResponseMaxBytes   = 128 * 1024;

    /// <summary>
    /// The exact OAuth 2.0 client-credentials token path for one tenant. Formatted "D" from a
    /// <see cref="Guid"/>, so nothing but 36 canonical hex-and-hyphen characters can occupy the
    /// segment — there is no string to escape and no traversal to attempt.
    /// </summary>
    public static string TokenPath(Guid entraTenantId)
        => $"/{entraTenantId:D}/oauth2/v2.0/token";

    /// <summary>
    /// The standard API v2.0 prefix for one environment, with a trailing slash so a prefix test
    /// cannot match a sibling environment whose name merely starts with the same characters.
    ///
    /// The two "v2.0" segments are different things and both are required: the first is Microsoft's
    /// multi-environment base marker, the second is the API version.
    /// </summary>
    public static string ApiPrefix(string environmentName)
    {
        if (!BusinessCentralConfigurationRules.IsValidEnvironmentName(environmentName))
        {
            // Defence in depth. The provider and the runtime builder both already refused anything
            // else, so reaching this means a stored value bypassed both.
            throw new BusinessCentralOutboundPolicyException(
                "The Business Central environment name is not a valid path segment.");
        }

        return $"/v2.0/{Uri.EscapeDataString(environmentName)}/api/v2.0/";
    }

    /// <summary>
    /// THE TEST-CONNECTION PROBE: the documented companies COLLECTION, filtered to one id.
    ///
    /// The collection plus <c>$filter</c> is what Microsoft actually documents and exemplifies; the
    /// singleton <c>companies(guid)</c> form appears only in prose on two pages, so a connection test
    /// does not rest on it. <c>$top=1</c> bounds the answer, and the caller still requires exactly one
    /// row whose id equals the configured company — the filter is not trusted to have been applied.
    ///
    /// The query is composed by <see cref="QueryHelpers"/>, never by string concatenation: the OData
    /// filter contains spaces and would otherwise need hand-escaping, which is precisely how an
    /// injected query value gets in.
    /// </summary>
    public static string CompanyProbePath(string environmentName, Guid companyId)
        => QueryHelpers.AddQueryString(
            ApiPrefix(environmentName) + "companies",
            new Dictionary<string, string?>(StringComparer.Ordinal)
            {
                // Edm.Guid literals are unquoted in OData v4.
                ["$filter"] = $"id eq {companyId:D}",
                ["$top"] = "1",
            });

    /// <summary>
    /// The source key — and the path segment — of one approved discovery entity. The two are the SAME
    /// string by construction, so the entity name a snapshot records can never drift from the endpoint
    /// that was actually probed. An undeclared enum value is refused rather than mapped.
    /// </summary>
    public static string EntitySourceKey(BusinessCentralDiscoveryEntity entity) => entity switch
    {
        BusinessCentralDiscoveryEntity.SalesOrders => "salesOrders",
        BusinessCentralDiscoveryEntity.ItemLedgerEntries => "itemLedgerEntries",
        _ => throw new BusinessCentralOutboundPolicyException(
            "The Business Central discovery entity is not in the approved set."),
    };

    /// <summary>
    /// THE DISCOVERY PROBE: one approved entity's company-scoped COLLECTION, asking for at most one row
    /// and only its <c>id</c>.
    ///
    /// Microsoft documents company-scoped resource paths (<c>companies({id})/{resource}</c>) and a GET
    /// on a resource as returning its instances. <c>$top=1</c> bounds the answer and <c>$select=id</c>
    /// asks for an opaque GUID and nothing else, so proving an entity is readable never requires a
    /// business field. The response contract is still checked by the caller rather than trusted.
    ///
    /// The path stays beneath <see cref="ApiPrefix"/>, which is what the API guard enforces, and the
    /// query is composed by <see cref="QueryHelpers"/> — it cannot influence path authorization.
    /// </summary>
    public static string EntityCollectionProbePath(
        string environmentName, Guid companyId, BusinessCentralDiscoveryEntity entity)
        => QueryHelpers.AddQueryString(
            ApiPrefix(environmentName) + $"companies({companyId:D})/" + EntitySourceKey(entity),
            new Dictionary<string, string?>(StringComparer.Ordinal)
            {
                ["$top"] = "1",
                ["$select"] = "id",
            });
}
