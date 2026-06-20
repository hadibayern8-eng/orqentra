using OrqentraApi.Invitations;

namespace OrqentraApi.Tests.Invitations;

/// <summary>
/// In-memory invitation repository for integration tests.
/// No invitations are pre-seeded; each test seeds what it needs.
/// </summary>
public sealed class InMemoryInvitationRepository : IInvitationRepository
{
    private readonly List<InvitationRecord> _store = [];

    public void Seed(InvitationRecord record) => _store.Add(record);

    public void Clear() => _store.Clear();

    public Task<IReadOnlyList<InvitationRecord>> ListByOrganizationAsync(
        Guid              organizationId,
        string?           status            = null,
        CancellationToken ct                = default)
    {
        var query = _store.Where(i => i.OrganizationId == organizationId);
        if (status is not null)
            query = query.Where(i => i.Status == status);

        IReadOnlyList<InvitationRecord> results =
            query.OrderByDescending(i => i.CreatedAt).ToList();

        return Task.FromResult(results);
    }
}
