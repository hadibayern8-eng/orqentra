using System.Net;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using OrqentraApi.Connectors.Framework.Dispatch.IngestAuthentication;

namespace OrqentraApi.Connectors.Framework.Dispatch;

/// <summary>
/// ITEM 11, O3a — THE CONNECTOR → orqentra-ingest COMPOSITION, IN THE DISPATCH DOMAIN.
///
/// WHY IT IS NOT IN THE COMPOSITION ROOT. Business Central's structure tests make whole-FILE claims about
/// <c>OrqentraApiServiceRegistration.cs</c>: that it contains exactly two redirect-disabled primary handlers,
/// exactly two infinite <c>HttpClient.Timeout</c> assignments, and no proxy override at all. Those claims are
/// true, they are about Business Central's own transport, and they are worth keeping. Odoo's outbound
/// composition already moved out of the root for exactly this reason (O2a); the generic dispatch boundary
/// follows the same rule, so every dispatch transport decision lives next to the dispatcher that depends on
/// it rather than blunting another connector's invariant.
///
/// WHAT IT COMPOSES: the validated ingest destination, the dispatcher, and the one named client — with the
/// ambient behaviours that could route a raw event around the configured destination turned off, and with no
/// timeout of its own so the dispatcher's single linked deadline is the only timer. Certificate validation is
/// untouched: no callback, no pinning, no protocol list.
/// </summary>
public static class ConnectorDispatchRegistration
{
    public static IServiceCollection AddConnectorRawEventDispatch(
        this IServiceCollection services, IConfiguration configuration)
    {
        // REQUIRED CONFIGURATION, VALIDATED AT STARTUP. There is deliberately no repository default:
        // a missing or malformed ingest address stops the service rather than letting connector events
        // flow to an unintended destination, or nowhere, unnoticed.
        services.AddOptions<ConnectorIngestOptions>()
            .Bind(configuration.GetSection(ConnectorIngestOptions.SectionName))
            .ValidateOnStart();

        services.AddSingleton<IValidateOptions<ConnectorIngestOptions>, ConnectorIngestOptionsValidator>();

        services.AddScoped<IConnectorRawEventDispatcher, ConnectorRawEventDispatcher>();

        // ── The connector ingest client (S5, hardened by Item 11 O3a) ────────────
        //
        // NO TIMEOUT OF ITS OWN, AND THAT IS A BOUND BEING MOVED, NOT REMOVED. The dispatcher owns ONE
        // linked deadline per dispatch (ConnectorRawEventDispatcher.DispatchDeadline, 15 seconds). A second
        // timer on the client would race it to classify the same stall, and the client's timer surfaces as a
        // bare cancellation carrying no evidence about whether the request was transmitted — which is exactly
        // the fact a claim-owning caller needs in order to decide whether releasing a claim is safe.
        //
        // REDIRECTS OFF IS A DELIVERY-CORRECTNESS RULE, not a preference. A 307 or 308 REPLAYS the POST body
        // at a new location, so an internal service answering a redirect could re-send a raw event to a
        // destination the operator never configured — a second delivery the connector would never learn
        // about. The dispatcher must SEE the 3xx as a status and classify it.
        //
        // COOKIES OFF — a handler-wide container has no business on a dispatch path. PROXY OFF — an ambient
        // proxy would be a second, unvalidated hop to an internal address. DECOMPRESSION OFF — the verdict is
        // the status line and no response body is ever read, so there is nothing to decompress.
        //
        // NO RETRY OR RESILIENCE HANDLER, DELIBERATELY. One DispatchAsync is exactly one HTTP attempt; a
        // generic retry/rate policy remains Item 12 work.
        services.AddHttpClient(
                ConnectorRawEventDispatcher.ClientName,
                client => client.Timeout = Timeout.InfiniteTimeSpan)
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
            {
                AllowAutoRedirect      = false,
                UseCookies             = false,
                UseProxy               = false,
                AutomaticDecompression = DecompressionMethods.None,
            });

        services.AddIngestServiceTokenAcquisition(configuration);

        return services;
    }

    /// <summary>
    /// ITEM 12, S5a — THE API → IAM SERVICE-TOKEN EDGE, WIRED.
    ///
    /// REQUIRED CONFIGURATION, VALIDATED AT STARTUP, NO DEFAULT. <c>IamServiceToken:BaseUrl</c>,
    /// <c>:ClientId</c> and <c>:ClientSecret</c> (environment <c>IamServiceToken__*</c>) are platform secrets
    /// supplied by deployment; a missing or malformed one stops the service. The dispatcher cannot send an
    /// authenticated event without them, so a quietly degraded start would only move the failure to the
    /// first sync.
    ///
    /// LIFETIMES. The caching provider is a SINGLETON — its per-organization cache, single-flight table and
    /// credential back-off are process-wide by design (frozen D1/D2) — and it depends only on singletons: the
    /// exchange, <see cref="TimeProvider"/>, and through the exchange the <see cref="IHttpClientFactory"/> and
    /// validated options. The scoped dispatcher depends on it, which is the safe direction.
    ///
    /// THE NAMED CLIENT uses exactly the reviewed S4 handler and no timer of its own; the exchange's 5-second
    /// deadline is the only bound, and it sits inside the dispatcher's 15. No retry or resilience handler.
    /// </summary>
    public static IServiceCollection AddIngestServiceTokenAcquisition(
        this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<IamServiceTokenOptions>()
            .Bind(configuration.GetSection(IamServiceTokenOptions.SectionName))
            .ValidateOnStart();
        services.AddSingleton<IValidateOptions<IamServiceTokenOptions>, IamServiceTokenOptionsValidator>();

        services.TryAddSingleton(TimeProvider.System);

        services.AddHttpClient(IamServiceTokenClient.ClientName, IamServiceTokenHttp.ConfigureClient)
            .ConfigurePrimaryHttpMessageHandler(IamServiceTokenHttp.CreatePrimaryHandler);

        services.AddSingleton<IIamServiceTokenExchange>(sp => new IamServiceTokenClient(
            sp.GetRequiredService<IHttpClientFactory>(),
            sp.GetRequiredService<IOptions<IamServiceTokenOptions>>(),
            sp.GetRequiredService<ILogger<IamServiceTokenClient>>(),
            sp.GetRequiredService<TimeProvider>()));

        services.AddSingleton<IIngestServiceTokenProvider>(sp => new CachingIngestServiceTokenProvider(
            sp.GetRequiredService<IIamServiceTokenExchange>(),
            sp.GetRequiredService<TimeProvider>()));

        return services;
    }
}
