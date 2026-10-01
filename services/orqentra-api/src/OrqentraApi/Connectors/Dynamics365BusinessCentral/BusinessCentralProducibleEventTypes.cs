using OrqentraApi.Connectors.Framework.EventTypeCoverage;

namespace OrqentraApi.Connectors.Dynamics365BusinessCentral;

/// <summary>
/// RUNTIME EVENT-TYPE H1a — what a Business Central sync can emit for its FROZEN configuration.
///
/// <para>
/// CONFIGURATION-GATED, NOT FIXED PER TENANT. The executor syncs only the streams its two toggles enable
/// (<c>sync_sales_orders</c> → <see cref="BusinessCentralSyncStream.SalesOrders"/>,
/// <c>sync_inventory_ledger_entries</c> → <see cref="BusinessCentralSyncStream.ItemLedgerEntries"/>), so a connector
/// with one toggle off emits only the other family. Each enabled stream contributes exactly the identifier
/// <see cref="BusinessCentralEventMapper.EventTypeFor"/> stamps — the mapper's own selection, not a copy.
/// </para>
///
/// <para>
/// STRUCTURALLY COVERED. Registration and every declaration replacement require BOTH families
/// (<see cref="BusinessCentralEventTypes.Required"/>), so every valid toggle combination is covered; a single-stream
/// connector over-declares, which is safe.
/// </para>
///
/// <para>
/// NO ENABLED STREAM is not a plan the executor runs (configuration validation refuses it and the executor fails
/// closed), so it is <see cref="ProducibleEventTypesUndeterminableReason.PlanInvalid"/>, never an empty "covered" set.
/// </para>
///
/// <para>PURE AND NOT WIRED (H1a).</para>
/// </summary>
public static class BusinessCentralProducibleEventTypes
{
    public static ProducibleEventTypes ForConfiguration(BusinessCentralRuntimeConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        return ForStreamToggles(configuration.SyncSalesOrders, configuration.SyncInventoryLedgerEntries);
    }

    public static ProducibleEventTypes ForStreamToggles(bool syncSalesOrders, bool syncInventoryLedgerEntries)
    {
        var streams = new List<BusinessCentralSyncStream>(2);
        if (syncSalesOrders) streams.Add(BusinessCentralSyncStream.SalesOrders);
        if (syncInventoryLedgerEntries) streams.Add(BusinessCentralSyncStream.ItemLedgerEntries);

        return streams.Count == 0
            ? ProducibleEventTypes.Undeterminable(ProducibleEventTypesUndeterminableReason.PlanInvalid)
            : ProducibleEventTypes.Determined(streams.Select(BusinessCentralEventMapper.EventTypeFor));
    }
}
