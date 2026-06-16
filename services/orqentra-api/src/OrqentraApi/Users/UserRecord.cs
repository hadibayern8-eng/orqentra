namespace OrqentraApi.Users;

public sealed record UserRecord(
    Guid            Id,
    Guid            OrganizationId,
    string          Email,
    string          Role,
    bool            MfaEnabled,
    DateTimeOffset  CreatedAt,
    DateTimeOffset? DeactivatedAt);
