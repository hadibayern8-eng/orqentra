using FluentAssertions;
using Npgsql;
using static OrqentraApi.Tests.Tenancy.GenericPersistenceRlsFixture;

namespace OrqentraApi.Tests.Tenancy;

/// <summary>
/// V038's SHAPE, asked of PostgreSQL rather than of the migration text.
///
/// A migration file says what was intended; the catalog says what exists. Every claim this slice makes
/// about tenant safety rests on objects the database must actually hold — FORCE RLS, a policy with both
/// halves, composite foreign keys, CHECK constraints, the exact grant matrix — and each of those can be
/// silently absent while the SQL file still reads correctly (a DROP in a later migration, a hand-patched
/// database, a grant script that was never re-run).
///
/// THE TRANSITIVITY DEPENDENCY IS PINNED HERE. Claims and checkpoints carry no direct connectors
/// foreign key: their tenant safety comes from referencing a run, plus the run's own composite
/// reference to connectors. That makes the run FK load-bearing for three tables, so its existence and
/// its exact column list are asserted, not assumed.
/// </summary>
[Collection(RealPostgresCollection.Name)]
public sealed class ConnectorPersistenceCatalogRlsTests
{
    private static readonly string[] AllFour =
    [
        "connector_sync_runs",
        "connector_sync_checkpoints",
        "connector_dispatch_claims",
        "connector_discovery_snapshots",
    ];

    [RequiresRlsTestDatabaseFact]
    public async Task TheHarnessRole_IsGenuinelySubjectToRowLevelSecurity()
        => await AssertRestrictedRoleAsync();

    // ── Row-level security ────────────────────────────────────────────────────

    [RequiresRlsTestDatabaseFact]
    public async Task EveryNewTable_HasRlsEnabledAndForced()
    {
        await using var conn = await OpenApiAsync();

        foreach (var table in AllFour)
        {
            await using var cmd = conn.CreateCommand();
            cmd.CommandText =
                "SELECT relrowsecurity, relforcerowsecurity FROM pg_class WHERE relname = @t";
            cmd.Parameters.AddWithValue("t", table);

            await using var reader = await cmd.ExecuteReaderAsync();
            (await reader.ReadAsync()).Should().BeTrue("{0} must exist", table);

            reader.GetBoolean(0).Should().BeTrue("{0} must have RLS ENABLED", table);
            reader.GetBoolean(1).Should().BeTrue(
                "{0} must have RLS FORCED, or the policy would not apply to the schema owner", table);
        }
    }

    [RequiresRlsTestDatabaseFact]
    public async Task EveryNewTable_HasExactlyOneFailClosedTenantPolicy_WithBothHalves()
    {
        await using var conn = await OpenApiAsync();

        foreach (var table in AllFour)
        {
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = @"
                SELECT polname, polpermissive, polcmd, pg_get_expr(polqual, polrelid),
                       pg_get_expr(polwithcheck, polrelid)
                  FROM pg_policy p JOIN pg_class c ON c.oid = p.polrelid
                 WHERE c.relname = @t";
            cmd.Parameters.AddWithValue("t", table);

            var policies = new List<(string Name, bool Permissive, char Cmd, string? Using, string? Check)>();
            await using (var reader = await cmd.ExecuteReaderAsync())
            {
                while (await reader.ReadAsync())
                {
                    policies.Add((
                        reader.GetString(0),
                        reader.GetBoolean(1),
                        reader.GetChar(2),
                        reader.IsDBNull(3) ? null : reader.GetString(3),
                        reader.IsDBNull(4) ? null : reader.GetString(4)));
                }
            }

            policies.Should().ContainSingle("{0} must carry exactly one tenant policy", table);
            var policy = policies[0];

            policy.Name.Should().Be("tenant_isolation");
            policy.Permissive.Should().BeTrue();
            policy.Cmd.Should().Be('*', "the policy governs ALL commands, not just SELECT");

            policy.Using.Should().NotBeNull("{0} needs a USING half for reads", table);
            policy.Check.Should().NotBeNull(
                "{0} needs a WITH CHECK half, or writes are governed by a default nobody reviewed", table);

            foreach (var half in new[] { policy.Using!, policy.Check! })
            {
                half.Should().Contain("organization_id");
                half.Should().Contain("app.current_organization_id");
                // NULLIF is what turns an unset context into NULL rather than a cast error, which is
                // the difference between failing closed and failing loudly at the wrong layer.
                half.Should().Contain("NULLIF",
                    "{0} must map an empty tenant context to NULL, matching V016 and not the weaker " +
                    "V023/V024/V025 form", table);
            }
        }
    }

    [RequiresRlsTestDatabaseFact]
    public async Task NoNewTable_CarriesATrigger()
    {
        await using var conn = await OpenApiAsync();

        foreach (var table in AllFour)
        {
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = @"
                SELECT count(*) FROM pg_trigger t JOIN pg_class c ON c.oid = t.tgrelid
                 WHERE c.relname = @t AND NOT t.tgisinternal";
            cmd.Parameters.AddWithValue("t", table);

            ((long)(await cmd.ExecuteScalarAsync())!).Should().Be(0,
                "{0} must carry no trigger. The claim acquisition statement deliberately reassigns a " +
                "non-reclaimable row its own values so exactly one row always comes back for " +
                "classification; a trigger would make that observable and would touch terminal rows", table);
        }
    }

    // ── Foreign keys ──────────────────────────────────────────────────────────

    [RequiresRlsTestDatabaseFact]
    public async Task TheForeignKeyGraph_IsExactlyTheApprovedOne()
    {
        await using var conn = await OpenApiAsync();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = @"
            SELECT c.conname, rel.relname, pg_get_constraintdef(c.oid)
              FROM pg_constraint c
              JOIN pg_class rel ON rel.oid = c.conrelid
             WHERE c.contype = 'f'
               AND rel.relname = ANY(@tables)
             ORDER BY rel.relname, c.conname";
        cmd.Parameters.AddWithValue("tables", AllFour);

        var fks = new List<(string Name, string Table, string Definition)>();
        await using (var reader = await cmd.ExecuteReaderAsync())
        {
            while (await reader.ReadAsync())
                fks.Add((reader.GetString(0), reader.GetString(1), reader.GetString(2)));
        }

        fks.Should().HaveCount(4, "four tables, four foreign keys — no more, no fewer");

        // Runs and discovery snapshots anchor DIRECTLY on the tenant-safe composite connector key.
        foreach (var table in new[] { "connector_sync_runs", "connector_discovery_snapshots" })
        {
            var fk = fks.Single(f => f.Table == table);
            fk.Definition.Should().Contain("FOREIGN KEY (organization_id, connector_id)");
            fk.Definition.Should().Contain("REFERENCES connectors(organization_id, id)",
                "a single-column reference to connectors(id) would pass for another tenant's connector, " +
                "because FK checks are not subject to RLS");
            fk.Definition.Should().NotContain("CASCADE",
                "sync history and discovery snapshots are operational evidence; a cascade would destroy it");
        }

        // Claims and checkpoints anchor on the RUN, which transitively carries the tenant.
        foreach (var table in new[] { "connector_dispatch_claims", "connector_sync_checkpoints" })
        {
            var fk = fks.Single(f => f.Table == table);
            fk.Definition.Should().Contain("REFERENCES connector_sync_runs(organization_id, connector_id, sync_run_id)");
            fk.Definition.Should().NotContain("REFERENCES connectors",
                "{0} deliberately has no direct connectors FK: ownership is transitive through the run, " +
                "which saves an index probe per write on the hottest path", table);
            fk.Definition.Should().NotContain("CASCADE");
        }
    }

    /// <summary>
    /// THE LOAD-BEARING DEPENDENCY. Claims and checkpoints prove tenant ownership only because the run
    /// they reference proves its own. Remove this key and two tables silently lose their guarantee
    /// while every other test in this file still passes.
    /// </summary>
    [RequiresRlsTestDatabaseFact]
    public async Task TheRunToConnectorCompositeKey_Exists_BecauseTwoOtherTablesDependOnIt()
    {
        await using var conn = await OpenApiAsync();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = @"
            SELECT pg_get_constraintdef(c.oid)
              FROM pg_constraint c JOIN pg_class rel ON rel.oid = c.conrelid
             WHERE rel.relname = 'connector_sync_runs' AND c.contype = 'f'";

        var definition = (string?)await cmd.ExecuteScalarAsync();

        definition.Should().NotBeNull(
            "connector_sync_runs must reference connectors, or the claim and checkpoint foreign keys " +
            "prove nothing about which tenant owns the connector");
        definition.Should().Contain("FOREIGN KEY (organization_id, connector_id)");
        definition.Should().Contain("REFERENCES connectors(organization_id, id)");
    }

    [RequiresRlsTestDatabaseFact]
    public async Task TheConnectorsUniqueKeySet_IsExactlyPkeyPlusTheCompositeFkTarget()
    {
        await using var conn = await OpenApiAsync();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = @"
            SELECT i.relname, pg_get_indexdef(ix.indexrelid)
              FROM pg_index ix
              JOIN pg_class i ON i.oid = ix.indexrelid
              JOIN pg_class t ON t.oid = ix.indrelid
             WHERE t.relname = 'connectors' AND ix.indisunique
             ORDER BY i.relname";

        var unique = new List<(string Name, string Definition)>();
        await using (var reader = await cmd.ExecuteReaderAsync())
        {
            while (await reader.ReadAsync())
                unique.Add((reader.GetString(0), reader.GetString(1)));
        }

        unique.Select(u => u.Name).Should().BeEquivalentTo(
            ["connectors_pkey", "connectors_organization_id_id_key"],
            "exactly two: the instance identity, and the redundant composite key V038 added purely as a " +
            "tenant-safe FK target");

        // THE BINDING INVARIANT, asserted separately from the set above so it survives any future
        // addition: uniqueness may never involve source_system.
        unique.Should().NotContain(u => u.Definition.Contains("source_system", StringComparison.Ordinal),
            "a unique index covering source_system would forbid an organization from owning two " +
            "instances of the same source system, which is architecturally valid");
    }

    /// <summary>
    /// THE NAME PROVES NOTHING. V038 creates connectors_organization_id_id_key unconditionally so that a
    /// same-named object of another shape stops the migration — and this is the other half of that
    /// guarantee: the index that exists is asked, field by field, whether it is the one reviewed.
    ///
    /// Column ORDER is pinned even though PostgreSQL matches a foreign key to a unique index by column
    /// SET: an (id, organization_id) index would satisfy every composite FK and every behavioural test,
    /// and still not be the approved object.
    /// </summary>
    [RequiresRlsTestDatabaseFact]
    public async Task TheCompositeFkTarget_HasExactlyTheApprovedIndexShape()
    {
        await using var conn = await OpenApiAsync();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = @"
            SELECT t.relname,
                   ix.indisunique,
                   ix.indpred IS NOT NULL,
                   ix.indexprs IS NOT NULL,
                   ix.indnatts,
                   ix.indnkeyatts,
                   ix.indimmediate,
                   ix.indisvalid,
                   ARRAY(SELECT coalesce(a.attname::text, '<expression>')
                           FROM unnest(ix.indkey::int2[]) WITH ORDINALITY AS k(attnum, ord)
                           LEFT JOIN pg_attribute a
                                  ON a.attrelid = ix.indrelid AND a.attnum = k.attnum
                          ORDER BY k.ord)
              FROM pg_index ix
              JOIN pg_class i ON i.oid = ix.indexrelid
              JOIN pg_class t ON t.oid = ix.indrelid
             WHERE i.relname = 'connectors_organization_id_id_key'";

        var rows = new List<(string Table, bool Unique, bool Partial, bool Expression, short Atts,
            short KeyAtts, bool Immediate, bool Valid, string[] Columns)>();
        await using (var reader = await cmd.ExecuteReaderAsync())
        {
            while (await reader.ReadAsync())
            {
                rows.Add((
                    reader.GetString(0),
                    reader.GetBoolean(1),
                    reader.GetBoolean(2),
                    reader.GetBoolean(3),
                    reader.GetInt16(4),
                    reader.GetInt16(5),
                    reader.GetBoolean(6),
                    reader.GetBoolean(7),
                    reader.GetFieldValue<string[]>(8)));
            }
        }

        rows.Should().ContainSingle("exactly one index carries the approved name");
        var index = rows[0];

        index.Table.Should().Be("connectors");
        index.Unique.Should().BeTrue("a non-unique index is not a foreign-key target");
        index.Partial.Should().BeFalse("a partial index is not a foreign-key target and enforces less");
        index.Expression.Should().BeFalse("the key is plain columns, never an expression");
        index.Immediate.Should().BeTrue("a deferrable key is not a foreign-key target");
        index.Valid.Should().BeTrue();

        index.Columns.Should().Equal(
            ["organization_id", "id"],
            "the key columns are exactly (organization_id, id), in that order");
        index.KeyAtts.Should().Be(2, "two key columns");
        index.Atts.Should().Be(2, "and no INCLUDE column — least of all source_system");
        index.Columns.Should().NotContain("source_system");
    }

    [RequiresRlsTestDatabaseFact]
    public async Task NoUniqueOrPrimaryKeyConstraintOnConnectors_ContainsSourceSystem()
    {
        // The index-level check above covers every unique index; this one asks pg_constraint as well,
        // so a unique or primary-key CONSTRAINT covering source_system fails here by name.
        await using var conn = await OpenApiAsync();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = @"
            SELECT count(*)
              FROM pg_constraint c
              JOIN pg_attribute a ON a.attrelid = c.conrelid AND a.attnum = ANY(c.conkey)
             WHERE c.conrelid = 'connectors'::regclass
               AND c.contype IN ('u', 'p')
               AND a.attname = 'source_system'";

        ((long)(await cmd.ExecuteScalarAsync())!).Should().Be(0,
            "one organization owning several connectors of the same source system is valid");
    }

    // ── Indexes and checks ────────────────────────────────────────────────────

    [RequiresRlsTestDatabaseFact]
    public async Task TheIndexSet_IsExactlyTheApprovedOne()
    {
        await using var conn = await OpenApiAsync();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = @"
            SELECT t.relname, i.relname
              FROM pg_index ix
              JOIN pg_class i ON i.oid = ix.indexrelid
              JOIN pg_class t ON t.oid = ix.indrelid
             WHERE t.relname = ANY(@tables)
             ORDER BY t.relname, i.relname";
        cmd.Parameters.AddWithValue("tables", AllFour);

        var indexes = new List<string>();
        await using (var reader = await cmd.ExecuteReaderAsync())
        {
            while (await reader.ReadAsync())
                indexes.Add($"{reader.GetString(0)}.{reader.GetString(1)}");
        }

        indexes.Should().BeEquivalentTo(
        [
            "connector_discovery_snapshots.connector_discovery_snapshots_latest_idx",
            "connector_discovery_snapshots.connector_discovery_snapshots_pkey",
            "connector_dispatch_claims.connector_dispatch_claims_pkey",
            "connector_sync_checkpoints.connector_sync_checkpoints_pkey",
            "connector_sync_runs.connector_sync_runs_history_idx",
            "connector_sync_runs.connector_sync_runs_org_connector_run_key",
            "connector_sync_runs.connector_sync_runs_pkey",
        ],
            "no speculative index: the claim and checkpoint primary keys serve every access path, and " +
            "no stale-claim scanner exists to justify one");
    }

    [RequiresRlsTestDatabaseFact]
    public async Task TheCheckConstraintSet_IsExactlyTheApprovedOne()
    {
        await using var conn = await OpenApiAsync();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = @"
            SELECT c.conname
              FROM pg_constraint c JOIN pg_class rel ON rel.oid = c.conrelid
             WHERE c.contype = 'c' AND rel.relname = ANY(@tables)
             ORDER BY c.conname";
        cmd.Parameters.AddWithValue("tables", AllFour);

        var checks = new List<string>();
        await using (var reader = await cmd.ExecuteReaderAsync())
        {
            while (await reader.ReadAsync())
                checks.Add(reader.GetString(0));
        }

        checks.Should().BeEquivalentTo(
        [
            "connector_discovery_snapshots_config_revision_non_negative",
            "connector_discovery_snapshots_entities_is_array",
            "connector_dispatch_claims_dispatched_after_claimed",
            "connector_dispatch_claims_dispatched_at_matches_status",
            "connector_dispatch_claims_failed_after_claimed",
            "connector_dispatch_claims_failed_at_matches_status",
            "connector_dispatch_claims_failure_class_matches_status",
            "connector_dispatch_claims_failure_class_valid",
            "connector_dispatch_claims_idempotency_key_shape",
            "connector_dispatch_claims_status_valid",
            "connector_sync_checkpoints_stream_key_bounded",
            "connector_sync_checkpoints_tie_breaker_bounded",
            "connector_sync_checkpoints_version_positive",
            "connector_sync_runs_configuration_revision_non_negative",
            "connector_sync_runs_counters_non_negative",
            "connector_sync_runs_error_message_bounded",
            "connector_sync_runs_finished_after_started",
            "connector_sync_runs_finished_matches_status",
            "connector_sync_runs_status_valid",
            "connector_sync_runs_trigger_valid",
        ]);
    }

    /// <summary>
    /// The nullability decisions are load-bearing, not stylistic: a nullable watermark would permit a
    /// placeholder checkpoint row that asserts nothing, and a defaulted entities column would turn a
    /// missing binding into a successfully persisted empty discovery.
    /// </summary>
    [RequiresRlsTestDatabaseFact]
    public async Task TheDeliberateNullabilityAndDefaultDecisions_AreInTheCatalog()
    {
        await using var conn = await OpenApiAsync();

        await using var cmd = conn.CreateCommand();
        cmd.CommandText = @"
            SELECT table_name, column_name, is_nullable, column_default
              FROM information_schema.columns
             WHERE table_name = ANY(@tables)
             ORDER BY table_name, column_name";
        cmd.Parameters.AddWithValue("tables", AllFour);

        var columns = new Dictionary<string, (string Nullable, string? Default)>(StringComparer.Ordinal);
        await using (var reader = await cmd.ExecuteReaderAsync())
        {
            while (await reader.ReadAsync())
            {
                columns[$"{reader.GetString(0)}.{reader.GetString(1)}"] =
                    (reader.GetString(2), reader.IsDBNull(3) ? null : reader.GetString(3));
            }
        }

        columns["connector_sync_checkpoints.watermark_at"].Nullable.Should().Be("NO",
            "absence of a ROW is the only representation of 'never advanced'; a null watermark would be " +
            "a second, meaningless one");
        columns["connector_sync_checkpoints.last_sync_run_id"].Nullable.Should().Be("NO",
            "a persisted advance always belongs to a run");
        columns["connector_sync_checkpoints.tie_breaker_key"].Nullable.Should().Be("YES",
            "a timestamp-only source has no stable secondary key, and that is a supported case");

        columns["connector_discovery_snapshots.entities"].Nullable.Should().Be("NO");
        columns["connector_discovery_snapshots.entities"].Default.Should().BeNull(
            "a DEFAULT here would turn a missing parameter binding into a successfully persisted, " +
            "empty, apparently valid discovery snapshot — the failure mode nothing would notice");

        columns["connector_discovery_snapshots.source_version"].Nullable.Should().Be("YES");

        // Our own timestamps come from the database clock.
        columns["connector_sync_runs.started_at"].Default.Should().Contain("now()");
        columns["connector_dispatch_claims.claimed_at"].Default.Should().Contain("now()");
        columns["connector_discovery_snapshots.discovered_at"].Default.Should().Contain("now()");
    }

    [RequiresRlsTestDatabaseFact]
    public async Task NoNewTable_CarriesAModeOrStatusColumnItDeliberatelyOmits()
    {
        await using var conn = await OpenApiAsync();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = @"
            SELECT table_name, column_name FROM information_schema.columns
             WHERE table_name = ANY(@tables) ORDER BY 1, 2";
        cmd.Parameters.AddWithValue("tables", AllFour);

        var columns = new List<string>();
        await using (var reader = await cmd.ExecuteReaderAsync())
        {
            while (await reader.ReadAsync())
                columns.Add($"{reader.GetString(0)}.{reader.GetString(1)}");
        }

        columns.Should().NotContain("connector_sync_runs.mode",
            "'mock'/'real' is an Odoo concept; the read provider projects the constant");
        columns.Should().NotContain("connector_discovery_snapshots.status",
            "only successes are persisted, so a status column would hold one value forever");
        columns.Should().NotContain("connector_discovery_snapshots.error");
        columns.Should().NotContain("connector_dispatch_claims.attempt_count");
        columns.Should().NotContain("connector_dispatch_claims.updated_at");

        foreach (var table in AllFour)
        {
            columns.Should().NotContain($"{table}.source_system",
                "connector_id identifies the source through connectors; duplicating it invites drift");
        }
    }

    // ── Grants ────────────────────────────────────────────────────────────────

    [RequiresRlsTestDatabaseFact]
    public async Task TheRuntimeGrantMatrix_IsExactlyTheApprovedOne()
    {
        await using var conn = await OpenApiAsync();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = @"
            SELECT table_name, string_agg(privilege_type, ',' ORDER BY privilege_type)
              FROM information_schema.table_privileges
             WHERE grantee = 'orqentra_api' AND table_name = ANY(@tables)
             GROUP BY table_name ORDER BY table_name";
        cmd.Parameters.AddWithValue("tables", AllFour);

        var grants = new Dictionary<string, string>(StringComparer.Ordinal);
        await using (var reader = await cmd.ExecuteReaderAsync())
        {
            while (await reader.ReadAsync())
                grants[reader.GetString(0)] = reader.GetString(1);
        }

        grants["connector_sync_runs"].Should().Be("INSERT,SELECT,UPDATE");
        grants["connector_sync_checkpoints"].Should().Be("INSERT,SELECT,UPDATE");
        grants["connector_dispatch_claims"].Should().Be("INSERT,SELECT,UPDATE");
        grants["connector_discovery_snapshots"].Should().Be("INSERT,SELECT",
            "append-only: no UPDATE path may exist even by accident");

        // The negatives, stated explicitly because their absence is the security property.
        foreach (var (table, privileges) in grants)
        {
            privileges.Should().NotContain("DELETE",
                "{0} holds operational evidence and claim retention has no proven-safe pruning rule", table);
            privileges.Should().NotContain("TRUNCATE",
                "{0}: TRUNCATE is not filtered by RLS and would erase every tenant at once", table);
            privileges.Should().NotContain("REFERENCES",
                "{0}: foreign keys are created by the migration owner, never by the runtime", table);
        }
    }

    [RequiresRlsTestDatabaseFact]
    public async Task TheRuntimeRole_IsRefusedDeleteAndTruncateOnEveryNewTable()
    {
        // Catalog absence is one thing; the database actually refusing is the proof.
        foreach (var table in AllFour)
        {
            await using var conn = await OpenApiAsync(OrgA);

            await using var del = conn.CreateCommand();
            del.CommandText = $"DELETE FROM {table} WHERE organization_id = '{Guid.Parse(OrgA)}'";
            var deleting = async () => await del.ExecuteNonQueryAsync();
            (await deleting.Should().ThrowAsync<PostgresException>(
                "{0} must refuse DELETE for the runtime role", table))
                .Which.SqlState.Should().Be(PostgresErrorCodes.InsufficientPrivilege);

            await using var trunc = conn.CreateCommand();
            trunc.CommandText = $"TRUNCATE TABLE {table}";
            var truncating = async () => await trunc.ExecuteNonQueryAsync();
            (await truncating.Should().ThrowAsync<PostgresException>(
                "{0} must refuse TRUNCATE for the runtime role", table))
                .Which.SqlState.Should().Be(PostgresErrorCodes.InsufficientPrivilege);
        }
    }

    [RequiresBothRlsConnectionsFact]
    public async Task TheRuntimeRole_IsRefusedUpdateOnDiscoverySnapshots()
    {
        await ResetAsync();
        var runId = await BeginRunAsync(OrgA, ConnectorA1);
        runId.Should().NotBe(Guid.Empty);

        await NewDiscovery().AppendSuccessAsync(OrgA, ConnectorA1, [], "18.0", SeededRevision);

        await using var conn = await OpenApiAsync(OrgA);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "UPDATE connector_discovery_snapshots SET source_version = 'tampered'";

        var updating = async () => await cmd.ExecuteNonQueryAsync();
        (await updating.Should().ThrowAsync<PostgresException>(
            "snapshots are append-only; correcting one means appending a newer one"))
            .Which.SqlState.Should().Be(PostgresErrorCodes.InsufficientPrivilege);
    }
}
