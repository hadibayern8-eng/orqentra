using FluentAssertions;
using Npgsql;

namespace OrqentraApi.Tests.Tenancy;

/// <summary>
/// Phase B — real-PostgreSQL proof that the connector lookup behind
/// GET /v1/connectors/{id}/capabilities is genuinely tenant-scoped by the DATABASE, not merely by
/// application code.
///
/// The capabilities route resolves an adapter from a connector's persisted source_system. Its
/// safety therefore rests on the lookup returning nothing for another tenant's connector — so this
/// suite exercises the exact query shape the repository uses (SELECT ... WHERE id = @id AND
/// organization_id = @org) as the ACTUAL non-superuser, non-BYPASSRLS orqentra_api role, and also
/// the deliberately weakened form (id only, no organization predicate) to show RLS alone still
/// refuses. Controller-level tests with in-memory repositories cannot prove either.
///
/// Runs only against the disposable RLS test database, via the same environment guard as the rest
/// of the harness; otherwise reported as Skipped. Connection strings are never echoed.
/// </summary>
[Collection(RealPostgresCollection.Name)]
public sealed class ConnectorLookupRlsTests
{
    // Stable UUIDs that collide with nothing in any environment.
    private const string OrgA = "a1a1a1a1-0000-4000-8000-0000000000b1";
    private const string OrgB = "b2b2b2b2-0000-4000-8000-0000000000b2";
    private static readonly Guid ConnectorA = new("c1c1c1c1-0000-4000-8000-0000000000b1");
    private static readonly Guid ConnectorB = new("c2c2c2c2-0000-4000-8000-0000000000b2");

    [RequiresBothRlsConnectionsFact]
    public async Task ConnectorLookup_IsRlsScoped_AndCannotReachAnotherTenantsConnector()
    {
        var adminCs = RlsHarnessEnvironment.AdminConnectionString!;
        var apiCs = RlsHarnessEnvironment.ApiConnectionString!;

        await CleanupAsync(adminCs);
        await SeedAsync(adminCs);

        try
        {
            // ── Org A context: its OWN connector resolves, and its source_system is readable ──
            await using (var conn = new NpgsqlConnection(apiCs))
            {
                await conn.OpenAsync();
                await SetOrgAsync(conn, OrgA);

                var source = await LookupSourceSystemAsync(conn, ConnectorA, OrgA);
                source.Should().Be("odoo",
                    "the capabilities route needs its own connector's source_system to resolve an adapter");
            }

            // ── NON-VACUITY GUARD: org B's connector genuinely EXISTS ──
            // Without this, every "invisible" assertion below would also pass against an empty
            // table — proving nothing. Org B's own context must see it.
            await using (var conn = new NpgsqlConnection(apiCs))
            {
                await conn.OpenAsync();
                await SetOrgAsync(conn, OrgB);

                var source = await LookupSourceSystemAsync(conn, ConnectorB, OrgB);
                source.Should().Be("odoo",
                    "the fixture row must exist, or the isolation assertions prove nothing");
            }

            // ── Org A context: org B's connector is INVISIBLE, by id ──
            await using (var conn = new NpgsqlConnection(apiCs))
            {
                await conn.OpenAsync();
                await SetOrgAsync(conn, OrgA);

                var source = await LookupSourceSystemAsync(conn, ConnectorB, OrgA);
                source.Should().BeNull(
                    "another tenant's connector must be indistinguishable from one that does not exist");
            }

            // ── Even WITHOUT the organization predicate, RLS alone refuses ──
            // Defense in depth: if a future query forgot its explicit organization filter, the
            // database still must not return the row.
            await using (var conn = new NpgsqlConnection(apiCs))
            {
                await conn.OpenAsync();
                await SetOrgAsync(conn, OrgA);

                await using var cmd = conn.CreateCommand();
                cmd.CommandText = "SELECT source_system FROM connectors WHERE id = @id";
                cmd.Parameters.AddWithValue("id", ConnectorB);

                var result = await cmd.ExecuteScalarAsync();
                result.Should().BeNull(
                    "RLS must refuse the row even when the application's own organization filter is absent");
            }

            // ── No tenant context at all: fails closed, discloses nothing ──
            await using (var conn = new NpgsqlConnection(apiCs))
            {
                await conn.OpenAsync();
                // Deliberately no set_config: the NULLIF-based policy yields NULL → zero rows.
                await using var cmd = conn.CreateCommand();
                cmd.CommandText = "SELECT count(*) FROM connectors WHERE id = ANY(@ids)";
                cmd.Parameters.AddWithValue("ids", new[] { ConnectorA, ConnectorB });

                var count = (long)(await cmd.ExecuteScalarAsync())!;
                count.Should().Be(0, "a missing tenant context must never fall back to seeing everything");
            }
        }
        finally
        {
            await CleanupAsync(adminCs);
        }
    }

    /// <summary>
    /// MULTI-CONNECTOR invariant, at the schema level: an organization may hold several instances
    /// of the SAME source system ("Odoo Main" and "Odoo Subsidiary"), so the database must NOT
    /// constrain (organization_id, source_system) to be unique.
    ///
    /// There IS an index on that pair — idx_connectors_source_system — but it is a non-unique
    /// LOOKUP index. This test asserts the distinction, because adding UNIQUE to that existing
    /// index would look like a harmless optimisation while silently making the multi-instance model
    /// impossible.
    /// </summary>
    [RequiresRlsTestDatabaseFact]
    public async Task Schema_DoesNotConstrainOrganizationPlusSourceSystemToBeUnique()
    {
        await using var conn = new NpgsqlConnection(RlsHarnessEnvironment.ApiConnectionString);
        await conn.OpenAsync();

        // Every unique constraint/index on connectors, with its column list.
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = @"
            SELECT i.relname,
                   pg_get_indexdef(ix.indexrelid)
              FROM pg_index ix
              JOIN pg_class i ON i.oid = ix.indexrelid
              JOIN pg_class t ON t.oid = ix.indrelid
             WHERE t.relname = 'connectors'
               AND ix.indisunique";

        var uniqueIndexes = new List<(string Name, string Definition)>();
        await using (var reader = await cmd.ExecuteReaderAsync())
        {
            while (await reader.ReadAsync())
                uniqueIndexes.Add((reader.GetString(0), reader.GetString(1)));
        }

        // TWO unique keys now, and the second one is not a business rule.
        //
        // V038 added UNIQUE (organization_id, id) purely so tenant-owned child tables can reference a
        // connector by a key that CARRIES the tenant. PostgreSQL performs referential-integrity checks
        // outside the querying role's RLS policies, so a single-column reference to connectors(id)
        // proves the connector exists somewhere in the cluster and nothing about who owns it. It adds
        // no business uniqueness at all: id is already the primary key, so (organization_id, id) is
        // unique by implication and forbids nothing that was previously permitted.
        //
        // The set is still asserted EXACTLY, so a third unique key is a failure rather than a shrug.
        uniqueIndexes.Select(ix => ix.Name).Should().BeEquivalentTo(
            ["connectors_pkey", "connectors_organization_id_id_key"],
            "the instance identity, plus the redundant composite foreign-key target");

        // THE INVARIANT THAT ACTUALLY DEFENDS MULTI-INSTANCE, asserted separately from the set above so
        // it survives any future addition to it.
        uniqueIndexes.Should().NotContain(ix =>
            ix.Definition.Contains("source_system", StringComparison.Ordinal),
            "a UNIQUE index covering source_system would forbid an organization from owning two " +
            "instances of the same source system, which is architecturally valid");
    }

    /// <summary>
    /// Phase C2 — the GENERIC EXECUTION lookup path specifically, against real PostgreSQL.
    ///
    /// ConnectorExecutionController resolves a connector with GetByIdAsync(connectorId,
    /// organizationId) and only then reads source_system to pick an adapter. This exercises that
    /// exact two-column query as the real non-superuser orqentra_api role, because the whole
    /// security argument for the execution routes rests on it returning NOTHING for another
    /// tenant's connector — at which point the controller returns 404 and no adapter ever runs.
    ///
    /// Deliberately not a reuse of the Phase B capability-lookup test: same shape, different
    /// caller, and the execution routes are the ones that mutate state.
    /// </summary>
    [RequiresBothRlsConnectionsFact]
    public async Task GenericExecutionLookup_ReturnsNothingForAnotherTenantsConnector()
    {
        var adminCs = RlsHarnessEnvironment.AdminConnectionString!;
        var apiCs = RlsHarnessEnvironment.ApiConnectionString!;

        await CleanupAsync(adminCs);
        await SeedAsync(adminCs);

        try
        {
            // Org A executing its OWN connector: the row is found, so execution may proceed.
            await using (var conn = new NpgsqlConnection(apiCs))
            {
                await conn.OpenAsync();
                await SetOrgAsync(conn, OrgA);
                (await LookupSourceSystemAsync(conn, ConnectorA, OrgA)).Should().Be("odoo",
                    "execution needs its own connector's source_system to resolve an adapter");
            }

            // Org A addressing ORG B's connector id: nothing comes back, so the controller 404s
            // and no adapter, credential or state is ever touched.
            await using (var conn = new NpgsqlConnection(apiCs))
            {
                await conn.OpenAsync();
                await SetOrgAsync(conn, OrgA);
                (await LookupSourceSystemAsync(conn, ConnectorB, OrgA)).Should().BeNull(
                    "a cross-tenant connector id must resolve to nothing at the database level");
            }

            // Org B addressing its own: proves the previous assertion is isolation, not absence.
            await using (var conn = new NpgsqlConnection(apiCs))
            {
                await conn.OpenAsync();
                await SetOrgAsync(conn, OrgB);
                (await LookupSourceSystemAsync(conn, ConnectorB, OrgB)).Should().Be("odoo");
            }
        }
        finally
        {
            await CleanupAsync(adminCs);
        }
    }

    [RequiresRlsTestDatabaseFact]
    public async Task ConnectorsTable_ForcesRls_SoOwnershipCannotBeBypassed()
    {
        await using var conn = new NpgsqlConnection(RlsHarnessEnvironment.ApiConnectionString);
        await conn.OpenAsync();

        await using var cmd = conn.CreateCommand();
        cmd.CommandText = @"
            SELECT c.relrowsecurity, c.relforcerowsecurity
              FROM pg_class c
             WHERE c.relname = 'connectors'";

        await using var reader = await cmd.ExecuteReaderAsync();
        (await reader.ReadAsync()).Should().BeTrue();

        reader.GetBoolean(0).Should().BeTrue("connectors must have RLS enabled");
        reader.GetBoolean(1).Should().BeTrue("connectors must FORCE RLS");
    }

    // ── helpers ───────────────────────────────────────────────────────────────────────────────

    private static async Task SetOrgAsync(NpgsqlConnection conn, string organizationId)
    {
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT set_config('app.current_organization_id', @o, false)";
        cmd.Parameters.AddWithValue("o", organizationId);
        await cmd.ExecuteNonQueryAsync();
    }

    /// <summary>The exact shape PostgresConnectorRepository.FindAsync uses: id AND organization.</summary>
    private static async Task<string?> LookupSourceSystemAsync(
        NpgsqlConnection conn, Guid connectorId, string organizationId)
    {
        await using var cmd = conn.CreateCommand();
        cmd.CommandText =
            "SELECT source_system FROM connectors WHERE id = @id AND organization_id = @org";
        cmd.Parameters.AddWithValue("id", connectorId);
        cmd.Parameters.AddWithValue("org", Guid.Parse(organizationId));

        return await cmd.ExecuteScalarAsync() as string;
    }

    private static async Task SeedAsync(string adminConnectionString)
    {
        await using var conn = new NpgsqlConnection(adminConnectionString);
        await conn.OpenAsync();

        // connectors.organization_id has a real FK to organizations, so the two tenants must exist
        // before their connectors can. Seeded here (and removed in cleanup) to keep the fixture
        // self-contained rather than depending on whatever the test database happens to hold.
        foreach (var org in new[] { OrgA, OrgB })
        {
            await using var orgCmd = conn.CreateCommand();
            // plan_id is a UUID FK to plans. Rather than inventing a plan (which would need its own
            // fixture and cleanup), reuse whichever plan an existing organization already points at
            // — this suite is about connector visibility, not about plans.
            orgCmd.CommandText = @"
                INSERT INTO organizations (id, name, slug, timezone, region, plan_id)
                SELECT @id, @name, @slug, 'UTC', 'us-east', o.plan_id
                  FROM organizations o
                 LIMIT 1
                ON CONFLICT (id) DO NOTHING";
            orgCmd.Parameters.AddWithValue("id", Guid.Parse(org));
            orgCmd.Parameters.AddWithValue("name", $"RLS Fixture Org {org[..8]}");
            orgCmd.Parameters.AddWithValue("slug", $"rls-fixture-{org[..8]}");
            await orgCmd.ExecuteNonQueryAsync();
        }

        foreach (var (connectorId, org) in new[] { (ConnectorA, OrgA), (ConnectorB, OrgB) })
        {
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = @"
                INSERT INTO connectors
                    (id, organization_id, connector_type, source_system, credential_ref,
                     auth_method, transport_mode, polling_interval_sec, event_type_definitions,
                     ues_mapping, retry_policy, rate_limit_policy, version, enabled)
                VALUES
                    (@id, @org, 'erp', 'odoo', @cref,
                     'api_key', 'polling', 300, '[{""event_type"":""sale_order_created"",""default_category"":""commercial"",""default_subcategory"":""sales"",""default_severity"":""info""}]'::jsonb,
                     '{}'::jsonb, '{}'::jsonb, '{}'::jsonb, '17.0', true)";
            cmd.Parameters.AddWithValue("id", connectorId);
            cmd.Parameters.AddWithValue("org", Guid.Parse(org));
            // A reference, never a credential value — and this is a disposable test database.
            cmd.Parameters.AddWithValue("cref", $"vault:secret/orqentra/{org}/connectors/odoo");
            await cmd.ExecuteNonQueryAsync();
        }
    }

    private static async Task CleanupAsync(string adminConnectionString)
    {
        await using var conn = new NpgsqlConnection(adminConnectionString);
        await conn.OpenAsync();

        // Connectors first — the FK points this way.
        await using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = "DELETE FROM connector_event_type_declaration_generations WHERE connector_id = ANY(@ids); DELETE FROM connectors WHERE id = ANY(@ids)";
            cmd.Parameters.AddWithValue("ids", new[] { ConnectorA, ConnectorB });
            await cmd.ExecuteNonQueryAsync();
        }

        await using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = "DELETE FROM organizations WHERE id = ANY(@ids)";
            cmd.Parameters.AddWithValue("ids", new[] { Guid.Parse(OrgA), Guid.Parse(OrgB) });
            await cmd.ExecuteNonQueryAsync();
        }
    }
}
