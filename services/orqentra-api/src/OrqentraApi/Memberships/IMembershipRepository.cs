namespace OrqentraApi.Memberships;

public interface IMembershipRepository
{
    Task<IReadOnlyList<MembershipRecord>> ListByOrganizationAsync(
        Guid              organizationId,
        bool              includeDeactivated = false,
        CancellationToken ct                 = default);

    Task<MembershipRecord?> GetByIdAsync(
        Guid              membershipId,
        Guid              organizationId,
        CancellationToken ct             = default);
}
