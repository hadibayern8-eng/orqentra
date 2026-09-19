using System.Text;
using System.Text.Json;

using OrqentraApi.Connectors.Odoo.Outbound;

namespace OrqentraApi.Connectors.Odoo;

/// <summary>
/// Odoo legacy JSON-RPC client using /web/dataset/call_kw.
/// This endpoint requires session-based authentication in standard Odoo.
/// Use only when a custom reverse proxy or middleware translates Bearer tokens
/// into Odoo session cookies.
/// Prefer OdooXmlRpcClient for standard deployments.
/// </summary>
public sealed class OdooLegacyJsonRpcClient(
    string baseUrl,
    IHttpClientFactory httpClientFactory,
    OdooHttpDeadlines deadlines,
    OdooResponseLimits limits) : IOdooApiClient
{
    private static readonly JsonSerializerOptions JsonOpts = new(JsonSerializerDefaults.Web);

    public string ApiMode => OdooApiMode.LegacyJsonRpc;

    public async Task<OdooAuthResult> AuthenticateAsync(
        string db, string username, string apiKey, CancellationToken ct = default)
    {
        try
        {
            var client = httpClientFactory.CreateClient(OdooOutboundClient.Name);
            using var req = new HttpRequestMessage(HttpMethod.Get, $"{baseUrl}/api/res.users/me");
            req.Headers.Add("Authorization", $"Bearer {apiKey}");

            using var resp = await ExchangeAsync(client, req, deadlines.Auth, limits.Auth, ct);
            if (resp.IsSuccessStatusCode)
                return new OdooAuthResult(true, 0, null, null);

            return new OdooAuthResult(false, 0, null,
                $"Legacy JSON-RPC auth check failed: HTTP {(int)resp.StatusCode}");
        }
        catch (HttpRequestException ex)
        {
            return new OdooAuthResult(false, 0, null, $"Cannot reach Odoo: {ex.Message}");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return new OdooAuthResult(false, 0, null, $"Legacy JSON-RPC error: {ex.Message}");
        }
    }

    public async Task<IReadOnlySet<string>> GetAvailableFieldsAsync(
        string db, int uid, string apiKey, string model, CancellationToken ct = default)
    {
        try
        {
            var body = new Dictionary<string, object>
            {
                ["jsonrpc"] = "2.0",
                ["id"]      = 1,
                ["method"]  = "call",
                ["params"]  = new Dictionary<string, object>
                {
                    ["model"]  = model,
                    ["method"] = "fields_get",
                    ["args"]   = Array.Empty<object>(),
                    ["kwargs"] = new Dictionary<string, object>
                    {
                        ["attributes"] = new[] { "string" },
                    },
                },
            };

            var json    = JsonSerializer.Serialize(body, JsonOpts);
            var client  = httpClientFactory.CreateClient(OdooOutboundClient.Name);
            using var req = new HttpRequestMessage(HttpMethod.Post,
                $"{baseUrl}/web/dataset/call_kw");
            req.Headers.Add("Authorization", $"Bearer {apiKey}");
            req.Content = new StringContent(json, Encoding.UTF8, "application/json");

            using var resp = await ExchangeAsync(client, req, deadlines.Metadata, limits.Metadata, ct);
            if (!resp.IsSuccessStatusCode || resp.BodyTooLarge)
                return new HashSet<string>(StringComparer.Ordinal);

            using var doc = JsonDocument.Parse(resp.Bytes);

            if (!doc.RootElement.TryGetProperty("result", out var resultEl) ||
                resultEl.ValueKind != JsonValueKind.Object)
                return new HashSet<string>(StringComparer.Ordinal);

            return new HashSet<string>(
                resultEl.EnumerateObject().Select(p => p.Name),
                StringComparer.Ordinal);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return new HashSet<string>(StringComparer.Ordinal);
        }
    }

    public async Task<ModelDiscoveryInfo> DiscoverModelAsync(
        string db, int uid, string apiKey,
        string model, CancellationToken ct = default)
    {
        var emptyFields = new HashSet<string>(StringComparer.Ordinal);

        // Try fields_get first
        IReadOnlySet<string> fields;
        try
        {
            fields = await GetAvailableFieldsAsync(db, uid, apiKey, model, ct);
            if (fields.Count == 0)
                return new ModelDiscoveryInfo(model, false, false, emptyFields,
                    "Model not found or no accessible fields");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return new ModelDiscoveryInfo(model, false, false, emptyFields, "Discovery failed");
        }

        // Try search_read limit=1 to verify access
        try
        {
            var bodyObj = new Dictionary<string, object>
            {
                ["jsonrpc"] = "2.0", ["id"] = 1, ["method"] = "call",
                ["params"]  = new Dictionary<string, object>
                {
                    ["model"]  = model,
                    ["method"] = "search_read",
                    ["args"]   = new object[] { Array.Empty<object>() },
                    ["kwargs"] = new Dictionary<string, object>
                    {
                        ["fields"] = new[] { "id" },
                        ["limit"]  = 1,
                    },
                },
            };
            var json    = JsonSerializer.Serialize(bodyObj, JsonOpts);
            var client  = httpClientFactory.CreateClient(OdooOutboundClient.Name);
            using var req = new HttpRequestMessage(HttpMethod.Post,
                $"{baseUrl}/web/dataset/call_kw");
            req.Headers.Add("Authorization", $"Bearer {apiKey}");
            req.Content = new StringContent(json, Encoding.UTF8, "application/json");

            using var resp = await ExchangeAsync(client, req, deadlines.Metadata, limits.Metadata, ct);
            if (!resp.IsSuccessStatusCode)
                return new ModelDiscoveryInfo(model, true, false, fields,
                    $"Read access denied: HTTP {(int)resp.StatusCode}");
            if (resp.BodyTooLarge)
                return new ModelDiscoveryInfo(model, true, false, fields,
                    OdooTransportMessages.SourceResponseTooLarge);

            using var doc = JsonDocument.Parse(resp.Bytes);
            if (doc.RootElement.TryGetProperty("error", out var errEl))
            {
                var msg = errEl.TryGetProperty("message", out var mEl)
                    ? mEl.GetString() : "Access denied";
                return new ModelDiscoveryInfo(model, true, false, fields,
                    $"Read access denied: {msg}");
            }

            return new ModelDiscoveryInfo(model, true, true, fields, null);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return new ModelDiscoveryInfo(model, true, false, fields, "Read access check failed");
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
            var bodyObj = new Dictionary<string, object>
            {
                ["jsonrpc"] = "2.0", ["id"] = 1, ["method"] = "call",
                ["params"]  = new Dictionary<string, object>
                {
                    ["model"]  = "res.users",
                    ["method"] = "search_read",
                    ["args"]   = new object[] { new object[] { new object[] { "id", "=", uid } } },
                    ["kwargs"] = new Dictionary<string, object>
                    {
                        ["fields"] = new[] { "tz", "lang" },
                        ["limit"]  = 1,
                    },
                },
            };
            var json   = JsonSerializer.Serialize(bodyObj, JsonOpts);
            var client = httpClientFactory.CreateClient(OdooOutboundClient.Name);
            using var req = new HttpRequestMessage(HttpMethod.Post,
                $"{baseUrl}/web/dataset/call_kw");
            req.Headers.Add("Authorization", $"Bearer {apiKey}");
            req.Content = new StringContent(json, Encoding.UTF8, "application/json");

            using var resp = await ExchangeAsync(client, req, deadlines.Metadata, limits.Metadata, ct);
            if (resp.IsSuccessStatusCode && !resp.BodyTooLarge)
            {
                using var doc = JsonDocument.Parse(resp.Bytes);
                if (doc.RootElement.TryGetProperty("result", out var resEl) &&
                    resEl.ValueKind == JsonValueKind.Array)
                {
                    foreach (var el in resEl.EnumerateArray())
                    {
                        if (el.TryGetProperty("tz", out var tzEl) &&
                            tzEl.ValueKind == JsonValueKind.String)
                            userTz = tzEl.GetString();
                        if (el.TryGetProperty("lang", out var langEl) &&
                            langEl.ValueKind == JsonValueKind.String)
                            userLang = langEl.GetString();
                        break;
                    }
                }
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException) { /* non-fatal */ }

        try
        {
            var bodyObj = new Dictionary<string, object>
            {
                ["jsonrpc"] = "2.0", ["id"] = 1, ["method"] = "call",
                ["params"]  = new Dictionary<string, object>
                {
                    ["model"]  = "res.company",
                    ["method"] = "search_read",
                    ["args"]   = new object[] { Array.Empty<object>() },
                    ["kwargs"] = new Dictionary<string, object>
                    {
                        ["fields"] = new[] { "name" },
                        ["limit"]  = 1,
                    },
                },
            };
            var json   = JsonSerializer.Serialize(bodyObj, JsonOpts);
            var client = httpClientFactory.CreateClient(OdooOutboundClient.Name);
            using var req = new HttpRequestMessage(HttpMethod.Post,
                $"{baseUrl}/web/dataset/call_kw");
            req.Headers.Add("Authorization", $"Bearer {apiKey}");
            req.Content = new StringContent(json, Encoding.UTF8, "application/json");

            using var resp = await ExchangeAsync(client, req, deadlines.Metadata, limits.Metadata, ct);
            if (resp.IsSuccessStatusCode && !resp.BodyTooLarge)
            {
                using var doc = JsonDocument.Parse(resp.Bytes);
                if (doc.RootElement.TryGetProperty("result", out var resEl) &&
                    resEl.ValueKind == JsonValueKind.Array)
                {
                    foreach (var el in resEl.EnumerateArray())
                    {
                        if (el.TryGetProperty("name", out var nameEl))
                            company = nameEl.GetString();
                        break;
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

    public async Task<OdooFetchResult> FetchSaleOrdersAsync(
        string db, int uid, string apiKey,
        IReadOnlyList<string> fields,
        int limit = 20, CancellationToken ct = default)
    {
        try
        {
            var body = new Dictionary<string, object>
            {
                ["jsonrpc"] = "2.0",
                ["id"]      = 1,
                ["method"]  = "call",
                ["params"]  = new Dictionary<string, object>
                {
                    ["model"]  = "sale.order",
                    ["method"] = "search_read",
                    ["args"]   = new object[] { Array.Empty<object>() },
                    ["kwargs"] = new Dictionary<string, object>
                    {
                        ["fields"] = fields.ToArray(),
                        ["limit"]  = limit,
                        ["order"]  = "id desc",
                    },
                },
            };

            var json = JsonSerializer.Serialize(body, JsonOpts);
            using var content = new StringContent(json, Encoding.UTF8, "application/json");

            var client = httpClientFactory.CreateClient(OdooOutboundClient.Name);
            using var req = new HttpRequestMessage(HttpMethod.Post,
                $"{baseUrl}/web/dataset/call_kw");
            req.Headers.Add("Authorization", $"Bearer {apiKey}");
            req.Content = content;

            using var resp = await ExchangeAsync(client, req, deadlines.DataPage, limits.DataPage, ct);
            if (!resp.IsSuccessStatusCode)
                return new OdooFetchResult(false, null, $"Odoo returned HTTP {(int)resp.StatusCode}");
            if (resp.BodyTooLarge)
                return new OdooFetchResult(false, null, OdooTransportMessages.SourceResponseTooLarge);

            using var doc = JsonDocument.Parse(resp.Bytes);
            var root = doc.RootElement;

            if (root.TryGetProperty("error", out var errEl))
            {
                var msg = errEl.TryGetProperty("message", out var mEl)
                    ? mEl.GetString() : "Odoo JSON-RPC error";
                return new OdooFetchResult(false, null, msg ?? "Odoo JSON-RPC error");
            }

            if (!root.TryGetProperty("result", out var resultEl) ||
                resultEl.ValueKind != JsonValueKind.Array)
                return new OdooFetchResult(false, null, "Unexpected Odoo API response format");

            var orders = new List<OdooSaleOrder>();
            foreach (var orderEl in resultEl.EnumerateArray())
            {
                try { orders.Add(ParseLegacyOrder(orderEl)); }
                catch { /* skip malformed */ }
            }
            return new OdooFetchResult(true, orders, null);
        }
        catch (HttpRequestException ex)
        {
            return new OdooFetchResult(false, null, $"Cannot reach Odoo: {ex.Message}");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return new OdooFetchResult(false, null, $"Legacy JSON-RPC error: {ex.Message}");
        }
    }

    private static OdooSaleOrder ParseLegacyOrder(JsonElement el)
    {
        var id        = el.GetProperty("id").GetInt32();
        var name      = el.TryGetProperty("name", out var nEl) ? nEl.GetString() ?? "" : "";
        var state     = el.TryGetProperty("state", out var stEl) ? stEl.GetString() ?? "" : "";
        var dateOrder = el.TryGetProperty("date_order", out var doEl) ? doEl.GetString() ?? "" : "";
        var writeDate = el.TryGetProperty("write_date", out var wdEl) ? wdEl.GetString() ?? "" : "";
        var amtTotal  = el.TryGetProperty("amount_total", out var amEl) ? amEl.GetDouble() : 0.0;
        var lineCount = el.TryGetProperty("order_line", out var lnEl) &&
                        lnEl.ValueKind == JsonValueKind.Array ? lnEl.GetArrayLength() : 0;

        var (partnerId, partnerName) = ParseMany2one(el, "partner_id");
        var (_, currency)            = ParseMany2one(el, "currency_id");
        var (_, warehouse)           = ParseMany2one(el, "warehouse_id");
        var (_, teamName)            = ParseMany2one(el, "team_id");
        var (_, salesperson)         = ParseMany2one(el, "user_id");

        return new OdooSaleOrder(
            Id: id, Name: name, State: state,
            DateOrder: dateOrder, WriteDate: writeDate,
            PartnerId: partnerId, PartnerName: partnerName,
            AmountTotal: amtTotal, Currency: currency,
            Warehouse: warehouse, TeamName: teamName,
            Salesperson: salesperson, LineCount: lineCount);
    }

    private static (int Id, string Name) ParseMany2one(JsonElement parent, string field)
    {
        if (!parent.TryGetProperty(field, out var el)) return (0, "");
        if (el.ValueKind is JsonValueKind.False or JsonValueKind.Null) return (0, "");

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
        if (!OdooSourceOrder.IsSupported(order))
            return new OdooFetchRecordsResult(false, [], "Unsupported search order.");

        try
        {
            object[] domainArg = domain is null || domain.Count == 0
                ? [Array.Empty<object>()]
                : [domain.Select(f => new object[] { f[0], f[1], f[2] }).ToArray()];

            var body = new Dictionary<string, object>
            {
                ["jsonrpc"] = "2.0", ["id"] = 1, ["method"] = "call",
                ["params"]  = new Dictionary<string, object>
                {
                    ["model"]  = model,
                    ["method"] = "search_read",
                    ["args"]   = domainArg,
                    ["kwargs"] = new Dictionary<string, object>
                    {
                        ["fields"] = fields.ToArray(),
                        ["limit"]  = limit,
                        ["order"]  = order,
                    },
                },
            };

            var json   = JsonSerializer.Serialize(body, JsonOpts);
            var client = httpClientFactory.CreateClient(OdooOutboundClient.Name);
            using var req = new HttpRequestMessage(HttpMethod.Post,
                $"{baseUrl}/web/dataset/call_kw");
            req.Headers.Add("Authorization", $"Bearer {apiKey}");
            req.Content = new StringContent(json, Encoding.UTF8, "application/json");

            using var resp = await ExchangeAsync(client, req, deadlines.DataPage, limits.DataPage, ct);
            if (!resp.IsSuccessStatusCode)
                return new OdooFetchRecordsResult(false, [],
                    $"Odoo returned HTTP {(int)resp.StatusCode}");
            if (resp.BodyTooLarge)
                return new OdooFetchRecordsResult(false, [], OdooTransportMessages.SourceResponseTooLarge);

            using var doc = JsonDocument.Parse(resp.Bytes);
            var root = doc.RootElement;

            if (root.TryGetProperty("error", out var errEl))
            {
                var msg = errEl.TryGetProperty("message", out var mEl)
                    ? mEl.GetString() : "Odoo JSON-RPC error";
                return new OdooFetchRecordsResult(false, [], msg ?? "error");
            }

            if (!root.TryGetProperty("result", out var resultEl) ||
                resultEl.ValueKind != JsonValueKind.Array)
                return new OdooFetchRecordsResult(false, [],
                    "Unexpected Odoo API response format");

            var records = resultEl.EnumerateArray()
                .Select(OdooJson2Client.JsonElementToDict)
                .ToList<IReadOnlyDictionary<string, object?>>();
            return new OdooFetchRecordsResult(true, records, null);
        }
        catch (HttpRequestException ex)
        {
            return new OdooFetchRecordsResult(false, [], $"Cannot reach Odoo: {ex.Message}");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return new OdooFetchRecordsResult(false, [], $"Legacy JSON-RPC error: {ex.Message}");
        }
    }

    /// <summary>
    /// EVERY request declares its destination (Item 11, O2a) and runs under ONE deadline covering headers and
    /// body, with the body read under a hard cap (Item 11, O2b). The caller's <c>using</c> returns the pooled
    /// bytes once it has finished with any <see cref="JsonDocument"/> parsed over them.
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
