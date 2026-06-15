using System.Text.Json;
using FluentAssertions;
using OrqentraApi.Connectors.Odoo.Adapters;

namespace OrqentraApi.Tests.Connectors;

/// <summary>
/// Tests for Odoo adapter display metadata: readable source_raw values,
/// _display_title, _display_subtitle, _source_record_model, and _source_event_type
/// presence across all 19 registered adapters.
/// Also covers invoice overdue detection and severity metadata.
/// </summary>
public sealed class OdooAdapterDisplayTests
{
    private const string ConnectorId    = "aaaaaaaa-0000-0000-0000-000000000001";
    private const string OrganizationId = "11000000-0000-0000-0000-000000000001";

    // Serialises the opaque Payload object and returns the root JsonElement.
    private static JsonElement PayloadRoot(object payload)
    {
        var json = JsonSerializer.Serialize(payload, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        return JsonDocument.Parse(json).RootElement;
    }

    // Returns the "payload" sub-object (the classified metadata wrapper).
    private static JsonElement InnerPayload(object eventPayload)
        => PayloadRoot(eventPayload).GetProperty("payload");

    private static string GetStr(JsonElement el, string key)
        => el.TryGetProperty(key, out var p) ? p.GetString() ?? "" : "";

    // Minimal record helper — only sets the fields the adapter needs.
    private static Dictionary<string, object?> MakeRecord(params (string key, object? value)[] fields)
    {
        var d = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var (k, v) in fields) d[k] = v;
        return d;
    }

    // Many-to-one helper: Odoo returns [id, name] tuples for M2O fields.
    private static object? M2O(int id, string name) => new object[] { id, name };

    // ── source_raw format tests ───────────────────────────────────────────────

    [Fact]
    public void SaleOrder_SourceRaw_HasSaleOrderPrefix()
    {
        var adapter = new OdooSaleOrderAdapter();
        var record = MakeRecord(
            ("id", (object?)42), ("name", "S00005"), ("state", "sale"),
            ("partner_id", M2O(1, "fouad")), ("amount_total", 123.0),
            ("write_date", "2026-01-01 10:00:00"), ("create_date", "2026-01-01"));

        var evt = adapter.MapRecord(record, ConnectorId, OrganizationId, null, null);

        evt.Should().NotBeNull();
        var root = PayloadRoot(evt!.Payload);
        root.GetProperty("source_raw").GetString().Should().Be("Sale Order: S00005");
    }

    [Fact]
    public void SaleOrderLine_SourceRaw_HasOrderLinePrefix()
    {
        var adapter = new OdooSaleOrderLineAdapter();
        var record = MakeRecord(
            ("id", (object?)7), ("order_id", M2O(5, "S00005")),
            ("product_id", M2O(3, "Cheese burger")),
            ("product_uom_qty", 2.0), ("price_unit", 10.0),
            ("write_date", "2026-01-01 10:00:00"), ("create_date", "2026-01-01"));

        var evt = adapter.MapRecord(record, ConnectorId, OrganizationId, null, null);

        evt.Should().NotBeNull();
        var root = PayloadRoot(evt!.Payload);
        root.GetProperty("source_raw").GetString().Should().Be("Order Line: S00005 / Cheese burger");
    }

    [Fact]
    public void Partner_SourceRaw_HasPartnerPrefix()
    {
        var adapter = new OdooPartnerAdapter();
        var record = MakeRecord(
            ("id", (object?)10), ("name", "fouad"), ("email", "fouad@example.com"),
            ("active", true), ("write_date", "2026-01-01 10:00:00"), ("create_date", "2026-01-01"));

        var evt = adapter.MapRecord(record, ConnectorId, OrganizationId, null, null);

        evt.Should().NotBeNull();
        var root = PayloadRoot(evt!.Payload);
        root.GetProperty("source_raw").GetString().Should().StartWith("Partner: ");
    }

    [Fact]
    public void Customer_SourceRaw_HasCustomerPrefix()
    {
        var adapter = new OdooPartnerAdapter();
        var record = MakeRecord(
            ("id", (object?)10), ("name", "fouad"), ("email", "fouad@example.com"),
            ("active", true), ("customer_rank", 1), ("supplier_rank", 0),
            ("write_date", "2026-01-01 10:00:00"), ("create_date", "2026-01-01"));

        var evt = adapter.MapRecord(record, ConnectorId, OrganizationId, null, null);

        evt.Should().NotBeNull();
        var root = PayloadRoot(evt!.Payload);
        root.GetProperty("source_raw").GetString().Should().Be("Customer: fouad");
    }

    [Fact]
    public void Product_SourceRaw_HasProductPrefix()
    {
        var adapter = new OdooProductTemplateAdapter();
        var record = MakeRecord(
            ("id", (object?)5), ("name", "Cheese burger"),
            ("list_price", 10.0), ("active", true),
            ("write_date", "2026-01-01 10:00:00"), ("create_date", "2026-01-01"));

        var evt = adapter.MapRecord(record, ConnectorId, OrganizationId, null, null);

        evt.Should().NotBeNull();
        var root = PayloadRoot(evt!.Payload);
        root.GetProperty("source_raw").GetString().Should().Be("Product: Cheese burger");
    }

    [Fact]
    public void Invoice_SourceRaw_HasInvoicePrefix()
    {
        var adapter = new OdooInvoiceAdapter();
        var record = MakeRecord(
            ("id", (object?)9), ("name", "INV/2026/00001"), ("move_type", "out_invoice"),
            ("partner_id", M2O(1, "fouad")), ("state", "posted"),
            ("amount_total", 500.0),
            ("write_date", "2026-01-01 10:00:00"), ("create_date", "2026-01-01"));

        var evt = adapter.MapRecord(record, ConnectorId, OrganizationId, null, null);

        evt.Should().NotBeNull();
        var root = PayloadRoot(evt!.Payload);
        root.GetProperty("source_raw").GetString().Should().Be("Invoice: INV/2026/00001");
    }

    [Fact]
    public void Payment_SourceRaw_HasPaymentPrefix()
    {
        var adapter = new OdooPaymentAdapter();
        var record = MakeRecord(
            ("id", (object?)3), ("name", "PAY/2026/00001"),
            ("partner_id", M2O(1, "fouad")), ("payment_type", "inbound"),
            ("amount", 100.0), ("state", "posted"),
            ("write_date", "2026-01-01 10:00:00"), ("create_date", "2026-01-01"));

        var evt = adapter.MapRecord(record, ConnectorId, OrganizationId, null, null);

        evt.Should().NotBeNull();
        var root = PayloadRoot(evt!.Payload);
        root.GetProperty("source_raw").GetString().Should().Be("Payment: PAY/2026/00001");
    }

    [Fact]
    public void Delivery_SourceRaw_HasDeliveryPrefix()
    {
        var adapter = new OdooStockPickingAdapter();
        var record = MakeRecord(
            ("id", (object?)8), ("name", "WH/OUT/00001"),
            ("picking_type_id", M2O(2, "Delivery Orders")),
            ("state", "done"),
            ("write_date", "2026-01-01 10:00:00"), ("create_date", "2026-01-01"));

        var evt = adapter.MapRecord(record, ConnectorId, OrganizationId, null, null);

        evt.Should().NotBeNull();
        var root = PayloadRoot(evt!.Payload);
        root.GetProperty("source_raw").GetString().Should().Be("Delivery: WH/OUT/00001");
    }

    [Fact]
    public void Activity_SourceRaw_HasActivityPrefix()
    {
        var adapter = new OdooMailActivityAdapter();
        var record = MakeRecord(
            ("id", (object?)4), ("res_model", "sale.order"), ("res_id", 42),
            ("user_id", M2O(1, "Alice")),
            ("activity_type_id", M2O(2, "Follow-up")),
            ("date_deadline", "2026-06-20"),
            ("write_date", "2026-01-01 10:00:00"), ("create_date", "2026-01-01"));

        var evt = adapter.MapRecord(record, ConnectorId, OrganizationId, null, null);

        evt.Should().NotBeNull();
        var root = PayloadRoot(evt!.Payload);
        root.GetProperty("source_raw").GetString().Should().StartWith("Activity: ");
    }

    // ── Display metadata in payload ───────────────────────────────────────────

    [Fact]
    public void SaleOrder_Payload_HasDisplayTitle()
    {
        var adapter = new OdooSaleOrderAdapter();
        var record = MakeRecord(
            ("id", (object?)42), ("name", "S00005"), ("state", "sale"),
            ("partner_id", M2O(1, "fouad")), ("amount_total", 123.0),
            ("write_date", "2026-01-01 10:00:00"), ("create_date", "2026-01-01"));

        var evt = adapter.MapRecord(record, ConnectorId, OrganizationId, null, null);

        var inner = InnerPayload(evt!.Payload);
        GetStr(inner, "_display_title").Should().Be("Sale Order: S00005");
    }

    [Fact]
    public void SaleOrder_Payload_HasSourceRecordModel()
    {
        var adapter = new OdooSaleOrderAdapter();
        var record = MakeRecord(
            ("id", (object?)42), ("name", "S00005"), ("state", "sale"),
            ("partner_id", M2O(1, "fouad")), ("amount_total", 123.0),
            ("write_date", "2026-01-01 10:00:00"), ("create_date", "2026-01-01"));

        var evt = adapter.MapRecord(record, ConnectorId, OrganizationId, null, null);

        var inner = InnerPayload(evt!.Payload);
        GetStr(inner, "_source_record_model").Should().Be("sale.order");
    }

    [Fact]
    public void SaleOrder_Payload_HasSourceEventType()
    {
        var adapter = new OdooSaleOrderAdapter();
        var record = MakeRecord(
            ("id", (object?)42), ("name", "S00005"), ("state", "sale"),
            ("partner_id", M2O(1, "fouad")), ("amount_total", 123.0),
            ("write_date", "2026-01-01 10:00:00"), ("create_date", "2026-01-01"));

        var evt = adapter.MapRecord(record, ConnectorId, OrganizationId, null, null);

        var inner = InnerPayload(evt!.Payload);
        GetStr(inner, "_source_event_type").Should().Be("sale_order_confirmed");
    }

    [Fact]
    public void AllAdapters_Payload_HaveRequiredDisplayMetadata()
    {
        // Build a minimal record satisfying each adapter's required fields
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

            GetStr(inner, "_source_record_model").Should().Be(modelName,
                $"adapter '{modelName}' must set _source_record_model");
            GetStr(inner, "_source_event_type").Should().NotBeNullOrEmpty(
                $"adapter '{modelName}' must set _source_event_type");
            GetStr(inner, "_display_title").Should().NotBeNullOrEmpty(
                $"adapter '{modelName}' must set _display_title");
        }
    }

    // ── Invoice overdue detection ─────────────────────────────────────────────

    [Fact]
    public void Invoice_OverdueDateInPast_ProducesInvoiceOverdue()
    {
        var adapter = new OdooInvoiceAdapter();
        var pastDate = DateTimeOffset.UtcNow.AddDays(-10).ToString("yyyy-MM-dd");
        var record = MakeRecord(
            ("id", (object?)9), ("name", "INV/2026/00001"), ("move_type", "out_invoice"),
            ("partner_id", M2O(1, "fouad")), ("state", "posted"),
            ("invoice_date_due", pastDate), ("payment_state", "not_paid"),
            ("amount_total", 500.0),
            ("write_date", "2026-01-01 10:00:00"), ("create_date", "2026-01-01"));

        var evt = adapter.MapRecord(record, ConnectorId, OrganizationId, null, null);

        evt.Should().NotBeNull();
        evt!.EventType.Should().Be("invoice_overdue");
    }

    [Fact]
    public void Invoice_OverdueDateInFuture_DoesNotProduceOverdue()
    {
        var adapter = new OdooInvoiceAdapter();
        var futureDate = DateTimeOffset.UtcNow.AddDays(30).ToString("yyyy-MM-dd");
        var record = MakeRecord(
            ("id", (object?)9), ("name", "INV/2026/00001"), ("move_type", "out_invoice"),
            ("partner_id", M2O(1, "fouad")), ("state", "posted"),
            ("invoice_date_due", futureDate), ("payment_state", "not_paid"),
            ("amount_total", 500.0),
            ("write_date", "2026-01-01 10:00:00"), ("create_date", "2026-01-01"));

        var evt = adapter.MapRecord(record, ConnectorId, OrganizationId, null, null);

        evt.Should().NotBeNull();
        evt!.EventType.Should().NotBe("invoice_overdue");
    }

    [Fact]
    public void Invoice_PaidState_ProducesInvoicePaidEvenIfDueDatePast()
    {
        var adapter = new OdooInvoiceAdapter();
        var pastDate = DateTimeOffset.UtcNow.AddDays(-5).ToString("yyyy-MM-dd");
        var record = MakeRecord(
            ("id", (object?)9), ("name", "INV/2026/00001"), ("move_type", "out_invoice"),
            ("partner_id", M2O(1, "fouad")), ("state", "posted"),
            ("invoice_date_due", pastDate), ("payment_state", "paid"),
            ("amount_total", 500.0),
            ("write_date", "2026-01-01 10:00:00"), ("create_date", "2026-01-01"));

        var evt = adapter.MapRecord(record, ConnectorId, OrganizationId, null, null);

        evt.Should().NotBeNull();
        evt!.EventType.Should().Be("invoice_paid",
            "paid invoices must never be marked overdue");
    }

    // ── Raw payload fields preserved ──────────────────────────────────────────

    [Fact]
    public void SaleOrder_RawPayloadFields_ArePreservedUnderInnerPayload()
    {
        var adapter = new OdooSaleOrderAdapter();
        var record = MakeRecord(
            ("id", (object?)42), ("name", "S00005"), ("state", "sale"),
            ("partner_id", M2O(1, "fouad")), ("amount_total", 999.99),
            ("write_date", "2026-01-01 10:00:00"), ("create_date", "2026-01-01"));

        var evt = adapter.MapRecord(record, ConnectorId, OrganizationId, null, null);

        var inner = InnerPayload(evt!.Payload);
        inner.TryGetProperty("_payload", out var rawPayload).Should().BeTrue(
            "_payload must exist in the metadata wrapper");
        rawPayload.TryGetProperty("name", out var nameProp).Should().BeTrue(
            "original 'name' field must be inside _payload");
        nameProp.GetString().Should().Be("S00005");
    }
}
