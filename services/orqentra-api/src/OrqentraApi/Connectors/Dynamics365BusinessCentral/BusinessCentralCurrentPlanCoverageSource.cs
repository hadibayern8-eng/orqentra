using OrqentraApi.Connectors.Framework.EventTypeCoverage;
using Keys = OrqentraApi.Connectors.Dynamics365BusinessCentral.BusinessCentralConfigurationProvider.Keys;
using Rules = OrqentraApi.Connectors.Dynamics365BusinessCentral.BusinessCentralConfigurationRules;

namespace OrqentraApi.Connectors.Dynamics365BusinessCentral;

/// <summary>
/// RUNTIME EVENT-TYPE H1c — the Business Central connector's CURRENT NORMAL executable plan, for declaration
/// replacement: the streams the STORED configuration enables, read exactly as the provider stores them (an omitted
/// toggle takes its server-owned default), and their families via <see cref="BusinessCentralProducibleEventTypes"/>.
///
/// <para>
/// The stored desired configuration is what a verified operational run executes (operational eligibility requires the
/// current revision to be the verified one), so this is the plan H1b would admit. A never-configured connector has no
/// toggles yet and takes the defaults (both streams) — the plan it would run once configured with defaults. Business
/// Central's API validation still REQUIRES both families in every declaration, so a valid replacement always covers
/// any toggle combination; this check can only over-cover. No Microsoft call, no Entra token, no Vault.
/// </para>
/// </summary>
public sealed class BusinessCentralCurrentPlanCoverageSource : IConnectorCurrentPlanCoverageSource
{
    public string SourceSystem => BusinessCentralSourceIdentity.SourceSystem;

    public Task<ConnectorCurrentPlanObservation> ObserveCurrentNormalPlanAsync(
        ConnectorCurrentPlanFacts facts, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(facts);

        var salesOrders = Rules.BooleanOf(facts.Configuration, Keys.SyncSalesOrders)
                          ?? BusinessCentralConfigurationProvider.DefaultSyncSalesOrders;
        var ledgerEntries = Rules.BooleanOf(facts.Configuration, Keys.SyncInventoryLedgerEntries)
                            ?? BusinessCentralConfigurationProvider.DefaultSyncInventoryLedgerEntries;

        return Task.FromResult(new ConnectorCurrentPlanObservation(
            BusinessCentralProducibleEventTypes.ForStreamToggles(salesOrders, ledgerEntries),
            $"business-central:configuration:sales={salesOrders}:ledger={ledgerEntries}"));
    }
}
