namespace OrqentraApi.Connectors.Odoo;

/// <summary>
/// Discovers what models, fields, and modules are available on a tenant's Odoo instance.
/// Builds a tenant-specific sync plan based on what was discovered.
/// </summary>
public interface IOdooDiscoveryService
{
    /// <summary>
    /// Runs full discovery against the tenant's Odoo instance, persists the snapshot,
    /// and returns the result. Never throws — errors are reflected in snapshot.Status.
    /// </summary>
    Task<OdooDiscoverySnapshot> RunDiscoveryAsync(
        string organizationId, Guid connectorId, CancellationToken ct = default);

    /// <summary>
    /// Returns the most recent persisted discovery snapshot for the tenant, or null if
    /// discovery has never been run.
    /// </summary>
    Task<OdooDiscoverySnapshot?> GetLatestSnapshotAsync(
        string organizationId, Guid connectorId, CancellationToken ct = default);

    /// <summary>
    /// Returns the sync plan derived from the latest discovery snapshot, or null if no
    /// snapshot exists.
    /// </summary>
    Task<OdooSyncPlanResponse?> GetSyncPlanAsync(
        string organizationId, Guid connectorId, CancellationToken ct = default);
}
