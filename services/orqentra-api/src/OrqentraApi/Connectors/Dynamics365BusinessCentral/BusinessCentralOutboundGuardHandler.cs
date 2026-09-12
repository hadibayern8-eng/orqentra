using Microsoft.Extensions.Logging;

namespace OrqentraApi.Connectors.Dynamics365BusinessCentral;

/// <summary>
/// A Business Central outbound request tried to leave the approved destination policy.
///
/// It is NOT a source failure and must never be mapped onto one: the source was never reached. It
/// means this connector's own code, or a redirect it was handed, attempted a destination the policy
/// forbids — a defect or an attack, either way an internal fault. It therefore propagates to
/// <c>GlobalExceptionFilter</c>, which answers a fixed 500 with no detail.
///
/// THE MESSAGE NAMES THE POLICY, NEVER THE URI. It is logged, and a rejected URI is exactly the kind
/// of attacker-influenced value that must not be written to a log line verbatim.
/// </summary>
public sealed class BusinessCentralOutboundPolicyException(string message) : Exception(message);

/// <summary>
/// Per-request destination options. The CLIENT that built a URL states what it intended; the guard
/// checks the request against that intent.
///
/// WHY AN OPTION RATHER THAN HANDLER CONFIGURATION. The API prefix contains the connector's
/// environment name, so it is per-request, not per-client — a statically configured handler could
/// only check the shape, and "some valid-looking environment" is not the check worth having. A
/// request that carries no expectation is REFUSED, so forgetting to set it fails closed.
/// </summary>
public static class BusinessCentralOutboundOptions
{
    public static readonly HttpRequestOptionsKey<string> ExpectedTokenPath = new("bc.expected_token_path");
    public static readonly HttpRequestOptionsKey<string> ExpectedApiPrefix = new("bc.expected_api_prefix");
}

/// <summary>
/// THE DESTINATION FENCE, APPLIED TO EVERY REQUEST — not to a base address once at startup.
///
/// "We constructed the URL ourselves" stops being true the moment anything else can influence it: a
/// redirect, a future code path, a mistaken relative URI. This handler sits in the pipeline of both
/// named clients and re-derives the answer from the request that is actually about to be sent.
///
/// Redirects are disabled on both primary handlers as well, so this is the second of two independent
/// controls rather than the only one.
/// </summary>
public abstract class BusinessCentralOutboundGuardHandler(ILogger logger) : DelegatingHandler
{
    protected abstract string PolicyName { get; }
    protected abstract string ExpectedHost { get; }
    protected abstract HttpMethod ExpectedMethod { get; }

    /// <summary>Path rule for the concrete policy. Returns null when acceptable.</summary>
    protected abstract string? ValidatePath(HttpRequestMessage request, string path);

    protected override Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var failure = Validate(request);
        if (failure is not null)
        {
            // POLICY AND FAILURE CLASS ONLY. No scheme, host, port or path from the request.
            logger.LogError(
                "Business Central outbound request refused by the {Policy} destination policy: {Failure}",
                PolicyName, failure);

            throw new BusinessCentralOutboundPolicyException(
                $"A Business Central outbound request violated the {PolicyName} destination policy: {failure}.");
        }

        return base.SendAsync(request, cancellationToken);
    }

    private string? Validate(HttpRequestMessage request)
    {
        var uri = request.RequestUri;
        if (uri is null) return "the request carries no absolute URI";
        if (!uri.IsAbsoluteUri) return "the request URI is not absolute";

        if (!string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.Ordinal))
            return "the scheme is not https";

        if (!string.Equals(uri.Host, ExpectedHost, StringComparison.Ordinal))
            return "the host is not the approved Microsoft origin";

        // An IP literal reaches the same socket without ever matching the host test above, but a
        // future change to that comparison must not silently admit one.
        if (uri.HostNameType is not UriHostNameType.Dns)
            return "the host is an IP literal";

        if (!uri.IsDefaultPort)
            return "the port is not the default HTTPS port";

        if (!string.IsNullOrEmpty(uri.UserInfo))
            return "the URI carries userinfo";

        if (request.Method != ExpectedMethod)
            return "the HTTP method is not the one this policy permits";

        // AbsolutePath is already normalised by Uri, so "/a/../b" cannot survive to here — the
        // explicit check exists so a future switch to an unnormalised source still fails closed.
        var path = uri.AbsolutePath;
        if (path.Contains("/..", StringComparison.Ordinal) || path.Contains("..", StringComparison.Ordinal))
            return "the path contains a traversal segment";

        return ValidatePath(request, path);
    }
}

/// <summary>
/// Token policy: one host, POST only, and the EXACT tenant-specific OAuth path this operation
/// intended. Not a prefix — there is exactly one legitimate token URL per request.
/// </summary>
public sealed class BusinessCentralTokenGuardHandler(ILogger<BusinessCentralTokenGuardHandler> logger)
    : BusinessCentralOutboundGuardHandler(logger)
{
    protected override string PolicyName => "token";
    protected override string ExpectedHost => BusinessCentralEndpointPolicy.TokenHost;
    protected override HttpMethod ExpectedMethod => HttpMethod.Post;

    protected override string? ValidatePath(HttpRequestMessage request, string path)
    {
        if (!request.Options.TryGetValue(BusinessCentralOutboundOptions.ExpectedTokenPath, out var expected)
            || string.IsNullOrEmpty(expected))
        {
            return "the request declared no expected token path";
        }

        return string.Equals(path, expected, StringComparison.Ordinal)
            ? null
            : "the path is not this tenant's OAuth token endpoint";
    }
}

/// <summary>
/// API policy: one host, GET only, and the request must stay BENEATH the connector's own validated
/// environment prefix. A sibling environment, another API route and the service root are all refused.
/// </summary>
public sealed class BusinessCentralApiGuardHandler(ILogger<BusinessCentralApiGuardHandler> logger)
    : BusinessCentralOutboundGuardHandler(logger)
{
    protected override string PolicyName => "API";
    protected override string ExpectedHost => BusinessCentralEndpointPolicy.ApiHost;
    protected override HttpMethod ExpectedMethod => HttpMethod.Get;

    protected override string? ValidatePath(HttpRequestMessage request, string path)
    {
        if (!request.Options.TryGetValue(BusinessCentralOutboundOptions.ExpectedApiPrefix, out var expected)
            || string.IsNullOrEmpty(expected))
        {
            return "the request declared no expected API prefix";
        }

        return path.StartsWith(expected, StringComparison.Ordinal)
            ? null
            : "the path is outside this connector's environment API prefix";
    }
}
