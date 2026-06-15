using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;

namespace OrqentraApi.Connectors.Models;

public sealed class RateLimitPolicy
{
    [Range(1, int.MaxValue)]
    [JsonPropertyName("max_requests_per_minute")]
    public int MaxRequestsPerMinute { get; init; }

    [Range(1, int.MaxValue)]
    [JsonPropertyName("burst_ceiling")]
    public int BurstCeiling { get; init; }
}
