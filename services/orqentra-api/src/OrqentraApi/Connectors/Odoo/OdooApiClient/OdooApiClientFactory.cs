using OrqentraApi.Connectors.Odoo.Outbound;

namespace OrqentraApi.Connectors.Odoo;

/// <summary>
/// Creates the correct IOdooApiClient for a given base URL and requested API mode.
/// The URL is normalized before being passed to any client.
/// For "auto" mode, OdooConnectorService drives the detection sequence
/// (XML-RPC → JSON-2) rather than the factory creating a compound client.
///
/// IT ALSO HANDS EVERY CLIENT ITS TRANSPORT BOUNDS (Item 11, O2b). The deadlines and response caps are
/// injected here rather than read inside a client, so production gets the immutable defaults, a test gets
/// millisecond and byte-sized values through the same path, and no client can quietly invent its own.
/// </summary>
public sealed class OdooApiClientFactory(
    IHttpClientFactory httpClientFactory,
    OdooHttpDeadlines deadlines,
    OdooResponseLimits limits) : IOdooApiClientFactory
{
    public IOdooApiClient Create(string baseUrl, string apiMode)
    {
        var normalizedUrl = OdooUrlNormalizer.Normalize(baseUrl);

        return apiMode switch
        {
            OdooApiMode.XmlRpc       => new OdooXmlRpcClient(normalizedUrl, httpClientFactory, deadlines, limits),
            OdooApiMode.Json2        => new OdooJson2Client(normalizedUrl, httpClientFactory, deadlines, limits),
            OdooApiMode.LegacyJsonRpc => new OdooLegacyJsonRpcClient(normalizedUrl, httpClientFactory, deadlines, limits),
            // "auto" or unknown → default to XML-RPC (the factory does not run detection itself)
            _                        => new OdooXmlRpcClient(normalizedUrl, httpClientFactory, deadlines, limits),
        };
    }
}
