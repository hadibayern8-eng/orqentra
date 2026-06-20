namespace OrqentraApi.Invitations;

public sealed record InvitationRecord(
    Guid             Id,
    Guid             OrganizationId,
    string           Email,
    string           Role,
    string           Status,
    DateTimeOffset   ExpiresAt,
    DateTimeOffset?  AcceptedAt,
    DateTimeOffset?  RevokedAt,
    DateTimeOffset   CreatedAt);
