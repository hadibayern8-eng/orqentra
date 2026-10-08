using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using OrqentraApi.Entities;

namespace OrqentraApi.Tests.Entities;

/// <summary>
/// Build Order Step 13, S13-6 — the entity API surface WITHOUT a database: authorization (401 / 403 before any lookup,
/// for every id), routing (<c>/proposals</c> is never an entity id), id validation (no lookup for an impossible id),
/// query validation, the bodiless decisions, the reviewer from the token, the wire shapes, and the safe 500 when the real
/// PostgreSQL repository cannot reach its database. A recording repository is the tripwire: every assertion that "nothing
/// was looked up" is made against its call log, which the positive cases prove is live.
/// </summary>
public sealed class EntityEndpointTests
{
    private static readonly Guid User = new("0a1b2c3d-0000-4000-8000-00000000000a");
    private const string Org = ApiWebApplicationFactory.DefaultOrgId;
    private static readonly string EntityId = "ent_" + new Guid("11111111-2222-4333-8444-555555555555");
    private static readonly Guid ProposalId = new("99999999-8888-4777-8666-555555555555");

    private static (ApiWebApplicationFactory Host, RecordingEntityRepository Repo) Build()
    {
        var repo = new RecordingEntityRepository();
        var host = new ApiWebApplicationFactory
        {
            TestOverrides = s =>
            {
                s.RemoveAll<IEntityRegistryRepository>();
                s.AddSingleton<IEntityRegistryRepository>(repo);
            },
        };
        return (host, repo);
    }

    private static HttpClient Client(ApiWebApplicationFactory host, string role = "admin", string? platformRole = null,
        bool includeRole = true, string? sub = null)
        => host.CreateClientWithToken(ApiWebApplicationFactory.MintToken(
            Org, role, platformRole, includeRole: includeRole, userId: sub ?? User.ToString()));

    private static readonly (string Method, string Url)[] Routes =
    [
        ("GET", "/v1/entities"),
        ("GET", "/v1/entities/proposals"),
        ("GET", $"/v1/entities/{EntityId}"),
        ("POST", $"/v1/entities/proposals/{ProposalId}/approve"),
        ("POST", $"/v1/entities/proposals/{ProposalId}/reject"),
    ];

    private static Task<HttpResponseMessage> Send(HttpClient client, string method, string url)
        => method == "GET" ? client.GetAsync(url) : client.PostAsync(url, content: null);

    // ── authorization ────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Unauthenticated_Is401_OnEveryRoute_WithNoLookup()
    {
        var (host, repo) = Build();
        using var _ = host;
        var anonymous = host.CreateClient();
        foreach (var (method, url) in Routes)
            (await Send(anonymous, method, url)).StatusCode.Should().Be(HttpStatusCode.Unauthorized, url);
        repo.Calls.Should().BeEmpty();
    }

    [Theory]
    [InlineData("employee")]
    [InlineData("manager")]
    [InlineData("executive")]
    [InlineData("Admin")]
    [InlineData("ANALYST")]
    public async Task ARoleOutsideEntityRead_Is403_OnEveryRoute_ForRealAndInventedIds_WithNoLookup(string role)
    {
        var (host, repo) = Build();
        using var _ = host;
        var client = Client(host, role);
        foreach (var (method, url) in Routes.Concat([("GET", "/v1/entities/not-an-id"), ("POST", "/v1/entities/proposals/xyz/approve")]))
            (await Send(client, method, url)).StatusCode.Should().Be(HttpStatusCode.Forbidden, $"{role} {url}");
        repo.Calls.Should().BeEmpty("authorization runs before any lookup, so a 403 says nothing about the target");
    }

    [Fact]
    public async Task PlatformSuperAdmin_IsNotATenantBypass_AndAMissingRoleFailsClosed()
    {
        var (host, repo) = Build();
        using var _ = host;
        foreach (var client in new[] { Client(host, "employee", platformRole: "super_admin"), Client(host, includeRole: false) })
            foreach (var (method, url) in Routes)
                (await Send(client, method, url)).StatusCode.Should().Be(HttpStatusCode.Forbidden, url);
        repo.Calls.Should().BeEmpty();
    }

    [Fact]
    public async Task Analyst_ReadsEverything_ButCannotDecide()
    {
        var (host, repo) = Build();
        using var _ = host;
        var analyst = Client(host, "analyst");
        foreach (var (method, url) in Routes.Take(3))
            (await Send(analyst, method, url)).StatusCode.Should().BeOneOf(HttpStatusCode.OK, HttpStatusCode.NotFound);
        repo.Calls.Should().Equal("ListEntities", "ListProposals", "GetEntity");
        repo.Calls.Clear();
        foreach (var (method, url) in Routes.Skip(3))
            (await Send(analyst, method, url)).StatusCode.Should().Be(HttpStatusCode.Forbidden, url);
        repo.Calls.Should().BeEmpty("EntityRead alone never reaches a decision");
    }

    [Fact]
    public async Task Admin_Decides_AsTheTokensSubject_InTheTokensOrganization()
    {
        var (host, repo) = Build();
        using var _ = host;
        repo.Decision = ProposalDecisionStatus.Approved;
        var r = await Client(host).PostAsync($"/v1/entities/proposals/{ProposalId}/approve?organization_id=00000000-0000-0000-0000-000000000002&reviewed_by=x", null);
        r.StatusCode.Should().Be(HttpStatusCode.OK);
        repo.Calls.Should().Equal("Approve");
        repo.LastOrganization.Should().Be(Guid.Parse(Org));
        repo.LastActor!.Value.UserId.Should().Be(User);
        repo.LastProposal.Should().Be(ProposalId);
        var data = JsonNode.Parse(await r.Content.ReadAsStringAsync())!["data"]!.AsObject();
        data.Select(k => k.Key).Should().Equal("proposal_id", "status", "survivor_entity_id", "retired_entity_id");
    }

    [Theory]
    [InlineData("00000000-0000-0000-0000-0000000000u1")]
    [InlineData("00000000-0000-0000-0000-00000000000A")]
    [InlineData("system")]
    public async Task ADecisionWithoutAUuidSubject_Is401_NeverAFakeReviewer(string sub)
    {
        var (host, repo) = Build();
        using var _ = host;
        (await Client(host, sub: sub).PostAsync($"/v1/entities/proposals/{ProposalId}/reject", null))
            .StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        repo.Calls.Should().BeEmpty();
    }

    // ── routing and ids ──────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Proposals_IsTheProposalList_NeverAnEntityId()
    {
        var (host, repo) = Build();
        using var _ = host;
        (await Client(host).GetAsync("/v1/entities/proposals")).StatusCode.Should().Be(HttpStatusCode.OK);
        repo.Calls.Should().Equal("ListProposals");
    }

    [Theory]
    [InlineData("proposal")]
    [InlineData("ent_proposed_acme")]
    [InlineData("ent_11111111-2222-4333-8444-55555555555")]
    [InlineData("ent_11111111-2222-4333-8444-5555555555555")]
    [InlineData("ENT_11111111-2222-4333-8444-555555555555")]
    [InlineData("ent_11111111-2222-4333-8444-55555555555A")]
    [InlineData("ent_{11111111-2222-4333-8444-555555555555}")]
    [InlineData("11111111-2222-4333-8444-555555555555")]
    [InlineData("ent_11111111-2222-4333-8444-555555555555%20")]
    [InlineData("%27%20OR%201%3D1")]
    public async Task AnImpossibleEntityId_IsTheUnknown404_WithoutALookup(string id)
    {
        var (host, repo) = Build();
        using var _ = host;
        var client = Client(host);
        var malformed = await client.GetAsync($"/v1/entities/{id}");
        repo.Calls.Should().BeEmpty($"'{id}' cannot be a canonical id");
        var unknown = await client.GetAsync($"/v1/entities/{EntityId}");
        repo.Calls.Should().Equal("GetEntity");
        malformed.StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await Stable(malformed)).Should().Be(await Stable(unknown));
    }

    [Theory]
    [InlineData("approve", "99999999-8888-4777-8666-55555555555A")]
    [InlineData("approve", "{99999999-8888-4777-8666-555555555555}")]
    [InlineData("reject", "99999999888847778666555555555555")]
    [InlineData("reject", "not-a-uuid")]
    public async Task AnImpossibleProposalId_IsTheUnknown404_WithoutALookup(string action, string id)
    {
        var (host, repo) = Build();
        using var _ = host;
        var client = Client(host);
        var malformed = await client.PostAsync($"/v1/entities/proposals/{id}/{action}", null);
        repo.Calls.Should().BeEmpty();
        var unknown = await client.PostAsync($"/v1/entities/proposals/{ProposalId}/{action}", null);
        repo.Calls.Should().ContainSingle();
        malformed.StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await Stable(malformed)).Should().Be(await Stable(unknown));
        (await Stable(unknown)).Should().Contain("ENTITY_PROPOSAL_NOT_FOUND");
    }

    [Fact]
    public async Task NoOtherEntityRouteExists()
    {
        var (host, repo) = Build();
        using var _ = host;
        var client = Client(host);
        (await client.PatchAsync($"/v1/entities/{EntityId}", JsonContent.Create(new { name = "x" }))).StatusCode
            .Should().BeOneOf(HttpStatusCode.MethodNotAllowed, HttpStatusCode.NotFound);
        (await client.DeleteAsync($"/v1/entities/{EntityId}")).StatusCode.Should().BeOneOf(HttpStatusCode.MethodNotAllowed, HttpStatusCode.NotFound);
        (await client.PostAsJsonAsync("/v1/entities", new { name = "x" })).StatusCode.Should().BeOneOf(HttpStatusCode.MethodNotAllowed, HttpStatusCode.NotFound);
        (await client.PostAsync($"/v1/entities/{EntityId}/merge", null)).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await client.GetAsync($"/v1/entities/{EntityId}/graph")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        repo.Calls.Should().BeEmpty();
    }

    // ── decisions ────────────────────────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData("approve")]
    [InlineData("reject")]
    public async Task ADecisionBody_Is400_AndNeverReachesTheRepository(string action)
    {
        var (host, repo) = Build();
        using var _ = host;
        var r = await Client(host).PostAsJsonAsync($"/v1/entities/proposals/{ProposalId}/{action}",
            new { reviewed_by = Guid.NewGuid(), survivor_entity_id = EntityId, organization_id = Guid.NewGuid() });
        r.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await Code(r)).Should().Be("VALIDATION_INVALID_FORMAT");
        repo.Calls.Should().BeEmpty();
    }

    [Theory]
    [InlineData("approve")]
    [InlineData("reject")]
    public async Task AConflict_Is409_EntityMergeConflict(string action)
    {
        var (host, repo) = Build();
        using var _ = host;
        repo.Decision = ProposalDecisionStatus.Conflict;
        var r = await Client(host).PostAsync($"/v1/entities/proposals/{ProposalId}/{action}", null);
        r.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await Code(r)).Should().Be("ENTITY_MERGE_CONFLICT");
    }

    // ── query validation ─────────────────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData("/v1/entities?type=company", HttpStatusCode.BadRequest, "VALIDATION_INVALID_ENUM")]
    [InlineData("/v1/entities?type=Party", HttpStatusCode.BadRequest, "VALIDATION_INVALID_ENUM")]
    [InlineData("/v1/entities?status=deleted", HttpStatusCode.BadRequest, "VALIDATION_INVALID_ENUM")]
    [InlineData("/v1/entities?limit=0", HttpStatusCode.BadRequest, "VALIDATION_OUT_OF_RANGE")]
    [InlineData("/v1/entities?limit=101", HttpStatusCode.BadRequest, "VALIDATION_OUT_OF_RANGE")]
    [InlineData("/v1/entities?limit=-1", HttpStatusCode.BadRequest, "VALIDATION_INVALID_FORMAT")]
    [InlineData("/v1/entities?limit=ten", HttpStatusCode.BadRequest, "VALIDATION_INVALID_FORMAT")]
    [InlineData("/v1/entities?q=", HttpStatusCode.BadRequest, "VALIDATION_OUT_OF_RANGE")]
    [InlineData("/v1/entities?q=%20%20%20", HttpStatusCode.BadRequest, "VALIDATION_INVALID_FORMAT")]
    [InlineData("/v1/entities?cursor=not-a-cursor", HttpStatusCode.UnprocessableEntity, "VALIDATION_ERROR")]
    [InlineData("/v1/entities/proposals?status=open", HttpStatusCode.BadRequest, "VALIDATION_INVALID_ENUM")]
    [InlineData("/v1/entities/proposals?limit=1000", HttpStatusCode.BadRequest, "VALIDATION_OUT_OF_RANGE")]
    [InlineData("/v1/entities/proposals?cursor=e30", HttpStatusCode.UnprocessableEntity, "VALIDATION_ERROR")]
    public async Task InvalidQueries_AreRefusedWithTheContractCodes_WithoutALookup(string url, HttpStatusCode status, string code)
    {
        var (host, repo) = Build();
        using var _ = host;
        var r = await Client(host).GetAsync(url);
        r.StatusCode.Should().Be(status);
        (await Code(r)).Should().Be(code);
        repo.Calls.Should().BeEmpty();
    }

    [Fact]
    public async Task ASearchLongerThan100_IsOutOfRange()
    {
        var (host, repo) = Build();
        using var _ = host;
        var r = await Client(host).GetAsync("/v1/entities?q=" + new string('a', 101));
        (await Code(r)).Should().Be("VALIDATION_OUT_OF_RANGE");
        repo.Calls.Should().BeEmpty();
    }

    [Fact]
    public async Task ACursorFromTheOtherList_OrCarryingAnyExtraField_IsRefused()
    {
        var (host, repo) = Build();
        using var _ = host;
        var client = Client(host);
        var proposalCursor = EntityRegistryCursorCodec.Encode(new(EntityCursorKind.Proposal, DateTimeOffset.UtcNow, ProposalId.ToString()));
        (await client.GetAsync("/v1/entities?cursor=" + proposalCursor)).StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        var withOrg = EntityRegistryCursorTests.Raw(
            $$"""{"v":1,"k":"entity","c":"2026-10-08T00:00:00.0000000+00:00","i":"{{EntityId}}","o":"00000000-0000-0000-0000-000000000002"}""");
        (await client.GetAsync("/v1/entities?cursor=" + withOrg)).StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity,
            "a cursor never carries a tenant, and a smuggled one is refused rather than ignored");
        repo.Calls.Should().BeEmpty();
    }

    [Fact]
    public async Task TheListQuery_ReachesTheRepository_Normalized_WithDefaults_AndTheTokensTenant()
    {
        var (host, repo) = Build();
        using var _ = host;
        var client = Client(host);
        (await client.GetAsync("/v1/entities?organization_id=00000000-0000-0000-0000-000000000002")).StatusCode.Should().Be(HttpStatusCode.OK);
        repo.LastEntityQuery.Should().Be(new EntityListQuery(null, "active", null, 50, null));
        repo.LastOrganization.Should().Be(Guid.Parse(Org));
        (await client.GetAsync("/v1/entities?type=party&status=merged&q=%20%20ACME%E2%80%83%20Ltd%20&limit=7")).StatusCode.Should().Be(HttpStatusCode.OK);
        repo.LastEntityQuery.Should().Be(new EntityListQuery("party", "merged", "acme ltd", 7, null));
        (await client.GetAsync("/v1/entities/proposals")).StatusCode.Should().Be(HttpStatusCode.OK);
        repo.LastProposalQuery.Should().Be(new ProposalListQuery("pending", 50, null));
    }

    // ── wire shapes ──────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task TheWireShapes_AreExactlyTheContract_AndCarryNoEvidenceOrAttribution()
    {
        var (host, repo) = Build();
        using var _ = host;
        var client = Client(host);

        var list = JsonNode.Parse(await (await client.GetAsync("/v1/entities")).Content.ReadAsStringAsync())!;
        list["data"]!.AsObject().Select(k => k.Key).Should().Equal("items", "next_cursor");
        list["data"]!["items"]![0]!.AsObject().Select(k => k.Key).Should().Equal(
            "id", "name", "type", "status", "alias_count", "source_systems", "created_at");
        list["pagination"]!["has_more"]!.GetValue<bool>().Should().BeTrue();
        list["data"]!["next_cursor"]!.GetValue<string>().Should().Be(list["pagination"]!["cursor"]!.GetValue<string>());

        var detail = JsonNode.Parse(await (await client.GetAsync($"/v1/entities/{RecordingEntityRepository.KnownEntity}")).Content.ReadAsStringAsync())!;
        detail["data"]!.AsObject().Select(k => k.Key).Should().Equal("id", "name", "type", "status", "merged_into_id", "merged_at",
            "created_at", "aliases", "alias_count", "aliases_truncated", "pending_proposal_count");
        detail["data"]!["aliases"]![0]!.AsObject().Select(k => k.Key).Should().Equal(
            "connector_id", "source_system", "source_model", "source_id", "link_method", "confidence_score", "created_at");

        var proposals = JsonNode.Parse(await (await client.GetAsync("/v1/entities/proposals")).Content.ReadAsStringAsync())!;
        proposals["data"]!["items"]![0]!.AsObject().Select(k => k.Key).Should().Equal("id", "status", "origin", "confidence_score",
            "evidence_type", "created_at", "reviewed_at", "reviewed_by", "superseded_at", "superseded_reason", "stale", "source", "target");
        proposals["data"]!["items"]![0]!["source"]!.AsObject().Select(k => k.Key).Should().Equal(
            "id", "name", "type", "status", "alias_count", "source_systems");

        foreach (var body in new[] { list, detail, proposals })
            body.ToJsonString().Should().NotContain("fingerprint").And.NotContain("digest").And.NotContain("subject_alias")
                .And.NotContain("founding");
    }

    // ── database failure ─────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task TheRealRepository_WithAnUnreachableDatabase_IsASafe500_NeverEmptyOr404()
    {
        // The default test host keeps the PRODUCTION repository, pointed at a connection string that is never answerable.
        using var host = new ApiWebApplicationFactory();
        var client = Client(host);
        foreach (var (method, url) in Routes)
        {
            var r = await Send(client, method, url);
            r.StatusCode.Should().Be(HttpStatusCode.InternalServerError, url);
            var body = await r.Content.ReadAsStringAsync();
            (await Code(r)).Should().Be("INTERNAL_ERROR");
            body.Should().NotContain("Npgsql").And.NotContain("127.0.0.1").And.NotContain("refused").And.NotContain("orqentra_api");
        }
    }

    // ── helpers ──────────────────────────────────────────────────────────────────────────────────────────

    private static async Task<string> Code(HttpResponseMessage r)
        => JsonNode.Parse(await r.Content.ReadAsStringAsync())!["errors"]![0]!["code"]!.GetValue<string>();

    private static async Task<string> Stable(HttpResponseMessage r)
    {
        var json = JsonNode.Parse(await r.Content.ReadAsStringAsync())!.AsObject();
        json["meta"]!.AsObject().Remove("request_id");
        json["meta"]!.AsObject().Remove("timestamp");
        return ((int)r.StatusCode) + json.ToJsonString();
    }
}

/// <summary>A repository that records every call and answers from a tiny fixed world.</summary>
internal sealed class RecordingEntityRepository : IEntityRegistryRepository
{
    public static readonly string KnownEntity = "ent_" + new Guid("aaaaaaaa-bbbb-4ccc-8ddd-eeeeeeeeeeee");
    private static readonly EntitySummary Summary = new(KnownEntity, "Acme", "party", "active", 1, ["odoo"]);

    public List<string> Calls { get; } = [];
    public ProposalDecisionStatus Decision { get; set; } = ProposalDecisionStatus.NotFound;
    public Guid? LastOrganization { get; private set; }
    public Guid? LastProposal { get; private set; }
    public EntityReviewActor? LastActor { get; private set; }
    public EntityListQuery? LastEntityQuery { get; private set; }
    public ProposalListQuery? LastProposalQuery { get; private set; }

    private readonly object _gate = new();
    private void Record(string call, Guid org) { lock (_gate) { Calls.Add(call); LastOrganization = org; } }

    public Task<EntityPage> ListEntitiesAsync(Guid organizationId, EntityListQuery query, CancellationToken ct)
    {
        Record("ListEntities", organizationId);
        LastEntityQuery = query;
        return Task.FromResult(new EntityPage(
            [new EntityListItem(KnownEntity, "Acme", "party", "active", 1, ["odoo"], DateTimeOffset.UtcNow)],
            new EntityRegistryCursor(EntityCursorKind.Entity, DateTimeOffset.UtcNow, KnownEntity)));
    }

    public Task<EntityDetail?> GetEntityAsync(Guid organizationId, string entityId, CancellationToken ct)
    {
        Record("GetEntity", organizationId);
        return Task.FromResult(entityId == KnownEntity
            ? new EntityDetail(KnownEntity, "Acme", "party", "active", null, null, DateTimeOffset.UtcNow,
                [new EntityAlias(Guid.NewGuid(), "odoo", "res.partner", "7", "created", 1.0, DateTimeOffset.UtcNow)], 1, false, 0)
            : null);
    }

    public Task<ProposalPage> ListProposalsAsync(Guid organizationId, ProposalListQuery query, CancellationToken ct)
    {
        Record("ListProposals", organizationId);
        LastProposalQuery = query;
        return Task.FromResult(new ProposalPage(
            [new MergeProposal(Guid.NewGuid(), "pending", "canonical_birth", 0.8, "name_similarity", DateTimeOffset.UtcNow,
                null, null, null, null, false, Summary, Summary)], null));
    }

    public Task<ProposalDecision> ApproveAsync(Guid organizationId, Guid proposalId, EntityReviewActor actor, CancellationToken ct)
    {
        Record("Approve", organizationId);
        LastProposal = proposalId;
        LastActor = actor;
        return Task.FromResult(new ProposalDecision(Decision, proposalId, KnownEntity, "ent_" + Guid.NewGuid()));
    }

    public Task<ProposalDecision> RejectAsync(Guid organizationId, Guid proposalId, EntityReviewActor actor, CancellationToken ct)
    {
        Record("Reject", organizationId);
        LastProposal = proposalId;
        LastActor = actor;
        return Task.FromResult(new ProposalDecision(Decision == ProposalDecisionStatus.Approved ? ProposalDecisionStatus.Rejected : Decision, proposalId));
    }
}
