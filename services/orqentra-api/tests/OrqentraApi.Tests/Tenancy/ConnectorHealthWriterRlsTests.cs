using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using NpgsqlTypes;
using OrqentraApi.Connectors;
using OrqentraApi.Connectors.Framework;
using OrqentraApi.Connectors.Odoo;
using OrqentraApi.Secrets;

namespace OrqentraApi.Tests.Tenancy;

/// <summary>
/// THE MANDATORY REAL-POSTGRESQL GATE FOR CONNECTOR HEALTH PERSISTENCE.
///
/// Every defect this slice corrects is a property of SQL, so none of it can be proven in memory:
///
///   S-1  A runtime hint patched with jsonb_set was ERASED by the whole-row health write that
///        followed it in the same operation. An in-memory double mutates one shared object, so the
///        hint survives there no matter how wrong the mechanism is — the test would pass vacuously
///        and prove nothing. Only a real row can show a column rewritten from stale state.
///   S-2  The threshold is a CASE expression inside an UPDATE. Asserting it in C# asserts the C#.
///   S-3  A lost update needs two writers and real row versions.
///   Atomicity  Needs a real row lock. A C# read-add-write passes every single-threaded test.
///
/// Run as the ACTUAL restricted orqentra_api role — non-superuser, non-BYPASSRLS — against the
/// disposable orqentra_rls_test database, so the privileges are production's privileges. The role
/// posture is asserted from the DATABASE'S OWN ANSWER, not assumed, because a BYPASSRLS role would
/// satisfy every isolation claim below while proving none of them.
///
/// NO MIGRATION, NO GRANT, NO POLICY CHANGE. The pre-existing table-level SELECT/INSERT/UPDATE on
/// connectors is sufficient: these are column-scoped UPDATEs on a table the role could already
/// update, and PostgreSQL requires no column privileges for that. V037 remains head.
///
/// THE TWO EXTERNAL SEAMS ARE THE SUITE'S EXISTING ONES — <see cref="LiveRlsFakeSecretStore"/> and
/// <see cref="LiveRlsFakeClientFactory"/>, reused rather than reimplemented, so this file cannot
/// drift from what the discovery gate already proves about those boundaries.
/// </summary>
[Collection(RealPostgresCollection.Name)]
public sealed class ConnectorHealthWriterRlsTests
{
    // Stable UUIDs that collide with nothing in any environment, including the other RLS suites.
    private const string OrgA = "ea11ea11-0000-4000-8000-0000000000a1";
    private const string OrgB = "eb22eb22-0000-4000-8000-0000000000b2";
    private static readonly Guid ConnectorA = new("ec11ec11-0000-4000-8000-0000000000a1");
    private static readonly Guid SiblingA   = new("ec33ec33-0000-4000-8000-0000000000a3");
    private static readonly Guid ConnectorB = new("ec22ec22-0000-4000-8000-0000000000b2");

    private const long SeededRevision = 5;

    private const string SourceError = "Cannot connect to Odoo at https://odoo.example.com.";
    private const string ConfigError = "Odoo connector credential is missing from the secret store.";

    // ── Role posture ──────────────────────────────────────────────────────────

    [RequiresRlsTestDatabaseFact]
    public async Task TheHarnessRole_IsGenuinelySubjectToRowLevelSecurity()
    {
        await using var conn = new NpgsqlConnection(RlsHarnessEnvironment.ApiConnectionString);
        await conn.OpenAsync();

        await using var cmd = conn.CreateCommand();
        cmd.CommandText = @"
            SELECT session_user, current_user, r.rolsuper, r.rolbypassrls
              FROM pg_roles r
             WHERE r.rolname = current_user";

        await using var reader = await cmd.ExecuteReaderAsync();
        (await reader.ReadAsync()).Should().BeTrue();

        reader.GetString(0).Should().Be("orqentra_api", "session_user");
        reader.GetString(1).Should().Be("orqentra_api", "current_user — no SET ROLE escalation");
        reader.GetBoolean(2).Should().BeFalse("a superuser would bypass every policy");
        reader.GetBoolean(3).Should().BeFalse("BYPASSRLS would make tenant isolation untestable");
    }

    // ── S-2: the threshold model, evaluated by PostgreSQL ─────────────────────

    /// <summary>
    /// THE DOCUMENTED THRESHOLDS, IN THE DATABASE.
    ///
    /// Before this slice the model was entirely unimplemented: <c>consecutive_failures</c> was never
    /// incremented by anything, and the literal "degraded" appeared nowhere in connector health — only
    /// in the unrelated platform health subsystem. One failure wrote "failed" directly.
    /// </summary>
    [RequiresBothRlsConnectionsFact]
    public async Task TheFailureStreak_CrossesDegradedAtThreeAndFailedAtTen()
    {
        await WithFixtureAsync(async writer =>
        {
            for (var attempt = 1; attempt <= 11; attempt++)
            {
                (await writer.RecordSourceUnreachableAsync(OrgA, ConnectorA, SourceError))
                    .Should().BeTrue("failure {0} must apply", attempt);

                var row = await ReadHealthAsync(OrgA, ConnectorA);

                row.ConsecutiveFailures.Should().Be(attempt,
                    "PostgreSQL incremented the counter on failure {0}", attempt);

                var expected = attempt >= ConnectorHealthThresholds.FailedAt ? "failed"
                             : attempt >= ConnectorHealthThresholds.DegradedAt ? "degraded"
                             : "healthy";
                row.HealthStatus.Should().Be(expected,
                    "status after {0} consecutive source failures", attempt);

                row.LastError.Should().Be(SourceError);
                row.LastErrorOccurredAt.Should().NotBeNull();
                row.LastSuccessfulSyncAt.Should().BeNull(
                    "a failure must never rewrite when data last moved");
            }

            // And the way back.
            (await writer.RecordSourceReachableAsync(OrgA, ConnectorA)).Should().BeTrue();

            var healed = await ReadHealthAsync(OrgA, ConnectorA);
            healed.ConsecutiveFailures.Should().Be(0);
            healed.HealthStatus.Should().Be("healthy");
            healed.LastError.Should().BeNull("the current problem is resolved");
            healed.LastErrorOccurredAt.Should().BeNull();
        });
    }

    /// <summary>
    /// A CONFIGURATION FAULT IS FAILED AT ONCE AND DOES NOT FEED THE STREAK — and a further source
    /// failure does not DOWNGRADE it to degraded, which would show a milder status on strictly more
    /// evidence of breakage.
    /// </summary>
    [RequiresBothRlsConnectionsFact]
    public async Task AConfigurationFault_FailsImmediatelyAndIsNeverDowngraded()
    {
        await WithFixtureAsync(async writer =>
        {
            (await writer.RecordConfigurationFaultAsync(OrgA, ConnectorA, ConfigError))
                .Should().BeTrue();

            var faulted = await ReadHealthAsync(OrgA, ConnectorA);
            faulted.HealthStatus.Should().Be("failed",
                "this preserves the operator-visible truth the previous implementation showed");
            faulted.ConsecutiveFailures.Should().Be(0,
                "the streak counts source reachability, and no source was contacted");
            faulted.LastError.Should().Be(ConfigError);

            // One more failure: the streak advances, the status holds.
            await writer.RecordSourceUnreachableAsync(OrgA, ConnectorA, SourceError);

            var after = await ReadHealthAsync(OrgA, ConnectorA);
            after.HealthStatus.Should().Be("failed",
                "the CASE holds 'failed' rather than recomputing 'healthy' from a count of 1");
            after.ConsecutiveFailures.Should().Be(1);

            // A real success is the only way out.
            await writer.RecordSourceReachableAsync(OrgA, ConnectorA);

            var healed = await ReadHealthAsync(OrgA, ConnectorA);
            healed.HealthStatus.Should().Be("healthy");
            healed.ConsecutiveFailures.Should().Be(0);
            healed.LastError.Should().BeNull();
        });
    }

    // ── Atomicity ─────────────────────────────────────────────────────────────

    /// <summary>
    /// TWO CONCURRENT FAILURES LAND ON 2, NOT 1.
    ///
    /// This is the invariant that forced the increment into SQL. A C# read-modify-write would read 0 on
    /// both connections, compute 1 on both, and store 1 — and would pass every single-threaded test
    /// ever written for it. Only a real row lock makes the second statement re-evaluate
    /// <c>consecutive_failures + 1</c> against the committed new version.
    ///
    /// Each writer is a FRESH repository instance, because each opens its own connection — two calls on
    /// one instance would serialise in the client and prove nothing.
    /// </summary>
    [RequiresBothRlsConnectionsFact]
    public async Task TwoConcurrentFailures_BothCount()
    {
        await WithFixtureAsync(async _ =>
        {
            (await ReadHealthAsync(OrgA, ConnectorA)).ConsecutiveFailures.Should().Be(0,
                "the fixture must start at zero, or this proves nothing");

            var first = NewWriter();
            var second = NewWriter();

            var results = await Task.WhenAll(
                first.RecordSourceUnreachableAsync(OrgA, ConnectorA, SourceError),
                second.RecordSourceUnreachableAsync(OrgA, ConnectorA, "a different diagnostic"));

            results.Should().AllBeEquivalentTo(true, "both observations must apply");

            (await ReadHealthAsync(OrgA, ConnectorA)).ConsecutiveFailures.Should().Be(2,
                "no increment may be lost — a read-modify-write counter would report 1 here");
        });
    }

    // ── S-1: the runtime hint survives a health write ─────────────────────────

    /// <summary>
    /// THE DEFECT, CLOSED AT THE MECHANISM LEVEL.
    ///
    /// Patch a generic runtime hint, then write health, then read the hint back. Under the old
    /// mechanism the health write rewrote <c>ues_mapping</c> from a <c>ConnectorRecord</c> loaded
    /// BEFORE the patch, so the hint was silently gone — and no existing test caught it, because the
    /// runtime-hint suite tests the patch in isolation and never drives an operation that writes health
    /// afterwards.
    ///
    /// All four methods are exercised, not just the reachable one: a single sync run writes several of
    /// them, so the hint must survive each.
    /// </summary>
    [RequiresBothRlsConnectionsFact]
    public async Task AGenericRuntimeHint_SurvivesEveryHealthWrite()
    {
        await WithFixtureAsync(async writer =>
        {
            var repo = NewRepository();

            var hint = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                [OdooRuntimeHintKeys.DetectedApiMode] = OdooApiMode.XmlRpc,
                [OdooRuntimeHintKeys.DetectedOdooVersion] = "17.0",
            };

            (await repo.TryPatchGenericRuntimeHintAsync(OrgA, ConnectorA, SeededRevision, hint))
                .Should().BeTrue("the fixture is GenericActive at the seeded revision");

            (await ReadHintAsync(OrgA, ConnectorA)).Should().Contain(OdooApiMode.XmlRpc,
                "the hint must actually be there before the health write, or this is vacuous");

            await writer.RecordSourceReachableAsync(OrgA, ConnectorA);
            (await ReadHintAsync(OrgA, ConnectorA)).Should().Contain(OdooApiMode.XmlRpc,
                "a reachability write must not touch ues_mapping");

            await writer.RecordSourceUnreachableAsync(OrgA, ConnectorA, SourceError);
            (await ReadHintAsync(OrgA, ConnectorA)).Should().Contain(OdooApiMode.XmlRpc);

            await writer.RecordConfigurationFaultAsync(OrgA, ConnectorA, ConfigError);
            (await ReadHintAsync(OrgA, ConnectorA)).Should().Contain(OdooApiMode.XmlRpc);

            await writer.RecordSuccessfulSyncAsync(OrgA, ConnectorA);

            var finalHint = await ReadHintAsync(OrgA, ConnectorA);
            finalHint.Should().Contain(OdooApiMode.XmlRpc, "the dialect survived all four writes");
            finalHint.Should().Contain("17.0", "and so did the detected version");
        });
    }

    /// <summary>
    /// THE SAME PROOF AT TEST CONNECTION'S ACTUAL LIVE ORDERING.
    ///
    /// The real <see cref="OdooConnectionTester"/>, the real <see cref="OdooRuntimeHintStore"/> and the
    /// real PostgreSQL repository, with only the two external seams faked. Auto-detect succeeds on
    /// XML-RPC, so the tester patches the hint and THEN records reachability — which is exactly the
    /// sequence that used to destroy the hint it had just written.
    /// </summary>
    [RequiresBothRlsConnectionsFact]
    public async Task TestConnection_WritesTheHintThenTheHealth_AndKeepsBoth()
    {
        await WithFixtureAsync(async _ =>
        {
            var repo = NewRepository();

            var tester = new OdooConnectionTester(
                repo,                                // IConnectorHealthWriter
                new LiveRlsFakeSecretStore(),         // the credential seam
                new LiveRlsFakeClientFactory(),       // the Odoo network seam
                new OdooRuntimeHintStore(repo, NullLogger<OdooRuntimeHintStore>.Instance),
                NullLogger<OdooConnectionTester>.Instance);

            // Start from a failed state, so the health change is observable rather than a no-op.
            await repo.RecordSourceUnreachableAsync(OrgA, ConnectorA, SourceError);

            var result = await tester.TestAsync(
                ConnectorExecutionContext.ForOrganization(OrgA, ConnectorA),
                RuntimeConfiguration());

            result.Succeeded.Should().BeTrue("the faked source authenticated");

            (await ReadHintAsync(OrgA, ConnectorA)).Should().Contain(OdooApiMode.XmlRpc,
                "S-1: the dialect the tester detected must still be there AFTER its own health write");

            var health = await ReadHealthAsync(OrgA, ConnectorA);
            health.HealthStatus.Should().Be("healthy");
            health.ConsecutiveFailures.Should().Be(0, "the earlier failure was reset");
            health.LastError.Should().BeNull();
            health.LastSuccessfulSyncAt.Should().BeNull(
                "A TEST CONNECTION MUST NEVER CLAIM A SYNC COMPLETED");
        });
    }

    // ── S-3: a concurrent Manage edit is not clobbered ────────────────────────

    /// <summary>
    /// A MANAGE-OWNED FIELD SURVIVES EVERY HEALTH WRITE.
    ///
    /// The old mechanism rewrote all twenty-two columns from a record read before the operation began,
    /// so an operator who changed the polling interval while a sync was running had the change reverted
    /// by whichever run finished next — silently, with no error anywhere.
    ///
    /// The interval is changed through the repository's real whole-row <c>UpdateAsync</c>, which is what
    /// Manage actually uses, so the two mechanisms genuinely meet on one row.
    /// </summary>
    [RequiresBothRlsConnectionsFact]
    public async Task AManageEditAndARuntimeHint_BothSurviveAHealthWrite()
    {
        await WithFixtureAsync(async writer =>
        {
            var repo = NewRepository();

            var hint = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                [OdooRuntimeHintKeys.DetectedApiMode] = OdooApiMode.Json2,
            };
            (await repo.TryPatchGenericRuntimeHintAsync(OrgA, ConnectorA, SeededRevision, hint))
                .Should().BeTrue();

            // The Manage edit, through the real control-plane write path.
            var record = await repo.FindAsync(ConnectorA, OrgA);
            record.Should().NotBeNull();
            record!.PollingIntervalSec = 900;
            await repo.UpdateAsync(record);

            (await ReadPollingIntervalAsync(OrgA, ConnectorA)).Should().Be(900,
                "the Manage edit must have landed before the health writes, or this is vacuous");

            await writer.RecordSourceUnreachableAsync(OrgA, ConnectorA, SourceError);
            await writer.RecordSourceReachableAsync(OrgA, ConnectorA);
            await writer.RecordSuccessfulSyncAsync(OrgA, ConnectorA);

            (await ReadPollingIntervalAsync(OrgA, ConnectorA)).Should().Be(900,
                "S-3: a health observation must not revert a concurrent Manage edit");

            (await ReadHintAsync(OrgA, ConnectorA)).Should().Contain(OdooApiMode.Json2,
                "and the runtime hint is still there");

            // Configuration state is entirely untouched by health.
            var state = await repo.GetConfigurationStateAsync(OrgA, ConnectorA);
            state!.Revision.Should().Be(SeededRevision, "health never moves the configuration epoch");
            state.VerifiedRevision.Should().Be(SeededRevision, "nor the verification latch");
        });
    }

    /// <summary>
    /// last_successful_sync_at ADVANCES ON A CLEAN CYCLE, INDEPENDENTLY OF EVENT VOLUME.
    ///
    /// The previous implementation advanced it only when <c>TotalDispatched &gt; 0</c>, so a connector
    /// whose upstream had no changes appeared to have stopped syncing — the exact alert an operator
    /// learns to ignore. The writer takes no count at all, so it cannot regress to that.
    /// </summary>
    [RequiresBothRlsConnectionsFact]
    public async Task ACleanCycle_AdvancesLastSuccessfulSync_AndNothingElse()
    {
        await WithFixtureAsync(async writer =>
        {
            for (var i = 0; i < 3; i++)
                await writer.RecordSourceUnreachableAsync(OrgA, ConnectorA, SourceError);

            var before = await ReadHealthAsync(OrgA, ConnectorA);
            before.LastSuccessfulSyncAt.Should().BeNull();
            before.HealthStatus.Should().Be("degraded");

            (await writer.RecordSuccessfulSyncAsync(OrgA, ConnectorA)).Should().BeTrue();

            var after = await ReadHealthAsync(OrgA, ConnectorA);
            after.LastSuccessfulSyncAt.Should().NotBeNull("the cycle completed");
            after.HealthStatus.Should().Be("degraded",
                "recording a completed cycle asserts nothing about status");
            after.ConsecutiveFailures.Should().Be(3, "nor about the streak");
            after.LastError.Should().Be(SourceError);
        });
    }

    // ── Disabled is sticky ────────────────────────────────────────────────────

    /// <summary>
    /// A DISABLED CONNECTOR ABSORBS EVERY HEALTH OBSERVATION, AS THE DATABASE ENFORCES IT.
    ///
    /// The <c>health_status &lt;&gt; 'disabled'</c> predicate makes the no-op a property of the
    /// statement, not of a caller remembering to check first — so an in-flight or scheduled run
    /// finishing just after an operator disables a connector cannot resurrect it to healthy.
    ///
    /// This says nothing about whether execution SHOULD have started for a disabled connector. That is
    /// the separate, still-open finding that operational eligibility does not consult
    /// <c>ConnectorRecord.Enabled</c>, deliberately untouched by this slice.
    /// </summary>
    [RequiresBothRlsConnectionsFact]
    public async Task ADisabledConnector_IsNeverMutatedByAnyHealthObservation()
    {
        await WithFixtureAsync(async writer =>
        {
            await SetDisabledAsync(ConnectorA, consecutiveFailures: 7, lastError: "pre-existing");

            (await ReadHealthAsync(OrgA, ConnectorA)).HealthStatus.Should().Be("disabled",
                "the fixture must really be disabled");

            (await writer.RecordSourceReachableAsync(OrgA, ConnectorA)).Should().BeFalse();
            (await writer.RecordSourceUnreachableAsync(OrgA, ConnectorA, SourceError))
                .Should().BeFalse();
            (await writer.RecordConfigurationFaultAsync(OrgA, ConnectorA, ConfigError))
                .Should().BeFalse();
            (await writer.RecordSuccessfulSyncAsync(OrgA, ConnectorA)).Should().BeFalse();

            var after = await ReadHealthAsync(OrgA, ConnectorA);
            after.HealthStatus.Should().Be("disabled", "the control plane owns this status");
            after.ConsecutiveFailures.Should().Be(7, "no runtime health field moved");
            after.LastError.Should().Be("pre-existing");
            after.LastSuccessfulSyncAt.Should().BeNull();
        });
    }

    // ── Tenant isolation and siblings ─────────────────────────────────────────

    /// <summary>
    /// ONE CONNECTOR'S HEALTH IS ONE CONNECTOR'S. A tenant owning two Odoo instances must not see one
    /// run's outcome reported against the other — the defect the whole instance-addressing phase exists
    /// to remove.
    /// </summary>
    [RequiresBothRlsConnectionsFact]
    public async Task AHealthWrite_TouchesTheAddressedConnectorAndNoSibling()
    {
        await WithFixtureAsync(async writer =>
        {
            for (var i = 0; i < 3; i++)
                await writer.RecordSourceUnreachableAsync(OrgA, ConnectorA, SourceError);

            (await ReadHealthAsync(OrgA, ConnectorA)).HealthStatus.Should().Be("degraded");

            var sibling = await ReadHealthAsync(OrgA, SiblingA);
            sibling.HealthStatus.Should().Be("healthy", "the sibling is a different connector");
            sibling.ConsecutiveFailures.Should().Be(0);
            sibling.LastError.Should().BeNull();
        });
    }

    /// <summary>
    /// A CROSS-TENANT ID APPLIES ZERO ROWS, UNDER REAL RLS.
    ///
    /// Paired with a POSITIVE CONTROL read through the admin connection proving OrgB's connector
    /// genuinely exists and is genuinely unchanged. Without that control an empty table would satisfy
    /// this claim and the test would prove nothing.
    ///
    /// WHICH LAYER REFUSES IT, STATED HONESTLY. A non-vacuity probe that DELETED
    /// <c>AND organization_id = @org_id</c> from the statement did not fail this test, and the reason is
    /// that ROW-LEVEL SECURITY refuses the row first: the session's tenant context makes OrgB's row
    /// invisible to a connection scoped to OrgA, so the statement matches nothing with or without the
    /// predicate. That is the correct outcome for the platform — RLS is the security boundary — but it
    /// means this test proves RLS rather than the predicate.
    ///
    /// The explicit predicate is DEFENCE IN DEPTH, required by the repository's PostgreSQL rules even
    /// when RLS is active, and its presence in all four statements is proven separately and
    /// structurally by <c>ConnectorHealthStructureTests</c>. Both layers are asserted; neither
    /// assertion is asked to stand in for the other. The invisibility of the row is asserted below so
    /// the load-bearing layer is visible in the test rather than inferred.
    /// </summary>
    [RequiresBothRlsConnectionsFact]
    public async Task ACrossTenantConnectorId_AppliesNothingAndLeavesTheTargetIntact()
    {
        await WithFixtureAsync(async writer =>
        {
            (await ReadHealthAsAdminAsync(ConnectorB)).HealthStatus.Should().Be("healthy",
                "positive control: OrgB's connector exists");

            // THE FIRST LAYER, MADE EXPLICIT: under OrgA's tenant context the runtime role cannot even
            // see OrgB's row. This is what refuses the write below.
            (await CountVisibleAsync(OrgA, ConnectorB)).Should().Be(0,
                "RLS hides another tenant's connector from this session entirely");
            (await CountVisibleAsync(OrgB, ConnectorB)).Should().Be(1,
                "positive control: the same role DOES see it under its own tenant context, so the " +
                "zero above is isolation and not a missing row");

            (await writer.RecordSourceUnreachableAsync(OrgA, ConnectorB, SourceError))
                .Should().BeFalse("OrgA must not be able to write OrgB's connector health");
            (await writer.RecordConfigurationFaultAsync(OrgA, ConnectorB, ConfigError))
                .Should().BeFalse();
            (await writer.RecordSourceReachableAsync(OrgA, ConnectorB)).Should().BeFalse();
            (await writer.RecordSuccessfulSyncAsync(OrgA, ConnectorB)).Should().BeFalse();

            var target = await ReadHealthAsAdminAsync(ConnectorB);
            target.HealthStatus.Should().Be("healthy", "the other tenant's row is untouched");
            target.ConsecutiveFailures.Should().Be(0);
            target.LastError.Should().BeNull();
            target.LastSuccessfulSyncAt.Should().BeNull();
        });
    }

    [RequiresBothRlsConnectionsFact]
    public async Task AMissingConnectorOrAnInvalidOrganization_IsNotApplied()
    {
        await WithFixtureAsync(async writer =>
        {
            (await writer.RecordSourceReachableAsync(OrgA, Guid.NewGuid())).Should().BeFalse(
                "a connector that does not exist");
            (await writer.RecordSourceReachableAsync("not-a-uuid", ConnectorA)).Should().BeFalse(
                "an unparseable organization is not-applied, never a throw and never a leak");

            (await ReadHealthAsync(OrgA, ConnectorA)).HealthStatus.Should().Be("healthy");
        });
    }

    // ── updated_at is descriptive, not a token ────────────────────────────────

    /// <summary>
    /// updated_at MOVES ON A HEALTH WRITE, AND THAT IS FINE.
    ///
    /// V007's <c>set_updated_at</c> trigger stamps it on every UPDATE. Recorded explicitly because it
    /// is the one column outside the health set that a health write advances — and because it must be
    /// understood as DESCRIPTIVE: nothing compares it, no ETag derives from it, and configuration
    /// concurrency is decided by <c>configuration_revision</c>, which no health statement touches.
    /// </summary>
    [RequiresBothRlsConnectionsFact]
    public async Task AHealthWrite_MovesUpdatedAtButNotTheConfigurationEpoch()
    {
        await WithFixtureAsync(async writer =>
        {
            var before = await ReadHealthAsync(OrgA, ConnectorA);

            await Task.Delay(20);
            await writer.RecordSourceReachableAsync(OrgA, ConnectorA);

            var after = await ReadHealthAsync(OrgA, ConnectorA);
            after.UpdatedAt.Should().BeAfter(before.UpdatedAt, "the V007 trigger stamped it");

            var state = await NewRepository().GetConfigurationStateAsync(OrgA, ConnectorA);
            state!.Revision.Should().Be(SeededRevision,
                "the epoch is unmoved — updated_at is not the concurrency token");
            state.VerifiedRevision.Should().Be(SeededRevision);
        });
    }

    // ── Fixture ───────────────────────────────────────────────────────────────

    private readonly record struct HealthRow(
        string HealthStatus,
        int ConsecutiveFailures,
        string? LastError,
        DateTimeOffset? LastErrorOccurredAt,
        DateTimeOffset? LastSuccessfulSyncAt,
        DateTimeOffset UpdatedAt);

    private static IConfiguration ApiConfiguration() =>
        new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:Postgres"] = RlsHarnessEnvironment.ApiConnectionString,
            })
            .Build();

    private static PostgresConnectorRepository NewRepository() => new(ApiConfiguration());

    /// <summary>A FRESH instance, so a concurrency test really gets a second connection.</summary>
    private static IConnectorHealthWriter NewWriter() => NewRepository();

    private static OdooRuntimeConfiguration RuntimeConfiguration() => new()
    {
        Scope = OdooConfigurationScope.Generic,
        Url = "https://generic.example.com",
        Database = "generic_db",
        Username = "generic_user",
        ApiMode = OdooApiMode.Auto,
        CredentialReference = CredentialReference.Create(
            "development", Guid.Parse(OrgA), ConnectorA),
        ConfigurationRevision = SeededRevision,
        ConfigurationSchemaVersion = OdooConfigurationProvider.CurrentSchemaVersion,
    };

    private static async Task WithFixtureAsync(Func<IConnectorHealthWriter, Task> body)
    {
        await CleanupAsync();
        await SeedAsync();
        try
        {
            await body(NewRepository());
        }
        finally
        {
            await CleanupAsync();
        }
    }

    // ── Reads ─────────────────────────────────────────────────────────────────

    /// <summary>
    /// Read back AS THE RUNTIME ROLE. It holds SELECT on connectors, so asserting under the same
    /// privileges production uses is stronger than borrowing the admin connection.
    /// </summary>
    private static async Task<HealthRow> ReadHealthAsync(string organizationId, Guid connectorId)
    {
        await using var conn = new NpgsqlConnection(RlsHarnessEnvironment.ApiConnectionString);
        await conn.OpenAsync();
        await SetOrgAsync(conn, organizationId);

        await using var cmd = conn.CreateCommand();
        cmd.CommandText = @"
            SELECT health_status, consecutive_failures, last_error,
                   last_error_occurred_at, last_successful_sync_at, updated_at
              FROM connectors
             WHERE id = @id AND organization_id = @org";
        cmd.Parameters.AddWithValue("id", connectorId);
        cmd.Parameters.AddWithValue("org", Guid.Parse(organizationId));

        await using var reader = await cmd.ExecuteReaderAsync();
        (await reader.ReadAsync()).Should().BeTrue("the connector row must be visible");
        return ReadRow(reader);
    }

    /// <summary>
    /// Cross-tenant assertions need to see a row the caller's tenant context hides, which is exactly
    /// when the admin fixture is the right tool.
    /// </summary>
    private static async Task<HealthRow> ReadHealthAsAdminAsync(Guid connectorId)
    {
        await using var conn = new NpgsqlConnection(RlsHarnessEnvironment.AdminConnectionString);
        await conn.OpenAsync();

        await using var cmd = conn.CreateCommand();
        cmd.CommandText = @"
            SELECT health_status, consecutive_failures, last_error,
                   last_error_occurred_at, last_successful_sync_at, updated_at
              FROM connectors WHERE id = @id";
        cmd.Parameters.AddWithValue("id", connectorId);

        await using var reader = await cmd.ExecuteReaderAsync();
        (await reader.ReadAsync()).Should().BeTrue();
        return ReadRow(reader);
    }

    private static HealthRow ReadRow(NpgsqlDataReader reader) => new(
        reader.GetString(0),
        reader.GetInt32(1),
        reader.IsDBNull(2) ? null : reader.GetString(2),
        reader.IsDBNull(3) ? null : reader.GetFieldValue<DateTimeOffset>(3),
        reader.IsDBNull(4) ? null : reader.GetFieldValue<DateTimeOffset>(4),
        reader.GetFieldValue<DateTimeOffset>(5));

    /// <summary>
    /// How many rows the RUNTIME ROLE can see for this (tenant context, connector) pair. Zero under
    /// another tenant's context is row-level security doing its job.
    /// </summary>
    private static async Task<long> CountVisibleAsync(string organizationId, Guid connectorId)
    {
        await using var conn = new NpgsqlConnection(RlsHarnessEnvironment.ApiConnectionString);
        await conn.OpenAsync();
        await SetOrgAsync(conn, organizationId);

        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT COUNT(*) FROM connectors WHERE id = @id";
        cmd.Parameters.AddWithValue("id", connectorId);

        return (long)(await cmd.ExecuteScalarAsync())!;
    }

    private static async Task<string> ReadHintAsync(string organizationId, Guid connectorId)
        => await ReadScalarAsync<string>(organizationId, connectorId, "ues_mapping::text") ?? "";

    private static async Task<int?> ReadPollingIntervalAsync(string organizationId, Guid connectorId)
        => await ReadScalarAsync<int?>(organizationId, connectorId, "polling_interval_sec");

    private static async Task<T?> ReadScalarAsync<T>(
        string organizationId, Guid connectorId, string expression)
    {
        await using var conn = new NpgsqlConnection(RlsHarnessEnvironment.ApiConnectionString);
        await conn.OpenAsync();
        await SetOrgAsync(conn, organizationId);

        await using var cmd = conn.CreateCommand();
        cmd.CommandText =
            $"SELECT {expression} FROM connectors WHERE id = @id AND organization_id = @org";
        cmd.Parameters.AddWithValue("id", connectorId);
        cmd.Parameters.AddWithValue("org", Guid.Parse(organizationId));

        var value = await cmd.ExecuteScalarAsync();
        return value is null or DBNull ? default : (T)value;
    }

    private static async Task SetOrgAsync(NpgsqlConnection conn, string organizationId)
    {
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = $"SET app.current_organization_id = '{Guid.Parse(organizationId)}'";
        await cmd.ExecuteNonQueryAsync();
    }

    // ── Seed / cleanup (admin connection) ─────────────────────────────────────

    private static async Task SeedAsync()
    {
        await using var conn = new NpgsqlConnection(RlsHarnessEnvironment.AdminConnectionString);
        await conn.OpenAsync();

        foreach (var org in new[] { OrgA, OrgB })
        {
            await using var orgCmd = conn.CreateCommand();
            orgCmd.CommandText = @"
                INSERT INTO organizations (id, name, slug, timezone, region, plan_id)
                SELECT @id, @name, @slug, 'UTC', 'us-east', o.plan_id
                  FROM organizations o LIMIT 1
                ON CONFLICT (id) DO NOTHING";
            orgCmd.Parameters.AddWithValue("id", Guid.Parse(org));
            orgCmd.Parameters.AddWithValue("name", $"Health Fixture Org {org[..8]}");
            orgCmd.Parameters.AddWithValue("slug", $"health-fixture-{org[..8]}");
            await orgCmd.ExecuteNonQueryAsync();
        }

        // GenericActive at revision 5, verified 5 — an ordinary operable connector, so nothing here is
        // blocked for a reason unrelated to health.
        await InsertConnectorAsync(conn, OrgA, ConnectorA);
        await InsertConnectorAsync(conn, OrgA, SiblingA);
        await InsertConnectorAsync(conn, OrgB, ConnectorB);
    }

    private static async Task InsertConnectorAsync(
        NpgsqlConnection conn, string organizationId, Guid connectorId)
    {
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = @"
            INSERT INTO connectors
                (id, organization_id, connector_type, source_system, credential_ref,
                 auth_method, transport_mode, polling_interval_sec, event_type_definitions,
                 ues_mapping, retry_policy, rate_limit_policy, version, enabled,
                 configuration, configuration_schema_version, configuration_revision,
                 verified_configuration_revision,
                 health_status, consecutive_failures)
            VALUES
                (@id, @org, 'erp', 'odoo', @cref,
                 'api_key', 'polling', 300, '[{""event_type"":""sale_order_created"",""default_category"":""commercial"",""default_subcategory"":""sales"",""default_severity"":""info""}]'::jsonb,
                 '{}'::jsonb, '{}'::jsonb, '{}'::jsonb, '17.0', true,
                 @configuration::jsonb, @schema, @revision, @revision,
                 'healthy', 0)";

        cmd.Parameters.AddWithValue("id", connectorId);
        cmd.Parameters.AddWithValue("org", Guid.Parse(organizationId));
        // A REFERENCE, never a credential value — and this is a disposable test database.
        cmd.Parameters.AddWithValue("cref",
            CredentialReference.Create("development", Guid.Parse(organizationId), connectorId)
                .ToString());
        cmd.Parameters.AddWithValue("configuration",
            """{"url":"https://generic.example.com","database":"generic_db","username":"generic_user","api_mode":"auto"}""");
        cmd.Parameters.Add(new NpgsqlParameter("schema", NpgsqlDbType.Integer)
        {
            Value = OdooConfigurationProvider.CurrentSchemaVersion,
        });
        cmd.Parameters.AddWithValue("revision", SeededRevision);

        await cmd.ExecuteNonQueryAsync();
    }

    /// <summary>
    /// Sets the lifecycle status through the ADMIN connection, because that is the control plane's
    /// decision and not something a health test may claim to make.
    /// </summary>
    private static async Task SetDisabledAsync(
        Guid connectorId, int consecutiveFailures, string lastError)
    {
        await using var conn = new NpgsqlConnection(RlsHarnessEnvironment.AdminConnectionString);
        await conn.OpenAsync();

        await using var cmd = conn.CreateCommand();
        cmd.CommandText = @"
            UPDATE connectors
               SET health_status = 'disabled',
                   enabled = false,
                   consecutive_failures = @failures,
                   last_error = @error,
                   last_error_occurred_at = NOW()
             WHERE id = @id";
        cmd.Parameters.AddWithValue("id", connectorId);
        cmd.Parameters.AddWithValue("failures", consecutiveFailures);
        cmd.Parameters.AddWithValue("error", lastError);
        await cmd.ExecuteNonQueryAsync();
    }

    private static async Task CleanupAsync()
    {
        await using var conn = new NpgsqlConnection(RlsHarnessEnvironment.AdminConnectionString);
        await conn.OpenAsync();

        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "DELETE FROM connector_event_type_declaration_generations WHERE connector_id = ANY(@ids); DELETE FROM connectors WHERE id = ANY(@ids)";
        cmd.Parameters.AddWithValue("ids", new[] { ConnectorA, SiblingA, ConnectorB });
        await cmd.ExecuteNonQueryAsync();
    }
}
