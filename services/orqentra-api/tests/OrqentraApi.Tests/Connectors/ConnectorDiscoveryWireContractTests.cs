using System.Text.Json;
using FluentAssertions;
using OrqentraApi.Connectors.Dto;
using OrqentraApi.Connectors.Framework;
using OrqentraApi.Connectors.Framework.Reads;
using Xunit;

namespace OrqentraApi.Tests.Connectors;

/// <summary>
/// Phase C+1-C2 contract-boundary review: pins BOTH discovery wire contracts against each other.
///
/// Two routes now sit on one path, and they must not converge:
///
///   POST /v1/connectors/{id}/discovery  — pre-existing EXECUTION route. Its wire contract is
///                                         frozen at commit f9fb460 and C+1-C2 was not authorised
///                                         to change it.
///   GET  /v1/connectors/{id}/discovery  — new persisted READ route, carrying the C+1-B snake_case
///                                         read contract.
///
/// C+1-C2 added [JsonPropertyName] attributes to the generic ConnectorDiscoveredEntity /
/// ConnectorDiscoverySnapshot types so the GET route serialises snake_case rather than the
/// ASP.NET default camelCase (this API registers no JsonOptions override). Those attributes are
/// safe for the POST route ONLY because the execution path never serialises the generic type: it
/// projects into ConnectorDiscoveredEntityResponse, which carries its own attributes. These tests
/// pin that separation from both sides, so neither a change to the generic type nor a "tidy-up" of
/// the execution DTO can silently move the POST contract.
///
/// The expected POST field sets below are transcribed from f9fb460 and are deliberately literal.
/// If a future phase intends to change the execution contract, it must change these lists
/// explicitly — which is the point.
/// </summary>
public sealed class ConnectorDiscoveryWireContractTests
{
    // ── POST /discovery — frozen execution contract ─────────────────────────────

    /// <summary>Entity field set as it existed at f9fb460, in wire form.</summary>
    private static readonly string[] PostEntityFields =
    [
        "name", "available", "accessible", "recommended_for_sync", "group", "field_count",
    ];

    /// <summary>Top-level discovery-response field set as it existed at f9fb460.</summary>
    private static readonly string[] PostResponseFields =
    [
        "connector_id", "source_system", "operation", "status", "started_at", "completed_at",
        "message", "warnings", "entities", "entities_discovered",
        "entities_recommended_for_sync", "source_version",
        // Runtime Event-Type H1c — the additive, observational next-run coverage report (null when none applies).
        "event_type_coverage",
    ];

    [Fact]
    public void PostDiscovery_EntityWireFields_AreExactlyTheFrozenSet()
    {
        var entity = SerializeExecution().GetProperty("entities")[0];

        entity.EnumerateObject().Select(p => p.Name)
            .Should().BeEquivalentTo(PostEntityFields,
                "the POST execution entity contract is frozen at f9fb460; C+1-C2 was not " +
                "authorised to add, remove or rename a field on it");
    }

    [Fact]
    public void PostDiscovery_TopLevelWireFields_AreExactlyTheFrozenSet()
    {
        SerializeExecution().EnumerateObject().Select(p => p.Name)
            .Should().BeEquivalentTo(PostResponseFields);
    }

    [Fact]
    public void PostDiscovery_DoesNotExposeWarningsOrAccessError_PerEntity()
    {
        // The shared projection (OdooDiscoveryProjection) now populates Warnings/AccessError on the
        // DOMAIN type for both discovery paths. The execution route's DTO deliberately does not
        // carry them, so this must remain invisible on the POST wire. Note the top-level
        // "warnings" (an operation-level diagnostic) is a DIFFERENT, pre-existing field and is
        // asserted present by PostDiscovery_TopLevelWireFields_AreExactlyTheFrozenSet.
        var entity = SerializeExecution().GetProperty("entities")[0];

        entity.TryGetProperty("warnings", out _).Should().BeFalse();
        entity.TryGetProperty("access_error", out _).Should().BeFalse();
    }

    [Fact]
    public void PostDiscovery_EntityFields_AreSnakeCase_NotCamelCase()
    {
        var entity = SerializeExecution().GetProperty("entities")[0];

        entity.TryGetProperty("recommended_for_sync", out _).Should().BeTrue();
        entity.TryGetProperty("field_count", out _).Should().BeTrue();
        entity.TryGetProperty("recommendedForSync", out _).Should().BeFalse();
        entity.TryGetProperty("fieldCount", out _).Should().BeFalse();
    }

    [Fact]
    public void PostDiscovery_PopulatedDomainWarnings_DoNotAlterTheProjectedCounts()
    {
        // Guards the other observable part of the execution response: the aggregate counters are
        // derived from the entity list, so sharing the projection must not change them.
        var json = SerializeExecution();

        json.GetProperty("entities_discovered").GetInt32().Should().Be(2);
        json.GetProperty("entities_recommended_for_sync").GetInt32().Should().Be(1);
    }

    // ── GET /discovery — C+1-B read contract ───────────────────────────────────

    [Fact]
    public void GetDiscovery_SnapshotWireFields_AreExactlyTheFrozenReadContract()
    {
        SerializeRead().EnumerateObject().Select(p => p.Name)
            .Should().BeEquivalentTo(
                ["connector_id", "organization_id", "status", "error", "discovered_at", "entities"]);
    }

    [Fact]
    public void GetDiscovery_EntityWireFields_IncludeWarningsAndAccessError()
    {
        var entity = SerializeRead().GetProperty("entities")[0];

        entity.EnumerateObject().Select(p => p.Name)
            .Should().BeEquivalentTo(
                ["name", "available", "accessible", "recommended_for_sync", "group",
                 "field_count", "warnings", "access_error"],
                "the read contract exposes the two additive C+1-B fields the panel needs");
    }

    [Fact]
    public void GetDiscovery_NeverExposesOdooVocabulary()
    {
        var raw = JsonSerializer.Serialize(ReadSnapshot());

        foreach (var forbidden in new[]
                 {
                     "odoo_version", "api_mode", "timezone", "date_format", "modules",
                     "sync_plan", "domains", "available_fields", "missing_fields",
                     "sync_type", "priority", "never_run",
                 })
        {
            raw.Should().NotContain(forbidden,
                "the generic read contract must carry no source-system vocabulary");
        }
    }

    [Fact]
    public void GetDiscovery_IsCamelCaseFree_UnderTheApiDefaultJsonPolicy()
    {
        // This API registers AddControllers() with no AddJsonOptions override, so the default
        // camelCase policy applies to any property without an explicit name. Serialising with
        // default options is therefore a faithful stand-in for the real pipeline.
        var raw = JsonSerializer.Serialize(ReadSnapshot(), new JsonSerializerOptions());

        raw.Should().NotContain("connectorId").And.NotContain("organizationId");
        raw.Should().NotContain("discoveredAt").And.NotContain("accessError");
        raw.Should().Contain("connector_id").And.Contain("access_error");
    }

    // ── Fixtures ───────────────────────────────────────────────────────────────

    private static JsonElement SerializeExecution()
    {
        var response = ConnectorDiscoveryResponse.From(
            ConnectorId, "odoo", new ConnectorDiscoveryOutcome
            {
                Operation = ConnectorOperation.Discovery,
                Status = ConnectorOperationStatus.Succeeded,
                StartedAt = Moment,
                CompletedAt = Moment,
                Message = null,
                Warnings = ["an operation-level diagnostic"],
                Entities = Entities,
                EntitiesDiscovered = Entities.Count,
                EntitiesRecommendedForSync = Entities.Count(e => e.RecommendedForSync),
                SourceVersion = "17.0",
            });

        return Parse(response);
    }

    private static JsonElement SerializeRead() => Parse(ReadSnapshot());

    private static ConnectorDiscoverySnapshot ReadSnapshot() => new()
    {
        ConnectorId = ConnectorId,
        OrganizationId = OrganizationId.ToString(),
        Status = ConnectorDiscoverySnapshotStatus.Success,
        Error = null,
        DiscoveredAt = Moment,
        Entities = Entities,
    };

    /// <summary>Entities WITH Warnings/AccessError populated — the shared projection's output.</summary>
    private static IReadOnlyList<ConnectorDiscoveredEntity> Entities =>
    [
        new()
        {
            Name = "sale.order",
            Available = true,
            Accessible = true,
            RecommendedForSync = true,
            Group = "sales",
            FieldCount = 3,
            Warnings = ["field 'x_custom' not mapped"],
            AccessError = null,
        },
        new()
        {
            Name = "res.partner",
            Available = true,
            Accessible = false,
            RecommendedForSync = false,
            Group = "sales",
            FieldCount = 1,
            Warnings = [],
            AccessError = "insufficient Odoo group permissions",
        },
    ];

    private static JsonElement Parse<T>(T value) =>
        JsonDocument.Parse(JsonSerializer.Serialize(value)).RootElement;

    private static readonly Guid ConnectorId = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly Guid OrganizationId = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly DateTimeOffset Moment =
        new(2026, 9, 8, 12, 0, 0, TimeSpan.Zero);
}
