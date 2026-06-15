namespace OrqentraApi.Organizations;

public interface IOrganizationRepository
{
    Task<OrganizationRecord?> GetByIdAsync(Guid id, CancellationToken ct = default);
}
