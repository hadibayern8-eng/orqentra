using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;

namespace OrqentraApi.Connectors.Models;

public sealed class EventTypeDefinition
{
    [Required]
    [JsonPropertyName("event_type")]
    public string EventType { get; init; } = "";

    [Required]
    [JsonPropertyName("default_category")]
    public string DefaultCategory { get; init; } = "";

    [Required]
    [JsonPropertyName("default_subcategory")]
    public string DefaultSubcategory { get; init; } = "";

    [Required]
    [AllowedValues("critical", "high", "warning", "info")]
    [JsonPropertyName("default_severity")]
    public string DefaultSeverity { get; init; } = "";

    [JsonPropertyName("default_ai_tags")]
    public IReadOnlyList<string> DefaultAiTags { get; init; } = [];
}
