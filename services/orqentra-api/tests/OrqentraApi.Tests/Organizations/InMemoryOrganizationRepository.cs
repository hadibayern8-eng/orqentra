using OrqentraApi.Organizations;

namespace OrqentraApi.Tests.Organizations;

/// <summary>
/// In-memory organization repository for integration tests.
/// Pre-seeded with the development organization used throughout the test suite.
/// </summary>
public sealed class InMemoryOrganizationRepository : IOrganizationRepository
{
    public static readonly Guid DevOrgId =
        Guid.Parse("00000000-0000-0000-0000-000000000001");

    private static readonly OrganizationRecord DefaultDevOrg = new(
        Id:       DevOrgId,
        Name:     "Integration Test Org",
        Slug:     "org-integration-test-001",
        Timezone: "UTC",
        Region:   "eu-west");

    private readonly Dictionary<Guid, OrganizationRecord> _store = new()
    {
        [DevOrgId] = DefaultDevOrg,
    };

    public void Seed(OrganizationRecord record) => _store[record.Id] = record;

    /// <summary>Restores DevOrg to its original seeded state and removes any extra orgs.</summary>
    public void Reset()
    {
        _store.Clear();
        _store[DevOrgId] = DefaultDevOrg;
    }

    public Task<OrganizationRecord?> GetByIdAsync(Guid id, CancellationToken ct = default)
        => Task.FromResult(_store.TryGetValue(id, out var r) ? r : null);

    public Task<OrganizationRecord?> UpdateAsync(
        Guid id, string name, string timezone, CancellationToken ct = default)
    {
        if (!_store.TryGetValue(id, out var existing))
            return Task.FromResult<OrganizationRecord?>(null);
        var updated = existing with { Name = name, Timezone = timezone };
        _store[id] = updated;
        return Task.FromResult<OrganizationRecord?>(updated);
    }
}
