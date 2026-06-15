using System.Text.Json.Serialization;

namespace OrqentraApi.Connectors.Odoo;

public sealed record OdooTestResult(
    [property: JsonPropertyName("success")]            bool           Success,
    [property: JsonPropertyName("message")]            string         Message,
    [property: JsonPropertyName("checked_at")]         DateTimeOffset CheckedAt,
    [property: JsonPropertyName("mock_mode")]          bool           MockMode,
    [property: JsonPropertyName("detected_api_mode")]  string?        DetectedApiMode = null,
    [property: JsonPropertyName("odoo_version")]       string?        OdooVersion     = null
);
