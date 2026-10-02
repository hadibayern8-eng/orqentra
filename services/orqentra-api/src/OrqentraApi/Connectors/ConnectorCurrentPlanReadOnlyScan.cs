using Npgsql;
using OrqentraApi.Connectors.Dynamics365BusinessCentral;
using OrqentraApi.Connectors.Framework.EventTypeCoverage;
using OrqentraApi.Connectors.Odoo;

namespace OrqentraApi.Connectors;

/// <summary>
/// RUNTIME EVENT-TYPE H1d — the PRODUCTION current-plan sources, composed for a READ-ONLY FLEET SCAN.
///
/// <para>
/// This is composition, not logic: the same <see cref="IConnectorCurrentPlanCoverageSource"/> types the API host
/// registers (<c>OrqentraApiServiceRegistration</c>), with their persisted-state inputs bound to the scan's ONE
/// connection and transaction instead of opening their own. A composition test pins that this set and the host's set
/// name the same identities with the same types, and that every registered connector adapter has exactly one.
/// </para>
///
/// <para>
/// A new adapter adds its source here AND in the host registration; nothing else changes. The preflight that consumes
/// this resolver never names a source system.
/// </para>
/// </summary>
public static class ConnectorCurrentPlanReadOnlyScan
{
    public static ConnectorCurrentPlanCoverageSourceResolver Sources(
        NpgsqlConnection connection, NpgsqlTransaction transaction)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(transaction);
        return Compose(new OdooDiscoveryReadOnlyScanReader(connection, transaction));
    }

    /// <summary>The composition itself, over a given discovery read (the scan reader in production).</summary>
    public static ConnectorCurrentPlanCoverageSourceResolver Compose(IOdooDiscoveryRepository odooDiscovery)
        => new(
        [
            new OdooCurrentPlanCoverageSource(odooDiscovery),
            new BusinessCentralCurrentPlanCoverageSource(),
        ]);
}
