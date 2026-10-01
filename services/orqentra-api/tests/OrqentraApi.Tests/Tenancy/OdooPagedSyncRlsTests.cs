using System.Security.Cryptography;
using System.Text;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using OrqentraApi.Connectors.Framework;
using OrqentraApi.Connectors.Odoo;
using OrqentraApi.Connectors.Odoo.Adapters;
using OrqentraApi.Tests.Connectors;

namespace OrqentraApi.Tests.Tenancy;

/// <summary>
/// ITEM 11, O1b — THE SOURCE WATERMARK AND ITS OWNERSHIP, AGAINST REAL POSTGRESQL, AS THE RESTRICTED ROLE.
///
/// The REAL orchestrator drives the REAL PostgresOdooSyncHistoryRepository as orqentra_api (RLS active) over a
/// stateful source. A thin recording decorator observes each watermark write and can inject a competing writer or a
/// reset at exactly that moment; every statement still runs against the database. Seeding, cleanup and raw
/// inspection run as the admin connection.
/// </summary>
[Collection(RealPostgresCollection.Name)]
public sealed class OdooPagedSyncRlsTests
{
    private const string OrgA = "0e1a0000-0000-4000-8000-0000000000a1";
    private const string OrgB = "0e1b0000-0000-4000-8000-0000000000b2";
    private static readonly Guid ConnectorA1 = new("0e1c0000-0000-4000-8000-0000000000a1");
    private static readonly Guid ConnectorA2 = new("0e1c0000-0000-4000-8000-0000000000a2");
    private const string Model = "sale.order";

    private static readonly DateTime Origin = new(2026, 3, 1, 0, 0, 0, DateTimeKind.Utc);
    private static DateTime At(int minutes) => Origin.AddMinutes(minutes);
    private static string Src(DateTime t) => OdooSourceTime.ToSource(OdooSourceTime.Floor(t));

    [RequiresRlsTestDatabaseFact]
    public async Task TheHarnessRole_IsGenuinelySubjectToRowLevelSecurity()
        => await GenericPersistenceRlsFixture.AssertRestrictedRoleAsync();

    [RequiresBothRlsConnectionsFact]
    public async Task TheFirstWatermark_IsInsertedAtVersionOne_AndEachAdvanceIncrementsIt()
    {
        await ResetAsync();
        var source = Source(450);
        var history = new RecordingHistory(NewRepo());

        var outcome = await RunAsync(history, source, OrgA, ConnectorA1);

        outcome.Models.Single().Status.Should().Be("success");
        var writes = history.Writes.Where(w => w.Result is not null).ToList();
        writes.First().Should().Match<RecordingHistory.Write>(w => w.Kind == "insert" && w.Result == 1);
        for (var i = 1; i < writes.Count; i++)
        {
            writes[i].Kind.Should().Be("advance");
            writes[i].ExpectedVersion.Should().Be(writes[i - 1].Result, "each advance names exactly the version it adopted");
            writes[i].Result.Should().Be(writes[i - 1].Result + 1);
        }

        var (lastSeen, version) = await ReadStateAsync(OrgA, ConnectorA1);
        lastSeen.Should().Be(Src(At(450)));
        version.Should().Be(writes.Last().Result + 1, "the run's completion write advanced it once more");
    }

    [RequiresBothRlsConnectionsFact]
    public async Task ACasLoss_StopsTheAdvance_AndTheCompetingWriterStands()
    {
        await ResetAsync();
        var source = Source(450);
        var history = new RecordingHistory(NewRepo());
        history.BeforeWrite = async () =>
        {
            history.BeforeWrite = null;
            (await NewRepo().TryInsertModelSyncStateAsync(OrgA, ConnectorA1, Model,
                new OdooModelStateWrite(null, "2026-01-01 00:00:00", Guid.NewGuid(), "success"))).Should().Be(1);
        };

        var outcome = await RunAsync(history, source, OrgA, ConnectorA1);

        history.Writes.Should().ContainSingle().Which.Result.Should().BeNull("the first-writer insert lost");
        source.RequestsFor(Model).Count(r => !r.IsProbe).Should().Be(1, "the model stopped at the lost write");
        outcome.Models.Single().Status.Should().Be("partial_success");
        (await ReadStateAsync(OrgA, ConnectorA1)).Should().Be(("2026-01-01 00:00:00", 1L),
            "the loser's completion neither overwrote nor re-versioned the competing writer's row");
        (await ReadModelRunStatusesAsync(OrgA, ConnectorA1)).Should().Equal(["partial_success"],
            "the loser's per-model history is still recorded");
    }

    [RequiresBothRlsConnectionsFact]
    public async Task AResetDuringTheScan_InvalidatesTheWorker_AndThePreResetCursorIsNeverWritten()
    {
        await ResetAsync();
        var source = Source(450);
        var repo = NewRepo();
        (await repo.TryInsertModelSyncStateAsync(OrgA, ConnectorA1, Model,
            new OdooModelStateWrite(null, Src(At(-100)), Guid.NewGuid(), "success"))).Should().Be(1);
        var history = new RecordingHistory(repo);
        history.BeforeWrite = async () =>
        {
            history.BeforeWrite = null;
            await NewRepo().ClearSyncStateForModelsAsync(OrgA, ConnectorA1, [Model]);
        };

        var outcome = await RunAsync(history, source, OrgA, ConnectorA1);

        history.Writes.Should().OnlyContain(w => w.Result == null);
        (await ReadStateAsync(OrgA, ConnectorA1)).Should().Be(((string?)null, 2L),
            "the tombstone's NULL cursor and its generation survive the run — the worker never reacquired it");
        (await ReadStateStatusAsync(OrgA, ConnectorA1)).Should().Be(OdooModelStateStatus.Reset);
        outcome.Models.Single().Status.Should().Be("partial_success");
        (await ReadModelRunStatusesAsync(OrgA, ConnectorA1)).Should().Equal(["partial_success"]);

        // A worker that started after the reset owns the tombstone's generation and proceeds from scratch.
        var after = await RunAsync(new RecordingHistory(NewRepo()), source, OrgA, ConnectorA1);
        after.Models.Single().Status.Should().Be("success");
        (await ReadStateAsync(OrgA, ConnectorA1)).LastSeen.Should().Be(Src(At(450)));
    }

    [RequiresBothRlsConnectionsFact]
    public async Task ACasLoser_PersistsItsHistoryOnly_AndTheWinnerFinishesTheSameWindowInTheSameRun()
    {
        await ResetAsync();
        var source = Source(450);
        (await NewRepo().TryInsertModelSyncStateAsync(OrgA, ConnectorA1, Model,
            new OdooModelStateWrite(null, Src(At(-100)), Guid.NewGuid(), "success"))).Should().Be(1);

        var timeout = TimeSpan.FromSeconds(90);
        var loserReadState   = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var winnerFirstWrite = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var loserFinished    = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        long? versionAfterLoser = null;

        var winner = new RecordingHistory(NewRepo());
        var loser  = new RecordingHistory(NewRepo());

        // 1. Both replicas read version 1 before either writes.
        loser.AfterStateRead = async () =>
        {
            loser.AfterStateRead = null;
            loserReadState.SetResult();
            await winnerFirstWrite.Task.WaitAsync(timeout);
        };
        winner.BeforeWrite = async () =>
        {
            winner.BeforeWrite = null;
            await loserReadState.Task.WaitAsync(timeout);
        };
        // 2. The winner's first compare-and-set lands. A record becomes visible below it, which only the loser will
        //    read — so the loser makes real progress before it loses. 3. The winner waits until the loser has lost,
        //    recorded its history and returned; only then does it attempt its next compare-and-set.
        winner.AfterWrite = async _ =>
        {
            winner.AfterWrite = null;
            source.Put(Model, 1001, At(10).AddSeconds(30));
            winnerFirstWrite.SetResult();
            await loserFinished.Task.WaitAsync(timeout);
            versionAfterLoser = (await ReadStateAsync(OrgA, ConnectorA1)).Version;
        };

        var ingestWinner = new RecordingIngest();
        var ingestLoser  = new RecordingIngest();
        var winnerRun = Task.Run(() => RunAsync(winner, source, OrgA, ConnectorA1, ingestWinner));
        var loserRun  = Task.Run(async () =>
        {
            try { return await RunAsync(loser, source, OrgA, ConnectorA1, ingestLoser); }
            finally { loserFinished.TrySetResult(); }
        });
        var outcomes = await Task.WhenAll(winnerRun, loserRun).WaitAsync(TimeSpan.FromMinutes(3));
        var (winnerOutcome, loserOutcome) = (outcomes[0], outcomes[1]);

        // The loser: one lost compare-and-set, real progress, no state mutation, history recorded.
        loser.Writes.Should().ContainSingle().Which.Should().Match<RecordingHistory.Write>(
            w => w.Kind == "advance" && w.ExpectedVersion == 1 && w.Result == null);
        versionAfterLoser.Should().Be(2, "the loser's completion did not reacquire the winner's generation");
        ingestLoser.PostedIds().Should().Equal("1001");
        loserOutcome.Models.Single().Status.Should().Be("partial_success");
        (await ReadModelRunStatusesAsync(OrgA, ConnectorA1)).Should().BeEquivalentTo(["partial_success", "success"],
            "both replicas' per-model history is recorded");

        // The winner: its next compare-and-set names the version its own previous one returned, and succeeds.
        var won = winner.Writes.ToList();
        won.Should().OnlyContain(w => w.Result != null, "no write of the winner was fenced out");
        won[0].Should().Match<RecordingHistory.Write>(w => w.ExpectedVersion == 1 && w.Result == 2);
        won[1].ExpectedVersion.Should().Be(2, "the version its first compare-and-set returned");
        won[1].Result.Should().Be(3);
        won.Select(w => w.LastSeen!).Should().BeInAscendingOrder(StringComparer.Ordinal).And.OnlyHaveUniqueItems();
        winnerOutcome.Models.Single().Status.Should().Be("success", "the winner finished the window in the same run");
        (await ReadStateAsync(OrgA, ConnectorA1)).Should().Be((Src(At(450)), won.Last().Result!.Value + 1),
            "the winner's completion advanced its own last generation once");

        // Delivery: every version exactly once, every claim terminal, no leap past an undelivered record.
        ingestWinner.PostedIds().Concat(ingestLoser.PostedIds()).Should().HaveCount(451).And.OnlyHaveUniqueItems();
        (await ReadClaimStatusesAsync(OrgA)).Values.Should().HaveCount(451).And.OnlyContain(v => v == "dispatched");
        await AssertNoLeapAsync(source, 450);
    }

    [RequiresBothRlsConnectionsFact]
    public async Task TwoReplicasScanningTheSameModel_NeitherRegressNorLeap_NorDeliverAVersionTwice()
    {
        await ResetAsync();
        var source = Source(450);
        var shared = new List<RecordingHistory.Write>();
        var ingestA = new RecordingIngest();
        var ingestB = new RecordingIngest();

        await Task.WhenAll(
            Task.Run(() => RunAsync(new RecordingHistory(NewRepo(), shared), source, OrgA, ConnectorA1, ingestA)),
            Task.Run(() => RunAsync(new RecordingHistory(NewRepo(), shared), source, OrgA, ConnectorA1, ingestB)));

        var delivered = ingestA.PostedIds().Concat(ingestB.PostedIds()).ToList();
        delivered.Should().OnlyHaveUniqueItems("the claim fence lets exactly one replica deliver each version");

        List<RecordingHistory.Write> committed;
        lock (shared) committed = shared.Where(w => w.Result is not null).OrderBy(w => w.Result).ToList();
        committed.Select(w => w.LastSeen!).Should().BeInAscendingOrder(StringComparer.Ordinal,
            "no committed watermark ever moves backwards");

        await AssertNoLeapAsync(source, 450);

        // Uncontrolled, either replica may also stop at a record the other still holds in flight, so completion is
        // proven by a follow-up run. The controlled race above proves a CAS loser never stops the winner itself.
        var ingestC = new RecordingIngest();
        var third = await RunAsync(new RecordingHistory(NewRepo()), source, OrgA, ConnectorA1, ingestC);
        third.Models.Single().Status.Should().Be("success");
        delivered.Concat(ingestC.PostedIds()).Should().HaveCount(450).And.OnlyHaveUniqueItems();
        (await ReadStateAsync(OrgA, ConnectorA1)).LastSeen.Should().Be(Src(At(450)));
    }

    /// <summary>Every record at or below the committed watermark is a dispatched claim, and the watermark is a source value.</summary>
    private static async Task AssertNoLeapAsync(StatefulOdooSource source, int records)
    {
        var (lastSeen, _) = await ReadStateAsync(OrgA, ConnectorA1);
        if (lastSeen is null) return;
        string.CompareOrdinal(lastSeen, Src(At(records))).Should().BeLessThanOrEqualTo(0, "no leap past the source");

        var statuses = await ReadClaimStatusesAsync(OrgA);
        for (var i = 1; i <= records; i++)
        {
            if (string.CompareOrdinal(Src(At(i)), lastSeen) > 0) break;
            statuses.GetValueOrDefault(KeyFor(source, i, OrgA, ConnectorA1)).Should().Be("dispatched",
                "record {0} is at or below the committed watermark", i);
        }
    }

    [RequiresBothRlsConnectionsFact]
    public async Task AlreadyDispatchedReplay_IsTerminal_WhileAnInFlightRecord_HoldsTheWatermark()
    {
        await ResetAsync();
        var source = Source(5);
        var first = await RunAsync(new RecordingHistory(NewRepo()), source, OrgA, ConnectorA1);
        first.Models.Single().Status.Should().Be("success");
        (await ReadStateAsync(OrgA, ConnectorA1)).LastSeen.Should().Be(Src(At(5)));

        source.Put(Model, 6, At(6));
        source.Put(Model, 7, At(7));
        var other = await NewRepo().AcquireSyncedRecordClaimAsync(
            OrgA, ConnectorA1, Model, "6", KeyFor(source, 6, OrgA, ConnectorA1), Guid.NewGuid(), OdooClaimLease.Duration);
        other.IsAcquired.Should().BeTrue("another live worker owns record 6");

        var ingest = new RecordingIngest();
        var second = await RunAsync(new RecordingHistory(NewRepo()), source, OrgA, ConnectorA1, ingest);

        ingest.PostedIds().Should().Equal("7");
        second.Models.Single().DuplicatesSkipped.Should().Be(5, "the replayed versions are terminal duplicates");
        second.TotalInFlight.Should().Be(1);
        second.Models.Single().Status.Should().Be("partial_success");
        (await ReadStateAsync(OrgA, ConnectorA1)).LastSeen.Should().Be(Src(At(5)),
            "record 7 dispatched, but the watermark may not pass the in-flight record's second");
    }

    [RequiresBothRlsConnectionsFact]
    public async Task AnotherTenantsSync_WritesOnlyItsOwnState_AndCannotAdvanceThisOne()
    {
        await ResetAsync();
        await RunAsync(new RecordingHistory(NewRepo()), Source(5), OrgA, ConnectorA1);
        var before = await ReadStateAsync(OrgA, ConnectorA1);

        await RunAsync(new RecordingHistory(NewRepo()), Source(9), OrgB, ConnectorA1);

        (await ReadStateAsync(OrgA, ConnectorA1)).Should().Be(before, "org B's run never touched org A's row");
        (await ReadStateAsync(OrgB, ConnectorA1)).LastSeen.Should().Be(Src(At(9)));

        // A watermark write from org B's context aimed straight at org A's row reaches nothing.
        await using (var conn = await GenericPersistenceRlsFixture.OpenApiAsync(OrgB))
        await using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = @"
                UPDATE odoo_model_sync_state SET last_seen_write_date = '2099-01-01 00:00:00', version = version + 1
                 WHERE organization_id = @org AND connector_id = @connector AND model_name = @model";
            cmd.Parameters.AddWithValue("org", Guid.Parse(OrgA));
            cmd.Parameters.AddWithValue("connector", ConnectorA1);
            cmd.Parameters.AddWithValue("model", Model);
            (await cmd.ExecuteNonQueryAsync()).Should().Be(0);
        }
        (await ReadStateAsync(OrgA, ConnectorA1)).Should().Be(before);
    }

    [RequiresBothRlsConnectionsFact]
    public async Task TheSameOrganizationsOtherConnector_KeepsItsOwnWatermark()
    {
        await ResetAsync();
        await RunAsync(new RecordingHistory(NewRepo()), Source(5), OrgA, ConnectorA1);
        var a1 = await ReadStateAsync(OrgA, ConnectorA1);

        await RunAsync(new RecordingHistory(NewRepo()), Source(12), OrgA, ConnectorA2);

        (await ReadStateAsync(OrgA, ConnectorA1)).Should().Be(a1);
        (await ReadStateAsync(OrgA, ConnectorA2)).LastSeen.Should().Be(Src(At(12)));
    }

    // ── Fixture ───────────────────────────────────────────────────────────────

    private static StatefulOdooSource Source(int records)
    {
        var source = new StatefulOdooSource();
        for (var i = 1; i <= records; i++) source.Put(Model, i, At(i));
        return source;
    }

    private static async Task<MultiModelSyncOutcome> RunAsync(
        IOdooSyncHistoryRepository history, StatefulOdooSource source, string org, Guid connector,
        RecordingIngest? ingest = null)
    {
        var runId = await history.StartRunAsync(connector, org, "real");
        return await new OdooModelSyncOrchestrator(
                history, new FixedDiscovery(null),
                OdooSyncDispatchHarness.Real(ingest ?? new RecordingIngest()),
                NullLogger<OdooModelSyncOrchestrator>.Instance, new ManualClock())
            .RunAsync(runId, connector, org, source, 7, "fixture-key", "db", null, null, ConnectorRequestProvenance.System, TestEventTypeFences.One,
                CancellationToken.None);
    }

    private static PostgresOdooSyncHistoryRepository NewRepo() =>
        new(new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:Postgres"] = RlsHarnessEnvironment.ApiConnectionString,
            })
            .Build());

    private static string KeyFor(StatefulOdooSource source, int id, string org, Guid connector)
    {
        OdooAdapterRegistry.TryGet(Model, out var adapter).Should().BeTrue();
        var mapped = adapter!.MapRecord(source.Get(Model, id), connector.ToString(), org, null, null)!;
        var input = $"{org}:{connector}:odoo:{Model}:{mapped.RecordId}:{mapped.EventType}:{mapped.WriteDate}";
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(input))).ToLowerInvariant();
    }

    private static async Task ResetAsync()
    {
        await using var conn = await GenericPersistenceRlsFixture.OpenAdminAsync();
        foreach (var sql in new[]
                 {
                     "DELETE FROM odoo_synced_records WHERE organization_id = ANY(@orgs)",
                     "DELETE FROM odoo_model_sync_state WHERE organization_id = ANY(@orgs)",
                     "DELETE FROM odoo_sync_runs WHERE organization_id = ANY(@orgs)",
                 })
        {
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = sql;
            cmd.Parameters.AddWithValue("orgs", new[] { Guid.Parse(OrgA), Guid.Parse(OrgB) });
            await cmd.ExecuteNonQueryAsync();
        }
    }

    private static async Task<(string? LastSeen, long Version)> ReadStateAsync(string org, Guid connector)
    {
        await using var conn = await GenericPersistenceRlsFixture.OpenAdminAsync();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = @"
            SELECT last_seen_write_date, version FROM odoo_model_sync_state
             WHERE organization_id = @org AND connector_id = @connector AND model_name = @model";
        cmd.Parameters.AddWithValue("org", Guid.Parse(org));
        cmd.Parameters.AddWithValue("connector", connector);
        cmd.Parameters.AddWithValue("model", Model);
        await using var reader = await cmd.ExecuteReaderAsync();
        if (!await reader.ReadAsync()) return (null, 0);
        return (reader.IsDBNull(0) ? null : reader.GetString(0), reader.GetInt64(1));
    }

    private static async Task<string?> ReadStateStatusAsync(string org, Guid connector)
    {
        await using var conn = await GenericPersistenceRlsFixture.OpenAdminAsync();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = @"
            SELECT status FROM odoo_model_sync_state
             WHERE organization_id = @org AND connector_id = @connector AND model_name = @model";
        cmd.Parameters.AddWithValue("org", Guid.Parse(org));
        cmd.Parameters.AddWithValue("connector", connector);
        cmd.Parameters.AddWithValue("model", Model);
        return (string?)await cmd.ExecuteScalarAsync();
    }

    private static async Task<List<string>> ReadModelRunStatusesAsync(string org, Guid connector)
    {
        await using var conn = await GenericPersistenceRlsFixture.OpenAdminAsync();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = @"
            SELECT status FROM odoo_sync_run_models
             WHERE organization_id = @org AND connector_id = @connector AND model_name = @model ORDER BY id";
        cmd.Parameters.AddWithValue("org", Guid.Parse(org));
        cmd.Parameters.AddWithValue("connector", connector);
        cmd.Parameters.AddWithValue("model", Model);
        var statuses = new List<string>();
        await using var reader = await cmd.ExecuteReaderAsync();
        while (await reader.ReadAsync()) statuses.Add(reader.GetString(0));
        return statuses;
    }

    private static async Task<Dictionary<string, string>> ReadClaimStatusesAsync(string org)
    {
        await using var conn = await GenericPersistenceRlsFixture.OpenAdminAsync();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT idempotency_key, status FROM odoo_synced_records WHERE organization_id = @org";
        cmd.Parameters.AddWithValue("org", Guid.Parse(org));
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        await using var reader = await cmd.ExecuteReaderAsync();
        while (await reader.ReadAsync()) result[reader.GetString(0)] = reader.GetString(1);
        return result;
    }

    /// <summary>
    /// Delegates every member to the real repository. It only RECORDS the two watermark primitives and can run a
    /// competing action immediately before one — the statements themselves are the database's.
    /// </summary>
    private sealed class RecordingHistory(PostgresOdooSyncHistoryRepository inner, List<RecordingHistory.Write>? shared = null)
        : IOdooSyncHistoryRepository
    {
        public sealed record Write(string Kind, long? ExpectedVersion, string? LastSeen, long? Result);

        public List<Write> Writes { get; } = shared ?? [];
        public Func<Task>? BeforeWrite { get; set; }
        public Func<Write, Task>? AfterWrite { get; set; }
        public Func<Task>? AfterStateRead { get; set; }

        public async Task<long?> TryInsertModelSyncStateAsync(string organizationId, Guid connectorId, string modelName,
            OdooModelStateWrite write, CancellationToken ct = default)
        {
            if (BeforeWrite is { } hook) await hook();
            var result = await inner.TryInsertModelSyncStateAsync(organizationId, connectorId, modelName, write, ct);
            var recorded = new Write("insert", null, write.LastSeenWriteDate, result);
            lock (Writes) Writes.Add(recorded);
            if (AfterWrite is { } after) await after(recorded);
            return result;
        }

        public async Task<long?> TryAdvanceModelSyncStateAsync(string organizationId, Guid connectorId, string modelName,
            long expectedVersion, OdooModelStateWrite write, CancellationToken ct = default)
        {
            if (BeforeWrite is { } hook) await hook();
            var result = await inner.TryAdvanceModelSyncStateAsync(organizationId, connectorId, modelName, expectedVersion, write, ct);
            var recorded = new Write("advance", expectedVersion, write.LastSeenWriteDate, result);
            lock (Writes) Writes.Add(recorded);
            if (AfterWrite is { } after) await after(recorded);
            return result;
        }

        public Task<Guid> StartRunAsync(Guid connectorId, string organizationId, string mode, string trigger = "manual", CancellationToken ct = default)
            => inner.StartRunAsync(connectorId, organizationId, mode, trigger, ct);
        public Task FinishRunAsync(Guid syncRunId, string organizationId, string status, int recordsFetched, int eventsDispatched,
            int duplicatesSkipped, int failedRecords, string? errorMessage, CancellationToken ct = default)
            => inner.FinishRunAsync(syncRunId, organizationId, status, recordsFetched, eventsDispatched, duplicatesSkipped, failedRecords, errorMessage, ct);
        public Task<OdooClaimAcquisition> AcquireSyncedRecordClaimAsync(string organizationId, Guid connectorId, string recordModel,
            string recordId, string idempotencyKey, Guid candidateClaimToken, TimeSpan lease, CancellationToken ct = default)
            => inner.AcquireSyncedRecordClaimAsync(organizationId, connectorId, recordModel, recordId, idempotencyKey, candidateClaimToken, lease, ct);
        public Task<bool> MarkDispatchedAsync(string organizationId, Guid connectorId, string idempotencyKey, Guid claimToken, CancellationToken ct = default)
            => inner.MarkDispatchedAsync(organizationId, connectorId, idempotencyKey, claimToken, ct);
        public Task<bool> MarkDispatchFailedAsync(string organizationId, Guid connectorId, string idempotencyKey, Guid claimToken, CancellationToken ct = default)
            => inner.MarkDispatchFailedAsync(organizationId, connectorId, idempotencyKey, claimToken, ct);
        public Task<OdooClaimState> GetSyncedRecordClaimStateAsync(string organizationId, Guid connectorId, string idempotencyKey, CancellationToken ct = default)
            => inner.GetSyncedRecordClaimStateAsync(organizationId, connectorId, idempotencyKey, ct);
        public Task<IReadOnlyList<OdooSyncRun>> GetHistoryPageAsync(string organizationId, Guid connectorId, int fetchLimit,
            DateTimeOffset? cursorStartedAt, Guid? cursorSyncRunId, CancellationToken ct = default)
            => inner.GetHistoryPageAsync(organizationId, connectorId, fetchLimit, cursorStartedAt, cursorSyncRunId, ct);
        public Task<DateTimeOffset?> GetLastSuccessfulModelSyncAtAsync(string organizationId, Guid connectorId, string modelName, CancellationToken ct = default)
            => inner.GetLastSuccessfulModelSyncAtAsync(organizationId, connectorId, modelName, ct);
        public Task SaveModelRunsAsync(IReadOnlyList<OdooSyncRunModel> modelRuns, CancellationToken ct = default)
            => inner.SaveModelRunsAsync(modelRuns, ct);
        public Task<IReadOnlyDictionary<Guid, (int RecordsFetchedToday, int DuplicatesSkippedToday)>> GetTodaySyncTotalsGroupedAsync(string organizationId, CancellationToken ct = default)
            => inner.GetTodaySyncTotalsGroupedAsync(organizationId, ct);
        public async Task<OdooModelSyncState?> GetModelSyncStateAsync(string organizationId, Guid connectorId, string modelName, CancellationToken ct = default)
        {
            var state = await inner.GetModelSyncStateAsync(organizationId, connectorId, modelName, ct);
            if (AfterStateRead is { } hook) await hook();
            return state;
        }
        public Task<int> ClearSyncStateForModelsAsync(string organizationId, Guid connectorId, IReadOnlyList<string> modelNames, CancellationToken ct = default)
            => inner.ClearSyncStateForModelsAsync(organizationId, connectorId, modelNames, ct);
    }
}
