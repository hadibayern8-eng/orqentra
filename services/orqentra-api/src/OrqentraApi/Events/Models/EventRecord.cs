using System.Text.Json.Serialization;

namespace OrqentraApi.Events.Models;

/// <summary>
/// Internal model matching the orqentra.events ClickHouse table columns.
/// Deserialized from JSONEachRow format where DateTime64 arrives as
/// "YYYY-MM-DD HH:mm:ss.SSS" and UUID arrives as "xxxxxxxx-xxxx-..." string.
/// </summary>
public sealed record EventRecord
{
    [JsonPropertyName("event_id")]           public string  EventId              { get; init; } = "";
    [JsonPropertyName("organization_id")]    public string  OrganizationId       { get; init; } = "";
    [JsonPropertyName("event_time")]         public string  EventTime            { get; init; } = "";
    [JsonPropertyName("ingestion_time")]     public string  IngestionTime        { get; init; } = "";
    [JsonPropertyName("source_system")]      public string  SourceSystem         { get; init; } = "";
    [JsonPropertyName("source_category")]    public string  SourceCategory       { get; init; } = "";
    [JsonPropertyName("connector_id")]       public string  ConnectorId          { get; init; } = "";
    [JsonPropertyName("raw_event_id")]       public string? RawEventId           { get; init; }
    [JsonPropertyName("source_raw")]         public string? SourceRaw            { get; init; }
    [JsonPropertyName("department")]         public string? Department           { get; init; }
    [JsonPropertyName("location")]           public string? Location             { get; init; }
    [JsonPropertyName("category")]           public string  Category             { get; init; } = "";
    [JsonPropertyName("subcategory")]        public string  Subcategory          { get; init; } = "";
    [JsonPropertyName("preliminary_severity")] public string PreliminarySeverity { get; init; } = "";
    [JsonPropertyName("final_severity")]     public string? FinalSeverity        { get; init; }
    [JsonPropertyName("entities")]           public string  Entities             { get; init; } = "[]";
    [JsonPropertyName("entity_resolution_status")] public string? EntityResolutionStatus { get; init; }
    [JsonPropertyName("payload")]            public string  Payload              { get; init; } = "{}";
}
