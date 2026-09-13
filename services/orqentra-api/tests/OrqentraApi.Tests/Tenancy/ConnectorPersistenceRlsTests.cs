using FluentAssertions;
using Npgsql;
using NpgsqlTypes;
using OrqentraApi.Connectors.Framework;
using OrqentraApi.Connectors.Framework.Persistence;
using static OrqentraApi.Tests.Tenancy.GenericPersistenceRlsFixture;

namespace OrqentraApi.Tests.Tenancy;

/// <summary>
/// V038 ISOLATION AND CONSTRAINT BEHAVIOUR, as the real restricted role.
///
/// Three separate mechanisms have to hold, and they defend different things:
///
///   RLS                  separates TENANTS. It cannot separate two connectors inside one tenant.
///   Repository predicate separates CONNECTOR INSTANCES. Nothing in the database does this.
///   Composite FK         stops a row from POINTING at another tenant's connector or run — which RLS
///                        cannot do at all, because referential-integrity checks bypass it.
///
/// The third is the one a reader is most likely to assume the first already covers, so it gets the
/// adversarial cases.
/// </summary>
[Collection(RealPostgresCollection.Name)]
public sealed class ConnectorPersistenceRlsTests
{
    // ── Fail-closed with no tenant context ────────────────────────────────────

    [RequiresBothRlsConnectionsFact]
    public async Task WithNoTenantContext_EveryNewTableReadsZeroRows()
    {
        await ResetAsync();
        await SeedOneOfEverythingAsync();

        await using var conn = await OpenApiAsync();   // deliberately NO context

        foreach (var table in new[]
                 {
                     "connector_sync_runs", "connector_sync_checkpoints",
                     "connector_dispatch_claims", "connector_discovery_snapshots",
                 })
        {
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = $"SELECT count(*) FROM {table}";
            ((long)(await cmd.ExecuteScalarAsync())!).Should().Be(0,
                "{0} must fail closed: an unset context is NULL, and NULL never equals a tenant", table);
        }
    }

    [RequiresBothRlsConnectionsFact]
    public async Task WithNoTenantContext_AnInsertIsRefused()
    {
        await ResetAsync();
        var runId = await BeginRunAsync(OrgA, ConnectorA1);

        await using var conn = await OpenApiAsync();   // no context

        await using var cmd = conn.CreateCommand();
        cmd.CommandText = @"
            INSERT INTO connector_sync_checkpoints
                (organization_id, connector_id, stream_key, watermark_at, version, last_sync_run_id)
            VALUES (@org, @connector, 'no-context', now(), 1, @run)";
        cmd.Parameters.AddWithValue("org", Guid.Parse(OrgA));
        cmd.Parameters.AddWithValue("connector", ConnectorA1);
        cmd.Parameters.AddWithValue("run", runId);

        var inserting = async () => await cmd.ExecuteNonQueryAsync();
        await inserting.Should().ThrowAsync<PostgresException>(
            "WITH CHECK must refuse a write that names a tenant the session is not in");
    }

    [RequiresBothRlsConnectionsFact]
    public async Task WithNoTenantContext_AnUpdateAffectsZeroRows()
    {
        await ResetAsync();
        await SeedOneOfEverythingAsync();

        await using var conn = await OpenApiAsync();   // no context
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "UPDATE connector_sync_runs SET error_message = 'tampered'";

        (await cmd.ExecuteNonQueryAsync()).Should().Be(0,
            "invisible rows cannot be updated, so the statement matches nothing");
    }

    // ── Tenant isolation ──────────────────────────────────────────────────────

    [RequiresBothRlsConnectionsFact]
    public async Task OrgA_SeesOnlyItsOwnRunsAndCannotWriteIntoOrgB()
    {
        await ResetAsync();
        await BeginRunAsync(OrgA, ConnectorA1);
        await BeginRunAsync(OrgB, ConnectorB1);

        await using var conn = await OpenApiAsync(OrgA);

        await using (var mine = conn.CreateCommand())
        {
            mine.CommandText = "SELECT count(*) FROM connector_sync_runs";
            ((long)(await mine.ExecuteScalarAsync())!).Should().Be(1, "Org A owns exactly one run");
        }

        await using (var theirs = conn.CreateCommand())
        {
            theirs.CommandText = "SELECT count(*) FROM connector_sync_runs WHERE organization_id = @org";
            theirs.Parameters.AddWithValue("org", Guid.Parse(OrgB));
            ((long)(await theirs.ExecuteScalarAsync())!).Should().Be(0,
                "Org B's run must be invisible even when named explicitly");
        }

        // WITH CHECK isolation: Org A cannot write a row into Org B's tenancy.
        await using var write = conn.CreateCommand();
        write.CommandText = @"
            INSERT INTO connector_sync_runs (organization_id, connector_id, trigger, configuration_revision)
            VALUES (@org, @connector, 'manual', 0)";
        write.Parameters.AddWithValue("org", Guid.Parse(OrgB));
        write.Parameters.AddWithValue("connector", ConnectorB1);

        var writing = async () => await write.ExecuteNonQueryAsync();
        await writing.Should().ThrowAsync<PostgresException>();
    }

    [RequiresBothRlsConnectionsFact]
    public async Task AcrossTenants_TheRepositoryReturnsNothingForAnotherOrganizationsConnector()
    {
        await ResetAsync();
        var runId = await BeginRunAsync(OrgB, ConnectorB1);
        runId.Should().NotBe(Guid.Empty);

        // Org A's context asking for Org B's connector: RLS hides the rows, and the repository's own
        // predicates never widen that.
        var page = await NewSyncState().GetHistoryPageAsync(OrgA, ConnectorB1, limit: 10);

        page.Items.Should().BeEmpty();
        page.HasMore.Should().BeFalse();
    }

    /// <summary>
    /// THE CASE RLS CANNOT COVER. Both connectors belong to Org A, so every row is visible under the
    /// same policy; only the repository's explicit connector_id predicate keeps them apart.
    /// </summary>
    [RequiresBothRlsConnectionsFact]
    public async Task WithinOneTenant_TwoConnectorsDoNotSeeEachOthersState()
    {
        await ResetAsync();
        var repository = NewSyncState();

        await repository.BeginRunAsync(OrgA, ConnectorA1, ConnectorSyncTrigger.Manual, SeededRevision);
        await repository.BeginRunAsync(OrgA, ConnectorA2, ConnectorSyncTrigger.Scheduled, SeededRevision);

        var first = await repository.GetHistoryPageAsync(OrgA, ConnectorA1, limit: 10);
        var second = await repository.GetHistoryPageAsync(OrgA, ConnectorA2, limit: 10);

        first.Items.Should().ContainSingle().Which.Trigger.Should().Be(ConnectorSyncTrigger.Manual);
        second.Items.Should().ContainSingle().Which.Trigger.Should().Be(ConnectorSyncTrigger.Scheduled);
        first.Items[0].ConnectorId.Should().Be(ConnectorA1);
        second.Items[0].ConnectorId.Should().Be(ConnectorA2);
    }

    [RequiresBothRlsConnectionsFact]
    public async Task WithinOneTenant_ACheckpointBelongsToExactlyOneConnector()
    {
        await ResetAsync();
        var repository = NewSyncState();
        var runA1 = await BeginRunAsync(OrgA, ConnectorA1);

        var advanced = await repository.TryAdvanceCheckpointAsync(
            OrgA, ConnectorA1, "sales", expectedVersion: 0,
            watermarkAt: DateTimeOffset.UtcNow, tieBreakerKey: null, syncRunId: runA1);
        advanced.Should().BeTrue();

        (await repository.GetCheckpointAsync(OrgA, ConnectorA1, "sales")).Should().NotBeNull();
        (await repository.GetCheckpointAsync(OrgA, ConnectorA2, "sales")).Should().BeNull(
            "the sibling connector has its own stream namespace, and RLS cannot tell them apart");
    }

    // ── Foreign keys: the part RLS cannot do ──────────────────────────────────

    [RequiresBothRlsConnectionsFact]
    public async Task UnderOrgAContext_ARunCannotNameOrgBsConnector()
    {
        await ResetAsync();

        await using var conn = await OpenApiAsync(OrgA);
        await using var cmd = conn.CreateCommand();
        // The row's OWN organization_id is genuinely Org A, so WITH CHECK is satisfied. Only the
        // composite foreign key can refuse this, because the FK check itself bypasses RLS.
        cmd.CommandText = @"
            INSERT INTO connector_sync_runs (organization_id, connector_id, trigger, configuration_revision)
            VALUES (@org, @connector, 'manual', 0)";
        cmd.Parameters.AddWithValue("org", Guid.Parse(OrgA));
        cmd.Parameters.AddWithValue("connector", ConnectorB1);

        var inserting = async () => await cmd.ExecuteNonQueryAsync();
        (await inserting.Should().ThrowAsync<PostgresException>(
            "(OrgA, connectorOwnedByB) is not a pair that exists in connectors"))
            .Which.SqlState.Should().Be(PostgresErrorCodes.ForeignKeyViolation);
    }

    [RequiresBothRlsConnectionsFact]
    public async Task UnderOrgAContext_ADiscoverySnapshotCannotNameOrgBsConnector()
    {
        await ResetAsync();

        await using var conn = await OpenApiAsync(OrgA);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = @"
            INSERT INTO connector_discovery_snapshots
                (organization_id, connector_id, configuration_revision, entities)
            VALUES (@org, @connector, 0, '[]'::jsonb)";
        cmd.Parameters.AddWithValue("org", Guid.Parse(OrgA));
        cmd.Parameters.AddWithValue("connector", ConnectorB1);

        var inserting = async () => await cmd.ExecuteNonQueryAsync();
        (await inserting.Should().ThrowAsync<PostgresException>())
            .Which.SqlState.Should().Be(PostgresErrorCodes.ForeignKeyViolation);
    }

    [RequiresBothRlsConnectionsFact]
    public async Task AClaimCannotNameARunFromAnotherTenant()
    {
        await ResetAsync();
        var orgBRun = await BeginRunAsync(OrgB, ConnectorB1);

        await using var conn = await OpenApiAsync(OrgA);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = @"
            INSERT INTO connector_dispatch_claims
                (organization_id, connector_id, idempotency_key, sync_run_id, status, claim_token)
            VALUES (@org, @connector, @key, @run, 'claimed', gen_random_uuid())";
        cmd.Parameters.AddWithValue("org", Guid.Parse(OrgA));
        cmd.Parameters.AddWithValue("connector", ConnectorA1);
        cmd.Parameters.AddWithValue("key", Key("cross-tenant-run"));
        cmd.Parameters.AddWithValue("run", orgBRun);

        var inserting = async () => await cmd.ExecuteNonQueryAsync();
        (await inserting.Should().ThrowAsync<PostgresException>(
            "the composite run key carries the tenant, so another tenant's run id cannot be referenced"))
            .Which.SqlState.Should().Be(PostgresErrorCodes.ForeignKeyViolation);
    }

    /// <summary>
    /// The same-tenant variant, which is the sharper test: both rows belong to Org A, so RLS is
    /// satisfied in every direction and only the connector column of the composite key refuses it.
    /// </summary>
    [RequiresBothRlsConnectionsFact]
    public async Task AClaimCannotNameARunBelongingToASiblingConnector()
    {
        await ResetAsync();
        var siblingRun = await BeginRunAsync(OrgA, ConnectorA2);

        await using var conn = await OpenApiAsync(OrgA);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = @"
            INSERT INTO connector_dispatch_claims
                (organization_id, connector_id, idempotency_key, sync_run_id, status, claim_token)
            VALUES (@org, @connector, @key, @run, 'claimed', gen_random_uuid())";
        cmd.Parameters.AddWithValue("org", Guid.Parse(OrgA));
        cmd.Parameters.AddWithValue("connector", ConnectorA1);   // connector A1 ...
        cmd.Parameters.AddWithValue("key", Key("cross-connector-run"));
        cmd.Parameters.AddWithValue("run", siblingRun);           // ... but connector A2's run

        var inserting = async () => await cmd.ExecuteNonQueryAsync();
        (await inserting.Should().ThrowAsync<PostgresException>())
            .Which.SqlState.Should().Be(PostgresErrorCodes.ForeignKeyViolation);
    }

    [RequiresBothRlsConnectionsFact]
    public async Task ACheckpointCannotNameARunBelongingToASiblingConnector()
    {
        await ResetAsync();
        var siblingRun = await BeginRunAsync(OrgA, ConnectorA2);

        await using var conn = await OpenApiAsync(OrgA);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = @"
            INSERT INTO connector_sync_checkpoints
                (organization_id, connector_id, stream_key, watermark_at, version, last_sync_run_id)
            VALUES (@org, @connector, 'sales', now(), 1, @run)";
        cmd.Parameters.AddWithValue("org", Guid.Parse(OrgA));
        cmd.Parameters.AddWithValue("connector", ConnectorA1);
        cmd.Parameters.AddWithValue("run", siblingRun);

        var inserting = async () => await cmd.ExecuteNonQueryAsync();
        (await inserting.Should().ThrowAsync<PostgresException>())
            .Which.SqlState.Should().Be(PostgresErrorCodes.ForeignKeyViolation);
    }

    // ── Pooled connections ────────────────────────────────────────────────────

    [RequiresBothRlsConnectionsFact]
    public async Task AfterAFailedStatement_ThePooledConnectionCarriesNoTenantContext()
    {
        await ResetAsync();
        await SeedOneOfEverythingAsync();

        // Poison a connection mid-transaction-ish, return it to the pool, then take one back out.
        await using (var poisoned = await OpenApiAsync(OrgA))
        {
            await using var boom = poisoned.CreateCommand();
            boom.CommandText = "SELECT 1 FROM connector_sync_runs WHERE organization_id = 'not-a-uuid'";
            var exploding = async () => await boom.ExecuteScalarAsync();
            await exploding.Should().ThrowAsync<PostgresException>("the fixture must actually fail");
        }

        await using var reused = new NpgsqlConnection(RlsHarnessEnvironment.ApiConnectionString);
        await reused.OpenAsync();

        await using var check = reused.CreateCommand();
        check.CommandText = "SELECT current_setting('app.current_organization_id', TRUE)";
        var leaked = await check.ExecuteScalarAsync();

        (leaked as string).Should().BeNullOrEmpty(
            "a pooled connection must not hand the next request the previous tenant's context");

        await using var count = reused.CreateCommand();
        count.CommandText = "SELECT count(*) FROM connector_sync_runs";
        ((long)(await count.ExecuteScalarAsync())!).Should().Be(0,
            "and with no context it must read nothing at all");
    }

    // ── CHECK constraints, proven by trying to violate them ───────────────────

    [RequiresBothRlsConnectionsFact]
    public async Task ARunCannotFinishBeforeItStarted()
    {
        await ResetAsync();

        await using var conn = await OpenApiAsync(OrgA);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = @"
            INSERT INTO connector_sync_runs
                (organization_id, connector_id, trigger, status, started_at, finished_at,
                 configuration_revision)
            VALUES (@org, @connector, 'manual', 'success', now(), now() - interval '1 hour', 0)";
        cmd.Parameters.AddWithValue("org", Guid.Parse(OrgA));
        cmd.Parameters.AddWithValue("connector", ConnectorA1);

        await AssertCheckViolationAsync(cmd, "connector_sync_runs_finished_after_started");
    }

    [RequiresBothRlsConnectionsFact]
    public async Task ARunningRunCannotCarryAFinishTime_AndATerminalRunCannotLackOne()
    {
        await ResetAsync();

        await using var conn = await OpenApiAsync(OrgA);

        await using (var runningWithFinish = conn.CreateCommand())
        {
            runningWithFinish.CommandText = @"
                INSERT INTO connector_sync_runs
                    (organization_id, connector_id, trigger, status, finished_at, configuration_revision)
                VALUES (@org, @connector, 'manual', 'running', now(), 0)";
            runningWithFinish.Parameters.AddWithValue("org", Guid.Parse(OrgA));
            runningWithFinish.Parameters.AddWithValue("connector", ConnectorA1);
            await AssertCheckViolationAsync(runningWithFinish, "connector_sync_runs_finished_matches_status");
        }

        await using var terminalWithout = conn.CreateCommand();
        terminalWithout.CommandText = @"
            INSERT INTO connector_sync_runs
                (organization_id, connector_id, trigger, status, configuration_revision)
            VALUES (@org, @connector, 'manual', 'success', 0)";
        terminalWithout.Parameters.AddWithValue("org", Guid.Parse(OrgA));
        terminalWithout.Parameters.AddWithValue("connector", ConnectorA1);
        await AssertCheckViolationAsync(terminalWithout, "connector_sync_runs_finished_matches_status");
    }

    [RequiresBothRlsConnectionsFact]
    public async Task AClaimCannotBeDispatchedOrFailedBeforeItWasClaimed()
    {
        await ResetAsync();
        var runId = await BeginRunAsync(OrgA, ConnectorA1);

        await using var conn = await OpenApiAsync(OrgA);

        await using (var earlyDispatch = conn.CreateCommand())
        {
            earlyDispatch.CommandText = @"
                INSERT INTO connector_dispatch_claims
                    (organization_id, connector_id, idempotency_key, sync_run_id, status,
                     claim_token, claimed_at, dispatched_at)
                VALUES (@org, @connector, @key, @run, 'dispatched', gen_random_uuid(),
                        now(), now() - interval '1 hour')";
            BindClaim(earlyDispatch, runId, Key("early-dispatch"));
            await AssertCheckViolationAsync(
                earlyDispatch, "connector_dispatch_claims_dispatched_after_claimed");
        }

        await using var earlyFailure = conn.CreateCommand();
        earlyFailure.CommandText = @"
            INSERT INTO connector_dispatch_claims
                (organization_id, connector_id, idempotency_key, sync_run_id, status, failure_class,
                 claim_token, claimed_at, failed_at)
            VALUES (@org, @connector, @key, @run, 'failed', 'transient', gen_random_uuid(),
                    now(), now() - interval '1 hour')";
        BindClaim(earlyFailure, runId, Key("early-failure"));
        await AssertCheckViolationAsync(earlyFailure, "connector_dispatch_claims_failed_after_claimed");
    }

    [RequiresBothRlsConnectionsFact]
    public async Task APermanentlyFailedClaimCannotAlsoClaimItWasDispatched()
    {
        await ResetAsync();
        var runId = await BeginRunAsync(OrgA, ConnectorA1);

        await using var conn = await OpenApiAsync(OrgA);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = @"
            INSERT INTO connector_dispatch_claims
                (organization_id, connector_id, idempotency_key, sync_run_id, status, failure_class,
                 claim_token, claimed_at, dispatched_at, failed_at)
            VALUES (@org, @connector, @key, @run, 'failed', 'permanent', gen_random_uuid(),
                    now(), now(), now())";
        BindClaim(cmd, runId, Key("failed-and-dispatched"));

        // dispatched_at is the evidence an event reached the ingest boundary. A permanently rejected
        // record never did, so both together would make "was this delivered?" unanswerable.
        await AssertCheckViolationAsync(cmd, "connector_dispatch_claims_dispatched_at_matches_status");
    }

    [RequiresBothRlsConnectionsFact]
    public async Task AClaimKeyMustBeLowercaseSha256Hex()
    {
        await ResetAsync();
        var runId = await BeginRunAsync(OrgA, ConnectorA1);

        await using var conn = await OpenApiAsync(OrgA);

        foreach (var bad in new[]
                 {
                     "not-a-hash",
                     "ABCDEF0123456789ABCDEF0123456789ABCDEF0123456789ABCDEF0123456789", // uppercase
                     "abc123",                                                            // too short
                     Key("padded") + "00",                                                // too long
                 })
        {
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = @"
                INSERT INTO connector_dispatch_claims
                    (organization_id, connector_id, idempotency_key, sync_run_id, status, claim_token)
                VALUES (@org, @connector, @key, @run, 'claimed', gen_random_uuid())";
            BindClaim(cmd, runId, bad);
            await AssertCheckViolationAsync(cmd, "connector_dispatch_claims_idempotency_key_shape");
        }
    }

    [RequiresBothRlsConnectionsFact]
    public async Task ADiscoverySnapshotMustHoldAJsonArray()
    {
        await ResetAsync();

        await using var conn = await OpenApiAsync(OrgA);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = @"
            INSERT INTO connector_discovery_snapshots
                (organization_id, connector_id, configuration_revision, entities)
            VALUES (@org, @connector, 0, '{""not"": ""a list""}'::jsonb)";
        cmd.Parameters.AddWithValue("org", Guid.Parse(OrgA));
        cmd.Parameters.AddWithValue("connector", ConnectorA1);

        await AssertCheckViolationAsync(cmd, "connector_discovery_snapshots_entities_is_array");
    }

    /// <summary>
    /// Revision 0 is a REAL epoch — V035 defines it as "generic configuration persistence is not yet
    /// authoritative for this connector" — so a &gt; 0 constraint would have locked every legacy
    /// connector out of this table. Both ends are asserted so the boundary cannot drift either way.
    /// </summary>
    [RequiresBothRlsConnectionsFact]
    public async Task ConfigurationRevisionZero_IsAccepted_AndNegativeIsRefused()
    {
        await ResetAsync();

        var runId = await NewSyncState().BeginRunAsync(
            OrgA, ConnectorA1, ConnectorSyncTrigger.Manual, configurationRevision: 0);
        runId.Should().NotBe(Guid.Empty, "revision 0 is legitimate, not an absence");

        await using var conn = await OpenApiAsync(OrgA);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = @"
            INSERT INTO connector_sync_runs
                (organization_id, connector_id, trigger, configuration_revision)
            VALUES (@org, @connector, 'manual', -1)";
        cmd.Parameters.AddWithValue("org", Guid.Parse(OrgA));
        cmd.Parameters.AddWithValue("connector", ConnectorA1);

        await AssertCheckViolationAsync(cmd, "connector_sync_runs_configuration_revision_non_negative");
    }

    /// <summary>
    /// PROVES NO HIDDEN NARROWING. The generic discovery contract defines no length limit for a source
    /// version, so persistence must not quietly impose one — a 100-character CHECK was proposed and
    /// rejected for exactly this reason. A value longer than that must round-trip intact.
    /// </summary>
    [RequiresBothRlsConnectionsFact]
    public async Task ALongSourceVersion_PersistsAndReadsBackUnchanged()
    {
        await ResetAsync();

        var longVersion = new string('v', 250);
        longVersion.Length.Should().BeGreaterThan(100, "the point is to exceed the rejected bound");

        await NewDiscovery().AppendSuccessAsync(
            OrgA, ConnectorA1, [], longVersion, SeededRevision);

        var latest = await NewDiscovery().GetLatestAsync(OrgA, ConnectorA1);

        latest.Should().NotBeNull();
        latest!.SourceVersion.Should().Be(longVersion,
            "persistence must not be stricter than the framework contract it stores");
    }

    // ── Multi-instance, behaviourally ─────────────────────────────────────────

    /// <summary>
    /// THE MULTI-INSTANCE RULE, PROVEN BY DOING IT rather than by reading the catalog. The fixture's
    /// two Org A connectors share one source_system, and V038 added a unique key to connectors — so
    /// this is the test that would fail if that key had been drawn around source_system by mistake.
    /// </summary>
    [RequiresBothRlsConnectionsFact]
    public async Task OneOrganizationRunsTwoConnectorsOfTheSameSourceSystem_AndBothPersistIndependently()
    {
        await ResetAsync();

        await using (var conn = await OpenApiAsync(OrgA))
        {
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = @"
                SELECT count(*) FROM connectors
                 WHERE organization_id = @org AND source_system = 'dynamics365_business_central'";
            cmd.Parameters.AddWithValue("org", Guid.Parse(OrgA));
            ((long)(await cmd.ExecuteScalarAsync())!).Should().Be(2,
                "one organization owning two instances of the same source system is architecturally valid");
        }

        var repository = NewSyncState();
        var first = await repository.BeginRunAsync(
            OrgA, ConnectorA1, ConnectorSyncTrigger.Manual, SeededRevision);
        var second = await repository.BeginRunAsync(
            OrgA, ConnectorA2, ConnectorSyncTrigger.Manual, SeededRevision);

        first.Should().NotBe(second);
        (await repository.GetHistoryPageAsync(OrgA, ConnectorA1, 10)).Items.Should().ContainSingle();
        (await repository.GetHistoryPageAsync(OrgA, ConnectorA2, 10)).Items.Should().ContainSingle();
    }

    // ── Discovery snapshots ───────────────────────────────────────────────────

    [RequiresBothRlsConnectionsFact]
    public async Task ADiscoverySnapshot_RoundTripsItsEntitiesExactly()
    {
        await ResetAsync();

        var entities = new List<ConnectorDiscoveredEntity>
        {
            new()
            {
                Name = "salesOrders", Available = true, Accessible = true,
                RecommendedForSync = true, Group = "sales", FieldCount = 42,
                Warnings = ["one required field is missing"],
            },
            new()
            {
                Name = "itemLedgerEntries", Available = true, Accessible = false,
                RecommendedForSync = false, FieldCount = 0,
                AccessError = "the permission set does not grant read access",
            },
        };

        var snapshotId = await NewDiscovery().AppendSuccessAsync(
            OrgA, ConnectorA1, entities, "26.0", SeededRevision);

        var latest = await NewDiscovery().GetLatestAsync(OrgA, ConnectorA1);

        latest.Should().NotBeNull();
        latest!.SnapshotId.Should().Be(snapshotId);
        latest.ConnectorId.Should().Be(ConnectorA1);
        latest.ConfigurationRevision.Should().Be(SeededRevision);
        latest.SourceVersion.Should().Be("26.0");
        latest.Entities.Should().BeEquivalentTo(entities,
            "the generic discovered-entity shape is stored verbatim, including warnings and access errors");
    }

    [RequiresBothRlsConnectionsFact]
    public async Task AnIntentionallyEmptyDiscovery_IsExpressible()
    {
        await ResetAsync();

        await NewDiscovery().AppendSuccessAsync(OrgA, ConnectorA1, [], null, SeededRevision);

        var latest = await NewDiscovery().GetLatestAsync(OrgA, ConnectorA1);

        latest.Should().NotBeNull("an empty result is a real outcome; only an ACCIDENTAL one is forbidden");
        latest!.Entities.Should().BeEmpty();
        latest.SourceVersion.Should().BeNull();
    }

    [RequiresBothRlsConnectionsFact]
    public async Task TheLatestSnapshot_IsTheNewestOne_AndOlderOnesSurvive()
    {
        await ResetAsync();
        var repository = NewDiscovery();

        var older = await repository.AppendSuccessAsync(OrgA, ConnectorA1, [], "1.0", SeededRevision);
        var newer = await repository.AppendSuccessAsync(OrgA, ConnectorA1, [], "2.0", SeededRevision);
        older.Should().NotBe(newer);

        (await repository.GetLatestAsync(OrgA, ConnectorA1))!.SourceVersion.Should().Be("2.0",
            "append-only means correcting a snapshot is appending a newer one");

        await using var conn = await OpenApiAsync(OrgA);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT count(*) FROM connector_discovery_snapshots WHERE connector_id = @c";
        cmd.Parameters.AddWithValue("c", ConnectorA1);
        ((long)(await cmd.ExecuteScalarAsync())!).Should().Be(2, "and the older one is not replaced");
    }

    [RequiresBothRlsConnectionsFact]
    public async Task ASnapshotIsNeverVisibleToAnotherTenantOrSiblingConnector()
    {
        await ResetAsync();
        await NewDiscovery().AppendSuccessAsync(OrgA, ConnectorA1, [], "1.0", SeededRevision);

        (await NewDiscovery().GetLatestAsync(OrgB, ConnectorA1)).Should().BeNull(
            "another tenant sees nothing, even naming the right connector");
        (await NewDiscovery().GetLatestAsync(OrgA, ConnectorA2)).Should().BeNull(
            "and the sibling connector has its own history, which RLS cannot separate");
    }

    // ── Helpers ───────────────────────────────────────────────────────────────

    private static void BindClaim(NpgsqlCommand cmd, Guid runId, string key)
    {
        cmd.Parameters.AddWithValue("org", Guid.Parse(OrgA));
        cmd.Parameters.AddWithValue("connector", ConnectorA1);
        cmd.Parameters.AddWithValue("key", key);
        cmd.Parameters.AddWithValue("run", runId);
    }

    private static async Task AssertCheckViolationAsync(NpgsqlCommand cmd, string constraintName)
    {
        var act = async () => await cmd.ExecuteNonQueryAsync();
        var thrown = await act.Should().ThrowAsync<PostgresException>();

        thrown.Which.SqlState.Should().Be(PostgresErrorCodes.CheckViolation);
        thrown.Which.ConstraintName.Should().Be(constraintName,
            "the failure must come from the named invariant, not from some other constraint that " +
            "happened to fire first");
    }

    private static async Task SeedOneOfEverythingAsync()
    {
        var repository = NewSyncState();
        var runId = await repository.BeginRunAsync(
            OrgA, ConnectorA1, ConnectorSyncTrigger.Manual, SeededRevision);

        await repository.TryAdvanceCheckpointAsync(
            OrgA, ConnectorA1, "sales", 0, DateTimeOffset.UtcNow, "tie", runId);

        await repository.AcquireClaimAsync(
            OrgA, ConnectorA1, runId, Key("seed"), Guid.NewGuid(), TimeSpan.FromMinutes(10));

        await NewDiscovery().AppendSuccessAsync(OrgA, ConnectorA1, [], "1.0", SeededRevision);
    }
}
