using System.Text.Json.Serialization;

namespace OrqentraApi.Memberships.Dto;

/// <summary>
/// Safe membership projection returned by the API.
/// Never includes password_hash, mfa_secret, session tokens, or invitation data.
/// deactivated_at is omitted when null (active memberships).
/// </summary>
public sealed class MembershipResponse
{
    [JsonPropertyName("id")]
    public Guid Id { get; init; }

    [JsonPropertyName("user_id")]
    public Guid UserId { get; init; }

    [JsonPropertyName("email")]
    public string Email { get; init; } = "";

    [JsonPropertyName("role")]
    public string Role { get; init; } = "";

    [JsonPropertyName("joined_at")]
    public DateTimeOffset JoinedAt { get; init; }

    [JsonPropertyName("created_at")]
    public DateTimeOffset CreatedAt { get; init; }

    [JsonPropertyName("deactivated_at")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public DateTimeOffset? DeactivatedAt { get; init; }

    public static MembershipResponse From(MembershipRecord r, bool includeDeactivated) => new()
    {
        Id            = r.Id,
        UserId        = r.UserId,
        Email         = r.Email,
        Role          = r.Role,
        JoinedAt      = r.JoinedAt,
        CreatedAt     = r.CreatedAt,
        DeactivatedAt = includeDeactivated ? r.DeactivatedAt : null,
    };

    public static MembershipResponse FromDetail(MembershipRecord r) => new()
    {
        Id            = r.Id,
        UserId        = r.UserId,
        Email         = r.Email,
        Role          = r.Role,
        JoinedAt      = r.JoinedAt,
        CreatedAt     = r.CreatedAt,
        DeactivatedAt = r.DeactivatedAt,
    };
}
