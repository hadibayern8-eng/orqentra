using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using NpgsqlTypes;
using OrqentraApi.Connectors.Framework.Configuration;
using OrqentraApi.Tests.Tenancy;
using OrqentraTools.LegacySnapshotCleanup;

namespace OrqentraApi.Tests.Connectors;

/// <summary>
/// The D6 legacy-snapshot cleanup, against a REAL PostgreSQL.
///
/// This deletes rollback material irreversibly, so what matters is not that it works but that it
/// REFUSES everywhere it should. Six of the seven ownership states must be turned away, and the
/// seventh only when its revisions, schema version and pending marker all agree.
///
/// In-memory doubles cannot prove any of it: the gate is a row-locked read, the removal is a
/// jsonb key subtraction, and the audit is an RLS-forced insert in the same transaction.
/// </summary>
public sealed class LegacySnapshotCleanupTests : IAsyncLifetime
{
    private readonly string _cs = RlsHarnessEnvironment.AdminConnectionString ?? string.Empty;

    private readonly Guid _org       = Guid.NewGuid();
    private readonly Guid _connector = Guid.NewGuid();

    private LegacySnapshotCleaner Cleaner() => new(_cs, NullLogger.Instance);
    private NpgsqlConnection Connect() => new(_cs);

    private const string OtherKey = "_odoo_runtime_generic";

    public async Task InitializeAsync()
    {
        if (string.IsNullOrWhiteSpace(_cs)) return;

        await using var conn = Connect();
        await conn.OpenAsync();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = @"
            INSERT INTO organizations (id, name, slug, timezone, region, plan_id)
            SELECT @org, @name, @slug, 'UTC', 'eu-west', p.id FROM tenant_plans p LIMIT 1
            ON CONFLICT (id) DO NOTHING;";
        cmd.Parameters.AddWithValue("@org",  NpgsqlDbType.Uuid, _org);
        cmd.Parameters.AddWithValue("@name", NpgsqlDbType.Text, $"Snapshot Cleanup {_org:N}");
        cmd.Parameters.AddWithValue("@slug", NpgsqlDbType.Text, $"snapshot-cleanup-{_org:N}");
        await cmd.ExecuteNonQueryAsync();
    }

    public async Task DisposeAsync()
    {
        if (string.IsNullOrWhiteSpace(_cs)) return;

        await using var conn = Connect();
        await conn.OpenAsync();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = @"
            DELETE FROM audit_log     WHERE organization_id = @org;
            DELETE FROM connector_event_type_declaration_generations WHERE organization_id = @org; DELETE FROM connectors    WHERE organization_id = @org;
            DELETE FROM organizations WHERE id = @org;";
        cmd.Parameters.AddWithValue("@org", NpgsqlDbType.Uuid, _org);
        await cmd.ExecuteNonQueryAsync();
    }

    /// <summary>
    /// Seeds ONE connector in an exact ownership shape.
    ///
    /// The four durable values are set directly rather than driven through the API, because the
    /// point is to present each of the seven states to the gate — including the ones the API would
    /// refuse to create.
    /// </summary>
    private async Task SeedAsync(
        long revision, long? verified, Guid? pending, int? schemaVersion,
        bool snapshot, bool otherKey = true)
    {
        var mapping = new List<string>();
        if (snapshot) mapping.Add("\"_odoo_config\": {\"url\": \"https://example.invalid\"}");
        if (otherKey) mapping.Add($"\"{OtherKey}\": {{\"detected_odoo_version\": \"x\"}}");

        await using var conn = Connect();
        await conn.OpenAsync();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = @"
            DELETE FROM connector_event_type_declaration_generations WHERE connector_id = @id; DELETE FROM connectors WHERE id = @id;
            INSERT INTO connectors
                (id, organization_id, connector_type, source_system, credential_ref,
                 transport_mode, event_type_definitions, ues_mapping, enabled, health_status,
                 auth_method, configuration, configuration_schema_version,
                 configuration_revision, verified_configuration_revision,
                 pending_secret_mutation_id, pending_secret_mutation_started_at)
            VALUES
                (@id, @org, 'erp', 'odoo', @cred,
                 'polling', '[{""event_type"":""sale_order_created"",""default_category"":""commercial"",""default_subcategory"":""sales"",""default_severity"":""info""}]'::jsonb, @mapping::jsonb, true, 'healthy',
                 'api_key', '{}'::jsonb, @schema,
                 @rev, @verified, @pending, @pendingAt)";
        cmd.Parameters.AddWithValue("@id",   NpgsqlDbType.Uuid, _connector);
        cmd.Parameters.AddWithValue("@org",  NpgsqlDbType.Uuid, _org);
        cmd.Parameters.AddWithValue("@cred", NpgsqlDbType.Text, $"vault://secret/data/orqentra/{_org}/{_connector}");
        cmd.Parameters.AddWithValue("@mapping", NpgsqlDbType.Text, "{" + string.Join(",", mapping) + "}");
        cmd.Parameters.Add(new NpgsqlParameter("@schema", NpgsqlDbType.Integer)
        { Value = schemaVersion.HasValue ? schemaVersion.Value : DBNull.Value });
        cmd.Parameters.AddWithValue("@rev", NpgsqlDbType.Bigint, revision);
        cmd.Parameters.Add(new NpgsqlParameter("@verified", NpgsqlDbType.Bigint)
        { Value = verified.HasValue ? verified.Value : DBNull.Value });
        cmd.Parameters.Add(new NpgsqlParameter("@pending", NpgsqlDbType.Uuid)
        { Value = pending.HasValue ? pending.Value : DBNull.Value });
        // connectors_pending_secret_mutation_paired: the marker and its timestamp move together.
        cmd.Parameters.Add(new NpgsqlParameter("@pendingAt", NpgsqlDbType.TimestampTz)
        { Value = pending.HasValue ? DateTimeOffset.UtcNow : DBNull.Value });
        await cmd.ExecuteNonQueryAsync();
    }

    /// <summary>GENERIC_ACTIVE: verified latch set, equal to the current revision, schema current.</summary>
    private Task SeedGenericActiveAsync(bool snapshot = true, bool otherKey = true)
        => SeedAsync(1, 1, null, 1, snapshot, otherKey);

    private async Task<T> ScalarAsync<T>(string sql)
    {
        await using var conn = Connect();
        await conn.OpenAsync();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        cmd.Parameters.AddWithValue("@id", NpgsqlDbType.Uuid, _connector);
        return (T)(await cmd.ExecuteScalarAsync())!;
    }

    private Task<bool> HasSnapshotAsync() =>
        ScalarAsync<bool>("SELECT ues_mapping ? '_odoo_config' FROM connectors WHERE id = @id");

    private Task<long> AuditCountAsync() =>
        ScalarAsync<long>("SELECT count(*) FROM audit_log WHERE resource_id = @id::text");

    // ── the eligible case ─────────────────────────────────────────────────────

    [RequiresRlsAdminConnectionFact]
    public async Task GenericActive_with_snapshot_removes_it()
    {
        await SeedGenericActiveAsync();

        var result = await Cleaner().CleanAsync(_org, _connector, null, "test");

        result.Outcome.Should().Be(LegacySnapshotCleanupOutcome.Removed);
        result.Ownership.Should().Be(ConnectorOwnershipState.GenericActive);
        (await HasSnapshotAsync()).Should().BeFalse();
    }

    [RequiresRlsAdminConnectionFact]
    public async Task Removal_preserves_every_other_mapping_key()
    {
        // DETECTOR F. `ues_mapping = '{}'` or a jsonb_set rewrite would pass the snapshot check
        // and silently destroy the runtime hint beside it.
        await SeedGenericActiveAsync();

        var result = await Cleaner().CleanAsync(_org, _connector, null, "test");

        result.Outcome.Should().Be(LegacySnapshotCleanupOutcome.Removed);
        result.RemainingMappingKeys.Should().Equal(OtherKey);
        (await ScalarAsync<bool>($"SELECT ues_mapping ? '{OtherKey}' FROM connectors WHERE id = @id"))
            .Should().BeTrue();
    }

    [RequiresRlsAdminConnectionFact]
    public async Task Removal_changes_no_other_column()
    {
        // DETECTOR H. Revisions, the verification latch and credential_ref are untouched: this is a
        // metadata deletion, not a reconfiguration.
        await SeedGenericActiveAsync();
        var credBefore = await ScalarAsync<string>("SELECT credential_ref FROM connectors WHERE id = @id");

        await Cleaner().CleanAsync(_org, _connector, null, "test");

        (await ScalarAsync<long>("SELECT configuration_revision FROM connectors WHERE id = @id"))
            .Should().Be(1);
        (await ScalarAsync<long>("SELECT verified_configuration_revision FROM connectors WHERE id = @id"))
            .Should().Be(1);
        (await ScalarAsync<int>("SELECT configuration_schema_version FROM connectors WHERE id = @id"))
            .Should().Be(1);
        (await ScalarAsync<string>("SELECT credential_ref FROM connectors WHERE id = @id"))
            .Should().Be(credBefore);
        (await ScalarAsync<long>(
            "SELECT count(*) FROM connectors WHERE id = @id AND pending_secret_mutation_id IS NULL"))
            .Should().Be(1);
    }

    [RequiresRlsAdminConnectionFact]
    public async Task Ownership_is_unchanged_by_removal()
    {
        // The latch dominates snapshot presence, so deleting the snapshot must not move the row to
        // a different state. If it did, the crash window between removal and reclassification
        // would be real.
        await SeedGenericActiveAsync();
        await Cleaner().CleanAsync(_org, _connector, null, "test");

        var after = await Cleaner().PreflightAsync(_org, _connector);
        after.Ownership.Should().Be(ConnectorOwnershipState.GenericActive);
    }

    // ── idempotency ───────────────────────────────────────────────────────────

    [RequiresRlsAdminConnectionFact]
    public async Task GenericActive_without_snapshot_reports_already_clean_and_writes_nothing()
    {
        await SeedGenericActiveAsync(snapshot: false);

        var result = await Cleaner().CleanAsync(_org, _connector, null, "test");

        result.Outcome.Should().Be(LegacySnapshotCleanupOutcome.AlreadyClean);
        (await AuditCountAsync()).Should().Be(0, "a no-op must not create mutation history");
    }

    [RequiresRlsAdminConnectionFact]
    public async Task Running_twice_removes_once_and_audits_once()
    {
        await SeedGenericActiveAsync();

        var first  = await Cleaner().CleanAsync(_org, _connector, null, "test");
        var second = await Cleaner().CleanAsync(_org, _connector, null, "test");

        first.Outcome.Should().Be(LegacySnapshotCleanupOutcome.Removed);
        second.Outcome.Should().Be(LegacySnapshotCleanupOutcome.AlreadyClean);
        (await AuditCountAsync()).Should().Be(1);
        (await ScalarAsync<bool>($"SELECT ues_mapping ? '{OtherKey}' FROM connectors WHERE id = @id"))
            .Should().BeTrue();
    }

    // ── every ineligible state is refused ─────────────────────────────────────

    [RequiresRlsAdminConnectionTheory]
    [InlineData("LegacyManaged",            0L, null, null, true)]
    [InlineData("LegacyAdoptionCandidate",  1L, null, 1,    true)]
    [InlineData("GenericInitialUnverified", 1L, null, 1,    false)]
    [InlineData("UnconfiguredGeneric",      0L, null, null, false)]
    public async Task Ineligible_states_are_refused(
        string label, long revision, long? verified, int? schemaVersion, bool snapshot)
    {
        // DETECTOR D. LEGACY_MANAGED and LEGACY_ADOPTION_CANDIDATE still EXECUTE from the snapshot;
        // removing it would take those connectors offline with no way back.
        await SeedAsync(revision, verified, null, schemaVersion, snapshot);

        var result = await Cleaner().CleanAsync(_org, _connector, null, "test");

        result.Outcome.Should().Be(LegacySnapshotCleanupOutcome.Refused, because: label);
        if (snapshot) (await HasSnapshotAsync()).Should().BeTrue(because: label);
        (await AuditCountAsync()).Should().Be(0, because: label);
    }

    [RequiresRlsAdminConnectionFact]
    public async Task GenericUnverifiedUpdate_is_refused()
    {
        // Latch set, but the configuration moved on since it was verified.
        await SeedAsync(revision: 2, verified: 1, pending: null, schemaVersion: 1, snapshot: true);

        var result = await Cleaner().CleanAsync(_org, _connector, null, "test");

        result.Outcome.Should().Be(LegacySnapshotCleanupOutcome.Refused);
        result.Ownership.Should().Be(ConnectorOwnershipState.GenericUnverifiedUpdate);
        (await HasSnapshotAsync()).Should().BeTrue();
    }

    [RequiresRlsAdminConnectionFact]
    public async Task RecoveryRequired_is_refused()
    {
        // DETECTOR E. Mid-mutation the credential is legitimately ambiguous. Nothing about this
        // connector may be acted on, including its metadata.
        // connectors_pending_secret_mutation_not_verified forbids a marker on a fully-verified
        // row, so a post-activation mutation is revision 2 with the latch still at 1. Ownership is
        // RecoveryRequired regardless: the marker has the highest precedence.
        await SeedAsync(revision: 2, verified: 1, pending: Guid.NewGuid(), schemaVersion: 1, snapshot: true);

        var result = await Cleaner().CleanAsync(_org, _connector, null, "test");

        result.Outcome.Should().Be(LegacySnapshotCleanupOutcome.Refused);
        result.Ownership.Should().Be(ConnectorOwnershipState.RecoveryRequired);
        result.PendingSecretMutation.Should().BeTrue();
        (await HasSnapshotAsync()).Should().BeTrue();
    }

    [RequiresRlsAdminConnectionFact]
    public async Task Verified_revision_mismatch_is_refused()
    {
        await SeedAsync(revision: 3, verified: 2, pending: null, schemaVersion: 1, snapshot: true);

        (await Cleaner().CleanAsync(_org, _connector, null, "test")).Outcome
            .Should().Be(LegacySnapshotCleanupOutcome.Refused);
        (await HasSnapshotAsync()).Should().BeTrue();
    }

    [RequiresRlsAdminConnectionFact]
    public async Task Unsupported_schema_version_is_refused()
    {
        // A document written for another contract was verified under THAT contract. Acting on it
        // now would reinterpret it silently.
        await SeedAsync(revision: 1, verified: 1, pending: null, schemaVersion: 99, snapshot: true);

        (await Cleaner().CleanAsync(_org, _connector, null, "test")).Outcome
            .Should().Be(LegacySnapshotCleanupOutcome.Refused);
        (await HasSnapshotAsync()).Should().BeTrue();
    }

    [RequiresRlsAdminConnectionFact]
    public async Task An_unknown_connector_is_not_found_and_nothing_is_written()
    {
        await SeedGenericActiveAsync();

        var result = await Cleaner().CleanAsync(_org, Guid.NewGuid(), null, "test");

        result.Outcome.Should().Be(LegacySnapshotCleanupOutcome.NotFound);
        (await HasSnapshotAsync()).Should().BeTrue();
    }

    [RequiresRlsAdminConnectionFact]
    public async Task A_connector_in_another_organization_is_not_found()
    {
        // The organization is part of the address, not a hint. Naming the right connector id under
        // the wrong tenant must not reach the row.
        await SeedGenericActiveAsync();

        var result = await Cleaner().CleanAsync(Guid.NewGuid(), _connector, null, "test");

        result.Outcome.Should().Be(LegacySnapshotCleanupOutcome.NotFound);
        (await HasSnapshotAsync()).Should().BeTrue();
    }

    // ── preflight writes nothing ──────────────────────────────────────────────

    [RequiresRlsAdminConnectionFact]
    public async Task Preflight_reports_eligibility_without_mutating()
    {
        await SeedGenericActiveAsync();

        var pre = await Cleaner().PreflightAsync(_org, _connector);

        pre.Outcome.Should().Be(LegacySnapshotCleanupOutcome.Removed, "preflight reports the verdict");
        pre.HadSnapshot.Should().BeTrue();
        (await HasSnapshotAsync()).Should().BeTrue("preflight is read-only");
        (await AuditCountAsync()).Should().Be(0);
    }

    [RequiresRlsAdminConnectionFact]
    public async Task Preflight_refuses_a_legacy_connector_without_mutating()
    {
        await SeedAsync(revision: 0, verified: null, pending: null, schemaVersion: null, snapshot: true);

        var pre = await Cleaner().PreflightAsync(_org, _connector);

        pre.Outcome.Should().Be(LegacySnapshotCleanupOutcome.Refused);
        pre.Ownership.Should().Be(ConnectorOwnershipState.LegacyManaged);
        (await HasSnapshotAsync()).Should().BeTrue();
    }

    // ── audit ─────────────────────────────────────────────────────────────────

    [RequiresRlsAdminConnectionFact]
    public async Task A_successful_removal_writes_one_safe_audit_row()
    {
        await SeedGenericActiveAsync();

        await Cleaner().CleanAsync(_org, _connector, null, "req-1");

        await using var conn = Connect();
        await conn.OpenAsync();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = @"
            SELECT action, resource_type, changes::text
              FROM audit_log WHERE resource_id = @id::text";
        cmd.Parameters.AddWithValue("@id", NpgsqlDbType.Uuid, _connector);
        await using var reader = await cmd.ExecuteReaderAsync();

        (await reader.ReadAsync()).Should().BeTrue();
        reader.GetString(0).Should().Be("connector.legacy_snapshot.removed");
        reader.GetString(1).Should().Be("connector");

        var changes = reader.GetString(2);
        changes.Should().Contain("_odoo_config").And.Contain("configuration_revision");
        // Never the snapshot's CONTENTS, and never anything credential-shaped.
        changes.Should().NotContain("example.invalid");
        changes.Should().NotContain("vault://");
        changes.Should().NotContain("credential_ref");
        changes.ToLowerInvariant().Should().NotContain("password").And.NotContain("api_key");
    }

    [RequiresRlsAdminConnectionFact]
    public async Task Audit_failure_prevents_the_cleanup()
    {
        // The audit insert and the removal share one transaction, so a failing audit must roll the
        // deletion back rather than leave an unrecorded irreversible change. Removing INSERT on
        // audit_log for this session is the closest honest simulation of an audit failure.
        await SeedGenericActiveAsync();

        await using var conn = Connect();
        await conn.OpenAsync();
        await using (var deny = conn.CreateCommand())
        {
            deny.CommandText = "CREATE RULE no_audit AS ON INSERT TO audit_log DO INSTEAD NOTHING";
            await deny.ExecuteNonQueryAsync();
        }

        try
        {
            // The rule swallows the insert WITHOUT raising, so the cleaner cannot rely on an
            // exception: it checks the affected row count and aborts. Discovered by this test -
            // the first version committed the deletion with no audit row at all.
            var act = async () => await Cleaner().CleanAsync(_org, _connector, null, "test");
            await act.Should().ThrowAsync<InvalidOperationException>()
                .WithMessage("*audit row was not written*");

            (await HasSnapshotAsync()).Should().BeTrue(
                "the removal must roll back when its record cannot be written");
            (await AuditCountAsync()).Should().Be(0);
        }
        finally
        {
            await using var drop = conn.CreateCommand();
            drop.CommandText = "DROP RULE IF EXISTS no_audit ON audit_log";
            await drop.ExecuteNonQueryAsync();
        }
    }
}
