using System.Globalization;
using System.Text;
using System.Xml;
using System.Xml.Linq;

using OrqentraApi.Connectors.Odoo.Outbound;

namespace OrqentraApi.Connectors.Odoo;

/// <summary>
/// Odoo XML-RPC client. Compatible with Odoo 14 through 19+ on any hosting type.
/// Uses the standard XML-RPC protocol:
///   POST /xmlrpc/2/common → version(), authenticate()
///   POST /xmlrpc/2/object → execute_kw()
/// Authentication uses the Odoo API key (or password) directly — no session needed.
/// </summary>
public sealed class OdooXmlRpcClient(
    string baseUrl,
    IHttpClientFactory httpClientFactory,
    OdooHttpDeadlines deadlines,
    OdooResponseLimits limits) : IOdooApiClient
{
    public string ApiMode => OdooApiMode.XmlRpc;

    // ── Public API ────────────────────────────────────────────────────────────

    public async Task<OdooAuthResult> AuthenticateAsync(
        string db, string username, string apiKey, CancellationToken ct = default)
    {
        try
        {
            // version() is optional — retrieve Odoo server version for diagnostics
            string? version = null;
            try
            {
                var verXml  = BuildCall("version");
                var verResp = await PostXmlAsync($"{baseUrl}/xmlrpc/2/common", verXml, deadlines.Auth, limits.Auth, ct);
                version = ExtractVersion(verResp);
            }
            catch (Exception ex) when (ex is not OperationCanceledException) { /* non-fatal — proceed without version info */ }

            // authenticate(db, user, apiKey, {}) → int uid or boolean False
            var authXml  = BuildCall("authenticate",
                Str(db), Str(username), Str(apiKey), EmptyStruct());
            var authResp = await PostXmlAsync($"{baseUrl}/xmlrpc/2/common", authXml, deadlines.Auth, limits.Auth, ct);
            var uid      = ExtractUid(authResp);

            if (uid <= 0)
                return new OdooAuthResult(false, 0, version,
                    OdooFailureMessages.AuthenticationRejected);

            return new OdooAuthResult(true, uid, version, null);
        }
        // A FAULT RAISED WHILE AUTHENTICATING IS AN AUTHENTICATION VERDICT. Odoo raises one for an unknown
        // database as readily as it returns uid 0 for a wrong key, so both arrive at the same sentence rather
        // than at a generic refusal the operator cannot act on.
        catch (OdooXmlRpcFaultException)
        {
            return new OdooAuthResult(false, 0, null, OdooFailureMessages.AuthenticationRejected);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return new OdooAuthResult(false, 0, null, OdooFailure.FromException(ex).Message);
        }
    }

    public async Task<IReadOnlySet<string>> GetAvailableFieldsAsync(
        string db, int uid, string apiKey, string model, CancellationToken ct = default)
    {
        try
        {
            // fields_get with attributes=['string'] — minimal response, just field names
            var xml = BuildCall("execute_kw",
                Str(db), Int(uid), Str(apiKey),
                Str(model), Str("fields_get"),
                Arr(),
                Struct(("attributes", Arr(Str("string")))));

            var response = await PostXmlAsync($"{baseUrl}/xmlrpc/2/object", xml, deadlines.Metadata, limits.Metadata, ct);
            return ParseFieldNames(response);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Return empty to signal the caller to fall back to requesting all fields
            return new HashSet<string>(StringComparer.Ordinal);
        }
    }

    public async Task<OdooFetchResult> FetchSaleOrdersAsync(
        string db, int uid, string apiKey,
        IReadOnlyList<string> fields,
        int limit = 20, CancellationToken ct = default)
    {
        try
        {
            var xml = BuildCall("execute_kw",
                Str(db), Int(uid), Str(apiKey),
                Str("sale.order"), Str("search_read"),
                // args: [[]] — empty domain (fetch all)
                Arr(Arr()),
                // kwargs: fields, limit, order
                Struct(
                    ("fields", Arr(fields.Select(Str).ToArray())),
                    ("limit",  Int(limit)),
                    ("order",  Str("id desc"))));

            var response = await PostXmlAsync($"{baseUrl}/xmlrpc/2/object", xml, deadlines.DataPage, limits.DataPage, ct);
            var orders   = ParseSaleOrders(response);
            return new OdooFetchResult(true, orders, null);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return new OdooFetchResult(false, null, OdooFailure.FromException(ex).Message);
        }
    }

    public async Task<ModelDiscoveryInfo> DiscoverModelAsync(
        string db, int uid, string apiKey,
        string model, CancellationToken ct = default)
    {
        var emptyFields = new HashSet<string>(StringComparer.Ordinal);

        // Step 1: check existence and read field set via fields_get
        IReadOnlySet<string> fields;
        try
        {
            var xml = BuildCall("execute_kw",
                Str(db), Int(uid), Str(apiKey),
                Str(model), Str("fields_get"),
                Arr(),
                Struct(("attributes", Arr(Str("string")))));

            var resp = await PostXmlAsync($"{baseUrl}/xmlrpc/2/object", xml, deadlines.Metadata, limits.Metadata, ct);
            fields = ParseFieldNames(resp);

            if (fields.Count == 0)
                return new ModelDiscoveryInfo(model, false, false, emptyFields,
                    OdooFailureMessages.ModelNotAvailable);
        }
        // THE SAME TWO OUTCOMES AS BEFORE, DECIDED FROM THE CLASS RATHER THAN THE TEXT. A missing model is
        // reported unavailable; anything else at a model probe stays an access refusal, which is what this
        // branch has always concluded. Only the sentence changed.
        catch (OdooXmlRpcFaultException ex)
        {
            return ex.FaultClass == OdooXmlRpcFaultClass.ModelNotFound
                ? new ModelDiscoveryInfo(model, false, false, emptyFields,
                    OdooFailureMessages.ModelNotAvailable)
                : new ModelDiscoveryInfo(model, true, false, emptyFields,
                    OdooFailureMessages.ModelAccessDenied);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return new ModelDiscoveryInfo(model, false, false, emptyFields,
                OdooFailure.FromException(ex).Message);
        }

        // Step 2: verify read access via search_read with limit=0
        try
        {
            var xml = BuildCall("execute_kw",
                Str(db), Int(uid), Str(apiKey),
                Str(model), Str("search_read"),
                Arr(Arr()),
                Struct(
                    ("fields", Arr(Str("id"))),
                    ("limit",  Int(1))));
            await PostXmlAsync($"{baseUrl}/xmlrpc/2/object", xml, deadlines.Metadata, limits.Metadata, ct);
            return new ModelDiscoveryInfo(model, true, true, fields, null);
        }
        catch (OdooXmlRpcFaultException)
        {
            return new ModelDiscoveryInfo(model, true, false, fields,
                OdooFailureMessages.ModelAccessDenied);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // search_read failed but fields_get succeeded — treat as partial access
            return new ModelDiscoveryInfo(model, true, false, fields,
                OdooFailure.FromException(ex).Message);
        }
    }

    public async Task<OdooContextInfo> GetContextInfoAsync(
        string db, int uid, string apiKey, CancellationToken ct = default)
    {
        string? userTz   = null;
        string? userLang = null;
        string? company  = null;

        try
        {
            var xml = BuildCall("execute_kw",
                Str(db), Int(uid), Str(apiKey),
                Str("res.users"), Str("search_read"),
                Arr(Arr(Arr(Str("id"), Str("="), Int(uid)))),
                Struct(
                    ("fields", Arr(Str("tz"), Str("lang"))),
                    ("limit",  Int(1))));
            var resp = await PostXmlAsync($"{baseUrl}/xmlrpc/2/object", xml, deadlines.Metadata, limits.Metadata, ct);
            var rows = ParseRawStructList(resp);
            if (rows.Count > 0)
            {
                userTz   = GetStr(rows[0], "tz");
                userLang = GetStr(rows[0], "lang");
                if (string.IsNullOrEmpty(userTz))   userTz   = null;
                if (string.IsNullOrEmpty(userLang)) userLang = null;
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException) { /* non-fatal */ }

        try
        {
            var xml = BuildCall("execute_kw",
                Str(db), Int(uid), Str(apiKey),
                Str("res.company"), Str("search_read"),
                Arr(Arr()),
                Struct(
                    ("fields", Arr(Str("name"))),
                    ("limit",  Int(1))));
            var resp = await PostXmlAsync($"{baseUrl}/xmlrpc/2/object", xml, deadlines.Metadata, limits.Metadata, ct);
            var rows = ParseRawStructList(resp);
            if (rows.Count > 0)
            {
                company = GetStr(rows[0], "name");
                if (string.IsNullOrEmpty(company)) company = null;
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException) { /* non-fatal */ }

        return new OdooContextInfo(userTz, userLang, company);
    }

    // ── XML-RPC request builders ──────────────────────────────────────────────

    private static XDocument BuildCall(string method, params XElement[] paramValues)
        => new(
            new XDeclaration("1.0", "utf-8", null),
            new XElement("methodCall",
                new XElement("methodName", method),
                new XElement("params",
                    paramValues.Select(v => new XElement("param", v)))));

    // Value factories
    private static XElement Str(string v) => new("value", new XElement("string", v));
    private static XElement Int(int v)    => new("value", new XElement("int", v.ToString(CultureInfo.InvariantCulture)));

    private static XElement Arr(params XElement[] items)
        => new("value", new XElement("array",
            new XElement("data", items.Cast<object>().ToArray())));

    private static XElement Struct(params (string Name, XElement Value)[] members)
        => new("value", new XElement("struct",
            members.Select(m => new XElement("member",
                new XElement("name", m.Name), m.Value))));

    private static XElement EmptyStruct() => new("value", new XElement("struct"));

    // ── HTTP transport ────────────────────────────────────────────────────────

    /// <summary>
    /// THE ONE XML-RPC EXCHANGE (Item 11, O2a/O2b). It declares its destination for the outbound guard, runs
    /// under ONE deadline covering headers and body, and parses at most <paramref name="maxBytes"/> of response
    /// — from the pooled BYTES, through a reader that refuses a DTD, never from an unbounded string.
    /// </summary>
    private async Task<XDocument> PostXmlAsync(
        string url, XDocument body, TimeSpan deadline, int maxBytes, CancellationToken ct)
    {
        var client  = httpClientFactory.CreateClient(OdooOutboundClient.Name);
        var xmlText = body.ToString(SaveOptions.DisableFormatting);
        using var content = new StringContent(xmlText, Encoding.UTF8, "text/xml");
        using var request = new HttpRequestMessage(HttpMethod.Post, url) { Content = content };

        var outcome = await OdooTransport.SendAsync(
            client, request, baseUrl, deadline, maxBytes, OdooTransportMessages.SourceTimedOut, ct);

        if (!outcome.IsSuccess)
        {
            outcome.Body?.Dispose();
            throw new HttpRequestException(
                $"XML-RPC endpoint returned HTTP {(int)outcome.Status}");
        }

        if (outcome.BodyTooLarge) throw new OdooTransportException(OdooTransportMessages.SourceResponseTooLarge);

        // The lease owns the bytes; XDocument.Load copies what it keeps, so the lease is released here.
        using var bounded = outcome.Body!;
        var doc = LoadHardened(bounded);
        CheckForFault(doc);
        return doc;
    }

    /// <summary>
    /// XML-RPC parsed with DTDs PROHIBITED and no resolver. A source that answers with a doctype — an entity
    /// expansion or an external entity pointing at a file or an internal address — fails closed here rather
    /// than being handed to a parser that might fetch it.
    /// </summary>
    private static XDocument LoadHardened(OdooBoundedBody bounded)
    {
        var settings = new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver   = null,
            CloseInput    = true,
        };

        using var stream = bounded.OpenRead();
        using var reader = XmlReader.Create(stream, settings);
        try
        {
            return XDocument.Load(reader);
        }
        catch (XmlException)
        {
            // A REFUSED DOCTYPE AND A MALFORMED DOCUMENT REPORT IDENTICALLY, as one fixed string. The parser
            // names the offending construct, its line and its column, and none of that belongs in an
            // operator-facing error a tenant can provoke.
            throw new OdooTransportException(OdooTransportMessages.SourceResponseUnreadable);
        }
    }

    // ── Response parsing ──────────────────────────────────────────────────────

    private static void CheckForFault(XDocument doc)
    {
        var fault = doc.Root?.Element("fault");
        if (fault is null) return;

        var structEl = fault.Element("value")?.Element("struct");
        if (structEl is null) throw new OdooXmlRpcFaultException(OdooXmlRpcFaultClass.Unclassified);

        // THE ONLY PLACE THE VENDOR faultString IS READ, AND IT DOES NOT LEAVE THIS METHOD. It is classified
        // and dropped: the local goes out of scope at the throw, and the exception carries the CLASS only.
        // O2c chose non-collection over redaction here deliberately — redacting an arbitrary Python traceback
        // is a filter that must be right every time against content the source controls.
        string? faultString = null;
        foreach (var member in structEl.Elements("member"))
        {
            if (member.Element("name")?.Value == "faultString")
                faultString = GetStringValue(member.Element("value"));
        }
        throw new OdooXmlRpcFaultException(ClassifyFault(faultString));
    }

    /// <summary>
    /// Reads the fault text ONCE to decide what it meant, and returns only that decision.
    ///
    /// The order reproduces the pre-O2c discovery behaviour exactly: the missing-model markers are tested
    /// first, and everything else at a model probe was already treated as an access refusal. Nothing here is a
    /// new judgement about Odoo — it is the judgement that was already being made, moved to where the text
    /// arrives so the text does not have to travel to reach it.
    /// </summary>
    private static OdooXmlRpcFaultClass ClassifyFault(string? faultString)
    {
        if (string.IsNullOrEmpty(faultString)) return OdooXmlRpcFaultClass.Unclassified;

        if (faultString.Contains("KeyError", StringComparison.OrdinalIgnoreCase) ||
            faultString.Contains("model not found", StringComparison.OrdinalIgnoreCase) ||
            faultString.Contains("Object", StringComparison.OrdinalIgnoreCase))
            return OdooXmlRpcFaultClass.ModelNotFound;

        if (faultString.Contains("AccessError", StringComparison.OrdinalIgnoreCase) ||
            faultString.Contains("AccessDenied", StringComparison.OrdinalIgnoreCase) ||
            faultString.Contains("access denied", StringComparison.OrdinalIgnoreCase) ||
            faultString.Contains("not allowed", StringComparison.OrdinalIgnoreCase))
            return OdooXmlRpcFaultClass.AccessDenied;

        return OdooXmlRpcFaultClass.Unclassified;
    }

    private static int ExtractUid(XDocument doc)
    {
        var valueEl = doc.Root
            ?.Element("params")
            ?.Element("param")
            ?.Element("value");
        if (valueEl is null) return 0;

        // Success: <int>N</int> or <i4>N</i4>
        var intEl = valueEl.Element("int") ?? valueEl.Element("i4");
        if (intEl is not null && int.TryParse(intEl.Value, out var uid))
            return uid;

        // Failure: <boolean>0</boolean> (Python False)
        return 0;
    }

    private static string? ExtractVersion(XDocument doc)
    {
        var structEl = doc.Root
            ?.Element("params")
            ?.Element("param")
            ?.Element("value")
            ?.Element("struct");
        if (structEl is null) return null;

        foreach (var member in structEl.Elements("member"))
        {
            if (member.Element("name")?.Value == "server_version")
                return GetStringValue(member.Element("value"));
        }
        return null;
    }

    private static IReadOnlySet<string> ParseFieldNames(XDocument doc)
    {
        var structEl = doc.Root
            ?.Element("params")
            ?.Element("param")
            ?.Element("value")
            ?.Element("struct");
        if (structEl is null) return new HashSet<string>(StringComparer.Ordinal);

        return new HashSet<string>(
            structEl.Elements("member")
                .Select(m => m.Element("name")?.Value)
                .Where(n => n is not null)
                .Select(n => n!),
            StringComparer.Ordinal);
    }

    private static IReadOnlyList<Dictionary<string, XElement>> ParseRawStructList(XDocument doc)
    {
        var dataEl = doc.Root
            ?.Element("params")
            ?.Element("param")
            ?.Element("value")
            ?.Element("array")
            ?.Element("data");
        if (dataEl is null) return [];

        var result = new List<Dictionary<string, XElement>>();
        foreach (var valueEl in dataEl.Elements("value"))
        {
            var structEl = valueEl.Element("struct");
            if (structEl is not null)
                result.Add(ParseStruct(structEl));
        }
        return result;
    }

    private static IReadOnlyList<OdooSaleOrder> ParseSaleOrders(XDocument doc)
    {
        var dataEl = doc.Root
            ?.Element("params")
            ?.Element("param")
            ?.Element("value")
            ?.Element("array")
            ?.Element("data");
        if (dataEl is null) return [];

        var orders = new List<OdooSaleOrder>();
        foreach (var valueEl in dataEl.Elements("value"))
        {
            var structEl = valueEl.Element("struct");
            if (structEl is null) continue;
            try
            {
                orders.Add(StructToOrder(ParseStruct(structEl)));
            }
            catch { /* skip malformed records — counted as failedMapping upstream */ }
        }
        return orders;
    }

    private static OdooSaleOrder StructToOrder(Dictionary<string, XElement> d)
    {
        var (partnerId, partnerName) = GetMany2one(d, "partner_id");
        var (_, currency)            = GetMany2one(d, "currency_id");
        var (_, warehouse)           = GetMany2one(d, "warehouse_id");
        var (_, teamName)            = GetMany2one(d, "team_id");
        var (_, salesperson)         = GetMany2one(d, "user_id");

        return new OdooSaleOrder(
            Id:          GetInt(d, "id"),
            Name:        GetStr(d, "name"),
            State:       GetStr(d, "state"),
            DateOrder:   GetStr(d, "date_order"),
            WriteDate:   GetStr(d, "write_date"),
            PartnerId:   partnerId,
            PartnerName: partnerName,
            AmountTotal: GetDouble(d, "amount_total"),
            Currency:    currency,
            Warehouse:   warehouse,
            TeamName:    teamName,
            Salesperson: salesperson,
            LineCount:   GetArrayLength(d, "order_line"));
    }

    private static Dictionary<string, XElement> ParseStruct(XElement structEl)
    {
        var dict = new Dictionary<string, XElement>(StringComparer.Ordinal);
        foreach (var member in structEl.Elements("member"))
        {
            var name  = member.Element("name")?.Value;
            var value = member.Element("value");
            if (name is not null && value is not null)
                dict[name] = value;
        }
        return dict;
    }

    // ── Field extraction helpers ──────────────────────────────────────────────

    private static int GetInt(Dictionary<string, XElement> d, string key)
    {
        if (!d.TryGetValue(key, out var v)) return 0;
        var el = v.Element("int") ?? v.Element("i4");
        return el is not null && int.TryParse(el.Value, out var i) ? i : 0;
    }

    private static string GetStr(Dictionary<string, XElement> d, string key)
    {
        if (!d.TryGetValue(key, out var v)) return "";
        return GetStringValue(v) ?? "";
    }

    private static double GetDouble(Dictionary<string, XElement> d, string key)
    {
        if (!d.TryGetValue(key, out var v)) return 0.0;
        var dblEl = v.Element("double");
        if (dblEl is not null &&
            double.TryParse(dblEl.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var dbl))
            return dbl;
        var intEl = v.Element("int") ?? v.Element("i4");
        if (intEl is not null && double.TryParse(intEl.Value, out var di)) return di;
        return 0.0;
    }

    private static int GetArrayLength(Dictionary<string, XElement> d, string key)
    {
        if (!d.TryGetValue(key, out var v)) return 0;
        return v.Element("array")?.Element("data")?.Elements("value").Count() ?? 0;
    }

    /// <summary>
    /// Many2one fields in Odoo XML-RPC are either:
    ///   - [id, "Display Name"] as a 2-element array, or
    ///   - boolean false (Python False) when unset.
    /// </summary>
    private static (int Id, string Name) GetMany2one(Dictionary<string, XElement> d, string key)
    {
        if (!d.TryGetValue(key, out var v)) return (0, "");

        // False = <boolean>0</boolean>
        if (v.Element("boolean")?.Value == "0") return (0, "");

        var dataEl = v.Element("array")?.Element("data");
        if (dataEl is null) return (0, "");

        var items = dataEl.Elements("value").ToArray();
        var id    = 0;
        var name  = "";

        if (items.Length > 0)
        {
            var idEl = items[0].Element("int") ?? items[0].Element("i4");
            if (idEl is not null) int.TryParse(idEl.Value, out id);
        }
        if (items.Length > 1)
            name = GetStringValue(items[1]) ?? "";

        return (id, name);
    }

    private static string? GetStringValue(XElement? valueEl)
    {
        if (valueEl is null) return null;
        var strEl = valueEl.Element("string");
        if (strEl is not null) return strEl.Value;
        // A <value> with no child element is implicitly a string in XML-RPC
        if (!valueEl.HasElements) return valueEl.Value;
        return null;
    }

    // ── FetchRecordsAsync ─────────────────────────────────────────────────────

    public async Task<OdooFetchRecordsResult> FetchRecordsAsync(
        string db, int uid, string apiKey,
        string model,
        IReadOnlyList<object[]>? domain,
        IReadOnlyList<string> fields,
        int limit,
        string order,
        CancellationToken ct = default)
    {
        if (!OdooSourceOrder.IsSupported(order))
            return new OdooFetchRecordsResult(false, [], "Unsupported search order.");

        try
        {
            // Build domain XML: wrap each [field, op, value] tuple as a nested array
            XElement domainXml;
            if (domain is null || domain.Count == 0)
            {
                domainXml = Arr(Arr()); // [[]] — empty domain
            }
            else
            {
                var filters = domain.Select(f => Arr(
                    BuildDomainValue(f[0]),
                    BuildDomainValue(f[1]),
                    BuildDomainValue(f[2]))).ToArray();
                domainXml = Arr(Arr(filters));
            }

            var xml = BuildCall("execute_kw",
                Str(db), Int(uid), Str(apiKey),
                Str(model), Str("search_read"),
                domainXml,
                Struct(
                    ("fields", Arr(fields.Select(Str).ToArray())),
                    ("limit",  Int(limit)),
                    ("order",  Str(order))));

            var response = await PostXmlAsync($"{baseUrl}/xmlrpc/2/object", xml, deadlines.DataPage, limits.DataPage, ct);
            var records  = ParseRawStructListAsDict(response);
            return new OdooFetchRecordsResult(true, records, null);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return new OdooFetchRecordsResult(false, [], OdooFailure.FromException(ex).Message);
        }
    }

    private static XElement BuildDomainValue(object v) => v switch
    {
        int i    => Int(i),
        bool b   => new XElement("value", new XElement("boolean", b ? "1" : "0")),
        string s => Str(s),
        _        => Str(v?.ToString() ?? ""),
    };

    private static IReadOnlyList<IReadOnlyDictionary<string, object?>> ParseRawStructListAsDict(
        XDocument doc)
    {
        var dataEl = doc.Root
            ?.Element("params")
            ?.Element("param")
            ?.Element("value")
            ?.Element("array")
            ?.Element("data");
        if (dataEl is null) return [];

        var result = new List<IReadOnlyDictionary<string, object?>>();
        foreach (var valueEl in dataEl.Elements("value"))
        {
            var structEl = valueEl.Element("struct");
            if (structEl is null) continue;
            result.Add(XmlStructToDict(structEl));
        }
        return result;
    }

    private static IReadOnlyDictionary<string, object?> XmlStructToDict(XElement structEl)
    {
        var dict = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var member in structEl.Elements("member"))
        {
            var name  = member.Element("name")?.Value;
            var value = member.Element("value");
            if (name is null || value is null) continue;
            dict[name] = XmlValueToObject(value);
        }
        return dict;
    }

    private static object? XmlValueToObject(XElement valueEl)
    {
        var intEl  = valueEl.Element("int") ?? valueEl.Element("i4");
        if (intEl is not null && int.TryParse(intEl.Value, out var i)) return i;

        var dblEl = valueEl.Element("double");
        if (dblEl is not null && double.TryParse(dblEl.Value,
            System.Globalization.NumberStyles.Float,
            System.Globalization.CultureInfo.InvariantCulture, out var d)) return d;

        var boolEl = valueEl.Element("boolean");
        if (boolEl is not null) return boolEl.Value == "1";

        var strEl = valueEl.Element("string");
        if (strEl is not null) return strEl.Value;

        // Many2one: array of 2 elements [id, name]
        var arrDataEl = valueEl.Element("array")?.Element("data");
        if (arrDataEl is not null)
        {
            var items = arrDataEl.Elements("value").ToArray();
            if (items.Length == 2)
            {
                var idEl2 = items[0].Element("int") ?? items[0].Element("i4");
                if (idEl2 is not null && int.TryParse(idEl2.Value, out var m2oId))
                {
                    var m2oName = GetStringValue(items[1]) ?? "";
                    return new object[] { m2oId, m2oName };
                }
            }
            // Generic array of ints (e.g. order_line ids)
            if (items.Length > 0)
            {
                var ids = new List<object?>();
                foreach (var item in items)
                    ids.Add(XmlValueToObject(item));
                return ids.ToArray();
            }
            return Array.Empty<object?>();
        }

        if (!valueEl.HasElements) return valueEl.Value; // implicit string
        return null;
    }
}

/// <summary>
/// ITEM 11, O2c — WHAT AN ODOO XML-RPC FAULT MEANT, WITHOUT WHAT IT SAID.
///
/// Odoo's <c>faultString</c> is the single richest leak in this connector: for a server-side error it is the
/// full Python traceback, which carries file paths, module versions, the database name, and — for a validation
/// error — the record values that failed. It arrives as attacker-influenceable content and is bounded only by
/// O2b's 4 MiB metadata ceiling.
///
/// So it is classified into this closed set at the parser, in the same expression that reads it, and is never
/// assigned to a field, a local that outlives the call, an exception message, a log property or a result.
///
/// INTERNAL: it is O2c classification, and no assembly outside `OrqentraApi` consumes it.
/// </summary>
internal enum OdooXmlRpcFaultClass
{
    /// <summary>The fault named a missing model or attribute.</summary>
    ModelNotFound,

    /// <summary>The fault named an access or permission refusal.</summary>
    AccessDenied,

    /// <summary>A fault this connector does not classify further. It never guesses a more specific meaning.</summary>
    Unclassified,
}

/// <summary>
/// Thrown when the Odoo XML-RPC server returns a fault response.
///
/// IT CANNOT CARRY THE VENDOR TEXT. It takes a <see cref="OdooXmlRpcFaultClass"/>, not a string, and derives
/// its own message from the fixed catalog — so there is no constructor a future call site could hand a
/// <c>faultString</c> to, and <c>ex.Message</c> is safe to surface wherever it lands.
/// </summary>
/// The TYPE stays public because it was public before O2c and callers may catch it; narrowing it would be a
/// compatibility change beyond this slice's remit. Its CONSTRUCTOR and its classification property are
/// internal, so O2c adds no public surface and the closed fault class is not exposed through a public member.
/// Nothing outside `OrqentraApi` constructs or inspects one.
public sealed class OdooXmlRpcFaultException : Exception
{
    internal OdooXmlRpcFaultException(OdooXmlRpcFaultClass faultClass)
        : base(OdooFailureMessages.For(OdooFailure.KindOf(faultClass)))
        => FaultClass = faultClass;

    internal OdooXmlRpcFaultClass FaultClass { get; }
}
