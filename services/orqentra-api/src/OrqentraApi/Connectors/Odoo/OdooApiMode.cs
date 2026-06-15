namespace OrqentraApi.Connectors.Odoo;

/// <summary>Supported Odoo API communication modes.</summary>
public static class OdooApiMode
{
    /// <summary>Try XML-RPC first, then JSON-2. Saves detected mode for subsequent requests.</summary>
    public const string Auto = "auto";

    /// <summary>XML-RPC at /xmlrpc/2/common + /xmlrpc/2/object. Works on all Odoo versions (14–19+).</summary>
    public const string XmlRpc = "xmlrpc";

    /// <summary>Odoo 17+ REST API at /api/... with Bearer token authentication.</summary>
    public const string Json2 = "json2";

    /// <summary>Legacy JSON-RPC at /web/dataset/call_kw. For older Odoo instances with session-compatible proxies.</summary>
    public const string LegacyJsonRpc = "legacy_jsonrpc";
}
