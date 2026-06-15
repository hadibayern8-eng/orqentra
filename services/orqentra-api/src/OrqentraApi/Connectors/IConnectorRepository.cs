using OrqentraApi.Connectors.Models;

namespace OrqentraApi.Connectors;

/// <summary>
/// Persistence abstraction for connector registrations.
/// All implementations must enforce organization_id isolation —
/// a connector is never visible to a different org, even for existence checks.
/// </summary>
public interface IConnectorRepository
{
    Task<ConnectorRecord> CreateAsync(ConnectorRecord record, CancellationToken ct = default);

    /// <summary>Returns null if the connector does not exist or belongs to a different org.</summary>
    Task<ConnectorRecord?> FindAsync(Guid connectorId, string organizationId, CancellationToken ct = default);

    Task<IReadOnlyList<ConnectorRecord>> ListByOrgAsync(string organizationId, CancellationToken ct = default);

    /// <summary>Persists mutations to an existing record. Caller must have already verified ownership.</summary>
    Task<ConnectorRecord> UpdateAsync(ConnectorRecord record, CancellationToken ct = default);

    /// <summary>
    /// Returns all enabled connectors with the given source_system across all organizations.
    /// Used by the background scheduler. Requires BYPASSRLS on the database role in production.
    /// </summary>
    Task<IReadOnlyList<ConnectorRecord>> ListAllEnabledBySourceSystemAsync(
        string sourceSystem, CancellationToken ct = default);
}
