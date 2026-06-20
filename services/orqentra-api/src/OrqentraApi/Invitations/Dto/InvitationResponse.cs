using System.Text.Json.Serialization;

namespace OrqentraApi.Invitations.Dto;

/// <summary>
/// Safe invitation projection returned by the API.
/// token_hash is never included — it must never appear in any API response.
/// invited_by_user_id is omitted until RBAC and real auth are in place.
/// </summary>
public sealed class InvitationResponse
{
    [JsonPropertyName("id")]
    public Guid Id { get; init; }

    [JsonPropertyName("email")]
    public string Email { get; init; } = "";

    [JsonPropertyName("role")]
    public string Role { get; init; } = "";

    [JsonPropertyName("status")]
    public string Status { get; init; } = "";

    [JsonPropertyName("expires_at")]
    public DateTimeOffset ExpiresAt { get; init; }

    [JsonPropertyName("accepted_at")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public DateTimeOffset? AcceptedAt { get; init; }

    [JsonPropertyName("revoked_at")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public DateTimeOffset? RevokedAt { get; init; }

    [JsonPropertyName("created_at")]
    public DateTimeOffset CreatedAt { get; init; }

    public static InvitationResponse From(InvitationRecord r) => new()
    {
        Id         = r.Id,
        Email      = r.Email,
        Role       = r.Role,
        Status     = r.Status,
        ExpiresAt  = r.ExpiresAt,
        AcceptedAt = r.AcceptedAt,
        RevokedAt  = r.RevokedAt,
        CreatedAt  = r.CreatedAt,
    };
}
