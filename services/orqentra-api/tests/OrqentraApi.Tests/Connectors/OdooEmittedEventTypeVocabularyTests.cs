using System;
using System.Collections.Generic;
using System.Linq;
using FluentAssertions;
using OrqentraApi.Connectors.Odoo.Adapters;

namespace OrqentraApi.Tests.Connectors;

/// <summary>
/// ITEM 11 — RequiredEventTypes CLOSURE. THE ODOO EMITTED EVENT-TYPE VOCABULARY, PINNED FROM BEHAVIOUR.
///
/// <para>
/// WHY THIS FILE EXISTS, AND WHY IT IS NOT A DECLARATION. <c>ConnectorAdapterDescriptor.RequiredEventTypes</c>
/// is ADAPTER-GLOBAL, COMPILE-TIME metadata: a minimum set every registration of that adapter must declare.
/// Business Central can use it because its emitted vocabulary is fixed for every tenant — two streams, one
/// event family each, all from <c>BusinessCentralEventTypes</c>. Odoo cannot, and its descriptor DELIBERATELY
/// declares none: which Odoo models emit at all is decided per connector by discovery
/// (<c>SyncEnabledRecommended</c>), so a tenant without the Helpdesk module never emits
/// <c>helpdesk_ticket_snapshot</c> and a tenant without MRP never emits <c>manufacturing_order_done</c>.
/// Declaring all thirty-two as REQUIRED would refuse those tenants at registration. Null means unchecked, and
/// unchecked is correct here.
/// </para>
///
/// <para>
/// THAT DECISION IS GUARDED ELSEWHERE, NOT HERE.
/// <c>BusinessCentralRegistrationTests.Odoo_DeclaresNoRequiredEventTypes_SoItsDeclarationsStayUnchecked</c>
/// asserts the null and proves CREATE and UPDATE stay unchecked. This file guards the OTHER half: the
/// vocabulary itself. Before it existed, thirty of Odoo's thirty-two emitted identifiers were pinned by
/// nothing at all, so renaming one would have silently re-identified every event of that family downstream —
/// <c>ClickHouseEventRepository</c> projects <c>payload._source_event_type</c> as <c>event_type</c>.
/// </para>
///
/// <para>
/// THE APPROVED SET LIVES HERE, IN TEST CODE, AND IS NEVER READ BACK FROM PRODUCTION. That is the whole point:
/// a second PRODUCTION declaration would be a second truth source to drift against, which is exactly what
/// <c>RequiredEventTypes</c> would have been. A test-owned expectation compared against REAL mapper output
/// costs production nothing and still fails on addition, removal, rename or case change.
/// </para>
///
/// <para>
/// BEHAVIOUR, NOT SOURCE TEXT. Every value below comes from calling the real
/// <see cref="IOdooModelSyncAdapter.MapRecord"/> on the real adapters resolved through the real
/// <see cref="OdooAdapterRegistry"/>. Nothing here parses a file, regexes a literal, or re-implements mapping.
/// </para>
/// </summary>
public sealed class OdooEmittedEventTypeVocabularyTests
{
    private const string ConnectorId    = "aaaaaaaa-0000-0000-0000-000000000001";
    private const string OrganizationId = "11000000-0000-0000-0000-000000000001";

    /// <summary>A fixed timestamp, so no case depends on when the suite runs.</summary>
    private const string WriteDate = "2026-01-01 10:00:00";

    /// <summary>
    /// THE COMPLETE APPROVED ODOO EMITTED VOCABULARY — thirty-two identifiers, ORDINAL.
    ///
    /// <para>
    /// Changing a value here is a CONTRACT CHANGE, not a rename: events already carry the old spelling,
    /// downstream classification keys off it, and the ClickHouse projection reads it verbatim. Adding one
    /// means a new event family genuinely shipped; removing one means a family was retired on purpose.
    /// </para>
    /// </summary>
    private static readonly string[] ApprovedVocabulary =
    [
        "activity_created",
        "activity_done",
        "activity_overdue",
        "customer_snapshot",
        "delivery_done",
        "delivery_snapshot",
        "helpdesk_ticket_snapshot",
        "invoice_overdue",
        "invoice_paid",
        "invoice_posted",
        "invoice_snapshot",
        "journal_line_snapshot",
        "manufacturing_order_done",
        "manufacturing_order_snapshot",
        "opportunity_lost",
        "opportunity_snapshot",
        "partner_snapshot",
        "payment_received",
        "pos_order_paid",
        "pos_order_snapshot",
        "pricelist_item_snapshot",
        "pricelist_snapshot",
        "product_snapshot",
        "purchase_order_confirmed",
        "purchase_order_snapshot",
        "sale_order_cancelled",
        "sale_order_confirmed",
        "sale_order_created",
        "sale_order_line_snapshot",
        "stock_move_snapshot",
        "task_snapshot",
        "vendor_snapshot",
    ];

    /// <summary>
    /// One mapping case: a real model, a real record, and the event type the real adapter must produce.
    /// <paramref name="Conditional"/> marks the cases that select a branch, which is the subset the
    /// branch-routing Fact re-checks one at a time.
    /// </summary>
    private sealed record MappingCase(
        string Model,
        string Label,
        bool Conditional,
        string Expected,
        Dictionary<string, object?> Record);

    // Minimal record helper — only the fields a case actually needs. Every OdooRecordReader accessor
    // guards a missing key with a safe default, so a sparse record selects the DEFAULT branch predictably
    // rather than throwing or returning null.
    private static Dictionary<string, object?> MakeRecord(params (string Key, object? Value)[] fields)
    {
        var d = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var (k, v) in fields) d[k] = v;
        return d;
    }

    // Odoo returns many2one fields as [id, name].
    private static object M2O(int id, string name) => new object[] { id, name };

    /// <summary>
    /// THE SHARED CASE TABLE — 24 conditional branch cases plus 10 unconditional adapters = 34 invocations,
    /// producing exactly the 32 approved identifiers.
    ///
    /// <para>
    /// THE ARITHMETIC IS NOT A COINCIDENCE AND IS WORTH STATING. The 24 branch cases yield 23 distinct types
    /// (the two <c>crm.lead</c> truthy paths both yield <c>opportunity_snapshot</c>); the 10 unconditional
    /// adapters yield 9 distinct (<c>product.template</c> and <c>product.product</c> share
    /// <c>product_snapshot</c>); the two groups do not overlap. 23 + 9 = 32.
    /// </para>
    /// </summary>
    private static readonly MappingCase[] Cases =
    [
        // ── res.partner — rank ternary ────────────────────────────────────────
        new("res.partner", "customer_rank > 0", true, "customer_snapshot",
            MakeRecord(("id", 1), ("name", "Acme Trading"), ("write_date", WriteDate), ("customer_rank", 1))),
        new("res.partner", "customer_rank == 0 and supplier_rank > 0", true, "vendor_snapshot",
            MakeRecord(("id", 2), ("name", "Nordwind Supply"), ("write_date", WriteDate),
                       ("customer_rank", 0), ("supplier_rank", 1))),
        new("res.partner", "neither rank key present", true, "partner_snapshot",
            MakeRecord(("id", 3), ("name", "Unranked Contact"), ("write_date", WriteDate))),

        // ── sale.order — state switch ─────────────────────────────────────────
        new("sale.order", "state = cancel", true, "sale_order_cancelled",
            MakeRecord(("id", 10), ("name", "S00010"), ("state", "cancel"), ("write_date", WriteDate),
                       ("partner_id", M2O(1, "Acme Trading")), ("amount_total", 120.0))),
        new("sale.order", "state = sale", true, "sale_order_confirmed",
            MakeRecord(("id", 11), ("name", "S00011"), ("state", "sale"), ("write_date", WriteDate),
                       ("partner_id", M2O(1, "Acme Trading")), ("amount_total", 240.0))),
        new("sale.order", "state = draft (switch discard arm)", true, "sale_order_created",
            MakeRecord(("id", 12), ("name", "S00012"), ("state", "draft"), ("write_date", WriteDate),
                       ("partner_id", M2O(1, "Acme Trading")), ("amount_total", 360.0))),

        // ── crm.lead — IsMissing(active) || GetBool(active) ───────────────────
        // Two truthy paths, one per operand of the ||, and they must both be exercised: dropping the
        // IsMissing half would break every lead record that simply does not carry the field.
        new("crm.lead", "active key absent (IsMissing short-circuit)", true, "opportunity_snapshot",
            MakeRecord(("id", 20), ("name", "Warehouse refresh"), ("write_date", WriteDate))),
        new("crm.lead", "active = true (GetBool path)", true, "opportunity_snapshot",
            MakeRecord(("id", 21), ("name", "Fleet renewal"), ("write_date", WriteDate), ("active", true))),
        new("crm.lead", "active = false", true, "opportunity_lost",
            MakeRecord(("id", 22), ("name", "Lapsed enquiry"), ("write_date", WriteDate), ("active", false))),

        // ── account.move — four-way, in precedence order ──────────────────────
        new("account.move", "payment_state = paid", true, "invoice_paid",
            MakeRecord(("id", 30), ("name", "INV/2026/0030"), ("write_date", WriteDate),
                       ("state", "posted"), ("payment_state", "paid"))),
        // The due date is deliberately far in the past, so this case can never become time-fragile.
        new("account.move", "invoice_date_due in the past and not paid", true, "invoice_overdue",
            MakeRecord(("id", 31), ("name", "INV/2026/0031"), ("write_date", WriteDate),
                       ("state", "posted"), ("payment_state", "not_paid"),
                       ("invoice_date_due", "2020-01-01"))),
        new("account.move", "state = posted, no due date", true, "invoice_posted",
            MakeRecord(("id", 32), ("name", "INV/2026/0032"), ("write_date", WriteDate),
                       ("state", "posted"), ("payment_state", "not_paid"))),
        new("account.move", "neither paid, overdue nor posted", true, "invoice_snapshot",
            MakeRecord(("id", 33), ("name", "INV/2026/0033"), ("write_date", WriteDate), ("state", "draft"))),

        // ── mail.activity — state ternary chain ───────────────────────────────
        new("mail.activity", "state = overdue", true, "activity_overdue",
            MakeRecord(("id", 40), ("summary", "Chase delivery"), ("write_date", WriteDate),
                       ("state", "overdue"), ("res_model", "sale.order"), ("res_id", 10))),
        new("mail.activity", "state = done", true, "activity_done",
            MakeRecord(("id", 41), ("summary", "Confirm pricing"), ("write_date", WriteDate),
                       ("state", "done"), ("res_model", "sale.order"), ("res_id", 11))),
        new("mail.activity", "state = planned", true, "activity_created",
            MakeRecord(("id", 42), ("summary", "Prepare quote"), ("write_date", WriteDate),
                       ("state", "planned"), ("res_model", "sale.order"), ("res_id", 12))),

        // ── stock.picking ─────────────────────────────────────────────────────
        new("stock.picking", "state = done", true, "delivery_done",
            MakeRecord(("id", 50), ("name", "WH/OUT/0050"), ("state", "done"), ("write_date", WriteDate),
                       ("partner_id", M2O(1, "Acme Trading")))),
        new("stock.picking", "state = assigned", true, "delivery_snapshot",
            MakeRecord(("id", 51), ("name", "WH/OUT/0051"), ("state", "assigned"), ("write_date", WriteDate),
                       ("partner_id", M2O(1, "Acme Trading")))),

        // ── purchase.order ────────────────────────────────────────────────────
        new("purchase.order", "state = purchase", true, "purchase_order_confirmed",
            MakeRecord(("id", 60), ("name", "P00060"), ("state", "purchase"), ("write_date", WriteDate),
                       ("partner_id", M2O(2, "Nordwind Supply")), ("amount_total", 480.0))),
        new("purchase.order", "state = draft", true, "purchase_order_snapshot",
            MakeRecord(("id", 61), ("name", "P00061"), ("state", "draft"), ("write_date", WriteDate),
                       ("partner_id", M2O(2, "Nordwind Supply")), ("amount_total", 90.0))),

        // ── pos.order ─────────────────────────────────────────────────────────
        new("pos.order", "state = paid", true, "pos_order_paid",
            MakeRecord(("id", 70), ("name", "POS/0070"), ("state", "paid"), ("write_date", WriteDate),
                       ("amount_total", 18.5))),
        new("pos.order", "state = draft", true, "pos_order_snapshot",
            MakeRecord(("id", 71), ("name", "POS/0071"), ("state", "draft"), ("write_date", WriteDate),
                       ("amount_total", 24.0))),

        // ── mrp.production ────────────────────────────────────────────────────
        new("mrp.production", "state = done", true, "manufacturing_order_done",
            MakeRecord(("id", 80), ("name", "MO/0080"), ("state", "done"), ("write_date", WriteDate),
                       ("product_id", M2O(5, "Widget")), ("product_qty", 10.0))),
        new("mrp.production", "state = progress", true, "manufacturing_order_snapshot",
            MakeRecord(("id", 81), ("name", "MO/0081"), ("state", "progress"), ("write_date", WriteDate),
                       ("product_id", M2O(5, "Widget")), ("product_qty", 4.0))),

        // ── the ten adapters that emit exactly one family ─────────────────────
        new("product.template", "single family", false, "product_snapshot",
            MakeRecord(("id", 100), ("name", "Widget"), ("write_date", WriteDate), ("list_price", 9.5))),
        new("product.product", "single family", false, "product_snapshot",
            MakeRecord(("id", 101), ("name", "Widget / Blue"), ("write_date", WriteDate), ("list_price", 9.5))),
        new("product.pricelist", "single family", false, "pricelist_snapshot",
            MakeRecord(("id", 110), ("name", "Public Pricelist"), ("write_date", WriteDate))),
        new("product.pricelist.item", "single family", false, "pricelist_item_snapshot",
            MakeRecord(("id", 111), ("write_date", WriteDate), ("pricelist_id", M2O(110, "Public Pricelist")),
                       ("fixed_price", 8.0))),
        new("sale.order.line", "single family", false, "sale_order_line_snapshot",
            MakeRecord(("id", 120), ("name", "Widget"), ("write_date", WriteDate),
                       ("order_id", M2O(10, "S00010")), ("product_uom_qty", 2.0))),
        new("account.payment", "single family", false, "payment_received",
            MakeRecord(("id", 130), ("name", "PAY/0130"), ("write_date", WriteDate),
                       ("partner_id", M2O(1, "Acme Trading")), ("amount", 120.0))),
        new("account.move.line", "single family", false, "journal_line_snapshot",
            MakeRecord(("id", 140), ("name", "Revenue"), ("write_date", WriteDate),
                       ("move_id", M2O(30, "INV/2026/0030")), ("debit", 0.0), ("credit", 120.0))),
        new("stock.move", "single family", false, "stock_move_snapshot",
            MakeRecord(("id", 150), ("name", "Widget"), ("write_date", WriteDate),
                       ("product_id", M2O(5, "Widget")), ("product_uom_qty", 3.0))),
        new("project.task", "single family", false, "task_snapshot",
            MakeRecord(("id", 160), ("name", "Install rack"), ("write_date", WriteDate))),
        new("helpdesk.ticket", "single family", false, "helpdesk_ticket_snapshot",
            MakeRecord(("id", 170), ("name", "Label printer offline"), ("write_date", WriteDate))),
    ];

    private static string MapEventType(MappingCase c)
    {
        OdooAdapterRegistry.All.TryGetValue(c.Model, out var adapter).Should().BeTrue(
            "the production registry must resolve '{0}', or this case is testing nothing", c.Model);

        var evt = adapter!.MapRecord(c.Record, ConnectorId, OrganizationId, null, null);

        evt.Should().NotBeNull(
            "{0} ({1}) must map its record to an event; a null here would silently shrink the observed "
            + "vocabulary instead of failing", c.Model, c.Label);

        return evt!.EventType;
    }

    /// <summary>
    /// THE COMPLETE ODOO EMITTED VOCABULARY IS EXACTLY THE THIRTY-TWO APPROVED IDENTIFIERS.
    ///
    /// <para>
    /// NON-VACUITY IS ASSERTED, NOT ASSUMED. A vocabulary test that quietly stopped exercising an adapter
    /// would keep passing with a SMALLER observed set, so three things are proven before the comparison: the
    /// production registry still holds nineteen adapters, the case table covers exactly the registry's model
    /// names in BOTH directions, and every case actually mapped. A new production adapter fails the count; a
    /// removed one fails the key-set equality; a case whose model vanished fails resolution.
    /// </para>
    ///
    /// <para>
    /// THE COMPARISON IS ORDERED AND ORDINAL ON PURPOSE. Sorting both sides with
    /// <see cref="StringComparer.Ordinal"/> and comparing element by element fails on addition, removal,
    /// rename AND case change — <c>Sale_Order_Created</c> is a different identifier, never a spelling of
    /// <c>sale_order_created</c>.
    /// </para>
    /// </summary>
    [Fact]
    public void OdooAdapters_EmitOnlyTheApprovedEventTypeVocabulary()
    {
        OdooAdapterRegistry.All.Count.Should().Be(19,
            "the production Odoo adapter registry is pinned at nineteen model adapters; a new one must be "
            + "added to this test's case table in the same change, not discovered later");

        Cases.Select(c => c.Model).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)
            .Should().Equal(
                OdooAdapterRegistry.All.Keys.Order(StringComparer.Ordinal),
                "the case table must cover every registered production adapter and no phantom model — "
                + "equality in both directions is what makes a silently dropped adapter fail here");

        var emitted = Cases.Select(MapEventType).ToHashSet(StringComparer.Ordinal);

        emitted.Count.Should().Be(32,
            "the thirty-four mapping cases must produce exactly thirty-two distinct event types: the "
            + "twenty-four branch cases yield twenty-three (both crm.lead truthy paths share "
            + "opportunity_snapshot) and the ten single-family adapters yield nine (product.template and "
            + "product.product share product_snapshot)");

        emitted.Order(StringComparer.Ordinal).Should().Equal(
            ApprovedVocabulary.Order(StringComparer.Ordinal),
            "Odoo's emitted event-type vocabulary is a downstream contract: ClickHouse projects "
            + "payload._source_event_type as event_type, so an addition, removal, rename or case change "
            + "re-identifies events that are already stored under the old spelling");
    }

    /// <summary>
    /// EVERY CONDITIONAL BRANCH ROUTES TO ITS OWN EVENT TYPE.
    ///
    /// <para>
    /// WHY SET EQUALITY IS NOT ENOUGH, AND THIS FACT IS NOT DECORATIVE. Transposing two arms of one switch —
    /// <c>"cancel" =&gt; "sale_order_confirmed"</c> and <c>"sale" =&gt; "sale_order_cancelled"</c> — leaves the
    /// emitted SET completely unchanged, so the vocabulary Fact above passes. Every cancelled order would be
    /// reported as confirmed. Only a per-branch assertion sees it, which is why each of the twenty-four
    /// branch cases is checked individually and the message names the model and the branch.
    /// </para>
    /// </summary>
    [Fact]
    public void EachConditionalOdooAdapter_MapsItsDocumentedBranchToItsOwnEventType()
    {
        var conditional = Cases.Where(c => c.Conditional).ToList();

        conditional.Should().HaveCount(24,
            "nine conditional adapters contribute twenty-four branch cases; a branch added to production "
            + "without a case here would go unchecked");

        foreach (var c in conditional)
        {
            MapEventType(c).Should().Be(c.Expected,
                "{0} with {1} must emit {2}; a branch re-pointed at another already-approved identifier "
                + "leaves the vocabulary set intact and is invisible to anything but this assertion",
                c.Model, c.Label, c.Expected);
        }
    }
}
