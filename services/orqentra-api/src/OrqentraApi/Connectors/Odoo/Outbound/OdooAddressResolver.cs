using System.Net;

namespace OrqentraApi.Connectors.Odoo.Outbound;

/// <summary>
/// ITEM 11, O2a — THE ONE RESOLUTION A REQUEST GETS.
///
/// A seam, not an abstraction layer: the destination policy must be provable without the Internet, and the
/// connection must dial exactly what the policy classified. One interface with one method is what that needs.
/// </summary>
public interface IOdooAddressResolver
{
    /// <summary>Every address the host resolves to. An empty result is a refusal, never a pass.</summary>
    Task<IReadOnlyList<IPAddress>> ResolveAsync(string host, CancellationToken ct);
}

/// <summary>The production resolver: the platform resolver, with no caching of its own.</summary>
public sealed class OdooSystemAddressResolver : IOdooAddressResolver
{
    public async Task<IReadOnlyList<IPAddress>> ResolveAsync(string host, CancellationToken ct) =>
        await Dns.GetHostAddressesAsync(host, ct);
}
