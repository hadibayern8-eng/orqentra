using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;

namespace OrqentraApi.Connectors.Odoo;

public sealed class OdooConfigureRequest
{
    [Required, JsonPropertyName("url")]
    public string Url { get; init; } = "";

    [Required, JsonPropertyName("database")]
    public string Database { get; init; } = "";

    [Required, JsonPropertyName("username")]
    public string Username { get; init; } = "";

    // Never returned in API responses — stored in secret store only.
    [JsonPropertyName("api_key")]
    public string ApiKey { get; init; } = "";

    // API communication mode. Defaults to "auto" (auto-detect).
    // Valid values: "auto", "xmlrpc", "json2", "legacy_jsonrpc".
    [JsonPropertyName("api_mode")]
    public string ApiMode { get; init; } = OdooApiMode.Auto;

    // Optional: IANA or Windows timezone ID for the Odoo server/company.
    // Used to interpret naive datetime strings (no timezone suffix).
    // Example: "Europe/Berlin", "America/New_York", "UTC".
    // If omitted, UTC is assumed.
    [JsonPropertyName("timezone")]
    public string? Timezone { get; init; }

    // Optional: date field format hint. "DMY" (day-month-year, default) or "MDY" (US month-day-year).
    // Only affects ambiguous slash-separated date formats (e.g., 01/02/2026).
    // Odoo internal fields always use YYYY-MM-DD, so this is rarely needed.
    [JsonPropertyName("date_format")]
    public string? DateFormat { get; init; }
}
