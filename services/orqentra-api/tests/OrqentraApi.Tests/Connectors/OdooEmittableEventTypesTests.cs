using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using FluentAssertions;
using OrqentraApi.Connectors.Framework;
using OrqentraApi.Connectors.Framework.EventTypeCoverage;
using OrqentraApi.Connectors.Odoo;
using OrqentraApi.Connectors.Odoo.Adapters;

namespace OrqentraApi.Tests.Connectors;

/// <summary>
/// RUNTIME EVENT-TYPE H1a — EVERY ODOO ADAPTER'S <c>EmittableEventTypes</c> IS EXACTLY WHAT ITS MAPPER CAN EMIT, AND A
/// FROZEN PLAN'S PRODUCIBLE SET IS THE UNION OF ITS ADAPTERS' SETS.
///
/// <para>
/// WHY THIS IS THE CODE-EVOLUTION GATE. After E6, a mapper that starts emitting a type no connector declared would be
/// refused event by event into the DLQ. H1 refuses the RUN instead, from <c>EmittableEventTypes</c> — so that metadata
/// must never lag the mapper. Three independent proofs:
/// </para>
/// <list type="number">
///   <item>BEHAVIOUR, BOTH DIRECTIONS: the real <c>MapRecord</c> over the vocabulary test's branch case table yields
///   EXACTLY each adapter's set — a branch whose type is missing from the set fails, and a set entry no case can
///   produce fails.</item>
///   <item>BEHAVIOUR, EXPLORATORY: thousands of generated records per adapter (every branch key, a pool of plausible and
///   implausible values) never produce a type outside the adapter's set — a NEW branch the case table does not know
///   about still has to stay inside the set, or this fails.</item>
///   <item>SOURCE, DEFENCE IN DEPTH: the catalog entries each adapter class's mapper code SELECTS equal its set, and no
///   adapter constructs an entry of its own. A source scan proves which entries the code names, not what it does at
///   runtime — it backs up, never replaces, the behavioural proofs.</item>
/// </list>
/// </summary>
public sealed class OdooEmittableEventTypesTests
{
    private const string ConnectorId = "aaaaaaaa-0000-0000-0000-000000000001";
    private const string OrganizationId = "11000000-0000-0000-0000-000000000001";

    private static IReadOnlyDictionary<string, IOdooModelSyncAdapter> Registry => OdooAdapterRegistry.All;

    private static string[] Emittable(IOdooModelSyncAdapter adapter)
        => adapter.EmittableEventTypes.Select(e => e.EventType).Order(StringComparer.Ordinal).ToArray();

    // ── the per-adapter set ────────────────────────────────────────────────────

    [Fact]
    public void EveryProductionAdapter_DeclaresANonEmptySetOfDistinctCatalogEntries()
    {
        Registry.Count.Should().Be(19, "anti-vacuity: the production registry is pinned at nineteen adapters");
        var catalog = OdooEventTypes.All.ToHashSet();

        foreach (var (model, adapter) in Registry)
        {
            adapter.EmittableEventTypes.Should().NotBeNullOrEmpty("{0} must list what its mapper can emit", model);
            adapter.EmittableEventTypes.Should().OnlyHaveUniqueItems("{0}", model);
            adapter.EmittableEventTypes.Should().OnlyContain(e => catalog.Contains(e),
                "{0}: every emittable entry is the catalog's own instance — never a second copy", model);
        }
    }

    [Fact]
    public void MapperBehaviour_OverTheBranchCaseTable_YieldsExactlyEachAdaptersSet_BothDirections()
    {
        var cases = OdooEmittedEventTypeVocabularyTests.MappingCasesForCoverage;
        cases.Select(c => c.Model).Distinct().Order(StringComparer.Ordinal)
            .Should().Equal(Registry.Keys.Order(StringComparer.Ordinal), "the case table covers every adapter");

        using var scope = new FluentAssertions.Execution.AssertionScope();
        foreach (var (model, adapter) in Registry)
        {
            var observed = cases.Where(c => c.Model == model)
                .Select(c =>
                {
                    var evt = adapter.MapRecord(c.Record, ConnectorId, OrganizationId, null, null);
                    evt.Should().NotBeNull("{0} ({1}) must map", model, c.Label);
                    return evt!.EventType;
                })
                .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();

            observed.Should().Equal(Emittable(adapter),
                "{0}: a mapper branch whose type is not in EmittableEventTypes would be emitted undeclared-by-design; "
                + "a listed type no branch produces would force connectors to over-declare for nothing", model);
        }
    }

    [Fact]
    public void GeneratedRecords_NeverEscapeTheAdaptersSet()
    {
        var cases = OdooEmittedEventTypeVocabularyTests.MappingCasesForCoverage;

        // Every key any branch case uses, plus each value those cases use, plus values a mapper might branch on.
        var keys = cases.SelectMany(c => c.Record.Keys).Distinct(StringComparer.Ordinal)
            .Concat(new[] { "state", "payment_state", "active", "customer_rank", "supplier_rank", "invoice_date_due", "move_type" })
            .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
        var pool = cases.SelectMany(c => c.Record.Values)
            .Concat(new object?[]
            {
                null, true, false, 0, 1, 7, -1, 0.0, 12.5, "", " ", "draft", "sent", "sale", "done", "cancel", "paid",
                "posted", "overdue", "today", "planned", "purchase", "progress", "assigned", "confirmed", "waiting",
                "not_paid", "in_payment", "partial", "reversed", "invoicing_legacy", "out_invoice", "in_invoice",
                "2020-01-01", "2999-12-31", "2026-01-01 10:00:00", "not a date", new object[] { 1, "X" }, new object[0],
            })
            .ToArray();

        var random = new Random(20261001);   // deterministic: the same records every run
        using var scope = new FluentAssertions.Execution.AssertionScope();
        foreach (var (model, adapter) in Registry)
        {
            var allowed = Emittable(adapter).ToHashSet(StringComparer.Ordinal);
            var mapped = 0;
            for (var i = 0; i < 3000; i++)
            {
                var record = new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["id"] = i + 1, ["name"] = "R" + i, ["write_date"] = "2026-01-01 10:00:00",
                };
                foreach (var key in keys)
                {
                    if (key is "id" or "name" or "write_date") continue;
                    if (random.Next(3) == 0) continue;               // sometimes absent
                    record[key] = pool[random.Next(pool.Length)];
                }

                AdapterEvent? evt;
                try { evt = adapter.MapRecord(record, ConnectorId, OrganizationId, null, null); }
                catch (Exception) { continue; }                      // a throwing record emits nothing
                if (evt is null) continue;
                mapped++;
                allowed.Should().Contain(evt.EventType, "{0} emitted a type outside its EmittableEventTypes", model);
            }
            mapped.Should().BeGreaterThan(100, "anti-vacuity: {0} must actually map generated records", model);
        }
    }

    [Fact]
    public void SourceScan_EachAdapterClass_SelectsExactlyTheEntriesItDeclares_AndConstructsNone()
    {
        var source = StripComments(ReadSource("src/OrqentraApi/Connectors/Odoo/Adapters/OdooModelAdapters.cs"));

        source.Should().NotContain("new DeclarableEventType", "adapters select catalog entries; they never mint one");
        source.Should().NotMatchRegex(@"\bDefine\(", "the catalog's factory belongs to OdooEventTypes only");

        var memberOf = typeof(OdooEventTypes).GetFields(BindingFlags.Public | BindingFlags.Static)
            .Where(f => f.FieldType == typeof(DeclarableEventType))
            .ToDictionary(f => (DeclarableEventType)f.GetValue(null)!, f => f.Name);

        var classes = Regex.Matches(source, @"public sealed class (\w+) : OdooAdapterBase");
        classes.Count.Should().Be(19, "anti-vacuity: every adapter class is scanned");

        using var scope = new FluentAssertions.Execution.AssertionScope();
        for (var i = 0; i < classes.Count; i++)
        {
            var start = classes[i].Index;
            var end = i + 1 < classes.Count ? classes[i + 1].Index : source.IndexOf("public static class OdooAdapterRegistry", StringComparison.Ordinal);
            var body = source[start..end];
            var className = classes[i].Groups[1].Value;

            // The declaration line itself is excluded, or this would compare the set with itself.
            var mapperCode = string.Join("\n", body.Split('\n').Where(l => !l.Contains("EmittableEventTypes", StringComparison.Ordinal)));
            var selected = Regex.Matches(mapperCode, @"OdooEventTypes\.(\w+)").Select(m => m.Groups[1].Value)
                .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();

            var adapter = Registry.Values.Single(a => a.GetType().Name == className);
            var declared = adapter.EmittableEventTypes.Select(e => memberOf[e]).Order(StringComparer.Ordinal).ToArray();

            selected.Should().NotBeEmpty("anti-vacuity: {0}'s mapper must select catalog entries", className);
            selected.Should().Equal(declared, "{0}: the entries its mapper code names must be exactly its EmittableEventTypes", className);
        }
    }

    // ── the catalog relationship ───────────────────────────────────────────────

    [Fact]
    public void TheUnionOverAllProductionAdapters_IsExactlyTheCatalog_AndEveryCatalogEntryHasAnOwner()
    {
        var union = Registry.Values.SelectMany(a => a.EmittableEventTypes).Distinct().ToHashSet();

        union.Select(e => e.EventType).Order(StringComparer.Ordinal)
            .Should().Equal(OdooEventTypes.All.Select(e => e.EventType).Order(StringComparer.Ordinal),
                "today every catalog identifier is emitted by some production adapter; a catalog-only entry would "
                + "need this invariant changed deliberately, never silently");

        // Ownership is behavioural, not by name: each catalog entry belongs to exactly the adapters whose mapper
        // produced it in the branch case table (already proven equal to EmittableEventTypes above).
        foreach (var entry in OdooEventTypes.All)
        {
            var owners = Registry.Where(kv => kv.Value.EmittableEventTypes.Contains(entry)).Select(kv => kv.Key).ToArray();
            owners.Should().NotBeEmpty("{0}", entry.EventType);
            if (entry.EventType != "product_snapshot")
                owners.Should().HaveCount(1, "{0} is emitted by exactly one model", entry.EventType);
            else
                owners.Order(StringComparer.Ordinal).Should().Equal("product.product", "product.template");
        }
    }

    // ── the frozen-plan calculation ────────────────────────────────────────────

    private static string[] ProducibleFor(params string[] models)
    {
        var calculation = OdooProducibleEventTypes.ForFrozenPlan(models);
        calculation.Producible.IsDetermined.Should().BeTrue();
        return calculation.Producible.EventTypes!.Order(StringComparer.Ordinal).ToArray();
    }

    [Fact]
    public void OneSupportedModel_ProducesExactlyItsAdaptersSet()
        => ProducibleFor("account.move").Should().Equal("invoice_overdue", "invoice_paid", "invoice_posted", "invoice_snapshot");

    [Fact]
    public void SeveralModels_ProduceTheUnion_AndDuplicatesCollapse()
    {
        ProducibleFor("crm.lead", "stock.picking", "crm.lead")
            .Should().Equal("delivery_done", "delivery_snapshot", "opportunity_lost", "opportunity_snapshot");
        ProducibleFor("product.template", "product.product").Should().Equal("product_snapshot");
    }

    [Fact]
    public void TheSaleOrderFallbackPlan_ProducesExactlyTheThreeSaleOrderTypes()
    {
        // Sync and backfill fall back to ["sale.order"] when no usable snapshot exists; the sale.order ADAPTER owns
        // that vocabulary — nothing in the framework hard-codes it.
        ProducibleFor("sale.order").Should().Equal("sale_order_cancelled", "sale_order_confirmed", "sale_order_created");
    }

    [Fact]
    public void TheAuditedFourteenModelPlan_ProducesExactlyTheTwentyFourDeclaredTypes()
    {
        // The latest snapshot's 17 recommended ∧ accessible models (audit of b7b42c92…), three of which have no adapter.
        string[] plan =
        [
            "crm.lead", "account.move", "account.move.line", "account.payment", "stock.picking", "stock.move",
            "stock.move.line", "stock.quant", "product.product", "product.template", "product.pricelist",
            "product.pricelist.item", "calendar.event", "mail.activity", "res.partner", "sale.order", "sale.order.line",
        ];

        var calculation = OdooProducibleEventTypes.ForFrozenPlan(plan);

        calculation.UnsupportedModels.Should().Equal("stock.move.line", "stock.quant", "calendar.event");
        calculation.Producible.EventTypes!.Order(StringComparer.Ordinal).Should().Equal(
            "activity_created", "activity_done", "activity_overdue", "customer_snapshot", "delivery_done",
            "delivery_snapshot", "invoice_overdue", "invoice_paid", "invoice_posted", "invoice_snapshot",
            "journal_line_snapshot", "opportunity_lost", "opportunity_snapshot", "partner_snapshot", "payment_received",
            "pricelist_item_snapshot", "pricelist_snapshot", "product_snapshot", "sale_order_cancelled",
            "sale_order_confirmed", "sale_order_created", "sale_order_line_snapshot", "stock_move_snapshot",
            "vendor_snapshot");
        calculation.Producible.EventTypes!.Count.Should().Be(24, "never the 32-type catalog");
    }

    [Fact]
    public void AnExplicitBackfillPlan_IsCalculatedExactlyAsSupplied_EvenOutsideTheRecommendedSet()
    {
        // D-H1-4: explicit entities are honoured as requested — here two models the audited snapshot does not
        // recommend. The calculation must count them, never filter them through discovery.
        ProducibleFor("helpdesk.ticket", "purchase.order")
            .Should().Equal("helpdesk_ticket_snapshot", "purchase_order_confirmed", "purchase_order_snapshot");
    }

    [Fact]
    public void AnUnsupportedModel_ContributesNothing_ButIsListed_BecauseExecutionSkipsIt()
    {
        var calculation = OdooProducibleEventTypes.ForFrozenPlan(new[] { "calendar.event", "sale.order", "x_custom.model" });

        calculation.Producible.EventTypes!.Order(StringComparer.Ordinal)
            .Should().Equal("sale_order_cancelled", "sale_order_confirmed", "sale_order_created");
        calculation.UnsupportedModels.Should().Equal("calendar.event", "x_custom.model");
    }

    [Fact]
    public void BothEmittingPaths_SkipAModelWithoutAnAdapter_BeforeAnyMapping()
    {
        // What makes "unsupported contributes nothing" true: both emitting paths resolve the adapter first and
        // `continue` past a model with none. Source evidence, pinned so the calculation's premise cannot rot.
        foreach (var path in new[]
                 {
                     "src/OrqentraApi/Connectors/Odoo/OdooModelSyncOrchestrator.cs",
                     "src/OrqentraApi/Connectors/Odoo/OdooBackfillExecutor.cs",
                 })
        {
            var code = StripComments(ReadSource(path));
            Regex.IsMatch(code, @"if \(!OdooAdapterRegistry\.TryGet\(modelName, out var adapter\)\)\s*\{[^{}]*(\{[^{}]*\}[^{}]*)*continue;\s*\}")
                .Should().BeTrue("{0} must skip (continue) a model with no adapter before mapping it", path);
        }
    }

    [Fact]
    public void AnEmptyPlan_IsADeterminedEmptySet()
    {
        var calculation = OdooProducibleEventTypes.ForFrozenPlan(Array.Empty<string>());
        calculation.Producible.IsDetermined.Should().BeTrue();
        calculation.Producible.EventTypes.Should().BeEmpty();
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    public void ANullPlanOrABlankModel_IsPlanInvalid(string? badEntry)
    {
        OdooProducibleEventTypes.ForFrozenPlan(null).Producible.UndeterminableReason
            .Should().Be(ProducibleEventTypesUndeterminableReason.PlanInvalid);
        OdooProducibleEventTypes.ForFrozenPlan(new[] { "sale.order", badEntry! }).Producible.UndeterminableReason
            .Should().Be(ProducibleEventTypesUndeterminableReason.PlanInvalid);
    }

    [Fact]
    public void AnInconsistentAdapter_IsAdapterInconsistent_NeverAnEmptyOrCatalogAnswer()
    {
        var empty = new Dictionary<string, IOdooModelSyncAdapter>(StringComparer.Ordinal)
        {
            ["sale.order"] = new FakeAdapter("sale.order", Array.Empty<DeclarableEventType>()),
        };
        var foreign = new Dictionary<string, IOdooModelSyncAdapter>(StringComparer.Ordinal)
        {
            ["sale.order"] = new FakeAdapter("sale.order", new[] { new DeclarableEventType("not_in_catalog", "c", "s", "info", []) }),
        };

        OdooProducibleEventTypes.ForFrozenPlan(new[] { "sale.order" }, empty).Producible.UndeterminableReason
            .Should().Be(ProducibleEventTypesUndeterminableReason.AdapterInconsistent);
        OdooProducibleEventTypes.ForFrozenPlan(new[] { "sale.order" }, foreign).Producible.UndeterminableReason
            .Should().Be(ProducibleEventTypesUndeterminableReason.AdapterInconsistent);
    }

    [Fact]
    public void TheCoverageAuthority_OverTheLiveDeclaration_IsCoveredExactly_AndRefusesOneMissingType()
    {
        string[] live =
        [
            "customer_snapshot", "vendor_snapshot", "partner_snapshot", "product_snapshot", "pricelist_snapshot",
            "pricelist_item_snapshot", "sale_order_cancelled", "sale_order_confirmed", "sale_order_created",
            "sale_order_line_snapshot", "opportunity_snapshot", "opportunity_lost", "invoice_paid", "invoice_overdue",
            "invoice_posted", "invoice_snapshot", "payment_received", "journal_line_snapshot", "activity_overdue",
            "activity_done", "activity_created", "delivery_done", "delivery_snapshot", "stock_move_snapshot",
        ];
        string[] plan =
        [
            "crm.lead", "account.move", "account.move.line", "account.payment", "stock.picking", "stock.move",
            "product.product", "product.template", "product.pricelist", "product.pricelist.item", "mail.activity",
            "res.partner", "sale.order", "sale.order.line",
        ];
        static StrictEventTypeDeclaration Declare(IEnumerable<string> types)
            => StrictEventTypeDeclaration.Parse("[" + string.Join(",", types.Select(t => $"{{\"event_type\":\"{t}\"}}")) + "]");

        var producible = OdooProducibleEventTypes.ForFrozenPlan(plan).Producible;

        EventTypeCoverageAuthority.Evaluate(Declare(live), producible).Outcome.Should().Be(EventTypeCoverageOutcome.Covered);

        var adding = OdooProducibleEventTypes.ForFrozenPlan(plan.Append("helpdesk.ticket").ToArray()).Producible;
        var refused = EventTypeCoverageAuthority.Evaluate(Declare(live), adding);
        refused.Outcome.Should().Be(EventTypeCoverageOutcome.MissingDeclarationTypes,
            "a discovery refresh that adds a recommended model makes the next run under-covered until widened");
        refused.MissingEventTypes.Should().Equal("helpdesk_ticket_snapshot");
    }

    private sealed class FakeAdapter(string model, IReadOnlyList<DeclarableEventType> emittable) : IOdooModelSyncAdapter
    {
        public string ModelName => model;
        public string DomainName => "test";
        public string SyncKind => "snapshot";
        public IReadOnlyList<string> RequiredFields => [];
        public IReadOnlyList<string> OptionalFields => [];
        public bool SupportsIncrementalSync => false;
        public IReadOnlyList<DeclarableEventType> EmittableEventTypes => emittable;
        public IReadOnlyList<object[]>? BuildSearchDomain(DateTimeOffset? since) => null;
        public IReadOnlyList<string> BuildFieldList(IReadOnlySet<string> availableFields) => [];
        public AdapterEvent? MapRecord(IReadOnlyDictionary<string, object?> record, string connectorId,
            string organizationId, string? connectorTimezone, string? dateFormat) => null;
    }

    // ── helpers ────────────────────────────────────────────────────────────────

    private static string ReadSource(string relativePath) => File.ReadAllText(Path.Combine(ApiRoot(), relativePath));

    private static string ApiRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, "src", "OrqentraApi")))
            dir = dir.Parent;
        dir.Should().NotBeNull();
        return dir!.FullName;
    }

    private static string StripComments(string source)
    {
        var withoutBlock = Regex.Replace(source, @"/\*.*?\*/", "", RegexOptions.Singleline);
        return Regex.Replace(withoutBlock, @"//.*?$", "", RegexOptions.Multiline);
    }
}
