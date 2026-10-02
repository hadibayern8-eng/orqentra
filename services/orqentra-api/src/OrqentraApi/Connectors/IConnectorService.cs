using OrqentraApi.Connectors.Dto;
using OrqentraApi.Connectors.Models;

namespace OrqentraApi.Connectors;

public interface IConnectorService
{
    Task<ConnectorRecord> RegisterAsync(string organizationId, RegisterConnectorRequest req, CancellationToken ct = default);

    /// <summary>Returns null if the connector does not exist or belongs to a different org.</summary>
    Task<ConnectorRecord?> GetByIdAsync(Guid connectorId, string organizationId, CancellationToken ct = default);

    Task<IReadOnlyList<ConnectorRecord>> ListAsync(string organizationId, CancellationToken ct = default);

    /// <summary>Throws KeyNotFoundException if the connector does not exist or belongs to a different org.</summary>
    Task<ConnectorRecord> UpdateAsync(Guid connectorId, string organizationId, UpdateConnectorRequest req, CancellationToken ct = default);

    /// <summary>
    /// The same update, with the request envelope's actor. A supplied <c>event_type_definitions</c> is coverage-checked
    /// against the connector's current plan and replaced atomically with a <c>connector.event_type_definitions.updated</c>
    /// audit attributed to this actor (Runtime Event-Type H1c).
    /// </summary>
    Task<ConnectorRecord> UpdateAsync(
        Guid connectorId, string organizationId, UpdateConnectorRequest req,
        OrqentraApi.Connectors.Framework.EventTypeCoverage.ConnectorDeclarationActor actor, CancellationToken ct = default);

    Task<ConnectorRecord> EnableAsync(Guid connectorId, string organizationId, CancellationToken ct = default);
    Task<ConnectorRecord> DisableAsync(Guid connectorId, string organizationId, CancellationToken ct = default);
    Task<ConnectorHealth> GetHealthAsync(Guid connectorId, string organizationId, CancellationToken ct = default);
    Task<IReadOnlyList<ConnectorSyncLogEntry>> GetLogsAsync(Guid connectorId, string organizationId, int limit = 50, CancellationToken ct = default);
    Task<ConnectorTestResult> TestConnectionAsync(Guid connectorId, string organizationId, CancellationToken ct = default);
}
