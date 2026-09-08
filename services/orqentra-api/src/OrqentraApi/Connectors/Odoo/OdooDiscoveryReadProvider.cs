using OrqentraApi.Connectors.Framework;
using OrqentraApi.Connectors.Framework.Reads;

namespace OrqentraApi.Connectors.Odoo;

/// <summary>
/// The Odoo implementation of the generic connector-ID persisted-discovery read
/// (<c>GET /v1/connectors/{connectorId}/discovery</c>, Phase C+1-C2).
///
/// A PURE READ of the latest already-persisted <c>odoo_discovery_snapshots</c> row for exactly the
/// connector instance named in <see cref="ConnectorExecutionContext.ConnectorId"/> — see
/// <see cref="IConnectorDiscoveryReadProvider"/> for the full contract. It never infers a tenant's
/// sole instance, never contacts Vault, never calls the Odoo API, never runs discovery, and never
/// mutates any connector or snapshot state. Its only dependency is
/// <see cref="IOdooDiscoveryRepository"/> — the smallest correct reuse boundary already proven by
/// <c>OdooConnectorHistoryProvider</c>'s identical relationship to
/// <c>IOdooSyncHistoryRepository</c>: going through <c>IOdooDiscoveryService</c> instead would
/// redundantly re-check connector ownership the calling controller has already proven.
///
/// Scoped, like <see cref="OdooConnectorAdapter"/> and <c>OdooConnectorHistoryProvider</c>: it
/// delegates to a scoped repository and caches nothing across requests.
/// </summary>
public sealed class OdooDiscoveryReadProvider(IOdooDiscoveryRepository discoveryRepository)
    : IConnectorDiscoveryReadProvider
{
    /// <summary>
    /// Must stay exactly <see cref="OdooConnectorAdapter.OdooSourceSystem"/> — the same canonical
    /// identity every other Odoo-keyed registry (adapter, configuration, history) uses, so
    /// execution, configuration and every read can never disagree about which adapter a connector
    /// belongs to.
    /// </summary>
    public string SourceSystem => OdooConnectorAdapter.OdooSourceSystem;

    public async Task<ConnectorDiscoverySnapshot?> GetLatestSnapshotAsync(
        ConnectorExecutionContext context, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(context);

        if (context.ConnectorId is not { } connectorId)
        {
            throw new ArgumentException(
                "A discovery-snapshot read requires an explicit connector id; this provider never " +
                "infers a tenant's sole instance the way the legacy source-wide route does.",
                nameof(context));
        }

        var snapshot = await discoveryRepository.GetLatestSnapshotAsync(
            context.OrganizationId, connectorId, ct);

        if (snapshot is null)
        {
            return null;
        }

        // Persisted-data invariant guard: OdooDiscoveryService writes a snapshot through exactly
        // one call site, reached only after constructing one with Status = "success" (the failure
        // path is returned directly to the live-execution caller and is never persisted) — verified
        // in docs/06_CONNECTOR_FRAMEWORK.md's "Phase C+1" section. A row with any other status is
        // therefore not a state this read path is designed to translate; it is evidence the
        // persisted-data invariant this provider relies on no longer holds.
        //
        // NEVER silently coerced to "success" or to any other generic status. This is a SERVER-SIDE
        // data-integrity fault, not a client-correctable condition and not a business conflict: the
        // caller did nothing wrong and can do nothing about it. It therefore uses
        // ConnectorPersistedReadInvariantException, which GlobalExceptionFilter deliberately does
        // NOT map — so it lands on the default arm as 500 INTERNAL_ERROR with that arm's FIXED
        // generic message, exactly as VaultSecretStoreException's comment describes for detail that
        // must be logged but never returned. The offending status value and the snapshot id stay
        // server-side in the filter's LogError; a 409 CONFLICT carrying the exception message (this
        // guard's first implementation) would have both mis-stated the fault class and echoed the
        // invalid persisted value straight back to the caller.
        if (snapshot.Status != ConnectorDiscoverySnapshotStatus.Success)
        {
            throw new ConnectorPersistedReadInvariantException(
                $"Persisted Odoo discovery snapshot {snapshot.SnapshotId} for connector " +
                $"{connectorId} has status '{snapshot.Status}', which is not a supported " +
                $"persisted-read status. Only '{ConnectorDiscoverySnapshotStatus.Success}' is " +
                "currently ever persisted by OdooDiscoveryService.");
        }

        return new ConnectorDiscoverySnapshot
        {
            ConnectorId = connectorId,
            OrganizationId = context.OrganizationId,
            Status = ConnectorDiscoverySnapshotStatus.Success,
            Error = snapshot.Error,
            DiscoveredAt = snapshot.DiscoveredAt,
            Entities = OdooDiscoveryProjection.ToGenericEntities(snapshot.SyncPlan),
        };
    }

}
