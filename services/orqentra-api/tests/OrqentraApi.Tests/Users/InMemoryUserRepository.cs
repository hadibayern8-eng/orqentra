using OrqentraApi.Users;

namespace OrqentraApi.Tests.Users;

/// <summary>
/// In-memory user repository for integration tests.
/// Supports arbitrary seeding — no users are pre-seeded (each test seeds what it needs).
/// </summary>
public sealed class InMemoryUserRepository : IUserRepository
{
    private readonly List<UserRecord> _store = [];

    public void Seed(UserRecord record) => _store.Add(record);

    public void Clear() => _store.Clear();

    public Task<IReadOnlyList<UserRecord>> ListByOrganizationAsync(
        Guid             organizationId,
        bool             includeDeactivated = false,
        CancellationToken ct                = default)
    {
        var results = _store
            .Where(u => u.OrganizationId == organizationId)
            .Where(u => includeDeactivated || u.DeactivatedAt is null)
            .OrderBy(u => u.CreatedAt)
            .ToList();

        return Task.FromResult<IReadOnlyList<UserRecord>>(results);
    }
}
