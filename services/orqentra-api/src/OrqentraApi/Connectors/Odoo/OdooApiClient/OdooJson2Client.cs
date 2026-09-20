using System.Net.Http.Headers;
using System.Text.Json;

using OrqentraApi.Connectors.Odoo.Outbound;

namespace OrqentraApi.Connectors.Odoo;

/// <summary>
/// Odoo JSON-2 / REST client for Odoo 17+ instances.
/// Uses the REST API at /api/... with Bearer token authentication.
/// Falls back gracefully on older Odoo versions that don't support this endpoint.
/// </summary>
public sealed class OdooJson2Client(
    string baseUrl,
    IHttpClientFactory httpClientFactory,
    OdooHttpDeadlines deadlines,
    OdooResponseLimits limits) : IOdooApiClient
{
    private static readonly JsonSerializerOptions JsonOpts = new(JsonSerializerDefaults.Web);

    public string ApiMode => OdooApiMode.Json2;

    public async Task<OdooAuthResult> AuthenticateAsync(
        string db, string username, string apiKey, CancellationToken ct = default)
    {
        try
        {
            var client = httpClientFactory.CreateClient(OdooOutboundClient.Name);
            using var req = new HttpRequestMessage(HttpMethod.Get, $"{baseUrl}/api/res.users/me");
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);

            using var resp = await ExchangeAsync(client, req, deadlines.Auth, limits.Auth, ct);
            // THE STATUS DECIDES, AND THEN THE STATUS STOPS. It classifies the answer and does not travel
            // into the sentence: a number in an operator's face is not an action, and O2c keeps the status as
            // a structured log property instead.
            if (!resp.IsSuccessStatusCode)
                return new OdooAuthResult(false, 0, null,
                    OdooFailureMessages.AuthenticationRejected);
            if (resp.BodyTooLarge)
                return new OdooAuthResult(false, 0, null, OdooTransportMessages.SourceResponseTooLarge);

            using var doc = JsonDocument.Parse(resp.Bytes);
            var uid = doc.RootElement.TryGetProperty("id", out var idEl) ? idEl.GetInt32() : 0;
            return new OdooAuthResult(true, uid, null, null);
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
            // Odoo 17+ REST: GET /api/<model>/fields returns a JSON object keyed by field name
            var client = httpClientFactory.CreateClient(OdooOutboundClient.Name);
            using var req = new HttpRequestMessage(HttpMethod.Get,
                $"{baseUrl}/api/{Uri.EscapeDataString(model)}/fields?attributes=string");
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);

            using var resp = await ExchangeAsync(client, req, deadlines.Metadata, limits.Metadata, ct);
            if (!resp.IsSuccessStatusCode || resp.BodyTooLarge)
                return new HashSet<string>(StringComparer.Ordinal);

            using var doc = JsonDocument.Parse(resp.Bytes);

            if (doc.RootElement.ValueKind != JsonValueKind.Object)
                return new HashSet<string>(StringComparer.Ordinal);

            return new HashSet<string>(
                doc.RootElement.EnumerateObject().Select(p => p.Name),
                StringComparer.Ordinal);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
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
            var fieldsCsv = string.Join(",", fields);
            var url = $"{baseUrl}/api/sale.order?fields={Uri.EscapeDataString(fieldsCsv)}" +
                      $"&limit={limit}&order=id+desc";

            var client = httpClientFactory.CreateClient(OdooOutboundClient.Name);
            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);

            using var resp = await ExchangeAsync(client, req, deadlines.DataPage, limits.DataPage, ct);
            if (!resp.IsSuccessStatusCode)
                return new OdooFetchResult(false, null, OdooFailureMessages.SourceRequestRefused);
            if (resp.BodyTooLarge)
                return new OdooFetchResult(false, null, OdooTransportMessages.SourceResponseTooLarge);

            var orders = ParseOrders(resp.Bytes);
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

        // Step 1: check fields via /api/{model}/fields
        IReadOnlySet<string> fields;
        try
        {
            var client = httpClientFactory.CreateClient(OdooOutboundClient.Name);
            using var req = new HttpRequestMessage(HttpMethod.Get,
                $"{baseUrl}/api/{Uri.EscapeDataString(model)}/fields?attributes=string");
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);

            using var resp = await ExchangeAsync(client, req, deadlines.Metadata, limits.Metadata, ct);
            // The available/accessible booleans are the TRUTH this probe reports, and they are unchanged.
            // Only the accompanying sentence lost its status number.
            if (resp.StatusCode == System.Net.HttpStatusCode.NotFound)
                return new ModelDiscoveryInfo(model, false, false, emptyFields,
                    OdooFailureMessages.ModelNotAvailable);
            if (resp.StatusCode == System.Net.HttpStatusCode.Forbidden ||
                resp.StatusCode == System.Net.HttpStatusCode.Unauthorized)
                return new ModelDiscoveryInfo(model, true, false, emptyFields,
                    OdooFailureMessages.ModelAccessDenied);
            if (!resp.IsSuccessStatusCode)
                return new ModelDiscoveryInfo(model, false, false, emptyFields,
                    OdooFailureMessages.SourceRequestRefused);

            if (resp.BodyTooLarge)
                return new ModelDiscoveryInfo(model, false, false, emptyFields,
                    OdooTransportMessages.SourceResponseTooLarge);

            fields = await GetAvailableFieldsAsync(db, uid, apiKey, model, ct);

            if (fields.Count == 0)
                return new ModelDiscoveryInfo(model, false, false, emptyFields,
                    OdooFailureMessages.ModelNotAvailable);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return new ModelDiscoveryInfo(model, false, false, emptyFields,
                OdooFailure.FromException(ex).Message);
        }

        // Step 2: verify read access via a 1-record fetch
        try
        {
            var client = httpClientFactory.CreateClient(OdooOutboundClient.Name);
            using var req = new HttpRequestMessage(HttpMethod.Get,
                $"{baseUrl}/api/{Uri.EscapeDataString(model)}?fields=id&limit=1");
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);

            using var resp = await ExchangeAsync(client, req, deadlines.Metadata, limits.Metadata, ct);
            if (resp.StatusCode == System.Net.HttpStatusCode.Forbidden ||
                resp.StatusCode == System.Net.HttpStatusCode.Unauthorized)
                return new ModelDiscoveryInfo(model, true, false, fields,
                    OdooFailureMessages.ModelAccessDenied);

            return new ModelDiscoveryInfo(model, true, true, fields, null);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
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
            var client = httpClientFactory.CreateClient(OdooOutboundClient.Name);
            using var req = new HttpRequestMessage(HttpMethod.Get,
                $"{baseUrl}/api/res.users/{uid}?fields=tz,lang");
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);

            using var resp = await ExchangeAsync(client, req, deadlines.Metadata, limits.Metadata, ct);
            if (resp.IsSuccessStatusCode && !resp.BodyTooLarge)
            {
                using var doc = JsonDocument.Parse(resp.Bytes);
                if (doc.RootElement.TryGetProperty("tz", out var tzEl) &&
                    tzEl.ValueKind == JsonValueKind.String)
                    userTz = tzEl.GetString();
                if (doc.RootElement.TryGetProperty("lang", out var langEl) &&
                    langEl.ValueKind == JsonValueKind.String)
                    userLang = langEl.GetString();
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException) { /* non-fatal */ }

        try
        {
            var client = httpClientFactory.CreateClient(OdooOutboundClient.Name);
            using var req = new HttpRequestMessage(HttpMethod.Get,
                $"{baseUrl}/api/res.company?fields=name&limit=1");
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);

            using var resp = await ExchangeAsync(client, req, deadlines.Metadata, limits.Metadata, ct);
            if (resp.IsSuccessStatusCode && !resp.BodyTooLarge)
            {
                using var doc = JsonDocument.Parse(resp.Bytes);
                if (doc.RootElement.ValueKind == JsonValueKind.Array)
                {
                    foreach (var el in doc.RootElement.EnumerateArray())
                    {
                        if (el.TryGetProperty("name", out var nameEl))
                        {
                            company = nameEl.GetString();
                            break;
                        }
                    }
                }
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException) { /* non-fatal */ }

        return new OdooContextInfo(
            string.IsNullOrEmpty(userTz)   ? null : userTz,
            string.IsNullOrEmpty(userLang) ? null : userLang,
            string.IsNullOrEmpty(company)  ? null : company);
    }

    // ── JSON response parsing ─────────────────────────────────────────────────

    private static IReadOnlyList<OdooSaleOrder> ParseOrders(ReadOnlyMemory<byte> body)
    {
        using var doc = JsonDocument.Parse(body);
        var root = doc.RootElement;

        if (root.ValueKind != JsonValueKind.Array) return [];

        var orders = new List<OdooSaleOrder>();
        foreach (var el in root.EnumerateArray())
        {
            try { orders.Add(ElementToOrder(el)); }
            catch { /* skip malformed records */ }
        }
        return orders;
    }

    private static OdooSaleOrder ElementToOrder(JsonElement el)
    {
        var id        = el.TryGetProperty("id", out var idEl) ? idEl.GetInt32() : 0;
        var name      = el.TryGetProperty("name", out var nameEl) ? nameEl.GetString() ?? "" : "";
        var state     = el.TryGetProperty("state", out var stEl) ? stEl.GetString() ?? "" : "";
        var dateOrder = el.TryGetProperty("date_order", out var doEl) ? doEl.GetString() ?? "" : "";
        var writeDate = el.TryGetProperty("write_date", out var wdEl) ? wdEl.GetString() ?? "" : "";
        var amtTotal  = el.TryGetProperty("amount_total", out var amEl) ? amEl.GetDouble() : 0.0;

        var (partnerId, partnerName) = ParseMany2one(el, "partner_id");
        var (_, currency)            = ParseMany2one(el, "currency_id");
        var (_, warehouse)           = ParseMany2one(el, "warehouse_id");
        var (_, teamName)            = ParseMany2one(el, "team_id");
        var (_, salesperson)         = ParseMany2one(el, "user_id");

        var lineCount = el.TryGetProperty("order_line", out var linesEl) &&
                        linesEl.ValueKind == JsonValueKind.Array
            ? linesEl.GetArrayLength() : 0;

        return new OdooSaleOrder(
            Id: id, Name: name, State: state,
            DateOrder: dateOrder, WriteDate: writeDate,
            PartnerId: partnerId, PartnerName: partnerName,
            AmountTotal: amtTotal, Currency: currency,
            Warehouse: warehouse, TeamName: teamName,
            Salesperson: salesperson, LineCount: lineCount);
    }

    /// <summary>
    /// Many2one fields can be:
    ///   - Odoo 16 and earlier: [id, "Name"] array
    ///   - Odoo 17+ REST: {"id": N, "display_name": "Name"} object
    ///   - Unset (Python False): boolean false
    /// </summary>
    private static (int Id, string Name) ParseMany2one(JsonElement parent, string field)
    {
        if (!parent.TryGetProperty(field, out var el)) return (0, "");

        if (el.ValueKind is JsonValueKind.False or JsonValueKind.Null or JsonValueKind.Undefined)
            return (0, "");

        if (el.ValueKind == JsonValueKind.Array)
        {
            var arr  = el.EnumerateArray().ToArray();
            var id   = arr.Length > 0 ? arr[0].GetInt32() : 0;
            var name = arr.Length > 1 ? arr[1].GetString() ?? "" : "";
            return (id, name);
        }

        if (el.ValueKind == JsonValueKind.Object)
        {
            var id   = el.TryGetProperty("id", out var idEl) ? idEl.GetInt32() : 0;
            var name = el.TryGetProperty("display_name", out var dnEl) ? dnEl.GetString() ?? ""
                     : el.TryGetProperty("name", out var nEl) ? nEl.GetString() ?? "" : "";
            return (id, name);
        }

        return (0, "");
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
        // FAIL CLOSED (Item 11, O1b). This REST call's paging semantics are unverified, so it keeps its one
        // historical order and refuses any other rather than returning rows in an order the caller did not get.
        if (order != OdooSourceOrder.IdDesc)
            return new OdooFetchRecordsResult(false, [], OdooPagedExtraction.UnverifiedModeReason);

        try
        {
            var fieldsCsv = string.Join(",", fields);
            var url = $"{baseUrl}/api/{Uri.EscapeDataString(model)}" +
                      $"?fields={Uri.EscapeDataString(fieldsCsv)}" +
                      $"&limit={limit}&order=id+desc";

            if (domain is not null && domain.Count > 0)
            {
                // Encode domain as JSON array of filter tuples
                var domainJson = System.Text.Json.JsonSerializer.Serialize(
                    domain.Select(f => new object[] { f[0], f[1], f[2] }).ToArray());
                url += $"&domain={Uri.EscapeDataString(domainJson)}";
            }

            var client = httpClientFactory.CreateClient(OdooOutboundClient.Name);
            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            req.Headers.Authorization =
                new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", apiKey);

            using var resp = await ExchangeAsync(client, req, deadlines.DataPage, limits.DataPage, ct);
            if (!resp.IsSuccessStatusCode)
                return new OdooFetchRecordsResult(false, [], OdooFailureMessages.SourceRequestRefused);
            if (resp.BodyTooLarge)
                return new OdooFetchRecordsResult(false, [], OdooTransportMessages.SourceResponseTooLarge);

            var records = ParseGenericRecords(resp.Bytes);
            return new OdooFetchRecordsResult(true, records, null);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return new OdooFetchRecordsResult(false, [], OdooFailure.FromException(ex).Message);
        }
    }

    private static IReadOnlyList<IReadOnlyDictionary<string, object?>> ParseGenericRecords(
        ReadOnlyMemory<byte> body)
    {
        using var doc = JsonDocument.Parse(body);
        var root = doc.RootElement;
        // Odoo 17+ REST returns an array directly
        if (root.ValueKind == JsonValueKind.Array)
            return root.EnumerateArray().Select(JsonElementToDict).ToList();
        // Wrapped in {records: [...]} or {length: N, records: [...]}
        if (root.ValueKind == JsonValueKind.Object &&
            root.TryGetProperty("records", out var recordsEl) &&
            recordsEl.ValueKind == JsonValueKind.Array)
            return recordsEl.EnumerateArray().Select(JsonElementToDict).ToList();
        return [];
    }

    internal static IReadOnlyDictionary<string, object?> JsonElementToDict(JsonElement el)
    {
        var dict = new Dictionary<string, object?>(StringComparer.Ordinal);
        if (el.ValueKind != JsonValueKind.Object) return dict;
        foreach (var prop in el.EnumerateObject())
            dict[prop.Name] = JsonValueToObject(prop.Value);
        return dict;
    }

    private static object? JsonValueToObject(JsonElement el) => el.ValueKind switch
    {
        JsonValueKind.Number when el.TryGetInt32(out var i) => i,
        JsonValueKind.Number => el.GetDouble(),
        JsonValueKind.String => el.GetString(),
        JsonValueKind.True   => true,
        JsonValueKind.False  => false,
        JsonValueKind.Null   => null,
        JsonValueKind.Array  => JsonArrayToObject(el),
        JsonValueKind.Object => el.EnumerateObject().ToDictionary(p => p.Name, p => JsonValueToObject(p.Value)),
        _                    => null,
    };

    private static object? JsonArrayToObject(JsonElement el)
    {
        var arr = el.EnumerateArray().ToArray();
        // Many2one: [id, "name"] or [{id:N, display_name:...}]
        if (arr.Length == 2 &&
            (arr[0].ValueKind == JsonValueKind.Number) &&
            (arr[1].ValueKind == JsonValueKind.String))
            return new object[] { arr[0].GetInt32(), arr[1].GetString() ?? "" };
        // Generic array
        return arr.Select(JsonValueToObject).ToArray();
    }

    /// <summary>
    /// EVERY request declares its destination (Item 11, O2a) and runs under ONE deadline covering headers and
    /// body, with the body read under a hard cap (Item 11, O2b). The lease is disposed by the caller's
    /// <c>using</c>, after it has finished with any <see cref="JsonDocument"/> parsed over those bytes.
    /// </summary>
    private async Task<Exchange> ExchangeAsync(
        HttpClient client, HttpRequestMessage request, TimeSpan deadline, int maxBytes, CancellationToken ct)
    {
        var outcome = await OdooTransport.SendAsync(
            client, request, baseUrl, deadline, maxBytes, OdooTransportMessages.SourceTimedOut, ct);
        return new Exchange(outcome.Status, outcome.Body, outcome.BodyTooLarge);
    }

    /// <summary>One bounded exchange. Disposing it returns the pooled body bytes, cleared.</summary>
    private readonly record struct Exchange(
        System.Net.HttpStatusCode StatusCode, OdooBoundedBody? Body, bool BodyTooLarge) : IDisposable
    {
        public bool IsSuccessStatusCode => (int)StatusCode is >= 200 and <= 299;

        /// <summary>The body bytes. Valid until this exchange is disposed — parse, project, then dispose.</summary>
        public ReadOnlyMemory<byte> Bytes => Body?.Memory ?? ReadOnlyMemory<byte>.Empty;

        public void Dispose() => Body?.Dispose();
    }

}
