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
/// WHAT IT COMPOSES. The named client every Odoo source call uses, with the three ambient behaviours that would
/// otherwise route around the destination decision turned off, the connection pinned to the validated address,
/// and the destination guard in front. Certificate validation is untouched: no callback, no pinning, no protocol
/// list. Timeouts and response bounds are NOT here — O2b owns them.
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

        services.AddHttpClient(OdooOutboundClient.Name)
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
            })
            .AddHttpMessageHandler<OdooOutboundGuardHandler>();

        return services;
    }
}
