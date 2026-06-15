using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;

namespace OrqentraApi.Connectors.Models;

public sealed class RetryPolicy
{
    [Range(0, 100)]
    [JsonPropertyName("max_retries")]
    public int MaxRetries { get; init; }

    [AllowedValues("linear", "exponential")]
    [JsonPropertyName("backoff_strategy")]
    public string BackoffStrategy { get; init; } = "";

    [JsonPropertyName("dlq_topic")]
    public string DlqTopic { get; init; } = "";
}
