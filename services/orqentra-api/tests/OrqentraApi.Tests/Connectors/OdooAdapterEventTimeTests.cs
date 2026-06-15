using System.Text.Json;
using FluentAssertions;
using OrqentraApi.Connectors.Odoo.Adapters;

namespace OrqentraApi.Tests.Connectors;

/// <summary>
/// Verifies that each Odoo adapter resolves event_time from the correct source field,
/// embeds _source_event_time_* metadata in the payload, and marks fallbacks explicitly.
/// </summary>
public sealed class OdooAdapterEventTimeTests
{
    private const string ConnectorId    = "aaaaaaaa-0000-0000-0000-000000000001";
    private const string OrganizationId = "11000000-0000-0000-0000-000000000001";

    private static Dictionary<string, object?> MakeRecord(params (string key, object? value)[] fields)
    {
        var d = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var (k, v) in fields) d[k] = v;
        return d;
    }

    private static object? M2O(int id, string name) => new object[] { id, name };

    private static readonly JsonSerializerOptions JsonOpts = new(JsonSerializerDefaults.Web);

    // Serialises the opaque Payload object and returns the top-level root element (has event_time, payload, etc.)
    private static JsonElement OuterRoot(object eventPayload)
    {
        var json = JsonSerializer.Serialize(eventPayload, JsonOpts);
        return JsonDocument.Parse(json).RootElement;
    }

    // Gets the inner "payload" wrapper (has _source_event_time_* metadata).
    private static JsonElement InnerPayload(object eventPayload)
        => OuterRoot(eventPayload).GetProperty("payload");

    private static string? GetStr(JsonElement el, string key)
        => el.TryGetProperty(key, out var p) ? p.GetString() : null;

    private static bool? GetBool(JsonElement el, string key)
    {
        if (!el.TryGetProperty(key, out var p)) return null;
        return p.ValueKind == JsonValueKind.True ? true
             : p.ValueKind == JsonValueKind.False ? false
             : null;
    }

    // ── sale.order — event_time from date_order ───────────────────────────────

    [Fact]
    public void SaleOrder_EventTime_ComesFromDateOrder_NotWriteDate()
    {
        var adapter = new OdooSaleOrderAdapter();
        var record = MakeRecord(
            ("id", (object?)42), ("name", "S00005"), ("state", "sale"),
            ("partner_id", M2O(1, "fouad")), ("amount_total", 123.0),
            ("date_order",  "2026-03-15 09:00:00"),   // <- business date
            ("write_date",  "2026-06-14 18:00:00"),   // <- sync time (later)
            ("create_date", "2026-03-15 08:00:00"));

        var evt = adapter.MapRecord(record, ConnectorId, OrganizationId, null, null);

        evt.Should().NotBeNull();
        // event_time on the outer event must reflect date_order, not write_date
        var eventTime = GetStr(OuterRoot(evt!.Payload), "event_time") ?? "";
        eventTime.Should().StartWith("2026-03-15",
            "sale.order event_time must come from date_order, not write_date");

        // The source field metadata must confirm this
        var inner = InnerPayload(evt.Payload);
        GetStr(inner, "_source_event_time_field").Should().Be("date_order");
        GetStr(inner, "_source_event_time_raw").Should().Be("2026-03-15 09:00:00");
        GetBool(inner, "_event_time_fallback").Should().BeNull("no fallback needed when date_order present");
    }

    [Fact]
    public void SaleOrder_EventTime_FallsBackToWriteDate_WhenDateOrderMissing()
    {
        var adapter = new OdooSaleOrderAdapter();
        var record = MakeRecord(
            ("id", (object?)42), ("name", "S00005"), ("state", "draft"),
            ("partner_id", M2O(1, "fouad")), ("amount_total", 0.0),
            // no date_order
            ("write_date",  "2026-06-14 18:00:00"),
            ("create_date", "2026-06-14 08:00:00"));

        var evt = adapter.MapRecord(record, ConnectorId, OrganizationId, null, null);

        evt.Should().NotBeNull();
        var inner = InnerPayload(evt!.Payload);
        GetStr(inner, "_source_event_time_field").Should().Be("write_date",
            "when date_order is absent the fallback field is write_date");
        GetBool(inner, "_event_time_fallback").Should().BeNull(
            "write_date is a valid source — should not be marked as a missing-source fallback");
    }

    // ── account.move — event_time from invoice_date ───────────────────────────

    [Fact]
    public void Invoice_EventTime_ComesFromInvoiceDate_NotWriteDate()
    {
        var adapter = new OdooInvoiceAdapter();
        var record = MakeRecord(
            ("id", (object?)9), ("name", "INV/2026/00001"), ("move_type", "out_invoice"),
            ("partner_id", M2O(1, "fouad")), ("state", "posted"),
            ("amount_total", 500.0),
            ("invoice_date", "2026-04-01"),              // <- business date (date-only)
            ("write_date",   "2026-06-14 17:00:00"),     // <- sync time
            ("create_date",  "2026-04-01"));

        var evt = adapter.MapRecord(record, ConnectorId, OrganizationId, null, null);

        evt.Should().NotBeNull();
        var eventTime = GetStr(OuterRoot(evt!.Payload), "event_time") ?? "";
        eventTime.Should().StartWith("2026-04-01",
            "invoice event_time must come from invoice_date");

        var inner = InnerPayload(evt.Payload);
        GetStr(inner, "_source_event_time_field").Should().Be("invoice_date");
        GetStr(inner, "_source_event_time_raw").Should().Be("2026-04-01");
    }

    // ── account.payment — event_time from "date" field ────────────────────────

    [Fact]
    public void Payment_EventTime_ComesFromDateField_NotWriteDate()
    {
        var adapter = new OdooPaymentAdapter();
        var record = MakeRecord(
            ("id", (object?)3), ("name", "PAY/2026/00001"),
            ("partner_id", M2O(1, "fouad")), ("payment_type", "inbound"),
            ("amount", 100.0), ("state", "posted"),
            ("date",       "2026-05-10"),              // <- payment date
            ("write_date", "2026-06-14 16:00:00"),     // <- sync time
            ("create_date", "2026-05-10"));

        var evt = adapter.MapRecord(record, ConnectorId, OrganizationId, null, null);

        evt.Should().NotBeNull();
        var eventTime = GetStr(OuterRoot(evt!.Payload), "event_time") ?? "";
        eventTime.Should().StartWith("2026-05-10",
            "payment event_time must come from the 'date' field");

        var inner = InnerPayload(evt.Payload);
        GetStr(inner, "_source_event_time_field").Should().Be("date");
    }

    // ── All adapters carry _source_event_time_* metadata ─────────────────────

    [Fact]
    public void AllAdapters_Payload_HaveEventTimeMetadataFields()
    {
        var minimalRecords = new Dictionary<string, Dictionary<string, object?>>
        {
            ["res.partner"] = MakeRecord(
                ("id", (object?)1), ("name", "Test"), ("email", "t@t.com"),
                ("active", true), ("write_date", "2026-01-01 10:00:00"), ("create_date", "2026-01-01")),
            ["product.template"] = MakeRecord(
                ("id", (object?)1), ("name", "Test"), ("list_price", 1.0),
                ("active", true), ("write_date", "2026-01-01 10:00:00"), ("create_date", "2026-01-01")),
            ["product.product"] = MakeRecord(
                ("id", (object?)1), ("name", "Test"), ("active", true),
                ("write_date", "2026-01-01 10:00:00"), ("create_date", "2026-01-01")),
            ["product.pricelist"] = MakeRecord(
                ("id", (object?)1), ("name", "Test"), ("active", true),
                ("write_date", "2026-01-01 10:00:00"), ("create_date", "2026-01-01")),
            ["product.pricelist.item"] = MakeRecord(
                ("id", (object?)1), ("pricelist_id", M2O(1, "Test")),
                ("write_date", "2026-01-01 10:00:00"), ("create_date", "2026-01-01")),
            ["sale.order"] = MakeRecord(
                ("id", (object?)1), ("name", "S00001"), ("state", "draft"),
                ("partner_id", M2O(1, "T")), ("amount_total", 0.0),
                ("write_date", "2026-01-01 10:00:00"), ("create_date", "2026-01-01")),
            ["sale.order.line"] = MakeRecord(
                ("id", (object?)1), ("order_id", M2O(1, "S00001")),
                ("product_id", M2O(1, "P")), ("product_uom_qty", 1.0), ("price_unit", 1.0),
                ("write_date", "2026-01-01 10:00:00"), ("create_date", "2026-01-01")),
            ["crm.lead"] = MakeRecord(
                ("id", (object?)1), ("name", "Test Lead"),
                ("partner_id", M2O(1, "T")), ("stage_id", M2O(1, "S")),
                ("write_date", "2026-01-01 10:00:00"), ("create_date", "2026-01-01")),
            ["account.move"] = MakeRecord(
                ("id", (object?)1), ("name", "INV/001"), ("move_type", "out_invoice"),
                ("partner_id", M2O(1, "T")), ("state", "posted"), ("amount_total", 0.0),
                ("write_date", "2026-01-01 10:00:00"), ("create_date", "2026-01-01")),
            ["account.payment"] = MakeRecord(
                ("id", (object?)1), ("name", "PAY/001"),
                ("partner_id", M2O(1, "T")), ("payment_type", "inbound"),
                ("amount", 0.0), ("state", "posted"),
                ("write_date", "2026-01-01 10:00:00"), ("create_date", "2026-01-01")),
            ["account.move.line"] = MakeRecord(
                ("id", (object?)1), ("move_id", M2O(1, "INV/001")),
                ("account_id", M2O(1, "400")), ("debit", 0.0), ("credit", 0.0),
                ("write_date", "2026-01-01 10:00:00"), ("create_date", "2026-01-01")),
            ["mail.activity"] = MakeRecord(
                ("id", (object?)1), ("res_model", "sale.order"), ("res_id", 1),
                ("user_id", M2O(1, "A")), ("date_deadline", "2026-06-20"),
                ("write_date", "2026-01-01 10:00:00"), ("create_date", "2026-01-01")),
            ["stock.picking"] = MakeRecord(
                ("id", (object?)1), ("name", "WH/OUT/00001"),
                ("picking_type_id", M2O(1, "T")), ("state", "draft"),
                ("write_date", "2026-01-01 10:00:00"), ("create_date", "2026-01-01")),
            ["stock.move"] = MakeRecord(
                ("id", (object?)1), ("product_id", M2O(1, "P")),
                ("picking_id", M2O(1, "WH/001")), ("product_uom_qty", 1.0), ("state", "done"),
                ("write_date", "2026-01-01 10:00:00"), ("create_date", "2026-01-01")),
            ["purchase.order"] = MakeRecord(
                ("id", (object?)1), ("name", "P00001"), ("partner_id", M2O(1, "T")),
                ("state", "draft"), ("amount_total", 0.0),
                ("write_date", "2026-01-01 10:00:00"), ("create_date", "2026-01-01")),
            ["pos.order"] = MakeRecord(
                ("id", (object?)1), ("name", "POS/001"), ("partner_id", M2O(1, "T")),
                ("state", "draft"), ("amount_total", 0.0),
                ("write_date", "2026-01-01 10:00:00"), ("create_date", "2026-01-01")),
            ["mrp.production"] = MakeRecord(
                ("id", (object?)1), ("name", "MO/001"), ("product_id", M2O(1, "P")),
                ("state", "draft"), ("product_qty", 1.0),
                ("write_date", "2026-01-01 10:00:00"), ("create_date", "2026-01-01")),
            ["project.task"] = MakeRecord(
                ("id", (object?)1), ("name", "Task 1"), ("project_id", M2O(1, "Proj")),
                ("stage_id", M2O(1, "To Do")),
                ("write_date", "2026-01-01 10:00:00"), ("create_date", "2026-01-01")),
            ["helpdesk.ticket"] = MakeRecord(
                ("id", (object?)1), ("name", "Ticket 1"), ("partner_id", M2O(1, "T")),
                ("stage_id", M2O(1, "New")),
                ("write_date", "2026-01-01 10:00:00"), ("create_date", "2026-01-01")),
        };

        foreach (var (modelName, adapter) in OdooAdapterRegistry.All)
        {
            if (!minimalRecords.TryGetValue(modelName, out var record)) continue;

            var evt = adapter.MapRecord(record, ConnectorId, OrganizationId, null, null);
            evt.Should().NotBeNull($"adapter '{modelName}' must map the minimal record");

            var inner = InnerPayload(evt!.Payload);

            // All adapters must embed _source_event_time_field and _source_event_time_raw
            GetStr(inner, "_source_event_time_field").Should().NotBeNullOrEmpty(
                $"adapter '{modelName}' must set _source_event_time_field");
            GetStr(inner, "_source_event_time_raw").Should().NotBeNullOrEmpty(
                $"adapter '{modelName}' must set _source_event_time_raw");
            GetStr(inner, "_event_time_normalization").Should().NotBeNullOrEmpty(
                $"adapter '{modelName}' must set _event_time_normalization");
            GetStr(inner, "_source_timezone").Should().NotBeNullOrEmpty(
                $"adapter '{modelName}' must set _source_timezone");
        }
    }

    // ── Fallback: marked when no source timestamp present ─────────────────────

    [Fact]
    public void EventTime_FallbackMarked_WhenNoPrimaryOrFallbackFieldPresent()
    {
        // account.move with neither invoice_date nor write_date — forces UtcNow fallback
        var adapter = new OdooInvoiceAdapter();
        var record = MakeRecord(
            ("id", (object?)99), ("name", "INV/2026/00099"), ("move_type", "out_invoice"),
            ("partner_id", M2O(1, "Test")), ("state", "posted"),
            ("amount_total", 100.0),
            ("create_date", "2026-01-01"));
        // No invoice_date, no write_date — ResolveEventTime must fall back to UtcNow

        var evt = adapter.MapRecord(record, ConnectorId, OrganizationId, null, null);

        evt.Should().NotBeNull();
        var inner = InnerPayload(evt!.Payload);
        GetBool(inner, "_event_time_fallback").Should().Be(true,
            "_event_time_fallback must be true when neither primary nor fallback field exists");
        GetStr(inner, "_event_time_fallback_reason").Should().Be("missing_source_timestamp");
    }

    // ── Raw source value preserved ────────────────────────────────────────────

    [Fact]
    public void SaleOrder_SourceEventTimeRaw_MatchesOriginalOdooString()
    {
        var adapter = new OdooSaleOrderAdapter();
        const string expectedRaw = "2026-06-01 14:30:00";
        var record = MakeRecord(
            ("id", (object?)10), ("name", "S00010"), ("state", "sale"),
            ("partner_id", M2O(1, "Test")), ("amount_total", 250.0),
            ("date_order",  expectedRaw),
            ("write_date",  "2026-06-14 19:00:00"),
            ("create_date", "2026-06-01 14:00:00"));

        var evt = adapter.MapRecord(record, ConnectorId, OrganizationId, null, null);

        evt.Should().NotBeNull();
        var inner = InnerPayload(evt!.Payload);
        GetStr(inner, "_source_event_time_raw").Should().Be(expectedRaw,
            "the raw source value as it appears in Odoo must be preserved verbatim");
    }
}
