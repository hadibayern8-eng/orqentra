using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using Microsoft.Extensions.Logging;

namespace OrqentraApi.Connectors.Odoo.Outbound;

/// <summary>
/// The refusal a caller sees. It derives from <see cref="HttpRequestException"/> so the existing Odoo clients
/// classify it exactly as they classify an unreachable source — and its message is a FIXED string chosen from a
/// closed set. No host, port, address, URL, userinfo, redirect target or vendor text is ever in it.
/// </summary>
public sealed class OdooOutboundRefusedException(OdooDestinationRefusal refusal)
    : HttpRequestException(OdooOutboundMessages.For(refusal))
{
    public OdooDestinationRefusal Refusal { get; } = refusal;
}

/// <summary>The closed set of operator- and tenant-safe refusal texts.</summary>
public static class OdooOutboundMessages
{
    public const string NotPermitted =
        "The configured Odoo destination is not permitted by this deployment's outbound policy.";

    public const string InsecureHttp =
        "The configured Odoo destination uses plain HTTP, which this deployment's outbound policy does not permit.";

    public const string Unresolvable =
        "The configured Odoo destination could not be resolved.";

    public const string MalformedUrl =
        "The configured Odoo URL is not a valid instance base URL.";

    public const string Redirect =
        "The Odoo destination answered with a redirect, which is not followed.";

    public const string Undeclared =
        "An Odoo request was made without a declared destination and was refused.";

    public static string For(OdooDestinationRefusal refusal) => refusal switch
    {
        OdooDestinationRefusal.NotAbsolute or OdooDestinationRefusal.UnsupportedScheme
            or OdooDestinationRefusal.UserInfoPresent or OdooDestinationRefusal.PathQueryOrFragment => MalformedUrl,
        OdooDestinationRefusal.InsecureHttp    => InsecureHttp,
        OdooDestinationRefusal.ResolutionFailed => Unresolvable,
        OdooDestinationRefusal.RedirectRefused => Redirect,
        OdooDestinationRefusal.Undeclared      => Undeclared,
        _                                      => NotPermitted,
    };
}

/// <summary>Per-request declared intent: the origin the caller resolved and intends to reach.</summary>
public static class OdooOutboundDeclaration
{
    public static readonly HttpRequestOptionsKey<string> DeclaredOrigin = new("orqentra.odoo.declared-origin");

    /// <summary>The address the policy decided, carried to the connect callback so the socket dials exactly it.</summary>
    public static readonly HttpRequestOptionsKey<IPEndPoint> PinnedEndpoint = new("orqentra.odoo.pinned-endpoint");

    /// <summary>Stamps the caller's intent. A request without this is refused by the guard.</summary>
    public static void Declare(HttpRequestMessage request, string baseUrl) =>
        request.Options.Set(DeclaredOrigin, baseUrl);
}

/// <summary>
/// ITEM 11, O2a — THE ODOO DESTINATION FENCE, APPLIED TO EVERY REQUEST.
///
/// It sits on the named "odoo" client, so test connection, discovery, sync, backfill and the scheduler all
/// traverse it and no executor can hold a bypass. It:
///   * refuses a request that declares no destination (forgetting fails closed),
///   * refuses a request whose URI is not inside the declared origin,
///   * asks <see cref="OdooDestinationPolicy"/> to decide, and refuses on any refusal class,
///   * pins the decided address onto the request for the connect callback, and
///   * refuses any 3xx answer without reading, dereferencing or logging its Location.
///
/// WHAT IT LOGS. The refusal class, and nothing else. Not the URI, not the host, not the port, not the address,
/// not the redirect target — per docs/08_SECURITY_RULES.md, a connector's URL never reaches a log line.
/// </summary>
public sealed class OdooOutboundGuardHandler(
    OdooDestinationPolicy policy,
    ILogger<OdooOutboundGuardHandler> logger) : DelegatingHandler
{
    protected override async Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request, CancellationToken ct)
    {
        var uri = request.RequestUri;

        if (!request.Options.TryGetValue(OdooOutboundDeclaration.DeclaredOrigin, out var declared)
            || string.IsNullOrWhiteSpace(declared))
            throw Refuse(OdooDestinationRefusal.Undeclared);

        if (uri is null || !uri.IsAbsoluteUri) throw Refuse(OdooDestinationRefusal.NotAbsolute);

        // The declared origin is the tenant's configured base URL. A request that wandered off it — a later code
        // path, a rewritten URI — is refused before any policy work.
        if (!Uri.TryCreate(declared, UriKind.Absolute, out var declaredUri)
            || !string.Equals(declaredUri.Scheme, uri.Scheme, StringComparison.OrdinalIgnoreCase)
            || !string.Equals(declaredUri.IdnHost, uri.IdnHost, StringComparison.OrdinalIgnoreCase)
            || declaredUri.Port != uri.Port)
            throw Refuse(OdooDestinationRefusal.Undeclared);

        var decision = await policy.DecideAsync(uri, ct);
        if (!decision.Allowed) throw Refuse(decision.Refusal);

        request.Options.Set(OdooOutboundDeclaration.PinnedEndpoint, decision.Endpoint!);

        var response = await base.SendAsync(request, ct);

        // A 3xx is the one mechanism that moves a request off the destination this guard just approved. Automatic
        // following is off, so this is the whole redirect story: refuse, and never touch Location.
        if ((int)response.StatusCode is >= 300 and <= 399)
        {
            response.Dispose();
            throw Refuse(OdooDestinationRefusal.RedirectRefused);
        }

        return response;
    }

    private OdooOutboundRefusedException Refuse(OdooDestinationRefusal refusal)
    {
        logger.LogWarning("Odoo outbound request refused by destination policy refusal={Refusal}", refusal);
        return new OdooOutboundRefusedException(refusal);
    }
}

/// <summary>
/// ITEM 11, O2a — THE CONNECTION USES THE ADDRESS THE POLICY DECIDED.
///
/// Without this, the guard would validate one resolution and the transport would perform a SECOND, uncontrolled
/// one: classic DNS rebinding, where the answer that passed the check is not the answer that gets dialled. The
/// socket therefore connects to the pinned <see cref="IPEndPoint"/>, while the request URI keeps the original
/// host name so SNI and certificate hostname validation stay exactly as the platform does them.
/// </summary>
public static class OdooOutboundConnection
{
    /// <summary>The endpoint the guard approved for this request, or null when nothing pinned it.</summary>
    public static IPEndPoint? PinnedFor(HttpRequestMessage? request) =>
        request is not null && request.Options.TryGetValue(OdooOutboundDeclaration.PinnedEndpoint, out var endpoint)
            ? endpoint
            : null;

    /// <summary>
    /// The SocketsHttpHandler connect callback: dial the pinned endpoint, or refuse. There is deliberately no
    /// fallback to resolving the host here — a missing pin means the guard did not run, which is a refusal.
    /// </summary>
    public static async ValueTask<Stream> ConnectAsync(
        SocketsHttpConnectionContext context, CancellationToken ct)
    {
        var endpoint = PinnedFor(context.InitialRequestMessage)
                       ?? throw new OdooOutboundRefusedException(OdooDestinationRefusal.Undeclared);

        var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
        try
        {
            await socket.ConnectAsync(endpoint, ct);
            return new NetworkStream(socket, ownsSocket: true);
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }
}
