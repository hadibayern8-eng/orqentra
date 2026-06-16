namespace OrqentraApi.Users;

public interface IUserRepository
{
    Task<IReadOnlyList<UserRecord>> ListByOrganizationAsync(
        Guid             organizationId,
        bool             includeDeactivated = false,
        CancellationToken ct                = default);
}
