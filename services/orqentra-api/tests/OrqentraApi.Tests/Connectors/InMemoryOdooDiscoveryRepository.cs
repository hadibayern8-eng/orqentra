using OrqentraApi.Connectors.Odoo;

namespace OrqentraApi.Tests.Connectors;

/// <summary>
/// In-memory implementation of IOdooDiscoveryRepository for unit/integration tests.
/// State persists across calls to the same instance, matching InMemoryOdooSyncHistoryRepository's
/// pattern. Not previously registered in the test host at all (IOdooDiscoveryRepository was
/// RemoveAll'd with no replacement) — added for C+1-C2, whose OdooDiscoveryReadProvider and
/// OdooDiscoveryDetailController both depend on it directly.
/// </summary>
public sealed class InMemoryOdooDiscoveryRepository : IOdooDiscoveryRepository
{
    private readonly List<OdooDiscoverySnapshot> _snapshots = [];

    public Task<Guid> SaveSnapshotAsync(OdooDiscoverySnapshot snapshot, CancellationToken ct = default)
    {
        _snapshots.Add(snapshot);
        return Task.FromResult(snapshot.SnapshotId);
    }

    public Task<OdooDiscoverySnapshot?> GetLatestSnapshotAsync(
        string organizationId, Guid connectorId, CancellationToken ct = default)
    {
        var latest = _snapshots
            .Where(s => s.OrganizationId == organizationId
                     && Guid.TryParse(s.ConnectorId, out var cid) && cid == connectorId)
            .OrderByDescending(s => s.DiscoveredAt)
            .FirstOrDefault();
        return Task.FromResult(latest);
    }

    /// <summary>Directly inserts a fully-formed snapshot, for tests that need explicit control
    /// over SnapshotId/DiscoveredAt/Status (mirrors InMemoryOdooSyncHistoryRepository.SeedRun).</summary>
    public void SeedSnapshot(OdooDiscoverySnapshot snapshot) => _snapshots.Add(snapshot);

    public int SnapshotCount => _snapshots.Count;
}
