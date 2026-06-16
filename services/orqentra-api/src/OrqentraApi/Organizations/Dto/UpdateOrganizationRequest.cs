using System.Text.Json.Serialization;

namespace OrqentraApi.Organizations.Dto;

public sealed class UpdateOrganizationRequest
{
    [JsonPropertyName("name")]
    public string? Name { get; init; }

    [JsonPropertyName("timezone")]
    public string? Timezone { get; init; }
}
