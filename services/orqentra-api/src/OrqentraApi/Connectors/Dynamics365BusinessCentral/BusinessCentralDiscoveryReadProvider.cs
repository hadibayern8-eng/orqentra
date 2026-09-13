using OrqentraApi.Connectors.Framework;
using OrqentraApi.Connectors.Framework.Persistence;
using OrqentraApi.Connectors.Framework.Reads;

namespace OrqentraApi.Connectors.Dynamics365BusinessCentral;

/// <summary>
/// The Business Central implementation of the generic persisted-discovery read
/// (<c>GET /v1/connectors/{connectorId}/discovery</c>).
///
/// A PURE READ of the latest source-neutral discovery snapshot for exactly the connector instance on the
/// context. It never runs discovery, never contacts Vault or Microsoft, never writes, and its only
/// dependency is the generic snapshot repository. The calling controller has already proved the connector
/// belongs to the caller's organization, so nothing here re-checks ownership.
///
/// THE PROJECTION OWES THE READ CONTRACT TWO FIELDS THE TABLE DOES NOT STORE. Only successful discoveries
/// are ever persisted, so <c>status</c> is always <c>success</c> and <c>error</c> is always null — the
/// same compatibility projection the generic table was designed around. The persisted configuration
/// revision and source version stay provenance: the public read contract has no field for either, and
/// neither is invented here.
///
/// SOURCE-SPECIFIC ON PURPOSE. The resolver is keyed one provider per source system, so a single generic
/// provider cannot serve two sources without a framework change; extraction waits until a third connector
/// genuinely shares this table.
/// </summary>
public sealed class BusinessCentralDiscoveryReadProvider(IConnectorDiscoverySnapshotRepository snapshots)
    : IConnectorDiscoveryReadProvider
{
    public string SourceSystem => BusinessCentralSourceIdentity.SourceSystem;

    public async Task<ConnectorDiscoverySnapshot?> GetLatestSnapshotAsync(
        ConnectorExecutionContext context, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(context);

        if (context.ConnectorId is not { } connectorId)
        {
            throw new ArgumentException(
                "A discovery-snapshot read requires an explicit connector id; this provider never infers a " +
                "tenant's sole instance for a source system.",
                nameof(context));
        }

        var persisted = await snapshots.GetLatestAsync(context.OrganizationId, connectorId, ct);
        if (persisted is null) return null;

        return new ConnectorDiscoverySnapshot
        {
            ConnectorId = connectorId,
            OrganizationId = context.OrganizationId,
            Status = ConnectorDiscoverySnapshotStatus.Success,
            Error = null,
            DiscoveredAt = persisted.DiscoveredAt,
            Entities = persisted.Entities,
        };
    }
}
