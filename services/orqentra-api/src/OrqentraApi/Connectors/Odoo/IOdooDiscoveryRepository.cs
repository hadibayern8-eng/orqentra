namespace OrqentraApi.Connectors.Odoo;

/// <summary>
/// Persists and retrieves Odoo discovery snapshots.
/// All methods enforce tenant isolation via the PostgreSQL app.current_organization_id variable.
/// </summary>
public interface IOdooDiscoveryRepository
{
    /// <summary>Persists a discovery snapshot and returns its snapshot_id.</summary>
    Task<Guid> SaveSnapshotAsync(OdooDiscoverySnapshot snapshot, CancellationToken ct = default);

    /// <summary>
    /// Returns the most recent discovery snapshot for the given org+connector, or null
    /// if no discovery has been run.
    /// </summary>
    Task<OdooDiscoverySnapshot?> GetLatestSnapshotAsync(
        string organizationId, Guid connectorId, CancellationToken ct = default);
}
