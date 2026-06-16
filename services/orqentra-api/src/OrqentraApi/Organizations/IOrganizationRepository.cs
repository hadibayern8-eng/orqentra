namespace OrqentraApi.Organizations;

public interface IOrganizationRepository
{
    Task<OrganizationRecord?> GetByIdAsync(Guid id, CancellationToken ct = default);
    Task<OrganizationRecord?> UpdateAsync(Guid id, string name, string timezone, CancellationToken ct = default);
}
