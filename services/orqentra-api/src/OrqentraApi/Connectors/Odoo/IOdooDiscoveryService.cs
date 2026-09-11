using OrqentraApi.Connectors.Framework;

namespace OrqentraApi.Connectors.Odoo;

/// <summary>
/// Discovers what models, fields, and modules are available on a tenant's Odoo instance.
/// Builds a tenant-specific sync plan based on what was discovered.
///
/// EXECUTION ONLY. The two persisted READS this contract used to carry — the latest snapshot and
/// its sync plan — served only the source-wide GET routes retired in C+1. Persisted discovery is
/// read through GET /v1/connectors/{connectorId}/discovery (OdooDiscoveryReadProvider) and the
/// Odoo detail route, both of which read IOdooDiscoveryRepository for the exact instance named.
/// </summary>
public interface IOdooDiscoveryService
{
    /// <summary>
    /// Runs full discovery against the tenant's Odoo instance, persists the snapshot, and returns
    /// the result.
    ///
    /// TAKES THE TRUSTED EXECUTION CONTEXT, NOT LOOSE IDENTIFIERS. The generic route already holds
    /// a context built from the validated JWT, the route connector id, the subject claim and the
    /// request provenance; passing (organizationId, connectorId) would discard the attribution the
    /// platform already established. The connector id remains MANDATORY — a context without one is
    /// refused rather than resolved to a tenant's sole instance.
    ///
    /// ERRORS ARE REFLECTED IN snapshot.Status, WITH TWO DELIBERATE EXCEPTIONS:
    ///   - a missing or cross-tenant connector throws KeyNotFoundException (-> 404), because a
    ///     failure body would silently replace a security-relevant not-found; and
    ///   - an unreachable credential store propagates its own exception (-> 503).
    /// Both predate this contract and are preserved rather than described away.
    /// </summary>
    Task<OdooDiscoverySnapshot> RunDiscoveryAsync(
        ConnectorExecutionContext context, CancellationToken ct = default);

    // GetLatestSnapshotAsync and GetSyncPlanAsync WERE HERE AND ARE RETIRED (C+1) — see the type note.
}
