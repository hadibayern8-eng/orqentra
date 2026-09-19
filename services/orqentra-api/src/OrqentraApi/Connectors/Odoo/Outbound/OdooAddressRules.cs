using System.Net;
using System.Net.Sockets;

namespace OrqentraApi.Connectors.Odoo.Outbound;

/// <summary>What an address is, for destination policy. Never a message, never a log value.</summary>
public enum OdooAddressClass
{
    /// <summary>Routable on the public Internet: an ordinary hosted Odoo.</summary>
    Public,

    /// <summary>Private or otherwise site-local. Reachable only when an operator lists the exact destination.</summary>
    Private,

    /// <summary>Never reachable, whatever an operator lists: loopback, unspecified, link-local, multicast.</summary>
    AlwaysDenied,
}

/// <summary>
/// ITEM 11, O2a — ADDRESS CLASSIFICATION.
///
/// Pure and total: it takes an <see cref="IPAddress"/> and answers what class it belongs to, with no DNS, no
/// configuration and no I/O. Every address a destination resolves to is classified here, and the STRICTEST answer
/// wins, so one forbidden answer in a multi-answer DNS reply cannot be stepped over.
///
/// IPv4-MAPPED IPv6 IS NORMALIZED FIRST. <c>::ffff:127.0.0.1</c> is loopback, and a policy that classified the
/// mapped form as an ordinary IPv6 address would wave it through.
/// </summary>
public static class OdooAddressRules
{
    /// <summary>The cloud metadata address. It is link-local, and so already denied; named here for the record.</summary>
    public static readonly IPAddress CloudMetadataV4 = IPAddress.Parse("169.254.169.254");

    /// <summary>Collapses an IPv4-mapped IPv6 address to its IPv4 form; every other address is returned as given.</summary>
    public static IPAddress Normalize(IPAddress address) =>
        address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address;

    public static OdooAddressClass Classify(IPAddress address)
    {
        var ip = Normalize(address);

        if (IPAddress.IsLoopback(ip)) return OdooAddressClass.AlwaysDenied;
        if (ip.Equals(IPAddress.Any) || ip.Equals(IPAddress.IPv6Any)) return OdooAddressClass.AlwaysDenied;

        if (ip.AddressFamily == AddressFamily.InterNetwork)
        {
            var b = ip.GetAddressBytes();

            // 169.254.0.0/16 link-local, which is also where every cloud metadata endpoint lives.
            if (b[0] == 169 && b[1] == 254) return OdooAddressClass.AlwaysDenied;
            // 224.0.0.0/4 multicast and 240.0.0.0/4 reserved, including 255.255.255.255 broadcast.
            if (b[0] >= 224) return OdooAddressClass.AlwaysDenied;
            // 0.0.0.0/8 "this network".
            if (b[0] == 0) return OdooAddressClass.AlwaysDenied;

            if (b[0] == 10) return OdooAddressClass.Private;
            if (b[0] == 172 && b[1] >= 16 && b[1] <= 31) return OdooAddressClass.Private;
            if (b[0] == 192 && b[1] == 168) return OdooAddressClass.Private;
            // 100.64.0.0/10 carrier-grade NAT: shared address space, not the public Internet.
            if (b[0] == 100 && b[1] >= 64 && b[1] <= 127) return OdooAddressClass.Private;
            // 192.0.0.0/24 IETF protocol assignments and 192.0.2.0/24 / 198.51.100.0/24 / 203.0.113.0/24
            // documentation ranges stay PUBLIC: they are not reachable infrastructure, and the documentation
            // ranges are what deterministic tests dial.

            return OdooAddressClass.Public;
        }

        if (ip.AddressFamily == AddressFamily.InterNetworkV6)
        {
            if (ip.IsIPv6LinkLocal || ip.IsIPv6Multicast) return OdooAddressClass.AlwaysDenied;
            // fc00::/7 unique-local, and site-local fec0::/10 (deprecated, still refused as private).
            if (ip.IsIPv6UniqueLocal || ip.IsIPv6SiteLocal) return OdooAddressClass.Private;
            return OdooAddressClass.Public;
        }

        // Anything that is neither IPv4 nor IPv6 is not an Odoo destination.
        return OdooAddressClass.AlwaysDenied;
    }
}
