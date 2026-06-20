using OrqentraApi.Memberships;

namespace OrqentraApi.Tests.Memberships;

/// <summary>
/// In-memory membership repository for integration tests.
/// No memberships are pre-seeded; each test seeds what it needs.
/// </summary>
public sealed class InMemoryMembershipRepository : IMembershipRepository
{
    private readonly List<MembershipRecord> _store = [];

    public void Seed(MembershipRecord record) => _store.Add(record);

    public void Clear() => _store.Clear();

    public Task<IReadOnlyList<MembershipRecord>> ListByOrganizationAsync(
        Guid              organizationId,
        bool              includeDeactivated = false,
        CancellationToken ct                 = default)
    {
        var results = _store
            .Where(m => m.OrganizationId == organizationId)
            .Where(m => includeDeactivated || m.DeactivatedAt is null)
            .OrderBy(m => m.JoinedAt)
            .ToList();

        return Task.FromResult<IReadOnlyList<MembershipRecord>>(results);
    }

    public Task<MembershipRecord?> GetByIdAsync(
        Guid              membershipId,
        Guid              organizationId,
        CancellationToken ct             = default)
    {
        var result = _store.FirstOrDefault(
            m => m.Id == membershipId && m.OrganizationId == organizationId);

        return Task.FromResult(result);
    }
}
