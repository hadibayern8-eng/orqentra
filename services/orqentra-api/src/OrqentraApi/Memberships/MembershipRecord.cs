namespace OrqentraApi.Memberships;

public sealed record MembershipRecord(
    Guid            Id,
    Guid            UserId,
    Guid            OrganizationId,
    string          Email,
    string          Role,
    DateTimeOffset  JoinedAt,
    DateTimeOffset  CreatedAt,
    DateTimeOffset? DeactivatedAt);
