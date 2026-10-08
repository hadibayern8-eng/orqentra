using System.Net;
using System.Text.Json.Nodes;
using FluentAssertions;
using Npgsql;
using static OrqentraApi.Tests.Tenancy.EntityRegistryRlsFixture;

namespace OrqentraApi.Tests.Tenancy;

/// <summary>
/// Build Order Step 13, S13-6 — the entity / proposal API on REAL PostgreSQL at the frozen V044, through the real host as
/// the literal restricted <c>orqentra_api</c> login (scripts/test-entity-api-harness.ps1 builds the disposable cluster).
///
/// Proves: tenant isolation of list / detail / proposals; byte-identical unknown-vs-foreign 404s; data minimization (no
/// digest, fingerprint or attribution — the seeded marker values never appear); keyset pagination over several pages;
/// the complete merge transaction (target survives, aliases move with founding identity intact, one-hop re-pointing,
/// sibling entity_merged supersession, unrelated rows untouched, one audit row); rejection; terminal immutability; the
/// approve / reject races; the approve-vs-resolver-supersede race; audit-failure atomicity; and that the frozen S13-2
/// grant surface is exactly sufficient.
/// </summary>
[Collection(RealPostgresCollection.Name)]
public sealed class EntityRegistryApiRlsTests : IAsyncLifetime, IDisposable
{
    private readonly ApiWebApplicationFactory _host = Host();

    public Task InitializeAsync() => RlsHarnessEnvironment.ApiSkipReason is null && RlsHarnessEnvironment.AdminSkipReason is null
        ? ResetAsync()
        : Task.CompletedTask;

    public Task DisposeAsync() => Task.CompletedTask;
    public void Dispose() => _host.Dispose();

    private HttpClient AdminClientA => Client(_host, OrgA, AdminA);
    private HttpClient AnalystClientA => Client(_host, OrgA, AnalystA, "analyst");
    private HttpClient AdminClientB => Client(_host, OrgB, AdminB);

    // ── 0. The harness is subject to RLS ─────────────────────────────────────────────────────────────────

    [RequiresBothRlsConnectionsFact]
    public async Task TheApiConnection_IsTheRestrictedRuntimeRole_AndSeesNothingWithoutTenantContext()
    {
        await CanonicalAsync(OrgA, "Visible only in context");
        await using var api = await ApiAsync();
        (await ScalarAsync(api, "SELECT current_user || '|' || session_user || '|' || (SELECT rolsuper::text || rolbypassrls::text FROM pg_roles WHERE rolname = current_user)"))
            .Should().Be("orqentra_api|orqentra_api|falsefalse");
        (await ScalarAsync(api, "SELECT count(id) FROM entity_canonical")).Should().Be(0L, "FORCE RLS: no tenant context, no rows");
    }

    // ── 1. Entity list: tenancy, filters, minimization ───────────────────────────────────────────────────

    [RequiresBothRlsConnectionsFact]
    public async Task EntityList_IsTenantScoped_AndNoQueryParameterWidensIt()
    {
        var a = await CanonicalAsync(OrgA, "Acme Trading");
        var b = await CanonicalAsync(OrgB, "Beta Supplies");
        await AliasAsync(OrgA, a);
        await AliasAsync(OrgB, b);

        var listA = await JsonAsync(await AdminClientA.GetAsync($"/v1/entities?organization_id={OrgB}&org={OrgB}"));
        Ids(listA).Should().Equal(a);
        var listB = await JsonAsync(await AdminClientB.GetAsync("/v1/entities"));
        Ids(listB).Should().Equal(b);
        listA["meta"]!["organization_id"]!.GetValue<string>().Should().Be(OrgA.ToString());
    }

    [RequiresBothRlsConnectionsFact]
    public async Task EntityList_Filters_ByTypeStatusAndNormalizedSubstring_WithLikeMetacharactersLiteral()
    {
        var party = await CanonicalAsync(OrgA, "Acme Trading");
        var product = await CanonicalAsync(OrgA, "ACME   Widget 100%", "product");
        var survivor = await CanonicalAsync(OrgA, "Survivor Ltd");
        var merged = await CanonicalAsync(OrgA, "Acme_Old", status: "merged", mergedInto: survivor);

        Ids(await JsonAsync(await AdminClientA.GetAsync("/v1/entities"))).Should().BeEquivalentTo([party, product, survivor],
            "the default status is active");
        Ids(await JsonAsync(await AdminClientA.GetAsync("/v1/entities?status=merged"))).Should().Equal(merged);
        Ids(await JsonAsync(await AdminClientA.GetAsync("/v1/entities?type=product"))).Should().Equal(product);
        Ids(await JsonAsync(await AdminClientA.GetAsync("/v1/entities?q=%20acme%20%20WIDGET"))).Should().Equal(new[] { product },
            "q is company-name normalized (case and whitespace) and matched as a substring of name_key");
        Ids(await JsonAsync(await AdminClientA.GetAsync("/v1/entities?q=100%25"))).Should().Equal(product);
        Ids(await JsonAsync(await AdminClientA.GetAsync("/v1/entities?q=%25"))).Should().Equal(new[] { product },
            "'%' is matched literally, never as a wildcard");
        Ids(await JsonAsync(await AdminClientA.GetAsync("/v1/entities?q=acme_&status=merged"))).Should().Equal(merged);
        Ids(await JsonAsync(await AdminClientA.GetAsync("/v1/entities?q=acme_"))).Should().BeEmpty("'_' is literal too");
    }

    [RequiresBothRlsConnectionsFact]
    public async Task EntityList_Item_HasExactlyTheContractFields_WithAliasCountAndSourceSystems()
    {
        var a = await CanonicalAsync(OrgA, "Acme Trading");
        await AliasAsync(OrgA, a, ConnA);
        await AliasAsync(OrgA, a, ConnA2);

        var item = (await JsonAsync(await AdminClientA.GetAsync("/v1/entities")))["data"]!["items"]![0]!.AsObject();
        item.Select(p => p.Key).Should().BeEquivalentTo(["id", "name", "type", "status", "alias_count", "source_systems", "created_at"]);
        item["alias_count"]!.GetValue<long>().Should().Be(2);
        item["source_systems"]!.AsArray().Select(n => n!.GetValue<string>()).Should().Equal("odoo");
    }

    // ── 2. Cursor pagination ─────────────────────────────────────────────────────────────────────────────

    [RequiresBothRlsConnectionsFact]
    public async Task EntityList_Pages_AreDeterministic_Complete_AndDuplicateFree_IncludingCreatedAtTies()
    {
        var tie = DateTime.UtcNow.AddMinutes(-30);
        var expected = new List<string>();
        for (var i = 0; i < 4; i++) expected.Add(await CanonicalAsync(OrgA, $"Tie {i}", createdAt: tie));
        for (var i = 0; i < 3; i++) expected.Add(await CanonicalAsync(OrgA, $"Later {i}", createdAt: tie.AddMinutes(i + 1)));
        await CanonicalAsync(OrgB, "Other tenant", createdAt: tie.AddMinutes(10));

        var seen = new List<string>();
        string? cursor = null;
        var pages = 0;
        do
        {
            var url = "/v1/entities?limit=3" + (cursor is null ? "" : "&cursor=" + Uri.EscapeDataString(cursor));
            var body = await JsonAsync(await AdminClientA.GetAsync(url));
            Ids(body).Should().HaveCountLessOrEqualTo(3);
            seen.AddRange(Ids(body));
            cursor = body["data"]!["next_cursor"]?.GetValue<string>();
            body["pagination"]!["has_more"]!.GetValue<bool>().Should().Be(cursor is not null);
            pages++;
        } while (cursor is not null && pages < 10);

        pages.Should().Be(3);
        seen.Should().OnlyHaveUniqueItems().And.BeEquivalentTo(expected, "no item is missing or repeated across pages");
        var ordered = expected.Select((id, i) => (id, created: i < 4 ? tie : tie.AddMinutes(i - 3)))
            .OrderByDescending(x => x.created).ThenByDescending(x => x.id, StringComparer.Ordinal).Select(x => x.id);
        seen.Should().Equal(ordered, "created_at DESC, id DESC under ordinal (C) collation");
    }

    [RequiresBothRlsConnectionsFact]
    public async Task ACursorBuiltFromAnotherTenantsRow_StillSelectsOnlyTheCallersTenant()
    {
        var mine = await CanonicalAsync(OrgA, "Mine", createdAt: DateTime.UtcNow.AddMinutes(-5));
        var foreign = await CanonicalAsync(OrgB, "Foreign", createdAt: DateTime.UtcNow);
        var forged = OrqentraApi.Entities.EntityRegistryCursorCodec.Encode(new(
            OrqentraApi.Entities.EntityCursorKind.Entity, DateTimeOffset.UtcNow.AddMinutes(1), foreign));
        Ids(await JsonAsync(await AdminClientA.GetAsync("/v1/entities?cursor=" + forged))).Should().Equal(mine);
    }

    [RequiresBothRlsConnectionsFact]
    public async Task ProposalList_Pages_AreComplete_AndTenantScoped()
    {
        var expected = new List<string>();
        for (var i = 0; i < 5; i++)
        {
            var s = await CanonicalAsync(OrgA, $"S{i}");
            var t = await CanonicalAsync(OrgA, $"T{i}");
            var alias = await AliasAsync(OrgA, s);
            expected.Add((await ProposalAsync(OrgA, s, t, alias, createdAt: DateTime.UtcNow.AddHours(-2))).ToString());
        }
        var bs = await CanonicalAsync(OrgB, "BS");
        var bt = await CanonicalAsync(OrgB, "BT");
        await ProposalAsync(OrgB, bs, bt, await AliasAsync(OrgB, bs));

        var seen = new List<string>();
        string? cursor = null;
        do
        {
            var body = await JsonAsync(await AnalystClientA.GetAsync(
                "/v1/entities/proposals?limit=2" + (cursor is null ? "" : "&cursor=" + cursor)));
            seen.AddRange(Ids(body));
            cursor = body["data"]!["next_cursor"]?.GetValue<string>();
        } while (cursor is not null);
        seen.Should().OnlyHaveUniqueItems().And.BeEquivalentTo(expected);
    }

    // ── 3. Entity detail: parity, minimization, merged history ───────────────────────────────────────────

    [RequiresBothRlsConnectionsFact]
    public async Task EntityDetail_UnknownAndForeign_AreTheSameFixed404()
    {
        var own = await CanonicalAsync(OrgA, "Own");
        var foreign = await CanonicalAsync(OrgB, "Foreign Secret Name");
        await AliasAsync(OrgB, foreign, sourceId: "FOREIGN-SOURCE-ID");

        (await AdminClientA.GetAsync($"/v1/entities/{own}")).StatusCode.Should().Be(HttpStatusCode.OK);
        var unknown = await AdminClientA.GetAsync($"/v1/entities/{NewEntityId()}");
        var other = await AdminClientA.GetAsync($"/v1/entities/{foreign}");
        unknown.StatusCode.Should().Be(HttpStatusCode.NotFound);
        other.StatusCode.Should().Be(HttpStatusCode.NotFound);
        var unknownBody = await StableBodyAsync(unknown);
        (await StableBodyAsync(other)).Should().Be(unknownBody);
        unknownBody.Should().Contain("ENTITY_NOT_FOUND").And.NotContain("Foreign").And.NotContain("FOREIGN-SOURCE-ID")
            .And.NotContain(OrgB.ToString());
    }

    [RequiresBothRlsConnectionsFact]
    public async Task EntityDetail_ReturnsOnlyTheContractFields_AndNoEvidenceDigestOrFoundingIdentity()
    {
        var e = await CanonicalAsync(OrgA, "Acme Trading");
        var alias = await AliasAsync(OrgA, e, sourceId: "42");
        await ProposalAsync(OrgA, await CanonicalAsync(OrgA, "Acme Tradng"), e, await AliasAsync(OrgA, e));

        var response = await AdminClientA.GetAsync($"/v1/entities/{e}");
        var raw = await response.Content.ReadAsStringAsync();
        var data = JsonNode.Parse(raw)!["data"]!.AsObject();
        data.Select(p => p.Key).Should().BeEquivalentTo([
            "id", "name", "type", "status", "merged_into_id", "merged_at", "created_at", "aliases", "alias_count",
            "aliases_truncated", "pending_proposal_count"]);
        data["aliases"]![0]!.AsObject().Select(p => p.Key).Should().BeEquivalentTo([
            "connector_id", "source_system", "source_model", "source_id", "link_method", "confidence_score", "created_at"]);
        data["alias_count"]!.GetValue<long>().Should().Be(2);
        data["pending_proposal_count"]!.GetValue<long>().Should().Be(1);
        raw.Should().NotContain(Marker("digest:" + alias)).And.NotContain("subject_evidence_digest")
            .And.NotContain("founding_canonical_id").And.NotContain(alias.ToString(), "alias row ids are not exposed");
    }

    [RequiresBothRlsConnectionsFact]
    public async Task EntityDetail_OfAMergedEntity_IsHistory_NotARedirect_AndTheSurvivorShowsLateAliases()
    {
        var survivor = await CanonicalAsync(OrgA, "Survivor");
        var retired = await CanonicalAsync(OrgA, "Retired", status: "merged", mergedInto: survivor);
        await AliasAsync(OrgA, survivor, sourceId: "own");
        await AliasAsync(OrgA, retired, sourceId: "late"); // committed to the retired canonical after the merge

        var merged = (await JsonAsync(await AdminClientA.GetAsync($"/v1/entities/{retired}")))["data"]!;
        merged["id"]!.GetValue<string>().Should().Be(retired);
        merged["status"]!.GetValue<string>().Should().Be("merged");
        merged["merged_into_id"]!.GetValue<string>().Should().Be(survivor);
        merged["merged_at"].Should().NotBeNull();

        var live = (await JsonAsync(await AdminClientA.GetAsync($"/v1/entities/{survivor}")))["data"]!;
        live["aliases"]!.AsArray().Select(a => a!["source_id"]!.GetValue<string>()).Should().BeEquivalentTo(["own", "late"]);
        live["alias_count"]!.GetValue<long>().Should().Be(2);
    }

    [RequiresBothRlsConnectionsFact]
    public async Task EntityDetail_CapsAliasesAt200_AndReportsTruncation()
    {
        var e = await CanonicalAsync(OrgA, "Many");
        await AdminExecAsync(@"
            INSERT INTO entity_aliases (id, canonical_id, organization_id, source_system, source_id, confidence_score, connector_id,
                                        source_model, founding_canonical_id, link_method, subject_evidence_digest)
            SELECT gen_random_uuid(), @e, @org, 'odoo', 'bulk-' || g, 1.0, @conn, 'res.partner', @e, 'created',
                   'v1:' || repeat('a', 64)
              FROM generate_series(1, 205) g", ("e", e), ("org", OrgA), ("conn", ConnA));
        var data = (await JsonAsync(await AdminClientA.GetAsync($"/v1/entities/{e}")))["data"]!;
        data["aliases"]!.AsArray().Should().HaveCount(200);
        data["alias_count"]!.GetValue<long>().Should().Be(205);
        data["aliases_truncated"]!.GetValue<bool>().Should().BeTrue();
    }

    // ── 4. Proposal list: summaries, stale flag, minimization ────────────────────────────────────────────

    [RequiresBothRlsConnectionsFact]
    public async Task ProposalList_CarriesSummariesAndTheStaleFlag_AndNeverTheFingerprintOrAttribution()
    {
        var s = await CanonicalAsync(OrgA, "Acme Tradng");
        var t = await CanonicalAsync(OrgA, "Acme Trading");
        var subject = await AliasAsync(OrgA, s);
        var p = await ProposalAsync(OrgA, s, t, subject, score: 0.9);
        var elsewhere = await CanonicalAsync(OrgA, "Elsewhere");
        var retired = await CanonicalAsync(OrgA, "Retired since", status: "merged", mergedInto: elsewhere);
        var stale = await ProposalAsync(OrgA, retired, t, await AliasAsync(OrgA, retired));

        var raw = await (await AnalystClientA.GetAsync("/v1/entities/proposals")).Content.ReadAsStringAsync();
        var items = JsonNode.Parse(raw)!["data"]!["items"]!.AsArray();
        items.Should().HaveCount(2);
        var item = items.Single(i => i!["id"]!.GetValue<string>() == p.ToString())!.AsObject();
        item.Select(k => k.Key).Should().BeEquivalentTo([
            "id", "status", "origin", "confidence_score", "evidence_type", "created_at", "reviewed_at", "reviewed_by",
            "superseded_at", "superseded_reason", "stale", "source", "target"]);
        item["source"]!.AsObject().Select(k => k.Key).Should().BeEquivalentTo(["id", "name", "type", "status", "alias_count", "source_systems"]);
        item["source"]!["id"]!.GetValue<string>().Should().Be(s);
        item["target"]!["id"]!.GetValue<string>().Should().Be(t);
        item["confidence_score"]!.GetValue<double>().Should().Be(0.9);
        item["stale"]!.GetValue<bool>().Should().BeFalse();
        items.Single(i => i!["id"]!.GetValue<string>() == stale.ToString())!["stale"]!.GetValue<bool>().Should().BeTrue();

        raw.Should().NotContain(Marker("fingerprint:" + p)).And.NotContain("evidence_fingerprint")
            .And.NotContain("subject_alias_id").And.NotContain(subject.ToString()).And.NotContain(Marker("digest:" + subject));
    }

    [RequiresBothRlsConnectionsFact]
    public async Task ProposalList_StatusFilter_ShowsHistory_AndForeignProposalsAreInvisible()
    {
        var s = await CanonicalAsync(OrgA, "S");
        var t = await CanonicalAsync(OrgA, "T");
        var rejected = await ProposalAsync(OrgA, s, t, await AliasAsync(OrgA, s), status: "rejected");
        var bs = await CanonicalAsync(OrgB, "B secret");
        var bt = await CanonicalAsync(OrgB, "B target");
        await ProposalAsync(OrgB, bs, bt, await AliasAsync(OrgB, bs), status: "rejected", score: 0.777);

        var body = await JsonAsync(await AdminClientA.GetAsync("/v1/entities/proposals?status=rejected"));
        Ids(body).Should().Equal(rejected.ToString());
        body["data"]!["items"]![0]!["reviewed_by"]!.GetValue<string>().Should().Be(AdminA.ToString());
        Ids(await JsonAsync(await AdminClientA.GetAsync("/v1/entities/proposals"))).Should().BeEmpty("nothing pending in org A");
        body.ToJsonString().Should().NotContain("B secret").And.NotContain("0.777");
    }

    // ── 5. Approval ──────────────────────────────────────────────────────────────────────────────────────

    [RequiresBothRlsConnectionsFact]
    public async Task Approve_RunsTheWholeMergeTransaction_TargetSurvives_AndTouchesNothingElse()
    {
        var target = await CanonicalAsync(OrgA, "Acme Trading");
        var source = await CanonicalAsync(OrgA, "Acme Tradng");
        var predecessor = await CanonicalAsync(OrgA, "Acme Old", status: "merged", mergedInto: source);
        var predecessorMergedAt = await AdminScalarAsync("SELECT merged_at FROM entity_canonical WHERE id = @id", ("id", predecessor));
        var sourceAlias1 = await AliasAsync(OrgA, source, ConnA);
        var sourceAlias2 = await AliasAsync(OrgA, source, ConnA2, founding: predecessor); // moved here by the earlier merge
        var targetAlias = await AliasAsync(OrgA, target);
        var x = await CanonicalAsync(OrgA, "Acme Trade");
        var z = await CanonicalAsync(OrgA, "Acme Tr");
        var w = await CanonicalAsync(OrgA, "Unrelated W");
        var q = await CanonicalAsync(OrgA, "Rejected Q");

        var proposal = await ProposalAsync(OrgA, source, target, sourceAlias1, score: 0.88);
        var siblingAsSource = await ProposalAsync(OrgA, source, x, sourceAlias2);
        var siblingAsTarget = await ProposalAsync(OrgA, z, source, await AliasAsync(OrgA, z));
        var unrelatedOnTarget = await ProposalAsync(OrgA, w, target, await AliasAsync(OrgA, w));
        var rejectedOnSource = await ProposalAsync(OrgA, q, source, await AliasAsync(OrgA, q), status: "rejected");
        var untouched = new Dictionary<Guid, string>
        {
            [unrelatedOnTarget] = await ProposalRowAsync(unrelatedOnTarget),
            [rejectedOnSource] = await ProposalRowAsync(rejectedOnSource),
        };
        var targetRow = await CanonicalRowAsync(target);
        var targetAliasRow = await AliasRowAsync(targetAlias);
        var orgBWorld = await WorldAsync(OrgB);

        var response = await PostEmptyAsync(AdminClientA, $"/v1/entities/proposals/{proposal}/approve");
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        var data = (await JsonAsync(response))["data"]!.AsObject();
        data.Select(k => k.Key).Should().BeEquivalentTo(["proposal_id", "status", "survivor_entity_id", "retired_entity_id"]);
        data["status"]!.GetValue<string>().Should().Be("approved");
        data["survivor_entity_id"]!.GetValue<string>().Should().Be(target, "the proposal's target survives");
        data["retired_entity_id"]!.GetValue<string>().Should().Be(source);

        // The proposal: approved by the token's subject.
        (await AdminScalarAsync("SELECT status || '|' || reviewed_by || '|' || (reviewed_at IS NOT NULL) || '|' || (superseded_at IS NULL) FROM entity_merge_proposals WHERE id = @id",
            ("id", proposal))).Should().Be($"approved|{AdminA}|true|true");
        // The survivor is untouched; the source is retired into it.
        (await CanonicalRowAsync(target)).Should().Be(targetRow);
        (await AdminScalarAsync("SELECT status || '|' || merged_into_id || '|' || (merged_at IS NOT NULL) FROM entity_canonical WHERE id = @id",
            ("id", source))).Should().Be($"merged|{target}|true");
        // One hop: the earlier predecessor now points straight at the survivor; its merge time is history.
        (await AdminScalarAsync("SELECT merged_into_id FROM entity_canonical WHERE id = @id", ("id", predecessor))).Should().Be(target);
        (await AdminScalarAsync("SELECT merged_at FROM entity_canonical WHERE id = @id", ("id", predecessor))).Should().Be(predecessorMergedAt);
        (await AdminScalarAsync("SELECT count(*) FROM entity_canonical WHERE organization_id = @org AND status = 'merged' AND merged_into_id IN (SELECT id FROM entity_canonical WHERE status = 'merged')",
            ("org", OrgA))).Should().Be(0L, "every retired id is exactly one hop from an active one");
        // Aliases: canonical_id moved; id, founding identity, source identity and evidence digest unchanged.
        foreach (var (alias, founding) in new[] { (sourceAlias1, source), (sourceAlias2, predecessor) })
        {
            (await AdminScalarAsync("SELECT canonical_id || '|' || founding_canonical_id || '|' || subject_evidence_digest FROM entity_aliases WHERE id = @id",
                ("id", alias))).Should().Be($"{target}|{founding}|{Marker("digest:" + alias)}");
        }
        (await AliasRowAsync(targetAlias)).Should().Be(targetAliasRow);
        // Siblings touching the retired source: superseded(entity_merged), never review metadata.
        foreach (var sibling in new[] { siblingAsSource, siblingAsTarget })
        {
            (await AdminScalarAsync("SELECT status || '|' || superseded_reason || '|' || (superseded_at IS NOT NULL) || '|' || (reviewed_by IS NULL AND reviewed_at IS NULL) FROM entity_merge_proposals WHERE id = @id",
                ("id", sibling))).Should().Be("superseded|entity_merged|true|true");
        }
        foreach (var (id, row) in untouched) (await ProposalRowAsync(id)).Should().Be(row);
        (await WorldAsync(OrgB)).Should().Be(orgBWorld);

        // Exactly one audit row: ids and counts only.
        var audits = await AuditsAsync(OrgA, proposal);
        audits.Should().HaveCount(1);
        audits[0]["action"]!.GetValue<string>().Should().Be("entity.merge_proposal.approved");
        audits[0]["resource_type"]!.GetValue<string>().Should().Be("entity_merge_proposal");
        audits[0]["actor"]!.GetValue<string>().Should().Be(AdminA.ToString());
        var changes = audits[0]["changes"]!.AsObject();
        changes.Select(k => k.Key).Should().BeEquivalentTo(
            ["survivor_entity_id", "retired_entity_id", "aliases_moved", "superseded_count", "confidence_score", "request_id"]);
        changes["aliases_moved"]!.GetValue<int>().Should().Be(2);
        changes["superseded_count"]!.GetValue<int>().Should().Be(2);
        audits[0].ToJsonString().Should().NotContain("Acme").And.NotContain(Marker("fingerprint:" + proposal))
            .And.NotContain(sourceAlias1.ToString());
    }

    [RequiresBothRlsConnectionsFact]
    public async Task Approve_IgnoresNothingFromTheCaller_ABodyIsRefused_AndTheReviewerIsTheToken()
    {
        var s = await CanonicalAsync(OrgA, "S");
        var t = await CanonicalAsync(OrgA, "T");
        var p = await ProposalAsync(OrgA, s, t, await AliasAsync(OrgA, s));
        var world = await WorldAsync(OrgA);

        var withBody = await PostJsonAsync(AdminClientA, $"/v1/entities/proposals/{p}/approve",
            new { reviewed_by = AdminA2, survivor_entity_id = s, target_entity_id = s, organization_id = OrgB });
        withBody.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await WorldAsync(OrgA)).Should().Be(world, "a refused request changes nothing");

        var ok = await PostEmptyAsync(Client(_host, OrgA, AdminA2), $"/v1/entities/proposals/{p}/approve");
        ok.StatusCode.Should().Be(HttpStatusCode.OK);
        (await AdminScalarAsync("SELECT reviewed_by FROM entity_merge_proposals WHERE id = @id", ("id", p))).Should().Be(AdminA2);
        (await AdminScalarAsync("SELECT merged_into_id FROM entity_canonical WHERE id = @id", ("id", s))).Should().Be(t);
    }

    [RequiresBothRlsConnectionsTheory]
    [InlineData("retired")]
    [InlineData("type")]
    public async Task Approve_OfAPairThatCanNoLongerMerge_Is409_AndChangesNothing(string why)
    {
        var t = await CanonicalAsync(OrgA, "T");
        string s;
        if (why == "retired")
        {
            var elsewhere = await CanonicalAsync(OrgA, "Elsewhere");
            s = await CanonicalAsync(OrgA, "S", status: "merged", mergedInto: elsewhere);
        }
        else s = await CanonicalAsync(OrgA, "S", type: "product");
        var p = await ProposalAsync(OrgA, s, t, await AliasAsync(OrgA, s));
        var world = await WorldAsync(OrgA);

        var r = await PostEmptyAsync(AdminClientA, $"/v1/entities/proposals/{p}/approve");
        r.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await JsonAsync(r))["errors"]![0]!["code"]!.GetValue<string>().Should().Be("ENTITY_MERGE_CONFLICT");
        (await WorldAsync(OrgA)).Should().Be(world);

        var reject = await PostEmptyAsync(AdminClientA, $"/v1/entities/proposals/{p}/reject");
        reject.StatusCode.Should().Be(HttpStatusCode.OK, "rejecting a stale proposal is always allowed");
    }

    // ── 6. Rejection ─────────────────────────────────────────────────────────────────────────────────────

    [RequiresBothRlsConnectionsFact]
    public async Task Reject_RecordsTheReview_AndTouchesNoEntityAliasOrOtherProposal()
    {
        var s = await CanonicalAsync(OrgA, "S");
        var t = await CanonicalAsync(OrgA, "T");
        var subject = await AliasAsync(OrgA, s);
        var p = await ProposalAsync(OrgA, s, t, subject, score: 0.81);
        var other = await ProposalAsync(OrgA, await CanonicalAsync(OrgA, "X"), s, await AliasAsync(OrgA, t));
        var rows = (await CanonicalRowAsync(s), await CanonicalRowAsync(t), await AliasRowAsync(subject), await ProposalRowAsync(other));
        const string immutable = @"SELECT row_to_json(x)::text FROM (SELECT source_entity_id, target_entity_id, subject_alias_id,
            evidence_fingerprint, confidence_score, origin, evidence_type, proposed_by, created_at FROM entity_merge_proposals WHERE id = @id) x";
        var before = await AdminScalarAsync(immutable, ("id", p));

        var r = await PostEmptyAsync(AdminClientA, $"/v1/entities/proposals/{p}/reject");
        r.StatusCode.Should().Be(HttpStatusCode.OK);
        var data = (await JsonAsync(r))["data"]!.AsObject();
        data.Select(k => k.Key).Should().BeEquivalentTo(["proposal_id", "status"]);
        data["status"]!.GetValue<string>().Should().Be("rejected");

        (await AdminScalarAsync("SELECT status || '|' || reviewed_by || '|' || (reviewed_at IS NOT NULL) || '|' || (superseded_reason IS NULL) FROM entity_merge_proposals WHERE id = @id",
            ("id", p))).Should().Be($"rejected|{AdminA}|true|true");
        (await AdminScalarAsync(immutable, ("id", p))).Should().Be(before, "evidence, attribution and identity are untouched");
        (await CanonicalRowAsync(s), await CanonicalRowAsync(t), await AliasRowAsync(subject), await ProposalRowAsync(other))
            .Should().Be(rows);
        var audits = await AuditsAsync(OrgA, p);
        audits.Should().ContainSingle();
        audits[0]["action"]!.GetValue<string>().Should().Be("entity.merge_proposal.rejected");
        audits[0]["changes"]!.AsObject().Select(k => k.Key).Should().BeEquivalentTo(
            ["source_entity_id", "target_entity_id", "confidence_score", "request_id"]);
    }

    // ── 7. Terminal immutability, 404 parity ─────────────────────────────────────────────────────────────

    [RequiresBothRlsConnectionsTheory]
    [InlineData("approved", "approve")]
    [InlineData("approved", "reject")]
    [InlineData("rejected", "approve")]
    [InlineData("rejected", "reject")]
    [InlineData("superseded", "approve")]
    [InlineData("superseded", "reject")]
    public async Task ATerminalProposal_IsImmutable_Every409LeavesItByteIdentical(string status, string action)
    {
        var s = await CanonicalAsync(OrgA, "S");
        var t = await CanonicalAsync(OrgA, "T");
        var p = await ProposalAsync(OrgA, s, t, await AliasAsync(OrgA, s), status: status);
        var world = await WorldAsync(OrgA);

        var r = await PostEmptyAsync(AdminClientA, $"/v1/entities/proposals/{p}/{action}");
        r.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await JsonAsync(r))["errors"]![0]!["code"]!.GetValue<string>().Should().Be("ENTITY_MERGE_CONFLICT");
        (await WorldAsync(OrgA)).Should().Be(world, "terminal history, entities, aliases and the audit trail are unchanged");
    }

    [RequiresBothRlsConnectionsTheory]
    [InlineData("approve")]
    [InlineData("reject")]
    public async Task ADecisionOnAnUnknownOrForeignProposal_IsTheSameFixed404_AndChangesNothing(string action)
    {
        var bs = await CanonicalAsync(OrgB, "B");
        var bt = await CanonicalAsync(OrgB, "BT");
        var foreign = await ProposalAsync(OrgB, bs, bt, await AliasAsync(OrgB, bs));
        var worldB = await WorldAsync(OrgB);

        var unknown = await PostEmptyAsync(AdminClientA, $"/v1/entities/proposals/{Guid.NewGuid()}/{action}");
        var other = await PostEmptyAsync(AdminClientA, $"/v1/entities/proposals/{foreign}/{action}");
        unknown.StatusCode.Should().Be(HttpStatusCode.NotFound);
        other.StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await StableBodyAsync(other)).Should().Be(await StableBodyAsync(unknown));
        (await StableBodyAsync(unknown)).Should().Contain("ENTITY_PROPOSAL_NOT_FOUND");
        (await WorldAsync(OrgB)).Should().Be(worldB);
    }

    // ── 8. Races ─────────────────────────────────────────────────────────────────────────────────────────

    [RequiresBothRlsConnectionsTheory]
    [InlineData("approve", "approve")]
    [InlineData("approve", "reject")]
    [InlineData("reject", "reject")]
    public async Task TwoConcurrentDecisions_ExactlyOneWins_TheOtherIs409(string first, string second)
    {
        var s = await CanonicalAsync(OrgA, "S");
        var t = await CanonicalAsync(OrgA, "T");
        var subject = await AliasAsync(OrgA, s);
        await AliasAsync(OrgA, s);
        var p = await ProposalAsync(OrgA, s, t, subject);

        // Hold the alias and the proposal so both requests are genuinely in flight at once, then release them together.
        await using var gate = await AdminAsync();
        await using var tx = await gate.BeginTransactionAsync();
        await using (var hold = gate.CreateCommand())
        {
            hold.Transaction = tx;
            hold.CommandText = "SELECT 1 FROM entity_aliases WHERE id = @a FOR UPDATE; SELECT 1 FROM entity_merge_proposals WHERE id = @p FOR UPDATE";
            hold.Parameters.AddWithValue("a", subject);
            hold.Parameters.AddWithValue("p", p);
            await hold.ExecuteNonQueryAsync();
        }
        var one = PostEmptyAsync(AdminClientA, $"/v1/entities/proposals/{p}/{first}");
        var two = PostEmptyAsync(Client(_host, OrgA, AdminA2), $"/v1/entities/proposals/{p}/{second}");
        await WaitForLockWaitersAsync("orqentra_api", 2);
        await tx.RollbackAsync();
        var results = await Task.WhenAll(one, two);

        results.Select(r => r.StatusCode).Should().BeEquivalentTo([HttpStatusCode.OK, HttpStatusCode.Conflict]);
        var loser = results.Single(r => r.StatusCode == HttpStatusCode.Conflict);
        (await JsonAsync(loser))["errors"]![0]!["code"]!.GetValue<string>().Should().Be("ENTITY_MERGE_CONFLICT");
        (await AuditsAsync(OrgA, p)).Should().ContainSingle("the losing decision leaves no audit row");
        var final = (string)(await AdminScalarAsync("SELECT status FROM entity_merge_proposals WHERE id = @id", ("id", p)))!;
        final.Should().BeOneOf("approved", "rejected");
        (await AdminScalarAsync("SELECT count(*) FROM entity_aliases WHERE canonical_id = @t", ("t", t)))
            .Should().Be(final == "approved" ? 2L : 0L, "aliases moved once or not at all");
        (await AdminScalarAsync("SELECT count(*) FROM entity_canonical WHERE organization_id = @org AND status = 'merged'", ("org", OrgA)))
            .Should().Be(final == "approved" ? 1L : 0L, "the source retired once or not at all");
    }

    [RequiresResolverRaceFact]
    public async Task ResolverSupersedeWinsTheRace_TheApprovalIs409_AndNothingMerged()
    {
        var s = await CanonicalAsync(OrgA, "S");
        var t = await CanonicalAsync(OrgA, "T");
        var subject = await AliasAsync(OrgA, s);
        var p = await ProposalAsync(OrgA, s, t, subject);

        await using var resolver = await ResolverAsync();
        await using var tx = await resolver.BeginTransactionAsync();
        await using (var cmd = resolver.CreateCommand())
        {
            // The resolver's exact D-S13-17.7 order: tenant, alias FOR UPDATE, its pending proposal FOR UPDATE, supersede.
            cmd.Transaction = tx;
            cmd.CommandText = @"
                SELECT set_config('app.current_organization_id', @org, true);
                SELECT 1 FROM entity_aliases WHERE organization_id = @orgid AND id = @alias FOR UPDATE;
                SELECT 1 FROM entity_merge_proposals WHERE organization_id = @orgid AND subject_alias_id = @alias AND status = 'pending' FOR UPDATE;
                UPDATE entity_merge_proposals SET status = 'superseded', superseded_at = now(), superseded_reason = 'evidence_changed'
                 WHERE organization_id = @orgid AND id = @p AND status = 'pending';";
            cmd.Parameters.AddWithValue("org", OrgA.ToString());
            cmd.Parameters.AddWithValue("orgid", OrgA);
            cmd.Parameters.AddWithValue("alias", subject);
            cmd.Parameters.AddWithValue("p", p);
            await cmd.ExecuteNonQueryAsync();
        }
        var approve = PostEmptyAsync(AdminClientA, $"/v1/entities/proposals/{p}/approve");
        await WaitForLockWaitersAsync("orqentra_api", 1);
        await tx.CommitAsync();

        var r = await approve;
        r.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await AdminScalarAsync("SELECT status || '|' || superseded_reason FROM entity_merge_proposals WHERE id = @id", ("id", p)))
            .Should().Be("superseded|evidence_changed");
        (await AdminScalarAsync("SELECT status FROM entity_canonical WHERE id = @id", ("id", s))).Should().Be("active");
        (await AuditsAsync(OrgA, p)).Should().BeEmpty();
    }

    [RequiresResolverRaceFact]
    public async Task ApprovalWinsTheRace_TheResolverCanNoLongerTouchTheTerminalRow()
    {
        var s = await CanonicalAsync(OrgA, "S");
        var t = await CanonicalAsync(OrgA, "T");
        var subject = await AliasAsync(OrgA, s);
        var p = await ProposalAsync(OrgA, s, t, subject);
        (await PostEmptyAsync(AdminClientA, $"/v1/entities/proposals/{p}/approve")).StatusCode.Should().Be(HttpStatusCode.OK);
        var row = await ProposalRowAsync(p);

        await using var resolver = await ResolverAsync();
        await using (var tx = await resolver.BeginTransactionAsync())
        {
            await ExecAsync(resolver, "SELECT set_config('app.current_organization_id', @org, true)", ("org", OrgA.ToString()));
            (await ExecAsync(resolver, "UPDATE entity_merge_proposals SET status = 'superseded', superseded_at = now(), superseded_reason = 'evidence_changed' WHERE id = @p AND status = 'pending'",
                ("p", p))).Should().Be(0, "the resolver's guarded supersede finds nothing pending");
            var direct = () => ExecAsync(resolver, "UPDATE entity_merge_proposals SET status = 'superseded', superseded_at = now(), superseded_reason = 'evidence_changed' WHERE id = @p",
                ("p", p));
            (await direct.Should().ThrowAsync<PostgresException>()).Which.SqlState.Should().Be("23514", "the V044 guard: terminal rows are immutable");
            await tx.RollbackAsync();
        }
        (await ProposalRowAsync(p)).Should().Be(row);
    }

    // ── 9. Audit atomicity ───────────────────────────────────────────────────────────────────────────────

    [RequiresBothRlsConnectionsTheory]
    [InlineData("approve")]
    [InlineData("reject")]
    public async Task AnAuditFailure_RollsTheWholeDecisionBack_AndIsASafe500(string action)
    {
        var s = await CanonicalAsync(OrgA, "S");
        var t = await CanonicalAsync(OrgA, "T");
        var p = await ProposalAsync(OrgA, s, t, await AliasAsync(OrgA, s));
        await ProposalAsync(OrgA, s, await CanonicalAsync(OrgA, "Sibling"), await AliasAsync(OrgA, s));
        await AliasAsync(OrgA, s);
        var world = await WorldAsync(OrgA);

        var trigger = $"s136_fail_audit_{p:N}";
        await AdminExecAsync($@"
            CREATE FUNCTION {trigger}() RETURNS trigger LANGUAGE plpgsql AS $$
            BEGIN
                IF NEW.resource_id = '{p}' THEN RAISE EXCEPTION 's136 injected audit failure'; END IF;
                RETURN NEW;
            END $$;
            CREATE TRIGGER {trigger} BEFORE INSERT ON audit_log FOR EACH ROW EXECUTE FUNCTION {trigger}();");
        HttpResponseMessage r;
        try
        {
            r = await PostEmptyAsync(AdminClientA, $"/v1/entities/proposals/{p}/{action}");
        }
        finally
        {
            await AdminExecAsync($"DROP TRIGGER {trigger} ON audit_log; DROP FUNCTION {trigger}();");
        }

        r.StatusCode.Should().Be(HttpStatusCode.InternalServerError);
        var body = await r.Content.ReadAsStringAsync();
        body.Should().Contain("INTERNAL_ERROR").And.NotContain("s136 injected").And.NotContain("audit_log")
            .And.NotContain("P0001");
        (await WorldAsync(OrgA)).Should().Be(world, "no retirement, no alias move, no supersession, no finalization");
    }

    // ── 10. Database failure is never "nothing" ──────────────────────────────────────────────────────────

    [RequiresBothRlsConnectionsFact]
    public async Task ADatabaseFailure_IsASafe500_NeverAnEmptyListOrA404()
    {
        var p = Guid.NewGuid();
        var wrong = new NpgsqlConnectionStringBuilder(RlsHarnessEnvironment.ApiConnectionString) { Password = "wrong-" + p.ToString("N") };
        using var broken = Host(wrong.ConnectionString);
        var client = Client(broken, OrgA, AdminA);
        foreach (var (method, url) in new[]
                 {
                     ("GET", "/v1/entities"), ("GET", "/v1/entities/proposals"), ("GET", $"/v1/entities/{NewEntityId()}"),
                     ("POST", $"/v1/entities/proposals/{p}/approve"), ("POST", $"/v1/entities/proposals/{p}/reject"),
                 })
        {
            var r = method == "GET" ? await client.GetAsync(url) : await PostEmptyAsync(client, url);
            r.StatusCode.Should().Be(HttpStatusCode.InternalServerError, url);
            var body = await r.Content.ReadAsStringAsync();
            body.Should().Contain("INTERNAL_ERROR").And.NotContain("28P01").And.NotContain("password")
                .And.NotContain("orqentra_api");
        }
    }

    // ── 11. The frozen S13-2 grant surface, as orqentra_api directly ─────────────────────────────────────

    [RequiresBothRlsConnectionsFact]
    public async Task TheApiRole_CannotReadEvidence_WriteIdentity_UseResolverAuthority_DeleteOrCreate()
    {
        var s = await CanonicalAsync(OrgA, "S");
        var t = await CanonicalAsync(OrgA, "T");
        var alias = await AliasAsync(OrgA, s);
        var p = await ProposalAsync(OrgA, s, t, alias);

        foreach (var (sql, state) in new[]
                 {
                     ("SELECT subject_evidence_digest FROM entity_aliases LIMIT 1", "42501"),
                     ("SELECT evidence_fingerprint FROM entity_merge_proposals LIMIT 1", "42501"),
                     ($"UPDATE entity_aliases SET subject_evidence_digest = 'v1:{new string('b', 64)}' WHERE id = '{alias}'", "42501"),
                     ($"UPDATE entity_aliases SET founding_canonical_id = '{t}' WHERE id = '{alias}'", "42501"),
                     ($"UPDATE entity_merge_proposals SET status = 'superseded', superseded_at = now(), superseded_reason = 'evidence_changed' WHERE id = '{p}'", "42501"),
                     ($"UPDATE entity_merge_proposals SET evidence_fingerprint = 'x' WHERE id = '{p}'", "42501"),
                     ($"DELETE FROM entity_aliases WHERE id = '{alias}'", "42501"),
                     ($"DELETE FROM entity_canonical WHERE id = '{s}'", "42501"),
                     ($"DELETE FROM entity_merge_proposals WHERE id = '{p}'", "42501"),
                     ("TRUNCATE entity_merge_proposals", "42501"),
                     ($"INSERT INTO entity_canonical (id, organization_id, name, name_key, type) VALUES ('{NewEntityId()}', '{OrgA}', 'x', 'x', 'party')", "42501"),
                     ("CREATE TABLE s136_probe (id int)", "42501"),
                 })
        {
            await using var api = await ApiAsync();
            await using var tx = await api.BeginTransactionAsync();
            await ExecAsync(api, "SELECT set_config('app.current_organization_id', @org, true)", ("org", OrgA.ToString()));
            var act = () => ExecAsync(api, sql);
            (await act.Should().ThrowAsync<PostgresException>(sql)).Which.SqlState.Should().Be(state, sql);
        }

        // And it CAN do exactly the merge writes (proved end to end by the approval test); the reads above are the only
        // columns it cannot see.
        await using var ok = await ApiAsync();
        await using var okTx = await ok.BeginTransactionAsync();
        await ExecAsync(ok, "SELECT set_config('app.current_organization_id', @org, true)", ("org", OrgA.ToString()));
        (await ExecAsync(ok, "UPDATE entity_aliases SET canonical_id = @t WHERE id = @a", ("t", t), ("a", alias))).Should().Be(1);
        await okTx.RollbackAsync();
    }

    // ── helpers ──────────────────────────────────────────────────────────────────────────────────────────

    private static List<string> Ids(JsonObject body)
        => body["data"]!["items"]!.AsArray().Select(i => i!["id"]!.GetValue<string>()).ToList();
}

/// <summary>Runs only when the disposable cluster also provides the literal orqentra_resolve login (the race proofs).</summary>
public sealed class RequiresResolverRaceFactAttribute : FactAttribute
{
    public RequiresResolverRaceFactAttribute()
    {
        var reason = RlsHarnessEnvironment.ApiSkipReason ?? RlsHarnessEnvironment.AdminSkipReason;
        if (reason is null)
        {
            var cs = EntityRegistryRlsFixture.ResolveConnectionString;
            if (string.IsNullOrWhiteSpace(cs)) reason = $"{EntityRegistryRlsFixture.ResolveVar} is not set — resolver race skipped.";
            else
            {
                var b = new NpgsqlConnectionStringBuilder(cs);
                if (b.Database is null || !b.Database.Contains("rls_test", StringComparison.OrdinalIgnoreCase) || b.Username != "orqentra_resolve")
                    reason = "The resolver race needs the literal orqentra_resolve login on a disposable rls_test database.";
            }
        }
        if (reason is not null) Skip = reason;
    }
}
