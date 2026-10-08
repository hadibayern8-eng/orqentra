using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;
using NpgsqlTypes;
using OrqentraApi.Entities;

namespace OrqentraApi.Tests.Tenancy;

/// <summary>
/// Build Order Step 13, S13-6 — the disposable world for the entity registry API suites.
///
/// Seeding and read-back run as the OWNER (admin) connection, because the fixture creates entities, aliases and
/// proposals that only the resolver may create and reads columns the API role is not even granted (the evidence digest
/// and fingerprint), which is exactly how the suites prove those never move or leak. Every API call runs through the
/// real host, routing, authorization policies, controller and PostgreSQL repository as the literal restricted
/// <c>orqentra_api</c> login. The resolver race uses the literal <c>orqentra_resolve</c> login.
///
/// UUIDs are namespaced to this fixture (<c>e516…</c>) so it coexists with every other suite in the same database.
/// </summary>
internal static class EntityRegistryRlsFixture
{
    public static readonly Guid OrgA = new("e5160000-0000-4000-8000-0000000000a1");
    public static readonly Guid OrgB = new("e5160000-0000-4000-8000-0000000000b2");
    public static readonly Guid AdminA = new("e516a000-0000-4000-8000-0000000000a1");
    public static readonly Guid AnalystA = new("e516a000-0000-4000-8000-0000000000a2");
    public static readonly Guid AdminA2 = new("e516a000-0000-4000-8000-0000000000a3");
    public static readonly Guid AdminB = new("e516a000-0000-4000-8000-0000000000b1");
    public static readonly Guid ConnA = new("e516c000-0000-4000-8000-0000000000a1");
    public static readonly Guid ConnA2 = new("e516c000-0000-4000-8000-0000000000a2");
    public static readonly Guid ConnB = new("e516c000-0000-4000-8000-0000000000b1");

    public const string ResolveVar = "ORQENTRA_RLS_TEST_RESOLVE_CONNSTRING";
    public static string? ResolveConnectionString => Environment.GetEnvironmentVariable(ResolveVar);

    // ── hosts ─────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// The standard test host, with ONLY the entity repository bound to the disposable database as orqentra_api. Routing,
    /// JWT validation, policies, controller, validation and the production repository are all real.
    /// </summary>
    public static ApiWebApplicationFactory Host(string? apiConnectionString = null) => new()
    {
        TestOverrides = services =>
        {
            var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:Postgres"] = apiConnectionString ?? RlsHarnessEnvironment.ApiConnectionString,
            }).Build();
            services.RemoveAll<IEntityRegistryRepository>();
            services.AddScoped<IEntityRegistryRepository>(_ => new PostgresEntityRegistryRepository(config));
        },
    };

    public static HttpClient Client(ApiWebApplicationFactory host, Guid org, Guid user, string role = "admin")
        => host.CreateClientWithToken(ApiWebApplicationFactory.MintToken(org.ToString(), role, userId: user.ToString()));

    // ── connections ───────────────────────────────────────────────────────────────────────────────────────

    public static async Task<NpgsqlConnection> AdminAsync()
    {
        var conn = new NpgsqlConnection(RlsHarnessEnvironment.AdminConnectionString);
        await conn.OpenAsync();
        return conn;
    }

    public static async Task<NpgsqlConnection> ApiAsync()
    {
        var conn = new NpgsqlConnection(RlsHarnessEnvironment.ApiConnectionString);
        await conn.OpenAsync();
        return conn;
    }

    public static async Task<NpgsqlConnection> ResolverAsync()
    {
        var conn = new NpgsqlConnection(ResolveConnectionString);
        await conn.OpenAsync();
        return conn;
    }

    public static async Task<int> ExecAsync(NpgsqlConnection conn, string sql, params (string Name, object? Value)[] args)
    {
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        foreach (var (name, value) in args) cmd.Parameters.AddWithValue(name, value ?? DBNull.Value);
        return await cmd.ExecuteNonQueryAsync();
    }

    public static async Task<object?> ScalarAsync(NpgsqlConnection conn, string sql, params (string Name, object? Value)[] args)
    {
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        foreach (var (name, value) in args) cmd.Parameters.AddWithValue(name, value ?? DBNull.Value);
        return await cmd.ExecuteScalarAsync();
    }

    public static async Task<object?> AdminScalarAsync(string sql, params (string Name, object? Value)[] args)
    {
        await using var conn = await AdminAsync();
        return await ScalarAsync(conn, sql, args);
    }

    public static async Task AdminExecAsync(string sql, params (string Name, object? Value)[] args)
    {
        await using var conn = await AdminAsync();
        await ExecAsync(conn, sql, args);
    }

    // ── world ─────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>Organizations, users and connectors exist; every entity row and entity audit row of both orgs is gone.</summary>
    public static async Task ResetAsync()
    {
        await using var conn = await AdminAsync();
        foreach (var (org, slug) in new[] { (OrgA, "s136-org-a"), (OrgB, "s136-org-b") })
        {
            await ExecAsync(conn, @"
                INSERT INTO organizations (id, name, slug, region, plan_id)
                SELECT @id, @name, @slug, 'eu-west', id FROM tenant_plans ORDER BY id LIMIT 1
                ON CONFLICT (id) DO NOTHING", ("id", org), ("name", "S13-6 " + slug), ("slug", slug));
        }
        foreach (var (user, org, role) in new[]
                 {
                     (AdminA, OrgA, "admin"), (AnalystA, OrgA, "analyst"), (AdminA2, OrgA, "admin"), (AdminB, OrgB, "admin"),
                 })
        {
            await ExecAsync(conn, @"
                INSERT INTO users (id, organization_id, email, role) VALUES (@id, @org, @email, @role)
                ON CONFLICT (id) DO NOTHING", ("id", user), ("org", org), ("email", $"{user:N}@s136.invalid"), ("role", role));
        }
        foreach (var (connector, org) in new[] { (ConnA, OrgA), (ConnA2, OrgA), (ConnB, OrgB) })
        {
            await ExecAsync(conn, @"
                INSERT INTO connectors (id, organization_id, connector_type, source_system, credential_ref, transport_mode,
                                        event_type_definitions, enabled)
                VALUES (@id, @org, 'erp', 'odoo', @cref, 'polling',
                        jsonb_build_array(jsonb_build_object('event_type','sale_order_created','default_category','commercial',
                                                             'default_subcategory','sales','default_severity','info')), true)
                ON CONFLICT (id) DO NOTHING", ("id", connector), ("org", org), ("cref", $"vault://entity-api-s136/{connector:N}"));
        }

        // Children first; one statement per table so the self-referencing merge FK is checked at statement end.
        await ExecAsync(conn, "DELETE FROM audit_log WHERE organization_id = ANY(@orgs) AND resource_type = 'entity_merge_proposal'",
            ("orgs", new[] { OrgA, OrgB }));
        await ExecAsync(conn, "DELETE FROM entity_merge_proposals WHERE organization_id = ANY(@orgs)", ("orgs", new[] { OrgA, OrgB }));
        await ExecAsync(conn, "DELETE FROM entity_aliases WHERE organization_id = ANY(@orgs)", ("orgs", new[] { OrgA, OrgB }));
        await ExecAsync(conn, "DELETE FROM entity_canonical WHERE organization_id = ANY(@orgs)", ("orgs", new[] { OrgA, OrgB }));
    }

    public static string NewEntityId() => "ent_" + Guid.NewGuid().ToString();

    /// <summary>A deterministic, well-formed v1 digest / fingerprint — a marker the responses must never contain.</summary>
    public static string Marker(string label)
        => "v1:" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("s136:" + label))).ToLowerInvariant();

    public static async Task<string> CanonicalAsync(
        Guid org, string name, string type = "party", string status = "active", string? mergedInto = null,
        DateTime? createdAt = null, string? id = null)
    {
        id ??= NewEntityId();
        await AdminExecAsync(@"
            INSERT INTO entity_canonical (id, organization_id, name, name_key, type, status, merged_into_id, merged_at, created_at)
            VALUES (@id, @org, @name, @key, @type, @status, @into, CASE WHEN @status = 'merged' THEN now() END,
                    coalesce(@created, now()))",
            ("id", id), ("org", org), ("name", name), ("key", OrqentraApi.Organizations.CompanyName.Normalize(name)),
            ("type", type), ("status", status), ("into", mergedInto),
            ("created", createdAt is null ? DBNull.Value : DateTime.SpecifyKind(createdAt.Value, DateTimeKind.Utc)));
        return id;
    }

    public static async Task<Guid> AliasAsync(
        Guid org, string canonicalId, Guid? connector = null, string? sourceId = null, string? founding = null,
        DateTime? createdAt = null)
    {
        var id = Guid.NewGuid();
        await AdminExecAsync(@"
            INSERT INTO entity_aliases (id, canonical_id, organization_id, source_system, source_id, confidence_score,
                                        connector_id, source_model, founding_canonical_id, link_method,
                                        subject_evidence_digest, created_at)
            VALUES (@id, @canonical, @org, 'odoo', @source_id, 1.0, @connector, 'res.partner', @founding, 'created',
                    @digest, coalesce(@created, now()))",
            ("id", id), ("canonical", canonicalId), ("org", org), ("source_id", sourceId ?? id.ToString("N")[..12]),
            ("connector", connector ?? (org == OrgA ? ConnA : ConnB)), ("founding", founding ?? canonicalId),
            ("digest", Marker("digest:" + id)),
            ("created", createdAt is null ? DBNull.Value : DateTime.SpecifyKind(createdAt.Value, DateTimeKind.Utc)));
        return id;
    }

    /// <summary>A proposal row as the resolver (or history) would have left it. Terminal rows carry their metadata.</summary>
    public static async Task<Guid> ProposalAsync(
        Guid org, string source, string target, Guid subjectAlias, string status = "pending", double score = 0.85,
        DateTime? createdAt = null, string? supersededReason = null)
    {
        var id = Guid.NewGuid();
        var reviewed = status is "approved" or "rejected";
        await AdminExecAsync(@"
            INSERT INTO entity_merge_proposals
                (id, organization_id, source_entity_id, target_entity_id, confidence_score, status, proposed_by,
                 subject_alias_id, evidence_type, evidence_fingerprint, origin, created_at,
                 reviewed_by, reviewed_at, superseded_at, superseded_reason)
            VALUES (@id, @org, @source, @target, @score, @status, 'system', @alias, 'name_similarity', @fp,
                    'canonical_birth', coalesce(@created, now() - interval '1 hour'),
                    @reviewed_by, CASE WHEN @reviewed THEN now() END,
                    CASE WHEN @status = 'superseded' THEN now() END, @reason)",
            ("id", id), ("org", org), ("source", source), ("target", target), ("score", score), ("status", status),
            ("alias", subjectAlias), ("fp", Marker("fingerprint:" + id)),
            ("created", createdAt is null ? DBNull.Value : DateTime.SpecifyKind(createdAt.Value, DateTimeKind.Utc)),
            ("reviewed_by", reviewed ? (org == OrgA ? AdminA : AdminB) : DBNull.Value), ("reviewed", reviewed),
            ("reason", status == "superseded" ? supersededReason ?? "evidence_changed" : DBNull.Value));
        return id;
    }

    /// <summary>The whole proposal row as text — the byte-equivalence probe for terminal immutability.</summary>
    public static async Task<string> ProposalRowAsync(Guid id)
        => (string)(await AdminScalarAsync("SELECT row_to_json(p)::text FROM entity_merge_proposals p WHERE id = @id", ("id", id)))!;

    public static async Task<string> CanonicalRowAsync(string id)
        => (string)(await AdminScalarAsync("SELECT row_to_json(c)::text FROM entity_canonical c WHERE id = @id", ("id", id)))!;

    public static async Task<string> AliasRowAsync(Guid id)
        => (string)(await AdminScalarAsync("SELECT row_to_json(a)::text FROM entity_aliases a WHERE id = @id", ("id", id)))!;

    /// <summary>The org's entity + entity-audit state as one text value: everything a decision could change.</summary>
    public static async Task<string> WorldAsync(Guid org)
        => (string)(await AdminScalarAsync(@"
            SELECT coalesce((SELECT string_agg(row_to_json(c)::text, '|' ORDER BY c.id) FROM entity_canonical c WHERE c.organization_id = @org), '')
                || '#' || coalesce((SELECT string_agg(row_to_json(a)::text, '|' ORDER BY a.id) FROM entity_aliases a WHERE a.organization_id = @org), '')
                || '#' || coalesce((SELECT string_agg(row_to_json(p)::text, '|' ORDER BY p.id) FROM entity_merge_proposals p WHERE p.organization_id = @org), '')
                || '#' || (SELECT count(*) FROM audit_log l WHERE l.organization_id = @org AND l.resource_type = 'entity_merge_proposal')",
            ("org", org)))!;

    public static async Task<List<JsonObject>> AuditsAsync(Guid org, Guid proposal)
    {
        await using var conn = await AdminAsync();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = @"
            SELECT json_build_object('actor', actor_user_id, 'action', action, 'resource_type', resource_type,
                                     'resource_id', resource_id, 'changes', changes)::text
              FROM audit_log WHERE organization_id = @org AND resource_id = @id ORDER BY created_at";
        cmd.Parameters.AddWithValue("org", org);
        cmd.Parameters.AddWithValue("id", proposal.ToString());
        var list = new List<JsonObject>();
        await using var reader = await cmd.ExecuteReaderAsync();
        while (await reader.ReadAsync()) list.Add(JsonNode.Parse(reader.GetString(0))!.AsObject());
        return list;
    }

    /// <summary>Waits until <paramref name="count"/> sessions of <paramref name="role"/> are blocked on a lock.</summary>
    public static async Task WaitForLockWaitersAsync(string role, int count, TimeSpan? timeout = null)
    {
        var deadline = DateTime.UtcNow + (timeout ?? TimeSpan.FromSeconds(20));
        while (DateTime.UtcNow < deadline)
        {
            var waiting = (long)(await AdminScalarAsync(
                "SELECT count(*) FROM pg_stat_activity WHERE usename = @role AND wait_event_type = 'Lock'", ("role", role)))!;
            if (waiting >= count) return;
            await Task.Delay(50);
        }
        throw new TimeoutException($"Expected {count} {role} session(s) to block on a lock.");
    }

    // ── responses ─────────────────────────────────────────────────────────────────────────────────────────

    public static async Task<JsonObject> JsonAsync(HttpResponseMessage response)
        => JsonNode.Parse(await response.Content.ReadAsStringAsync())!.AsObject();

    /// <summary>The envelope with only the per-request fields (request id, timestamp) removed: the parity probe.</summary>
    public static async Task<string> StableBodyAsync(HttpResponseMessage response)
    {
        var json = await JsonAsync(response);
        var meta = json["meta"]!.AsObject();
        meta.Remove("request_id");
        meta.Remove("timestamp");
        return json.ToJsonString();
    }

    public static Task<HttpResponseMessage> PostEmptyAsync(HttpClient client, string url)
        => client.PostAsync(url, content: null);

    public static Task<HttpResponseMessage> PostJsonAsync(HttpClient client, string url, object body)
        => client.PostAsJsonAsync(url, body);

    public static IEnumerable<string> Keys(JsonNode? node)
    {
        switch (node)
        {
            case JsonObject o:
                foreach (var (k, v) in o)
                {
                    yield return k;
                    foreach (var inner in Keys(v)) yield return inner;
                }
                break;
            case JsonArray a:
                foreach (var item in a) foreach (var inner in Keys(item)) yield return inner;
                break;
        }
    }

    public static JsonSerializerOptions Json { get; } = new();
}
