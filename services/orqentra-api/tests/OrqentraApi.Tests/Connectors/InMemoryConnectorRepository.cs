using System.Collections.Concurrent;
using OrqentraApi.Connectors;
using OrqentraApi.Connectors.Models;

namespace OrqentraApi.Tests.Connectors;

/// <summary>
/// Thread-safe in-memory IConnectorRepository for use in tests.
/// Registered as singleton so data persists across HTTP requests within a test.
/// </summary>
public sealed class InMemoryConnectorRepository : IConnectorRepository
{
    private readonly ConcurrentDictionary<Guid, ConnectorRecord> _store = new();

    public Task<ConnectorRecord> CreateAsync(ConnectorRecord record, CancellationToken ct = default)
    {
        _store[record.ConnectorId] = record;
        return Task.FromResult(record);
    }

    public Task<ConnectorRecord?> FindAsync(Guid connectorId, string organizationId, CancellationToken ct = default)
    {
        _store.TryGetValue(connectorId, out var record);
        ConnectorRecord? result = record?.OrganizationId == organizationId ? record : null;
        return Task.FromResult(result);
    }

    public Task<IReadOnlyList<ConnectorRecord>> ListByOrgAsync(string organizationId, CancellationToken ct = default)
    {
        IReadOnlyList<ConnectorRecord> result = _store.Values
            .Where(c => c.OrganizationId == organizationId)
            .OrderBy(c => c.CreatedAt)
            .ToList();
        return Task.FromResult(result);
    }

    public Task<ConnectorRecord> UpdateAsync(ConnectorRecord record, CancellationToken ct = default)
    {
        _store[record.ConnectorId] = record;
        return Task.FromResult(record);
    }

    public Task<IReadOnlyList<ConnectorRecord>> ListAllEnabledBySourceSystemAsync(
        string sourceSystem, CancellationToken ct = default)
    {
        IReadOnlyList<ConnectorRecord> result = _store.Values
            .Where(c => c.SourceSystem == sourceSystem && c.Enabled)
            .OrderBy(c => c.CreatedAt)
            .ToList();
        return Task.FromResult(result);
    }

    public int Count => _store.Count;

    /// <summary>Empties the repository, for suites that share one host across tests.</summary>
    public void Clear() => _store.Clear();
}
