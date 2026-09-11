using System.Collections.Concurrent;
using OrqentraApi.Connectors;
using OrqentraApi.Connectors.Models;

namespace OrqentraApi.Tests.Connectors;

/// <summary>
/// Thread-safe in-memory IConnectorRepository for use in tests.
/// Registered as singleton so data persists across HTTP requests within a test.
///
/// ALSO THE IN-MEMORY <see cref="IConnectorHealthWriter"/>, for the same reason production puts both
/// contracts on one PostgreSQL type: a test that wrote health into a separate store could not observe
/// the interaction that matters — a health write landing on the SAME row a runtime hint or a Manage
/// edit just touched. Two stores would make every such test pass vacuously.
///
/// The health methods here mirror the SQL semantics deliberately, including the threshold rule (from
/// the one shared <see cref="ConnectorHealthThresholds"/> definition) and the disabled no-op. They
/// are NOT the proof: an in-memory dictionary cannot demonstrate atomicity, a row lock, or a
/// privilege boundary. The real-PostgreSQL suite does that. These exist so ordinary Odoo tests keep
/// exercising realistic health outcomes.
/// </summary>
public sealed class InMemoryConnectorRepository : IConnectorRepository, IConnectorHealthWriter
{
    private readonly ConcurrentDictionary<Guid, ConnectorRecord> _store = new();
    private readonly object _healthGate = new();

    public Task<ConnectorRecord> CreateAsync(ConnectorRecord record, CancellationToken ct = default)
    {
        _store[record.ConnectorId] = record;
        return Task.FromResult(record);
    }

    /// <summary>
    /// Every exact-instance read. The configuration double's ownership read goes through here too, so a
    /// chain that performs the gate's read and nothing else shows exactly ONE — a redundant record read
    /// anywhere in a service or executor would make it two.
    /// </summary>
    public int FindCalls { get; private set; }

    public Task<ConnectorRecord?> FindAsync(Guid connectorId, string organizationId, CancellationToken ct = default)
    {
        FindCalls++;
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

    // -- IConnectorHealthWriter ------------------------------------------------

    public Task<bool> RecordSourceReachableAsync(
        string organizationId, Guid connectorId, CancellationToken ct = default)
        => MutateHealthAsync(organizationId, connectorId, health =>
        {
            health.HealthStatus = ConnectorHealthStatuses.Healthy;
            health.ConsecutiveFailures = 0;
            health.LastError = null;
            // last_successful_sync_at deliberately untouched: reachability is not a completed cycle.
        });

    public Task<bool> RecordSourceUnreachableAsync(
        string organizationId, Guid connectorId, string errorMessage,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(errorMessage);

        return MutateHealthAsync(organizationId, connectorId, health =>
        {
            var next = health.ConsecutiveFailures + 1;
            health.ConsecutiveFailures = next;
            health.LastError = new ConnectorLastError(errorMessage, DateTimeOffset.UtcNow);
            health.HealthStatus = ConnectorHealthThresholds.StatusAfterFailure(
                health.HealthStatus, next);
        });
    }

    public Task<bool> RecordConfigurationFaultAsync(
        string organizationId, Guid connectorId, string errorMessage,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(errorMessage);

        return MutateHealthAsync(organizationId, connectorId, health =>
        {
            health.HealthStatus = ConnectorHealthStatuses.Failed;
            health.LastError = new ConnectorLastError(errorMessage, DateTimeOffset.UtcNow);
            // consecutive_failures deliberately untouched: it counts source reachability.
        });
    }

    public Task<bool> RecordSuccessfulSyncAsync(
        string organizationId, Guid connectorId, CancellationToken ct = default)
        => MutateHealthAsync(organizationId, connectorId, health =>
            health.LastSuccessfulSyncAt = DateTimeOffset.UtcNow);

    /// <summary>
    /// The tenant-and-lifecycle predicate the SQL applies, in one place: wrong tenant or missing row
    /// is not-applied, and a DISABLED connector is a no-op whose runtime health fields are left
    /// exactly as they were.
    /// </summary>
    /// <summary>
    /// How many health observations were APPLIED. Health mutates a record in place, so a test asserting
    /// "no health was written" cannot see that by comparing field values — a no-op and an absent call
    /// look identical. This makes the absence measurable.
    /// </summary>
    public int HealthWriteCount { get; private set; }

    private Task<bool> MutateHealthAsync(
        string organizationId, Guid connectorId, Action<ConnectorHealth> mutate)
    {
        lock (_healthGate)
        {
            if (!_store.TryGetValue(connectorId, out var record) ||
                !string.Equals(record.OrganizationId, organizationId, StringComparison.Ordinal))
                return Task.FromResult(false);

            if (string.Equals(record.Health.HealthStatus, ConnectorHealthStatuses.Disabled,
                    StringComparison.Ordinal))
                return Task.FromResult(false);

            mutate(record.Health);
            record.UpdatedAt = DateTimeOffset.UtcNow;
            HealthWriteCount++;
            return Task.FromResult(true);
        }
    }

    public int Count => _store.Count;

    /// <summary>Empties the repository, for suites that share one host across tests.</summary>
    public void Clear() => _store.Clear();
}
