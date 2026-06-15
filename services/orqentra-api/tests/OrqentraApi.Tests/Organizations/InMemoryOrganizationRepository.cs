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

    private readonly Dictionary<Guid, OrganizationRecord> _store = new()
    {
        [DevOrgId] = new OrganizationRecord(
            Id:       DevOrgId,
            Name:     "Integration Test Org",
            Slug:     "org-integration-test-001",
            Timezone: "UTC",
            Region:   "eu-west"),
    };

    public void Seed(OrganizationRecord record) => _store[record.Id] = record;

    public Task<OrganizationRecord?> GetByIdAsync(Guid id, CancellationToken ct = default)
        => Task.FromResult(_store.TryGetValue(id, out var r) ? r : null);
}
