using System.Text.Json;
using System.Text.Json.Serialization;
using OrqentraApi.Events.Models;

namespace OrqentraApi.Events.Dto;

public sealed class EventResponse
{
    [JsonPropertyName("event_id")]                 public string      EventId                 { get; init; } = "";
    [JsonPropertyName("organization_id")]          public string      OrganizationId          { get; init; } = "";
    [JsonPropertyName("event_time")]               public string      EventTime               { get; init; } = "";
    [JsonPropertyName("ingestion_time")]           public string      IngestionTime           { get; init; } = "";
    [JsonPropertyName("source_system")]            public string      SourceSystem            { get; init; } = "";
    [JsonPropertyName("source_category")]          public string      SourceCategory          { get; init; } = "";
    [JsonPropertyName("source_raw")]               public string?     SourceRaw               { get; init; }
    [JsonPropertyName("connector_id")]             public string      ConnectorId             { get; init; } = "";
    [JsonPropertyName("department")]               public string?     Department              { get; init; }
    [JsonPropertyName("location")]                 public string?     Location                { get; init; }
    [JsonPropertyName("category")]                 public string      Category                { get; init; } = "";
    [JsonPropertyName("subcategory")]              public string      Subcategory             { get; init; } = "";
    [JsonPropertyName("preliminary_severity")]     public string      PreliminarySeverity     { get; init; } = "";
    [JsonPropertyName("final_severity")]           public string?     FinalSeverity           { get; init; }
    [JsonPropertyName("entity_resolution_status")] public string?     EntityResolutionStatus  { get; init; }
    [JsonPropertyName("payload")]                  public JsonElement Payload                 { get; init; }
    [JsonPropertyName("entities")]                 public JsonElement Entities                { get; init; }

    internal static EventResponse From(EventRecord r) => new()
    {
        EventId                = r.EventId,
        OrganizationId         = r.OrganizationId,
        EventTime              = r.EventTime,
        IngestionTime          = r.IngestionTime,
        SourceSystem           = r.SourceSystem,
        SourceCategory         = r.SourceCategory,
        SourceRaw              = r.SourceRaw,
        ConnectorId            = r.ConnectorId,
        Department             = r.Department,
        Location               = r.Location,
        Category               = r.Category,
        Subcategory            = r.Subcategory,
        PreliminarySeverity    = r.PreliminarySeverity,
        FinalSeverity          = r.FinalSeverity,
        EntityResolutionStatus = r.EntityResolutionStatus,
        Payload                = ParseJson(r.Payload, "{}"),
        Entities               = ParseJson(r.Entities, "[]"),
    };

    private static JsonElement ParseJson(string json, string fallback)
    {
        try   { return JsonDocument.Parse(json).RootElement.Clone(); }
        catch (JsonException) { return JsonDocument.Parse(fallback).RootElement.Clone(); }
    }
}
