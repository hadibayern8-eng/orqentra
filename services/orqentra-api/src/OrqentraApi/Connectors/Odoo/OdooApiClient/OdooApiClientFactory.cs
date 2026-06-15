namespace OrqentraApi.Connectors.Odoo;

/// <summary>
/// Creates the correct IOdooApiClient for a given base URL and requested API mode.
/// The URL is normalized before being passed to any client.
/// For "auto" mode, OdooConnectorService drives the detection sequence
/// (XML-RPC → JSON-2) rather than the factory creating a compound client.
/// </summary>
public sealed class OdooApiClientFactory(IHttpClientFactory httpClientFactory) : IOdooApiClientFactory
{
    public IOdooApiClient Create(string baseUrl, string apiMode)
    {
        var normalizedUrl = OdooUrlNormalizer.Normalize(baseUrl);

        return apiMode switch
        {
            OdooApiMode.XmlRpc       => new OdooXmlRpcClient(normalizedUrl, httpClientFactory),
            OdooApiMode.Json2        => new OdooJson2Client(normalizedUrl, httpClientFactory),
            OdooApiMode.LegacyJsonRpc => new OdooLegacyJsonRpcClient(normalizedUrl, httpClientFactory),
            // "auto" or unknown → default to XML-RPC (the factory does not run detection itself)
            _                        => new OdooXmlRpcClient(normalizedUrl, httpClientFactory),
        };
    }
}
