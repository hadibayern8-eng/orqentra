using System.Text.Json.Serialization;

namespace OrqentraApi.Users.Dto;

/// <summary>
/// Safe user projection returned by the API.
/// Never includes password_hash, mfa_secret, refresh tokens, or any internal security field.
/// deactivated_at is included only when the caller requested include_deactivated=true;
/// the controller sets it to null otherwise.
/// </summary>
public sealed class UserResponse
{
    [JsonPropertyName("id")]
    public Guid Id { get; init; }

    [JsonPropertyName("email")]
    public string Email { get; init; } = "";

    [JsonPropertyName("role")]
    public string Role { get; init; } = "";

    [JsonPropertyName("mfa_enabled")]
    public bool MfaEnabled { get; init; }

    [JsonPropertyName("created_at")]
    public DateTimeOffset CreatedAt { get; init; }

    [JsonPropertyName("deactivated_at")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public DateTimeOffset? DeactivatedAt { get; init; }

    public static UserResponse From(UserRecord r, bool includeDeactivated) => new()
    {
        Id             = r.Id,
        Email          = r.Email,
        Role           = r.Role,
        MfaEnabled     = r.MfaEnabled,
        CreatedAt      = r.CreatedAt,
        DeactivatedAt  = includeDeactivated ? r.DeactivatedAt : null,
    };
}
