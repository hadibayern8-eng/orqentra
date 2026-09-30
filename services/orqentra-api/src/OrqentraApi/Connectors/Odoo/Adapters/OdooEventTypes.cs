using OrqentraApi.Connectors.Framework;

namespace OrqentraApi.Connectors.Odoo.Adapters;

/// <summary>
/// THE ONE PRODUCTION SOURCE of the Odoo event-type vocabulary and the metadata the Odoo mappers stamp onto
/// each event.
///
/// SUPERSEDES the earlier "no Odoo event-type constants class" choice — but NOT its invariant. That choice
/// existed so the emitted vocabulary had exactly one declaration site. Runtime event-type enforcement now needs
/// a production catalog a registration can be checked against, so the catalog BECOMES that one site: every
/// branch in the adapters of <c>OdooModelAdapters.cs</c> selects one of these entries, and
/// <see cref="OdooAdapterBase"/>'s BuildBaseEvent reads the identifier, category, subcategory and severity from
/// the selected entry. There is no second copy for this catalog to drift against.
///
/// A PERMITTED VOCABULARY, NOT A REQUIREMENT. The Odoo adapter descriptor publishes this catalog as its
/// declarable event types and still declares NO required event types: which models run is decided per
/// connector by discovery, so a connector may legitimately declare a subset.
///
/// BRANCH DECISIONS STAY IN THE MAPPERS. This class says what an event type IS, never WHEN a record produces it.
///
/// METADATA IS MOVED, NOT INVENTED. Category and subcategory are the per-adapter values the mappers already
/// passed; severity is the <c>info</c> every Odoo event already carried; the AI-tag default is empty because no
/// Odoo mapper emits tags — and still none does.
///
/// CHANGING AN IDENTIFIER HERE IS A CONTRACT CHANGE: events already carry the old spelling, downstream
/// classification keys off it, and ClickHouse projects it verbatim as event_type.
/// </summary>
public static class OdooEventTypes
{
    private const string Info = "info";

    private static DeclarableEventType Define(string eventType, string category, string subcategory)
        => new(eventType, category, subcategory, Info, []);

    // ── res.partner ───────────────────────────────────────────────────────────
    public static readonly DeclarableEventType CustomerSnapshot = Define("customer_snapshot", "master_data", "partner");
    public static readonly DeclarableEventType VendorSnapshot   = Define("vendor_snapshot",   "master_data", "partner");
    public static readonly DeclarableEventType PartnerSnapshot  = Define("partner_snapshot",  "master_data", "partner");

    // ── product.template and product.product (one family, two adapters) ───────
    public static readonly DeclarableEventType ProductSnapshot = Define("product_snapshot", "master_data", "product");

    // ── product.pricelist / product.pricelist.item ────────────────────────────
    public static readonly DeclarableEventType PricelistSnapshot     = Define("pricelist_snapshot",      "commercial", "pricing");
    public static readonly DeclarableEventType PricelistItemSnapshot = Define("pricelist_item_snapshot", "commercial", "pricing");

    // ── sale.order ────────────────────────────────────────────────────────────
    public static readonly DeclarableEventType SaleOrderCancelled = Define("sale_order_cancelled", "commercial", "sales");
    public static readonly DeclarableEventType SaleOrderConfirmed = Define("sale_order_confirmed", "commercial", "sales");
    public static readonly DeclarableEventType SaleOrderCreated   = Define("sale_order_created",   "commercial", "sales");

    // ── sale.order.line ───────────────────────────────────────────────────────
    public static readonly DeclarableEventType SaleOrderLineSnapshot = Define("sale_order_line_snapshot", "commercial", "sales_line");

    // ── crm.lead ──────────────────────────────────────────────────────────────
    public static readonly DeclarableEventType OpportunitySnapshot = Define("opportunity_snapshot", "commercial", "crm");
    public static readonly DeclarableEventType OpportunityLost     = Define("opportunity_lost",     "commercial", "crm");

    // ── account.move ──────────────────────────────────────────────────────────
    public static readonly DeclarableEventType InvoicePaid     = Define("invoice_paid",     "finance", "invoice");
    public static readonly DeclarableEventType InvoiceOverdue  = Define("invoice_overdue",  "finance", "invoice");
    public static readonly DeclarableEventType InvoicePosted   = Define("invoice_posted",   "finance", "invoice");
    public static readonly DeclarableEventType InvoiceSnapshot = Define("invoice_snapshot", "finance", "invoice");

    // ── account.payment / account.move.line ───────────────────────────────────
    public static readonly DeclarableEventType PaymentReceived     = Define("payment_received",      "finance", "payment");
    public static readonly DeclarableEventType JournalLineSnapshot = Define("journal_line_snapshot", "finance", "journal_line");

    // ── mail.activity ─────────────────────────────────────────────────────────
    public static readonly DeclarableEventType ActivityOverdue = Define("activity_overdue", "productivity", "activity");
    public static readonly DeclarableEventType ActivityDone    = Define("activity_done",    "productivity", "activity");
    public static readonly DeclarableEventType ActivityCreated = Define("activity_created", "productivity", "activity");

    // ── stock.picking / stock.move ────────────────────────────────────────────
    public static readonly DeclarableEventType DeliveryDone      = Define("delivery_done",       "inventory", "picking");
    public static readonly DeclarableEventType DeliverySnapshot  = Define("delivery_snapshot",   "inventory", "picking");
    public static readonly DeclarableEventType StockMoveSnapshot = Define("stock_move_snapshot", "inventory", "stock_move");

    // ── purchase.order ────────────────────────────────────────────────────────
    public static readonly DeclarableEventType PurchaseOrderConfirmed = Define("purchase_order_confirmed", "procurement", "purchase");
    public static readonly DeclarableEventType PurchaseOrderSnapshot  = Define("purchase_order_snapshot",  "procurement", "purchase");

    // ── pos.order ─────────────────────────────────────────────────────────────
    public static readonly DeclarableEventType PosOrderPaid     = Define("pos_order_paid",     "commercial", "pos");
    public static readonly DeclarableEventType PosOrderSnapshot = Define("pos_order_snapshot", "commercial", "pos");

    // ── mrp.production ────────────────────────────────────────────────────────
    public static readonly DeclarableEventType ManufacturingOrderDone     = Define("manufacturing_order_done",     "manufacturing", "production");
    public static readonly DeclarableEventType ManufacturingOrderSnapshot = Define("manufacturing_order_snapshot", "manufacturing", "production");

    // ── project.task / helpdesk.ticket ────────────────────────────────────────
    public static readonly DeclarableEventType TaskSnapshot           = Define("task_snapshot",            "projects", "task");
    public static readonly DeclarableEventType HelpdeskTicketSnapshot = Define("helpdesk_ticket_snapshot", "service",  "ticket");

    /// <summary>
    /// The complete catalog, one entry per identifier — the Odoo adapter descriptor's declarable event types.
    /// </summary>
    public static readonly IReadOnlyList<DeclarableEventType> All = Array.AsReadOnly(new[]
    {
        CustomerSnapshot, VendorSnapshot, PartnerSnapshot,
        ProductSnapshot,
        PricelistSnapshot, PricelistItemSnapshot,
        SaleOrderCancelled, SaleOrderConfirmed, SaleOrderCreated,
        SaleOrderLineSnapshot,
        OpportunitySnapshot, OpportunityLost,
        InvoicePaid, InvoiceOverdue, InvoicePosted, InvoiceSnapshot,
        PaymentReceived, JournalLineSnapshot,
        ActivityOverdue, ActivityDone, ActivityCreated,
        DeliveryDone, DeliverySnapshot, StockMoveSnapshot,
        PurchaseOrderConfirmed, PurchaseOrderSnapshot,
        PosOrderPaid, PosOrderSnapshot,
        ManufacturingOrderDone, ManufacturingOrderSnapshot,
        TaskSnapshot, HelpdeskTicketSnapshot,
    });
}
