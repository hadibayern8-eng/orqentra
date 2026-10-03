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

    // NO CROSS-TENANT ENUMERATION (Connector Scheduler Identity, SI-3). The request repository runs as orqentra_api
    // under one tenant's RLS context and has no fleet method at all: ListAllEnabledBySourceSystemAsync was DELETED,
    // not re-enabled. Fleet candidates come only from the dedicated scheduler identity
    // (Connectors/Scheduling/PostgresSchedulerFleetAuthority), which nothing in the request graph can resolve.
}
