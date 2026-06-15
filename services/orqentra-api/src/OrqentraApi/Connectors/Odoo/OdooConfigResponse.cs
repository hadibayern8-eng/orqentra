using System.Text.Json.Serialization;

namespace OrqentraApi.Connectors.Odoo;

/// <summary>
/// Non-secret Odoo connector config returned to the frontend for pre-filling the Configure form.
/// api_key is never included.
/// </summary>
public sealed record OdooConfigResponse(
    [property: JsonPropertyName("url")]                   string  Url,
    [property: JsonPropertyName("database")]              string  Database,
    [property: JsonPropertyName("username")]              string  Username,
    [property: JsonPropertyName("api_mode")]              string  ApiMode,
    [property: JsonPropertyName("detected_api_mode")]     string? DetectedApiMode,
    [property: JsonPropertyName("detected_odoo_version")] string? DetectedOdooVersion,
    [property: JsonPropertyName("timezone")]              string? Timezone           = null,
    [property: JsonPropertyName("date_format")]           string? DateFormat         = null
);
