using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using FluentAssertions;
using OrqentraApi.Connectors.Dynamics365BusinessCentral;
using OrqentraApi.Connectors.Framework.EventTypeCoverage;
using OrqentraApi.Secrets;

namespace OrqentraApi.Tests.Connectors.Dynamics365BusinessCentral;

/// <summary>
/// RUNTIME EVENT-TYPE H1a — Business Central's producible set follows its two stream toggles, and its required
/// registration minimum covers every valid combination.
///
/// <para>
/// CORRECTS A STALE CLAIM. The catalog and adapter comments used to say both families are "emitted for every tenant".
/// They are not: a connector with <c>sync_inventory_ledger_entries=false</c> never emits
/// <c>inventory_ledger_entry_upserted</c>. That is still safe — registration requires both, so such a connector
/// over-declares — and the regression tests below pin both halves.
/// </para>
/// </summary>
public sealed class BusinessCentralProducibleEventTypesTests
{
    private static string[] Types(ProducibleEventTypes producible)
    {
        producible.IsDetermined.Should().BeTrue();
        return producible.EventTypes!.Order(StringComparer.Ordinal).ToArray();
    }

    [Fact]
    public void SalesOrdersOnly_ProducesOnlySalesOrderUpserted()
        => Types(BusinessCentralProducibleEventTypes.ForStreamToggles(true, false)).Should().Equal("sales_order_upserted");

    [Fact]
    public void InventoryOnly_ProducesOnlyInventoryLedgerEntryUpserted()
        => Types(BusinessCentralProducibleEventTypes.ForStreamToggles(false, true)).Should().Equal("inventory_ledger_entry_upserted");

    [Fact]
    public void BothStreams_ProduceBothFamilies()
        => Types(BusinessCentralProducibleEventTypes.ForStreamToggles(true, true))
            .Should().Equal("inventory_ledger_entry_upserted", "sales_order_upserted");

    [Fact]
    public void NoEnabledStream_IsPlanInvalid_NeverACoveredEmptySet()
    {
        // The configuration provider refuses it and the executor fails closed (BusinessCentralEligibilityTests,
        // BusinessCentralSyncExecutorTests). It is not a plan anything executes.
        BusinessCentralProducibleEventTypes.ForStreamToggles(false, false).UndeterminableReason
            .Should().Be(ProducibleEventTypesUndeterminableReason.PlanInvalid);
    }

    [Fact]
    public void EachEnabledStream_ContributesTheMappersOwnIdentifier()
    {
        foreach (var stream in Enum.GetValues<BusinessCentralSyncStream>())
        {
            var producible = stream == BusinessCentralSyncStream.SalesOrders
                ? BusinessCentralProducibleEventTypes.ForStreamToggles(true, false)
                : BusinessCentralProducibleEventTypes.ForStreamToggles(false, true);
            Types(producible).Should().Equal(BusinessCentralEventMapper.EventTypeFor(stream));
        }
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    public void TheCalculation_SelectsExactlyTheStreamsTheExecutorSyncs(bool salesOrders, bool ledgerEntries)
    {
        // The executor's own private EnabledStreams, invoked — so the calculation cannot drift from execution.
        var method = typeof(BusinessCentralSyncExecutor).GetMethod("EnabledStreams", BindingFlags.NonPublic | BindingFlags.Static);
        method.Should().NotBeNull("the executor's stream selection must stay locatable");

        var executorStreams = (IReadOnlyList<BusinessCentralSyncStream>)method!.Invoke(null, new object[] { Configuration(salesOrders, ledgerEntries) })!;
        var producible = BusinessCentralProducibleEventTypes.ForConfiguration(Configuration(salesOrders, ledgerEntries));

        if (executorStreams.Count == 0)
        {
            producible.IsDetermined.Should().BeFalse("no stream is not an executable plan");
            return;
        }
        Types(producible).Should().Equal(
            executorStreams.Select(BusinessCentralEventMapper.EventTypeFor).Order(StringComparer.Ordinal));
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void TheRequiredMinimum_CoversEveryValidToggleCombination(bool salesOrders, bool ledgerEntries)
    {
        var requiredDeclaration = StrictEventTypeDeclaration.Parse(
            "[" + string.Join(",", BusinessCentralEventTypes.Required.Select(t => $"{{\"event_type\":\"{t}\"}}")) + "]");

        EventTypeCoverageAuthority.Evaluate(requiredDeclaration, BusinessCentralProducibleEventTypes.ForStreamToggles(salesOrders, ledgerEntries))
            .Outcome.Should().Be(EventTypeCoverageOutcome.Covered,
                "registration and every declaration replacement require both families, so coverage is structural");
    }

    [Fact]
    public void ASingleStreamConnector_OverDeclares_WhichIsCovered_AndADeclarationMissingItsStreamIsNot()
    {
        var onlySales = BusinessCentralProducibleEventTypes.ForStreamToggles(true, false);

        Types(onlySales).Should().NotContain("inventory_ledger_entry_upserted",
            "regression: the family is NOT emitted for every tenant — a disabled stream emits nothing");

        EventTypeCoverageAuthority.Evaluate(
                StrictEventTypeDeclaration.Parse("[{\"event_type\":\"inventory_ledger_entry_upserted\"}]"), onlySales)
            .MissingEventTypes.Should().Equal("sales_order_upserted");
    }

    private static BusinessCentralRuntimeConfiguration Configuration(bool salesOrders, bool ledgerEntries)
    {
        var connector = Guid.Parse("bc000000-0000-4000-8000-000000000001");
        return new BusinessCentralRuntimeConfiguration
        {
            OrganizationId = "bc100000-0000-4000-8000-000000000001",
            ConnectorId = connector,
            EntraTenantId = Guid.Parse("bc200000-0000-4000-8000-000000000001"),
            ClientId = Guid.Parse("bc300000-0000-4000-8000-000000000001"),
            EnvironmentName = "production",
            CompanyId = Guid.Parse("bc400000-0000-4000-8000-000000000001"),
            SyncSalesOrders = salesOrders,
            SyncInventoryLedgerEntries = ledgerEntries,
            InitialLookbackDays = 30,
            CredentialReference = CredentialReference.Create("development", Guid.Parse("bc100000-0000-4000-8000-000000000001"), connector),
            ConfigurationRevision = 1,
        };
    }
}
