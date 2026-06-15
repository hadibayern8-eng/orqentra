using FluentAssertions;
using OrqentraApi.Events;
using OrqentraApi.Events.Models;

namespace OrqentraApi.Tests.Events;

public sealed class EventServiceTests
{
    private static EventRecord MakeRecord(string orgId, string? eventId = null, string? ingestionTime = null) => new()
    {
        EventId            = eventId ?? Guid.NewGuid().ToString(),
        OrganizationId     = orgId,
        EventTime          = "2026-06-10 17:04:48.604",
        IngestionTime      = ingestionTime ?? "2026-06-10 17:05:00.000",
        SourceSystem       = "odoo",
        SourceCategory     = "erp",
        ConnectorId        = Guid.NewGuid().ToString(),
        Category           = "operational",
        Subcategory        = "logistics",
        PreliminarySeverity = "warning",
        FinalSeverity      = null,
        Payload            = """{"order_name":"S00001"}""",
        Entities           = """[{"type":"product","canonical_id":"p-1"}]""",
    };

    private static (InMemoryEventRepository repo, EventService svc) Build()
    {
        var repo = new InMemoryEventRepository();
        return (repo, new EventService(repo));
    }

    [Fact]
    public async Task ListRecentAsync_ReturnsOnlyCallerOrgEvents()
    {
        var (repo, svc) = Build();
        var orgA = $"org-{Guid.NewGuid():N}";
        var orgB = $"org-{Guid.NewGuid():N}";
        repo.Seed([MakeRecord(orgA), MakeRecord(orgB)]);

        var result = await svc.ListRecentAsync(orgA, 50);

        result.Should().HaveCount(1);
        result[0].OrganizationId.Should().Be(orgA);
    }

    [Fact]
    public async Task ListRecentAsync_ReturnsEmptyList_WhenNoEventsForOrg()
    {
        var (_, svc) = Build();
        var result = await svc.ListRecentAsync($"org-{Guid.NewGuid():N}", 50);
        result.Should().BeEmpty();
    }

    [Theory]
    [InlineData(0,   1)]    // clamps to minimum 1
    [InlineData(300, 200)]  // clamps to maximum 200
    [InlineData(50,  50)]   // passes through unchanged
    public async Task ListRecentAsync_ClampsLimit(int requestedLimit, int expectedLimit)
    {
        var (repo, svc) = Build();
        var orgId = $"org-{Guid.NewGuid():N}";
        // Seed 250 records so the clamp is observable
        repo.Seed(Enumerable.Range(0, 250).Select(i => MakeRecord(orgId, ingestionTime: $"2026-06-10 17:0{i / 60:D2}:{i % 60:D2}.000")));

        var result = await svc.ListRecentAsync(orgId, requestedLimit);

        result.Count.Should().BeLessOrEqualTo(expectedLimit);
    }

    [Fact]
    public async Task ListRecentAsync_OrdersByIngestionTimeDescending()
    {
        var (repo, svc) = Build();
        var orgId = $"org-{Guid.NewGuid():N}";
        repo.Seed([
            MakeRecord(orgId, ingestionTime: "2026-06-10 17:01:00.000"),
            MakeRecord(orgId, ingestionTime: "2026-06-10 17:03:00.000"),
            MakeRecord(orgId, ingestionTime: "2026-06-10 17:02:00.000"),
        ]);

        var result = await svc.ListRecentAsync(orgId, 50);

        result[0].IngestionTime.Should().Be("2026-06-10 17:03:00.000");
        result[1].IngestionTime.Should().Be("2026-06-10 17:02:00.000");
        result[2].IngestionTime.Should().Be("2026-06-10 17:01:00.000");
    }

    [Fact]
    public async Task GetByIdAsync_ReturnsEvent_WhenOrgMatches()
    {
        var (repo, svc) = Build();
        var orgId = $"org-{Guid.NewGuid():N}";
        var id = Guid.NewGuid().ToString();
        repo.Seed([MakeRecord(orgId, eventId: id)]);

        var result = await svc.GetByIdAsync(id, orgId);

        result.Should().NotBeNull();
        result!.EventId.Should().Be(id);
    }

    [Fact]
    public async Task GetByIdAsync_ReturnsNull_WhenOrgDoesNotMatch()
    {
        var (repo, svc) = Build();
        var orgA = $"org-{Guid.NewGuid():N}";
        var orgB = $"org-{Guid.NewGuid():N}";
        var id = Guid.NewGuid().ToString();
        repo.Seed([MakeRecord(orgA, eventId: id)]);

        var result = await svc.GetByIdAsync(id, orgB);

        result.Should().BeNull();
    }

    [Fact]
    public async Task GetByIdAsync_ReturnsNull_WhenEventNotFound()
    {
        var (_, svc) = Build();
        var result = await svc.GetByIdAsync(Guid.NewGuid().ToString(), "org-abc");
        result.Should().BeNull();
    }

    [Fact]
    public async Task ListRecentAsync_ParsesPayloadAsJsonObject()
    {
        var (repo, svc) = Build();
        var orgId = $"org-{Guid.NewGuid():N}";
        repo.Seed([MakeRecord(orgId)]);

        var result = await svc.ListRecentAsync(orgId, 1);

        result[0].Payload.ValueKind.Should().Be(System.Text.Json.JsonValueKind.Object);
        result[0].Payload.GetProperty("order_name").GetString().Should().Be("S00001");
    }

    [Fact]
    public async Task ListRecentAsync_ParsesEntitiesAsJsonArray()
    {
        var (repo, svc) = Build();
        var orgId = $"org-{Guid.NewGuid():N}";
        repo.Seed([MakeRecord(orgId)]);

        var result = await svc.ListRecentAsync(orgId, 1);

        result[0].Entities.ValueKind.Should().Be(System.Text.Json.JsonValueKind.Array);
    }

    [Fact]
    public async Task ListRecentAsync_HandlesMalformedJson_WithFallback()
    {
        var (repo, svc) = Build();
        var orgId = $"org-{Guid.NewGuid():N}";
        repo.Seed([MakeRecord(orgId) with { Payload = "NOT_JSON", Entities = "NOT_JSON" }]);

        var result = await svc.ListRecentAsync(orgId, 1);

        result[0].Payload.ValueKind.Should().Be(System.Text.Json.JsonValueKind.Object);  // fallback "{}"
        result[0].Entities.ValueKind.Should().Be(System.Text.Json.JsonValueKind.Array);  // fallback "[]"
    }

    // ── Search ────────────────────────────────────────────────────────────────

    [Fact]
    public async Task ListRecentAsync_WithSearch_ReturnsMatchingSourceSystem()
    {
        var (repo, svc) = Build();
        var orgId = $"org-{Guid.NewGuid():N}";
        repo.Seed([
            MakeRecord(orgId) with { EventId = Guid.NewGuid().ToString(), SourceSystem = "odoo"        },
            MakeRecord(orgId) with { EventId = Guid.NewGuid().ToString(), SourceSystem = "sap-hana"    },
            MakeRecord(orgId) with { EventId = Guid.NewGuid().ToString(), SourceSystem = "servicenow"  },
        ]);

        var result = await svc.ListRecentAsync(orgId, 50, search: "odoo");

        result.Should().HaveCount(1);
        result[0].SourceSystem.Should().Be("odoo");
    }

    [Fact]
    public async Task ListRecentAsync_WithSearch_IsCaseInsensitive()
    {
        var (repo, svc) = Build();
        var orgId = $"org-{Guid.NewGuid():N}";
        repo.Seed([MakeRecord(orgId) with { EventId = Guid.NewGuid().ToString(), SourceSystem = "Odoo" }]);

        var result = await svc.ListRecentAsync(orgId, 50, search: "ODOO");

        result.Should().HaveCount(1);
    }

    [Fact]
    public async Task ListRecentAsync_WithSearch_MatchesDepartment()
    {
        var (repo, svc) = Build();
        var orgId = $"org-{Guid.NewGuid():N}";
        repo.Seed([
            MakeRecord(orgId) with { EventId = Guid.NewGuid().ToString(), Department = "Enterprise Sales" },
            MakeRecord(orgId) with { EventId = Guid.NewGuid().ToString(), Department = "Finance"          },
        ]);

        var result = await svc.ListRecentAsync(orgId, 50, search: "enterprise");

        result.Should().HaveCount(1);
        result[0].Department.Should().Be("Enterprise Sales");
    }

    [Fact]
    public async Task ListRecentAsync_WithSearch_NullSearchReturnsAll()
    {
        var (repo, svc) = Build();
        var orgId = $"org-{Guid.NewGuid():N}";
        repo.Seed([
            MakeRecord(orgId) with { EventId = Guid.NewGuid().ToString() },
            MakeRecord(orgId) with { EventId = Guid.NewGuid().ToString() },
        ]);

        var result = await svc.ListRecentAsync(orgId, 50, search: null);

        result.Should().HaveCount(2);
    }

    [Fact]
    public async Task ListRecentAsync_WithSearch_IsAlwaysOrgScoped()
    {
        var (repo, svc) = Build();
        var orgA = $"org-{Guid.NewGuid():N}";
        var orgB = $"org-{Guid.NewGuid():N}";
        repo.Seed([
            MakeRecord(orgA) with { EventId = Guid.NewGuid().ToString(), SourceSystem = "odoo" },
            MakeRecord(orgB) with { EventId = Guid.NewGuid().ToString(), SourceSystem = "odoo" },
        ]);

        var result = await svc.ListRecentAsync(orgA, 50, search: "odoo");

        result.Should().HaveCount(1);
        result[0].OrganizationId.Should().Be(orgA);
    }
}
