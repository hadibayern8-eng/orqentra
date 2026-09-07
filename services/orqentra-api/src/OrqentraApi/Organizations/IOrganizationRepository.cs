namespace OrqentraApi.Organizations;

public interface IOrganizationRepository
{
    Task<OrganizationRecord?> GetByIdAsync(Guid id, CancellationToken ct = default);

    /// <summary>
    /// Applies a name/timezone change to one organization.
    ///
    /// The actor is a parameter rather than something the implementation reaches for, because the
    /// audit record is written in the same transaction as the change and there is no correct value
    /// to substitute if the caller omits it.
    /// </summary>
    /// <exception cref="OrganizationNameConflictException">
    /// Another ACTIVE organization already holds the target name, compared after normalization.
    /// </exception>
    Task<OrganizationRecord?> UpdateAsync(
        Guid id, string name, string timezone, OrganizationActor actor,
        CancellationToken ct = default);
}
