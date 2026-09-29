using System.Text.RegularExpressions;
using Microsoft.Extensions.Options;

namespace OrqentraApi.Connectors.Framework.Dispatch.IngestAuthentication;

/// <summary>
/// ITEM 12, S4 — THE PLATFORM'S OWN SERVICE-PRINCIPAL CONFIGURATION FOR REACHING orqentra-iam.
///
/// PLATFORM CONFIGURATION, NEVER TENANT CONFIGURATION. The caller identity is Orqentra's infrastructure, not
/// a connector: none of these values may come from a connector row, a connector configuration schema, a
/// tenant Vault credential, PostgreSQL, or a tracked appsettings file. The target delivery is deployment
/// secret injection through the environment (<c>IamServiceToken__BaseUrl</c>,
/// <c>IamServiceToken__ClientId</c>, <c>IamServiceToken__ClientSecret</c>); local development may keep using
/// the established out-of-repository DPAPI convention.
///
/// BOUND AND REQUIRED (S5a). <c>ConnectorDispatchRegistration</c> binds this section and validates it at
/// startup (<c>ValidateOnStart</c>, no default): the API does not start without it, because the connector
/// dispatcher cannot reach orqentra-ingest without a service token.
///
/// A CLASS, NOT A RECORD, ON PURPOSE. A record's compiler-generated <c>ToString()</c> prints every property,
/// which would put the client secret into any log line or exception that formatted this object.
/// <see cref="ToString"/> is overridden to a fixed redacted form instead.
/// </summary>
public sealed class IamServiceTokenOptions
{
    /// <summary>Configuration section; environment spelling <c>IamServiceToken__*</c>.</summary>
    public const string SectionName = "IamServiceToken";

    /// <summary>IAM's base address. See <see cref="IamServiceTokenDestination"/> for the accepted shapes.</summary>
    public string? BaseUrl { get; init; }

    /// <summary>The service principal's non-secret client id.</summary>
    public string? ClientId { get; init; }

    /// <summary>The service principal's secret. Never logged, never formatted, never persisted.</summary>
    public string? ClientSecret { get; init; }

    public override string ToString() => "IamServiceTokenOptions { [redacted] }";
}

/// <summary>
/// ITEM 12, S4 — WHERE THE SERVICE-TOKEN REQUEST MAY GO.
///
/// THIS IS AN INTERNAL ORQENTRA EDGE, not a connector-vendor edge, so the tenant-destination policy does not
/// apply; this rule does. An address is accepted only in one of three shapes:
/// <list type="number">
///   <item><c>https</c> — operator/platform configuration, confidential by cryptography;</item>
///   <item><c>http</c> to a LOOPBACK host — local development, where the bytes cannot leave the machine;</item>
///   <item><c>http</c> to EXACTLY <c>orqentra-iam.&lt;namespace&gt;.svc.cluster.local</c> — the Kubernetes
///         service DNS shape, where Istio mesh mTLS protects pod-to-pod transport. The service name is fixed:
///         a sibling <c>.svc.cluster.local</c> service is NOT an accepted plain-HTTP destination.</item>
/// </list>
/// For every shape: no userinfo, no query, no fragment, no path of its own, no dot-segments and no
/// backslash — the endpoint is composed exactly once, as <see cref="EndpointPath"/>.
/// </summary>
public static class IamServiceTokenDestination
{
    /// <summary>The only IAM route this client ever calls.</summary>
    public const string EndpointPath = "/v1/auth/service-token";

    /// <summary>The one Kubernetes service name permitted over mesh-protected plain HTTP.</summary>
    public const string KubernetesServiceName = "orqentra-iam";

    // orqentra-iam.<namespace>.svc.cluster.local, namespace a DNS-1123 label (1-63, [a-z0-9-], alnum ends).
    private static readonly Regex KubernetesIamHost = new(
        @"^orqentra-iam\.[a-z0-9](?:[a-z0-9-]{0,61}[a-z0-9])?\.svc\.cluster\.local$",
        RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, TimeSpan.FromMilliseconds(100));

    /// <summary>
    /// Returns the absolute service-token endpoint for an accepted base address, or <c>null</c> when the
    /// address is refused. Never throws, and never returns a reason: the configuration value may be wrong in
    /// ways that should not be echoed.
    /// </summary>
    public static Uri? TryResolveEndpoint(string? baseUrl)
    {
        if (string.IsNullOrWhiteSpace(baseUrl) || baseUrl != baseUrl.Trim())
            return null;

        // Refused on the RAW text, before Uri normalization can hide them.
        if (baseUrl.Contains('\\') || baseUrl.Contains("..", StringComparison.Ordinal)
            || baseUrl.Contains('%') || baseUrl.Contains('?') || baseUrl.Contains('#')
            || baseUrl.Contains('@'))
            return null;

        if (!Uri.TryCreate(baseUrl, UriKind.Absolute, out var uri))
            return null;

        if (!string.IsNullOrEmpty(uri.UserInfo) || !string.IsNullOrEmpty(uri.Query)
            || !string.IsNullOrEmpty(uri.Fragment) || string.IsNullOrEmpty(uri.Host))
            return null;

        // A base address, not a document: its path must be empty ("/" after parsing).
        if (uri.AbsolutePath != "/")
            return null;

        var accepted = uri.Scheme switch
        {
            "https" => true,
            "http" => uri.IsLoopback || KubernetesIamHost.IsMatch(uri.Host),
            _ => false,
        };
        if (!accepted)
            return null;

        var endpoint = new Uri(uri, EndpointPath);
        return endpoint.AbsolutePath == EndpointPath && string.IsNullOrEmpty(endpoint.Query) ? endpoint : null;
    }
}

/// <summary>
/// Startup validation for <see cref="IamServiceTokenOptions"/>, registered with ValidateOnStart by
/// <c>ConnectorDispatchRegistration</c> (S5a). Messages name the requirement, never the value.
/// </summary>
public sealed class IamServiceTokenOptionsValidator : IValidateOptions<IamServiceTokenOptions>
{
    /// <summary>IAM's own bounds on the client id; checked here so a misconfiguration fails at startup.</summary>
    public const int ClientIdMaxLength = 256;
    public const int ClientSecretMinLength = 32;
    public const int ClientSecretMaxLength = 512;

    public ValidateOptionsResult Validate(string? name, IamServiceTokenOptions options)
    {
        var failures = new List<string>();

        if (IamServiceTokenDestination.TryResolveEndpoint(options.BaseUrl) is null)
            failures.Add("IamServiceToken:BaseUrl must be https, http to a loopback host, or http to " +
                         "orqentra-iam.<namespace>.svc.cluster.local, with no userinfo, query, fragment or path.");

        if (string.IsNullOrWhiteSpace(options.ClientId) || options.ClientId.Length > ClientIdMaxLength
            || options.ClientId != options.ClientId.Trim())
            failures.Add($"IamServiceToken:ClientId is required, trimmed, and at most {ClientIdMaxLength} characters.");

        if (options.ClientSecret is null || options.ClientSecret.Length < ClientSecretMinLength
            || options.ClientSecret.Length > ClientSecretMaxLength)
            failures.Add($"IamServiceToken:ClientSecret is required and must be {ClientSecretMinLength}-" +
                         $"{ClientSecretMaxLength} characters.");

        return failures.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(failures);
    }
}
