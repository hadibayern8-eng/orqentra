namespace OrqentraApi.Invitations;

public interface IInvitationRepository
{
    Task<IReadOnlyList<InvitationRecord>> ListByOrganizationAsync(
        Guid              organizationId,
        string?           status            = null,
        CancellationToken ct                = default);
}
