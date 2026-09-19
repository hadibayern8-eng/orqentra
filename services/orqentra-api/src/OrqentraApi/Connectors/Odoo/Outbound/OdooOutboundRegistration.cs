using System.Net;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace OrqentraApi.Connectors.Odoo.Outbound;

/// <summary>
/// ITEM 11, O2a — THE ODOO OUTBOUND COMPOSITION, IN THE ODOO DOMAIN.
///
/// WHY IT IS NOT IN THE COMPOSITION ROOT. Business Central's structure tests make whole-FILE claims about
/// <c>OrqentraApiServiceRegistration.cs</c> — that it contains exactly two redirect-disabled primary handlers,
/// both its own, and no proxy override at all. Those claims are true and worth keeping, and they are about
/// Business Central's transport, so Odoo composes its own client here rather than blunting somebody else's
/// invariant. The root keeps one call, and every Odoo-specific transport decision stays next to the guard that
/// enforces it.
///
/// WHAT IT COMPOSES. The two named clients Odoo uses — the source client and its own ingest client — with the
/// three ambient behaviours that would otherwise route around the destination decision turned off, the source
/// connection pinned to the validated address, and the destination guard in front of the source client.
/// Certificate validation is untouched: no callback, no pinning, no protocol list.
///
/// BOTH CLIENTS HAVE AN INFINITE HttpClient.Timeout (Item 11, O2b). Odoo streams with ResponseHeadersRead, under
/// which that timeout stops governing once the headers arrive — measured on this runtime: a 2-second timeout was
/// still reading a stalled body 12 seconds later. Each exchange therefore carries ONE linked deadline of its own
/// (see OdooTransport); a second timer here would race it to classify the same stall.
/// </summary>
public static class OdooOutboundRegistration
{
    public static IServiceCollection AddOdooOutbound(
        this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<OdooOutboundOptions>()
            .Bind(configuration.GetSection(OdooOutboundOptions.SectionName))
            .ValidateOnStart();
        services.AddSingleton<IValidateOptions<OdooOutboundOptions>, OdooOutboundOptionsValidator>();

        services.AddSingleton<IOdooAddressResolver, OdooSystemAddressResolver>();
        services.AddSingleton<OdooProtectedDestinations>();
        services.AddSingleton<OdooDestinationPolicy>();
        services.AddTransient<OdooOutboundGuardHandler>();

        services.AddSingleton(OdooHttpDeadlines.Default);
        services.AddSingleton(OdooResponseLimits.Default);

        services.AddHttpClient(OdooOutboundClient.Name, client => client.Timeout = Timeout.InfiniteTimeSpan)
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
            {
                // A redirect is the one mechanism that moves a request off the destination the policy approved.
                AllowAutoRedirect = false,
                // A handler-wide cookie container would replay one tenant's Odoo session for another tenant
                // configured against the same host.
                UseCookies = false,
                // An ambient proxy would be a second, unvalidated network path around the pinned connection.
                UseProxy = false,
                // The socket dials the address the policy classified; the URI keeps its host name, so SNI and
                // certificate hostname validation stay exactly as the platform does them.
                ConnectCallback = OdooOutboundConnection.ConnectAsync,
                // Stated rather than inherited: the response ceilings are measured against the bytes that
                // arrive, so a compressed body can never expand past a cap after it was admitted.
                AutomaticDecompression = DecompressionMethods.None,
            })
            .AddHttpMessageHandler<OdooOutboundGuardHandler>();

        // ── Odoo's own ingest client (Item 11, O2b) ──────────────────────────────
        //
        // An INTERNAL destination, addressed from application configuration only — no tenant input reaches it,
        // so it carries no destination guard and no DNS pinning. It exists separately from the generic
        // "connector-ingest" client because Odoo owns an explicit per-dispatch deadline, which needs an infinite
        // client timeout, and another connector depends on that client's 15-second timeout exactly as it is.
        //
        // The ambient behaviours are still turned off deliberately: an internal service that answered 3xx must
        // never cause a raw-event POST to be replayed somewhere else, a shared cookie container has no business
        // on a dispatch path, and an ambient proxy would be an unvalidated hop. Decompression stays off, so the
        // response-size ceiling is measured against the bytes that actually arrive.
        services.AddHttpClient(OdooIngestClient.Name, client => client.Timeout = Timeout.InfiniteTimeSpan)
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
            {
                AllowAutoRedirect      = false,
                UseCookies             = false,
                UseProxy               = false,
                AutomaticDecompression = DecompressionMethods.None,
            });

        return services;
    }
}
