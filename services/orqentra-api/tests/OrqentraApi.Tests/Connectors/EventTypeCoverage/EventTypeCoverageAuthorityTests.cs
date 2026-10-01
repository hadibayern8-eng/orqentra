using System;
using System.Collections.Generic;
using System.Linq;
using FluentAssertions;
using OrqentraApi.Connectors.Framework.EventTypeCoverage;
using OrqentraTools.EventTypeDeclarationPreflight;

namespace OrqentraApi.Tests.Connectors.EventTypeCoverage;

/// <summary>
/// RUNTIME EVENT-TYPE H1a — the source-neutral coverage authority and the strict declaration it reads.
///
/// <para>
/// THE RULE: <c>Producible ⊆ Declared</c>, ordinal. Over-declaration is covered; any producible type missing is not;
/// an unusable declaration and an undeterminable plan are never covered. Precedence is frozen:
/// UnusableDeclaration, UnableToDetermineCoverage, MissingDeclarationTypes, Covered.
/// </para>
/// </summary>
public sealed class EventTypeCoverageAuthorityTests
{
    private static StrictEventTypeDeclaration Declared(params string[] eventTypes)
        => StrictEventTypeDeclaration.Parse(
            "[" + string.Join(",", eventTypes.Select(t => "{\"event_type\":" + System.Text.Json.JsonSerializer.Serialize(t)
                + ",\"default_category\":\"c\",\"default_subcategory\":\"s\",\"default_severity\":\"info\"}")) + "]");

    private static ProducibleEventTypes Producible(params string[] eventTypes) => ProducibleEventTypes.Determined(eventTypes);

    // ── subset semantics ───────────────────────────────────────────────────────

    [Fact]
    public void AnEmptyProducibleSet_IsCovered_ByAnyUsableDeclaration()
    {
        // A plan that selects no model (a sync whose discovery plan recommends nothing) emits nothing.
        EventTypeCoverageAuthority.Evaluate(Declared("sale_order_created"), Producible())
            .Outcome.Should().Be(EventTypeCoverageOutcome.Covered);
    }

    [Fact]
    public void AnExactMatch_IsCovered()
    {
        var result = EventTypeCoverageAuthority.Evaluate(
            Declared("sale_order_created", "sale_order_confirmed"), Producible("sale_order_confirmed", "sale_order_created"));

        result.Outcome.Should().Be(EventTypeCoverageOutcome.Covered);
        result.IsCovered.Should().BeTrue();
        result.MissingEventTypes.Should().BeEmpty();
    }

    [Fact]
    public void AProducibleSubset_IsCovered_AndExtraDeclaredTypesAreAllowed()
    {
        EventTypeCoverageAuthority.Evaluate(
                Declared("sale_order_created", "sale_order_confirmed", "sale_order_cancelled", "invoice_paid"),
                Producible("sale_order_created"))
            .Outcome.Should().Be(EventTypeCoverageOutcome.Covered, "over-declaration is the safe direction");
    }

    [Fact]
    public void OneMissingProducibleType_IsMissingDeclarationTypes_NamingExactlyThatType()
    {
        var result = EventTypeCoverageAuthority.Evaluate(
            Declared("sale_order_created"), Producible("sale_order_created", "sale_order_cancelled"));

        result.Outcome.Should().Be(EventTypeCoverageOutcome.MissingDeclarationTypes);
        result.IsCovered.Should().BeFalse();
        result.MissingEventTypes.Should().Equal("sale_order_cancelled");
    }

    [Fact]
    public void SeveralMissingTypes_AreReturnedOrdinalSorted_Deterministically()
    {
        var result = EventTypeCoverageAuthority.Evaluate(
            Declared("partner_snapshot"),
            Producible("vendor_snapshot", "Customer_snapshot", "customer_snapshot", "activity_done", "partner_snapshot"));

        result.MissingEventTypes.Should().Equal(
            new[] { "Customer_snapshot", "activity_done", "customer_snapshot", "vendor_snapshot" },
            "ordinal order: uppercase code units sort before lowercase, and the order never depends on input order");

        EventTypeCoverageAuthority.Evaluate(
                Declared("partner_snapshot"),
                Producible("activity_done", "vendor_snapshot", "customer_snapshot", "Customer_snapshot"))
            .MissingEventTypes.Should().Equal(result.MissingEventTypes);
    }

    // ── ordinal: no normalization of any kind ──────────────────────────────────

    [Theory]
    [InlineData("Sale_Order_Created")]          // case
    [InlineData("SALE_ORDER_CREATED")]          // case
    [InlineData("sale_order_created ")]         // trailing whitespace
    [InlineData(" sale_order_created")]         // leading whitespace
    [InlineData("sale_order_created\u200B")]    // zero-width space
    [InlineData("sale_order_creat\u00E9d")]     // precomposed é
    [InlineData("sale_order_create\u0301d")]    // combining acute (a different code-unit sequence)
    [InlineData("sale-order-created")]          // alias spelling
    public void ANearMatchDeclaration_DoesNotCoverTheExactProducibleType(string nearMatch)
    {
        var result = EventTypeCoverageAuthority.Evaluate(Declared(nearMatch), Producible("sale_order_created"));

        result.Outcome.Should().Be(EventTypeCoverageOutcome.MissingDeclarationTypes);
        result.MissingEventTypes.Should().Equal("sale_order_created");
    }

    [Fact]
    public void AnExactNonAsciiIdentifier_IsCoveredOnlyByTheSameCodeUnits()
    {
        EventTypeCoverageAuthority.Evaluate(Declared("café_snapshot"), Producible("café_snapshot"))
            .Outcome.Should().Be(EventTypeCoverageOutcome.Covered);
        EventTypeCoverageAuthority.Evaluate(Declared("cafe\u0301_snapshot"), Producible("café_snapshot"))
            .Outcome.Should().Be(EventTypeCoverageOutcome.MissingDeclarationTypes, "no Unicode normalization");
    }

    [Fact]
    public void DuplicateDeclarations_DoNotChangeMembership()
    {
        var once = Declared("sale_order_created");
        var thrice = Declared("sale_order_created", "sale_order_created", "sale_order_created");

        thrice.DeclaredEventTypes.Should().BeEquivalentTo(once.DeclaredEventTypes);
        EventTypeCoverageAuthority.Evaluate(thrice, Producible("sale_order_created", "sale_order_cancelled"))
            .MissingEventTypes.Should().Equal(new[] { "sale_order_cancelled" }, "a repeated entry never widens anything");
    }

    // ── unusable declaration and undeterminable plan ───────────────────────────

    [Theory]
    [InlineData(null)]
    [InlineData("[]")]
    [InlineData("{}")]
    [InlineData("[{}]")]
    [InlineData("[{\"event_type\":\"   \"}]")]
    public void AnUnusableDeclaration_IsNeverCovered_EvenForAnEmptyPlan(string? stored)
    {
        var result = EventTypeCoverageAuthority.Evaluate(StrictEventTypeDeclaration.Parse(stored), Producible());

        result.Outcome.Should().Be(EventTypeCoverageOutcome.UnusableDeclaration,
            "there is no 'empty = allow all' — an empty or broken declaration covers nothing");
        result.DeclarationDefect.Should().NotBeNull();
        result.MissingEventTypes.Should().BeEmpty();
    }

    [Fact]
    public void AnUndeterminablePlan_IsUnableToDetermineCoverage_NeverCovered()
    {
        var result = EventTypeCoverageAuthority.Evaluate(
            Declared("sale_order_created"),
            ProducibleEventTypes.Undeterminable(ProducibleEventTypesUndeterminableReason.AdapterInconsistent));

        result.Outcome.Should().Be(EventTypeCoverageOutcome.UnableToDetermineCoverage);
        result.UndeterminableReason.Should().Be(ProducibleEventTypesUndeterminableReason.AdapterInconsistent);
        result.IsCovered.Should().BeFalse();
    }

    [Fact]
    public void Precedence_UnusableDeclarationWins_OverAnUndeterminablePlan()
    {
        EventTypeCoverageAuthority.Evaluate(
                StrictEventTypeDeclaration.Parse("[]"),
                ProducibleEventTypes.Undeterminable(ProducibleEventTypesUndeterminableReason.PlanInvalid))
            .Outcome.Should().Be(EventTypeCoverageOutcome.UnusableDeclaration);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void ABlankProducibleIdentifier_IsAnAdapterInconsistency_NotASetMember(string blank)
    {
        var producible = ProducibleEventTypes.Determined(new[] { "sale_order_created", blank });

        producible.IsDetermined.Should().BeFalse();
        producible.UndeterminableReason.Should().Be(ProducibleEventTypesUndeterminableReason.AdapterInconsistent);
    }

    // ── the strict declaration: one semantics with validate and the preflight ──

    /// <summary>
    /// THE SHARED VECTOR TABLE. The expected defects are validate's closed codes
    /// (<c>parseStoredDeclaration</c>: not_array, empty, entry_not_object, event_type_missing, event_type_not_string,
    /// event_type_blank), in validate's precedence — the first offending entry decides.
    /// </summary>
    public static IEnumerable<object?[]> DeclarationVectors() => new List<object?[]>
    {
        new object?[] { null, EventTypeDeclarationDefect.NotArray },
        new object?[] { "", EventTypeDeclarationDefect.NotArray },
        new object?[] { "not json", EventTypeDeclarationDefect.NotArray },
        new object?[] { "null", EventTypeDeclarationDefect.NotArray },
        new object?[] { "{}", EventTypeDeclarationDefect.NotArray },
        new object?[] { "\"sale_order_created\"", EventTypeDeclarationDefect.NotArray },
        new object?[] { "42", EventTypeDeclarationDefect.NotArray },
        new object?[] { "[]", EventTypeDeclarationDefect.Empty },
        new object?[] { "[1]", EventTypeDeclarationDefect.EntryNotObject },
        new object?[] { "[null]", EventTypeDeclarationDefect.EntryNotObject },
        new object?[] { "[[]]", EventTypeDeclarationDefect.EntryNotObject },
        new object?[] { "[\"sale_order_created\"]", EventTypeDeclarationDefect.EntryNotObject },
        new object?[] { "[{}]", EventTypeDeclarationDefect.EventTypeMissing },
        new object?[] { "[{\"eventType\":\"sale_order_created\"}]", EventTypeDeclarationDefect.EventTypeMissing },
        new object?[] { "[{\"event_type\":1}]", EventTypeDeclarationDefect.EventTypeNotString },
        new object?[] { "[{\"event_type\":null}]", EventTypeDeclarationDefect.EventTypeNotString },
        new object?[] { "[{\"event_type\":[\"sale_order_created\"]}]", EventTypeDeclarationDefect.EventTypeNotString },
        new object?[] { "[{\"event_type\":\"\"}]", EventTypeDeclarationDefect.EventTypeBlank },
        new object?[] { "[{\"event_type\":\" \\t\\n\"}]", EventTypeDeclarationDefect.EventTypeBlank },
        new object?[] { "[{\"event_type\":\"\\u0085\"}]", EventTypeDeclarationDefect.EventTypeBlank },
        new object?[] { "[{\"event_type\":\"\\u00a0\\u3000\"}]", EventTypeDeclarationDefect.EventTypeBlank },
        new object?[] { "[{\"event_type\":\"sale_order_created\"},{}]", EventTypeDeclarationDefect.EventTypeMissing },
        new object?[] { "[{\"event_type\":\"sale_order_created\"},{\"event_type\":\"\"}]", EventTypeDeclarationDefect.EventTypeBlank },
        new object?[] { "[{\"event_type\":\"sale_order_created\"}]", null },
        new object?[] { "[{\"event_type\":\"sale_order_created\"},{\"event_type\":\"sale_order_created\"}]", null },
        new object?[] { "[{\"event_type\":\"sale_order_created\",\"default_category\":7}]", null },
    };

    [Theory]
    [MemberData(nameof(DeclarationVectors))]
    public void TheStrictDeclaration_ProducesValidatesClosedDefect(string? stored, EventTypeDeclarationDefect? expected)
    {
        var parsed = StrictEventTypeDeclaration.Parse(stored);

        parsed.Defect.Should().Be(expected);
        parsed.IsUsable.Should().Be(expected is null);
        if (expected is null) parsed.DeclaredEventTypes.Should().Equal(new[] { "sale_order_created" });
        else parsed.DeclaredEventTypes.Should().BeNull();
    }

    [Theory]
    [MemberData(nameof(DeclarationVectors))]
    public void TheStrictDeclaration_AgreesWithTheDeclarationPreflight_OnUsability(string? stored, EventTypeDeclarationDefect? expected)
    {
        _ = expected;
        var preflight = DeclarationClassifier.ForRegisteredAdapters().Classify("odoo", stored);
        var preflightUsable = preflight.Status is not (DeclarationStatus.Malformed or DeclarationStatus.LegacyEmpty);

        StrictEventTypeDeclaration.Parse(stored).IsUsable.Should().Be(preflightUsable,
            "the coverage guard and the data gate must agree on what a usable declaration is");
    }

    [Fact]
    public void CaseVariantDeclarations_StayDistinctMembers_AndEachCoversOnlyItself()
    {
        var parsed = StrictEventTypeDeclaration.Parse(
            "[{\"event_type\":\"SALE_ORDER_CREATED\"},{\"event_type\":\"sale_order_created\"},{\"event_type\":\"Sale_Order_Created\"}]");

        parsed.DeclaredEventTypes!.Should().HaveCount(3, "only EXACT duplicates collapse; a case variant is another identifier");
        EventTypeCoverageAuthority.Evaluate(parsed, Producible("sale_order_created", "SALE_ORDER_CREATED"))
            .Outcome.Should().Be(EventTypeCoverageOutcome.Covered);
        EventTypeCoverageAuthority.Evaluate(
                StrictEventTypeDeclaration.Parse("[{\"event_type\":\"SALE_ORDER_CREATED\"},{\"event_type\":\"sale_order_created\"}]"),
                Producible("Sale_Order_Created"))
            .MissingEventTypes.Should().Equal(new[] { "Sale_Order_Created" });
    }

    [Fact]
    public void TheStrictDeclaration_KeepsIdentifiersExactly()
    {
        var parsed = StrictEventTypeDeclaration.Parse(
            "[{\"event_type\":\" Sale_Order_Created \"},{\"event_type\":\"sale_order_created\"}]");

        parsed.DeclaredEventTypes!.Order(StringComparer.Ordinal)
            .Should().Equal(" Sale_Order_Created ", "sale_order_created");
    }

    // ── the closed refusal vocabulary (defined for H1b / H1c; returned by nothing yet) ──

    [Fact]
    public void TheRefusalVocabulary_IsTheApprovedCode_409_AndAConfigurationFault()
    {
        EventTypeCoverageRefusal.ErrorCode.Should().Be("CONNECTOR_EVENT_TYPE_COVERAGE_INCOMPLETE");
        EventTypeCoverageRefusal.ErrorCode.Should().NotBe("CONNECTOR_UNKNOWN_EVENT_TYPE",
            "D-H1-2: a run / configuration refusal never reuses the per-event pipeline code");
        EventTypeCoverageRefusal.HttpStatus.Should().Be(409);

        var missing = EventTypeCoverageAuthority.Evaluate(Declared("a_type"), Producible("b_type"));
        var unusable = EventTypeCoverageAuthority.Evaluate(StrictEventTypeDeclaration.Parse("[]"), Producible());
        var undeterminable = EventTypeCoverageAuthority.Evaluate(
            Declared("a_type"), ProducibleEventTypes.Undeterminable(ProducibleEventTypesUndeterminableReason.PlanInvalid));
        var covered = EventTypeCoverageAuthority.Evaluate(Declared("a_type"), Producible("a_type"));

        EventTypeCoverageRefusal.ReasonFor(missing).Should().Be("missing_types");
        EventTypeCoverageRefusal.ReasonFor(unusable).Should().Be("declaration_unusable");
        EventTypeCoverageRefusal.ReasonFor(undeterminable).Should().Be("coverage_undeterminable");
        EventTypeCoverageRefusal.ReasonFor(covered).Should().BeNull();

        foreach (var refused in new[] { missing, unusable, undeterminable })
            EventTypeCoverageRefusal.FaultKindFor(refused).Should().Be(EventTypeCoverageFaultKind.ConfigurationFault,
                "D-H1-5: a coverage defect is a configuration fault, never a source outage");
        EventTypeCoverageRefusal.FaultKindFor(covered).Should().Be(EventTypeCoverageFaultKind.None);
    }

    [Fact]
    public void TheResult_CarriesNoDeclarationJsonOrPlanDetail()
    {
        typeof(EventTypeCoverageResult).GetProperties().Select(p => p.Name).Order(StringComparer.Ordinal)
            .Should().Equal(
                new[] { "DeclarationDefect", "IsCovered", "MissingEventTypes", "Outcome", "UndeterminableReason" },
                "the API-safe result is closed: identifiers and closed codes only — no models, configuration, "
                + "URLs, credentials, field lists or stored JSON");
    }
}
