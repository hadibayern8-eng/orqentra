using System;
using System.Collections.Frozen;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using FluentAssertions;
using OrqentraApi.Connectors.Dynamics365BusinessCentral;
using OrqentraApi.Connectors.Framework;
using OrqentraApi.Connectors.Odoo.Adapters;
using static OrqentraApi.Tests.Connectors.Dynamics365BusinessCentral.BusinessCentralTestData;

namespace OrqentraApi.Tests.Connectors;

/// <summary>
/// THE DECLARABLE EVENT-TYPE CATALOG — its invariants, its single production source, and the structure that
/// keeps it single.
///
/// <para>
/// WHAT IS PINNED WHERE. Behaviour (what the real Odoo mappers emit, identifier AND metadata) is pinned by
/// <see cref="OdooEmittedEventTypeVocabularyTests"/> and Business Central's by its sync-mapping tests, both
/// against test-owned expectations. This class pins the CATALOG against the same test-owned vocabulary, proves
/// the descriptor invariants, and guards the ARCHITECTURE the behaviour tests cannot see: a mapper that re-typed
/// a catalog identifier as a literal would emit identical bytes, so only a structural assertion catches it.
/// </para>
/// </summary>
public sealed class ConnectorEventTypeCatalogTests
{
    // ── The Odoo catalog equals the test-owned approved vocabulary ─────────────

    [Fact]
    public void TheOdooCatalog_IsExactlyTheApprovedVocabulary_OneEntryPerIdentifier()
    {
        var identifiers = OdooEventTypes.All.Select(e => e.EventType).ToList();

        identifiers.Should().OnlyHaveUniqueItems("the catalog holds ONE entry per identifier, even when two "
            + "mapper paths emit it (product_snapshot, opportunity_snapshot)");
        identifiers.Order(StringComparer.Ordinal).Should().Equal(
            OdooEmittedEventTypeVocabularyTests.ApprovedOdooVocabulary.Order(StringComparer.Ordinal),
            "the declarable catalog must be exactly the test-owned approved vocabulary — no permitted "
            + "identifier the mappers cannot emit, and no emitted identifier a registration cannot declare");
    }

    [Fact]
    public void EveryOdooCatalogEntry_CarriesInfoSeverity_AndNoAiTags()
    {
        foreach (var entry in OdooEventTypes.All)
        {
            entry.DefaultSeverity.Should().Be("info", "{0}: every Odoo event already carried info", entry.EventType);
            entry.DefaultAiTags.Should().BeEmpty("{0}: no Odoo mapper emits tags", entry.EventType);
        }
    }

    // ── Descriptor invariants ──────────────────────────────────────────────────

    private static DeclarableEventType Entry(string eventType) => new(eventType, "commercial", "sales", "info", []);

    [Fact]
    public void ADescriptorCatalog_WithADuplicateIdentifier_IsRefusedAtConstruction()
    {
        var act = () => new ConnectorAdapterDescriptor
        {
            SourceSystem = "catalog_test",
            ConnectorType = "erp",
            Capabilities = ConnectorCapabilities.None,
            DeclarableEventTypes = [Entry("a_type"), Entry("b_type"), Entry("a_type")],
        };

        act.Should().Throw<ConnectorAdapterRegistrationException>()
            .WithMessage("*more than once*", "a malformed catalog is refused, never silently de-duplicated");
    }

    [Fact]
    public void ADescriptorCatalog_WithANullEntry_IsRefusedAtConstruction()
    {
        var act = () => new ConnectorAdapterDescriptor
        {
            SourceSystem = "catalog_test",
            ConnectorType = "erp",
            Capabilities = ConnectorCapabilities.None,
            DeclarableEventTypes = [Entry("a_type"), null!],
        };

        act.Should().Throw<ConnectorAdapterRegistrationException>();
    }

    [Fact]
    public void ARequiredTypeOutsideTheCatalog_IsRefusedAtConstruction_InEitherInitializerOrder()
    {
        var requiredFirst = () => new ConnectorAdapterDescriptor
        {
            SourceSystem = "catalog_test",
            ConnectorType = "erp",
            Capabilities = ConnectorCapabilities.None,
            RequiredEventTypes = new[] { "a_type", "outside" }.ToFrozenSet(StringComparer.Ordinal),
            DeclarableEventTypes = [Entry("a_type")],
        };
        var catalogFirst = () => new ConnectorAdapterDescriptor
        {
            SourceSystem = "catalog_test",
            ConnectorType = "erp",
            Capabilities = ConnectorCapabilities.None,
            DeclarableEventTypes = [Entry("a_type")],
            RequiredEventTypes = new[] { "a_type", "outside" }.ToFrozenSet(StringComparer.Ordinal),
        };

        requiredFirst.Should().Throw<ConnectorAdapterRegistrationException>().WithMessage("*outside*");
        catalogFirst.Should().Throw<ConnectorAdapterRegistrationException>().WithMessage("*outside*");
    }

    [Fact]
    public void ARequiredTypeDifferingOnlyInCase_IsOutsideTheCatalog()
    {
        var act = () => new ConnectorAdapterDescriptor
        {
            SourceSystem = "catalog_test",
            ConnectorType = "erp",
            Capabilities = ConnectorCapabilities.None,
            DeclarableEventTypes = [Entry("a_type")],
            RequiredEventTypes = new[] { "A_Type" }.ToFrozenSet(StringComparer.Ordinal),
        };

        act.Should().Throw<ConnectorAdapterRegistrationException>();
    }

    [Fact]
    public void TheRealDescriptors_SatisfyTheInvariants()
    {
        var odoo = OdooAdapter().Descriptor;
        odoo.RequiredEventTypes.Should().BeNull("Odoo's required minimum stays deliberately unset");
        odoo.DeclarableEventTypes.Should().BeSameAs(OdooEventTypes.All,
            "the descriptor publishes the ONE production catalog, never a copy");

        var bc = Adapter().Descriptor;
        bc.DeclarableEventTypes.Should().BeSameAs(BusinessCentralEventTypes.Declarable);
        bc.RequiredEventTypes.Should().BeSameAs(BusinessCentralEventTypes.Required);
        bc.RequiredEventTypes!.Should().BeSubsetOf(bc.DeclarableEventTypes!.Select(e => e.EventType));
    }

    // ── Ordinal membership, no normalization ───────────────────────────────────

    [Theory]
    [InlineData("sale_order_created", 0)]
    [InlineData("Sale_Order_Created", 1)]
    [InlineData(" sale_order_created", 1)]
    [InlineData("sale_order_created ", 1)]
    [InlineData("sale‐order_created", 1)]
    [InlineData("sale_order_created​", 1)]
    [InlineData("anything_else", 1)]
    public void CatalogMembership_IsOrdinal_WithNoNormalization(string declared, int expectedOutside)
    {
        OdooAdapter().Descriptor.CountUndeclarableEventTypes([declared]).Should().Be(expectedOutside);
    }

    [Fact]
    public void AnAdapterWithoutACatalog_LeavesMembershipUnchecked()
    {
        var descriptor = new ConnectorAdapterDescriptor
        {
            SourceSystem = "catalog_test",
            ConnectorType = "erp",
            Capabilities = ConnectorCapabilities.None,
        };

        descriptor.CountUndeclarableEventTypes(["anything", "at_all"]).Should().Be(0);
        descriptor.DeclarableEventTypeIdentifiers().Should().BeEmpty();
    }

    [Fact]
    public void ADeclarableEntry_IsImmutable_AndCopiesItsTags()
    {
        var tags = new List<string> { "one" };
        var entry = new DeclarableEventType("x_type", "commercial", "sales", "info", tags);

        tags.Add("two");

        entry.DefaultAiTags.Should().Equal("one");
        entry.DefaultAiTags.Should().NotBeAssignableTo<List<string>>();
    }

    // ── Business Central: one production source for identifier AND metadata ────

    [Fact]
    public void TheBusinessCentralMapper_SelectsTheCatalogEntries_AndTheirIdentifiersAreTheConstants()
    {
        BusinessCentralEventMapper.DefinitionFor(BusinessCentralSyncStream.SalesOrders)
            .Should().BeSameAs(BusinessCentralEventTypes.SalesOrderUpsertedDefinition);
        BusinessCentralEventMapper.DefinitionFor(BusinessCentralSyncStream.ItemLedgerEntries)
            .Should().BeSameAs(BusinessCentralEventTypes.InventoryLedgerEntryUpsertedDefinition);

        BusinessCentralEventTypes.SalesOrderUpsertedDefinition.EventType
            .Should().BeSameAs(BusinessCentralEventTypes.SalesOrderUpserted);
        BusinessCentralEventTypes.InventoryLedgerEntryUpsertedDefinition.EventType
            .Should().BeSameAs(BusinessCentralEventTypes.InventoryLedgerEntryUpserted);
    }

    [Fact]
    public void TheBusinessCentralMapper_ReTypesNoIdentifierOrMetadataLiteral()
    {
        var source = StripComments(ReadSource(
            "src/OrqentraApi/Connectors/Dynamics365BusinessCentral/BusinessCentralEventMapper.cs"));

        foreach (var literal in new[]
                 {
                     "\"sales_order_upserted\"", "\"inventory_ledger_entry_upserted\"",
                     "\"commercial\"", "\"inventory\"", "\"sales_order\"", "\"item_ledger_entry\"", "\"info\"",
                 })
        {
            source.Should().NotContain(literal,
                "the mapper reads identifier and metadata from the selected catalog entry, never a second copy");
        }

        source.Should().Contain("DefinitionFor", "anti-vacuity: the selection point must exist");
    }

    // ── Odoo: the mappers consume the catalog; nothing re-types it ─────────────

    [Fact]
    public void OdooModelAdapters_ReTypeNoApprovedIdentifier()
    {
        var source = StripComments(ReadSource("src/OrqentraApi/Connectors/Odoo/Adapters/OdooModelAdapters.cs"));

        source.Should().Contain("OdooEventTypes.", "anti-vacuity: the mappers must select catalog entries");

        foreach (var identifier in OdooEmittedEventTypeVocabularyTests.ApprovedOdooVocabulary)
        {
            source.Should().NotContain($"\"{identifier}\"",
                "a mapper that re-typed a catalog identifier would emit identical bytes today and drift tomorrow");
        }

        source.Should().NotContain("_preliminary_severity         = \"",
            "severity is read from the selected entry, never hard-coded");
    }

    [Fact]
    public void BuildBaseEvent_TakesTheCanonicalEntry_NotSeparateIdentifierAndMetadata()
    {
        var method = typeof(OdooAdapterBase).GetMethod(
            "BuildBaseEvent", BindingFlags.Static | BindingFlags.NonPublic);

        method.Should().NotBeNull();
        var parameters = method!.GetParameters();

        parameters.Should().ContainSingle(p => p.ParameterType == typeof(DeclarableEventType));
        parameters.Select(p => p.Name).Should().NotContain(new[] { "category", "subcategory", "severity" });
        parameters.Where(p => p.Name == "eventType").Should().OnlyContain(p => p.ParameterType == typeof(DeclarableEventType));
    }

    [Fact]
    public void TheVocabularyOracle_NeverReadsTheProductionCatalog()
    {
        var source = StripComments(ReadSource(
            "tests/OrqentraApi.Tests/Connectors/OdooEmittedEventTypeVocabularyTests.cs"));

        source.Should().NotContain("OdooEventTypes",
            "an oracle that read its expectations from production would move with production and prove nothing");
        source.Should().Contain("ApprovedVocabulary", "anti-vacuity: the test-owned list must still exist");
    }

    // ── helpers ────────────────────────────────────────────────────────────────

    private static string ReadSource(string relativePath)
        => File.ReadAllText(Path.Combine(ApiRoot(), relativePath));

    private static string ApiRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, "src", "OrqentraApi")))
            dir = dir.Parent;

        dir.Should().NotBeNull("the orqentra-api project root must be locatable from the test output");
        return dir!.FullName;
    }

    private static string StripComments(string source)
    {
        var withoutBlock = Regex.Replace(source, @"/\*.*?\*/", "", RegexOptions.Singleline);
        return Regex.Replace(withoutBlock, @"//.*?$", "", RegexOptions.Multiline);
    }
}
