using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Npgsql;
using OrqentraApi.Connectors.Odoo;

namespace OrqentraApi.Tests.Tenancy;

/// <summary>
/// ITEM 11, O1a — ODOO STATE OWNERSHIP, AGAINST REAL POSTGRESQL, AS THE RESTRICTED ROLE.
///
/// Nothing here is provable in memory. The claim acquisition is one INSERT … ON CONFLICT … DO UPDATE …
/// WHERE whose outcome PostgreSQL decides under a row lock; the lease compares against the database clock;
/// the state compare-and-set and the reset transaction are properties of real connections racing. Every
/// assertion runs as orqentra_api (session_user = current_user, not superuser, not BYPASSRLS). Seeding and
/// raw inspection run as the admin connection, because they create and read other tenants' rows.
/// </summary>
[Collection(RealPostgresCollection.Name)]
public sealed class OdooStateOwnershipRlsTests
{
    private const string OrgA = "0d1a0000-0000-4000-8000-0000000000a1";
    private const string OrgB = "0d1b0000-0000-4000-8000-0000000000b2";
    private static readonly Guid ConnectorA1 = new("0d1c0000-0000-4000-8000-0000000000a1");
    private static readonly Guid ConnectorA2 = new("0d1c0000-0000-4000-8000-0000000000a2");
    private static readonly Guid ConnectorB1 = new("0d1c0000-0000-4000-8000-0000000000b1");
    private const string Model = "sale.order";

    private static readonly TimeSpan Lease = OdooClaimLease.Duration;

    [RequiresRlsTestDatabaseFact]
    public async Task TheHarnessRole_IsGenuinelySubjectToRowLevelSecurity()
        => await GenericPersistenceRlsFixture.AssertRestrictedRoleAsync();

    // ══ MODEL STATE: version-fenced ═════════════════════════════════════════

    [RequiresBothRlsConnectionsFact]
    public async Task TwoFirstWriters_ProduceExactlyOneVersionOneRow()
    {
        await ResetAsync();

        var results = await Task.WhenAll(
            NewRepo().TryInsertModelSyncStateAsync(OrgA, ConnectorA1, Model, Write("success")),
            NewRepo().TryInsertModelSyncStateAsync(OrgA, ConnectorA1, Model, Write("success")));

        results.Count(v => v == 1).Should().Be(1, "exactly one first writer may create the row");
        results.Count(v => v is null).Should().Be(1, "the loser learns it lost and must not fall back to an update");
        (await ReadVersionAsync(ConnectorA1, Model)).Should().Be(1);
    }

    [RequiresBothRlsConnectionsFact]
    public async Task TwoReadersOfTheSameVersion_ProduceExactlyOneCasWinner()
    {
        await ResetAsync();
        var repo = NewRepo();
        (await repo.TryInsertModelSyncStateAsync(OrgA, ConnectorA1, Model, Write("success"))).Should().Be(1);
        var read = await repo.GetModelSyncStateAsync(OrgA, ConnectorA1, Model);
        read!.Version.Should().Be(1);

        var results = await Task.WhenAll(
            NewRepo().TryAdvanceModelSyncStateAsync(OrgA, ConnectorA1, Model, read.Version, Write("success")),
            NewRepo().TryAdvanceModelSyncStateAsync(OrgA, ConnectorA1, Model, read.Version, Write("partial_success")));

        results.Count(v => v == 2).Should().Be(1, "one writer advanced the version it read");
        results.Count(v => v is null).Should().Be(1, "the other lost its compare-and-set — no last-writer-wins");
        (await ReadVersionAsync(ConnectorA1, Model)).Should().Be(2);
    }

    [RequiresBothRlsConnectionsFact]
    public async Task TheVersion_OnlyMovesForward_AndAnOldVersionCanNeverWrite()
    {
        await ResetAsync();
        var repo = NewRepo();
        var v = (await repo.TryInsertModelSyncStateAsync(OrgA, ConnectorA1, Model, Write("success")))!.Value;

        for (var i = 0; i < 3; i++)
        {
            var next = await repo.TryAdvanceModelSyncStateAsync(OrgA, ConnectorA1, Model, v, Write("success"));
            next.Should().Be(v + 1);
            v = next!.Value;
        }

        (await repo.TryAdvanceModelSyncStateAsync(OrgA, ConnectorA1, Model, 2, Write("success")))
            .Should().BeNull("a stale generation can never commit");
        (await ReadVersionAsync(ConnectorA1, Model)).Should().Be(4, "and the version never regressed");
    }

    [RequiresBothRlsConnectionsFact]
    public async Task AResetTombstone_InvalidatesAVersionAWorkerAlreadyRead()
    {
        await ResetAsync();
        var worker = NewRepo();
        await worker.TryInsertModelSyncStateAsync(OrgA, ConnectorA1, Model, Write("success", lastSeen: "2026-01-01 00:00:00"));
        var read = await worker.GetModelSyncStateAsync(OrgA, ConnectorA1, Model);

        await NewRepo().ClearSyncStateForModelsAsync(OrgA, ConnectorA1, [Model]);

        (await worker.TryAdvanceModelSyncStateAsync(OrgA, ConnectorA1, Model, read!.Version, Write("success", lastSeen: "2026-02-01 00:00:00")))
            .Should().BeNull("the reset moved the version, so the pre-reset reader must lose");

        var after = await worker.GetModelSyncStateAsync(OrgA, ConnectorA1, Model);
        after!.Status.Should().Be(OdooModelStateStatus.Reset);
        after.Version.Should().Be(read.Version + 1);
        after.LastSeenWriteDate.Should().BeNull("pre-reset progress was not recreated");
        after.LastSuccessfulSyncAt.Should().BeNull();
    }

    [RequiresBothRlsConnectionsFact]
    public async Task AWorkerThatSawNoRow_LosesItsFirstInsert_AfterAResetTombstone()
    {
        await ResetAsync();
        var worker = NewRepo();
        (await worker.GetModelSyncStateAsync(OrgA, ConnectorA1, Model)).Should().BeNull("the worker observed absence");

        await NewRepo().ClearSyncStateForModelsAsync(OrgA, ConnectorA1, [Model]);

        (await worker.TryInsertModelSyncStateAsync(OrgA, ConnectorA1, Model, Write("success", lastSeen: "2026-02-01 00:00:00")))
            .Should().BeNull("the tombstone exists, so the stale first insert conflicts and stops");

        var state = await worker.GetModelSyncStateAsync(OrgA, ConnectorA1, Model);
        state!.Version.Should().Be(1);
        state.Status.Should().Be(OdooModelStateStatus.Reset, "no fallback update overwrote the tombstone");
        state.LastSeenWriteDate.Should().BeNull();
    }

    [RequiresBothRlsConnectionsFact]
    public async Task AResetRacingAnAdvance_SerializesToEitherOrder_WithoutAba()
    {
        for (var attempt = 0; attempt < 10; attempt++)
        {
            await ResetAsync();
            var repo = NewRepo();
            await repo.TryInsertModelSyncStateAsync(OrgA, ConnectorA1, Model, Write("success"));
            var read = await repo.GetModelSyncStateAsync(OrgA, ConnectorA1, Model);

            var advance = NewRepo().TryAdvanceModelSyncStateAsync(OrgA, ConnectorA1, Model, read!.Version, Write("success", lastSeen: "2026-03-01 00:00:00"));
            var reset = NewRepo().ClearSyncStateForModelsAsync(OrgA, ConnectorA1, [Model]);
            await Task.WhenAll(advance, reset);

            var final = await repo.GetModelSyncStateAsync(OrgA, ConnectorA1, Model);
            final!.Status.Should().Be(OdooModelStateStatus.Reset, "the reset is always the last committed state");
            final.LastSeenWriteDate.Should().BeNull();

            if (advance.Result is null)
                final.Version.Should().Be(2, "reset first, then the stale advance lost");
            else
                final.Version.Should().Be(3, "advance first (v2), then the reset tombstone (v3)");
        }
    }

    [RequiresBothRlsConnectionsFact]
    public async Task TheRuntimeRole_CannotDeleteModelState()
    {
        await using var conn = await GenericPersistenceRlsFixture.OpenApiAsync(OrgA);
        await using var tx = await conn.BeginTransactionAsync();
        await using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "DELETE FROM odoo_model_sync_state WHERE false";

        var act = () => cmd.ExecuteNonQueryAsync();

        (await act.Should().ThrowAsync<PostgresException>()).Which.SqlState.Should().Be("42501",
            "a model-state row is never deleted: its version must not restart through delete and re-insert");
    }

    [RequiresBothRlsConnectionsFact]
    public async Task TheRuntimeRole_CanStillDeleteClaims_ForReset()
    {
        await using var conn = await GenericPersistenceRlsFixture.OpenApiAsync(OrgA);
        await using var tx = await conn.BeginTransactionAsync();
        await using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "DELETE FROM odoo_synced_records WHERE false";

        (await cmd.ExecuteNonQueryAsync()).Should().Be(0, "reset still needs DELETE on odoo_synced_records");
        await tx.RollbackAsync();
    }

    // ══ CLAIMS: token-fenced, lease-recovered ═══════════════════════════════

    [RequiresBothRlsConnectionsFact]
    public async Task TwoWorkersClaimingAnAbsentKey_ProduceExactlyOneOwner()
    {
        await ResetAsync();
        var key = Key("absent-race");
        var tokens = new[] { Guid.NewGuid(), Guid.NewGuid() };

        var results = await Task.WhenAll(tokens.Select(t =>
            NewRepo().AcquireSyncedRecordClaimAsync(OrgA, ConnectorA1, Model, "1", key, t, Lease)));

        results.Count(r => r.IsAcquired).Should().Be(1);
        results.Count(r => r.Status == OdooClaimAcquisitionStatus.InFlight).Should().Be(1,
            "the loser learns the record is live elsewhere, not that it is finished");
        var winner = results.Single(r => r.IsAcquired).ClaimToken!.Value;
        tokens.Should().Contain(winner);
        (await ReadClaimAsync(key)).Token.Should().Be(winner, "the committed token is the one returned");
    }

    [RequiresBothRlsConnectionsFact]
    public async Task TwoConcurrentStaleReclaimers_ProduceExactlyOneOwner()
    {
        await ResetAsync();
        var key = Key("stale-race");
        await SeedClaimAsync(OrgA, ConnectorA1, key, "claimed", Guid.NewGuid(), claimedMinutesAgo: 60);

        var results = await Task.WhenAll(
            NewRepo().AcquireSyncedRecordClaimAsync(OrgA, ConnectorA1, Model, "1", key, Guid.NewGuid(), Lease),
            NewRepo().AcquireSyncedRecordClaimAsync(OrgA, ConnectorA1, Model, "1", key, Guid.NewGuid(), Lease));

        results.Count(r => r.IsAcquired).Should().Be(1, "the row lock serializes the two reclaims");
        results.Count(r => r.Status == OdooClaimAcquisitionStatus.InFlight).Should().Be(1);
    }

    [RequiresBothRlsConnectionsFact]
    public async Task AFreshClaim_IsNotReclaimed()
    {
        await ResetAsync();
        var key = Key("fresh");
        var owner = Guid.NewGuid();
        await SeedClaimAsync(OrgA, ConnectorA1, key, "claimed", owner, claimedMinutesAgo: 1);

        var result = await NewRepo().AcquireSyncedRecordClaimAsync(OrgA, ConnectorA1, Model, "1", key, Guid.NewGuid(), Lease);

        result.Status.Should().Be(OdooClaimAcquisitionStatus.InFlight);
        (await ReadClaimAsync(key)).Token.Should().Be(owner, "a live claim is never taken over");
    }

    [RequiresBothRlsConnectionsFact]
    public async Task ADispatchedClaim_IsAlreadyDispatched_AndUntouched()
    {
        await ResetAsync();
        var key = Key("dispatched");
        await SeedClaimAsync(OrgA, ConnectorA1, key, "dispatched", null, claimedMinutesAgo: 600);

        var result = await NewRepo().AcquireSyncedRecordClaimAsync(OrgA, ConnectorA1, Model, "1", key, Guid.NewGuid(), Lease);

        result.Status.Should().Be(OdooClaimAcquisitionStatus.AlreadyDispatched);
        var row = await ReadClaimAsync(key);
        row.Status.Should().Be("dispatched");
        row.Token.Should().BeNull();
    }

    [RequiresBothRlsConnectionsFact]
    public async Task AFailedClaim_IsReacquiredWithANewToken()
    {
        await ResetAsync();
        var repo = NewRepo();
        var key = Key("failed-reacquire");
        var first = await repo.AcquireSyncedRecordClaimAsync(OrgA, ConnectorA1, Model, "1", key, Guid.NewGuid(), Lease);
        (await repo.MarkDispatchFailedAsync(OrgA, ConnectorA1, key, first.ClaimToken!.Value)).Should().BeTrue();

        var second = await repo.AcquireSyncedRecordClaimAsync(OrgA, ConnectorA1, Model, "1", key, Guid.NewGuid(), Lease);

        second.IsAcquired.Should().BeTrue("a failed record is retryable");
        second.ClaimToken.Should().NotBe(first.ClaimToken!.Value, "every acquisition is a new ownership generation");
        (await ReadClaimAsync(key)).Token.Should().Be(second.ClaimToken!.Value);
    }

    [RequiresBothRlsConnectionsFact]
    public async Task AStaleToken_CannotMarkDispatchedOrFailed_AfterAReclaim()
    {
        await ResetAsync();
        var key = Key("stale-owner");
        var staleToken = Guid.NewGuid();
        await SeedClaimAsync(OrgA, ConnectorA1, key, "claimed", staleToken, claimedMinutesAgo: 60);

        var reclaim = await NewRepo().AcquireSyncedRecordClaimAsync(OrgA, ConnectorA1, Model, "1", key, Guid.NewGuid(), Lease);
        reclaim.IsAcquired.Should().BeTrue();

        (await NewRepo().MarkDispatchedAsync(OrgA, ConnectorA1, key, staleToken)).Should().BeFalse();
        (await NewRepo().MarkDispatchFailedAsync(OrgA, ConnectorA1, key, staleToken)).Should().BeFalse();

        var row = await ReadClaimAsync(key);
        row.Status.Should().Be("claimed", "the stale owner mutated nothing");
        row.Token.Should().Be(reclaim.ClaimToken!.Value);
        (await NewRepo().GetSyncedRecordClaimStateAsync(OrgA, ConnectorA1, key)).Should().Be(OdooClaimState.Claimed);
    }

    [RequiresBothRlsConnectionsFact]
    public async Task ALegacyNullTokenClaim_IsNeverMarkable_AndInFlightInsideItsLease()
    {
        await ResetAsync();
        var key = Key("legacy-fresh");
        await SeedClaimAsync(OrgA, ConnectorA1, key, "claimed", token: null, claimedMinutesAgo: 1);

        (await NewRepo().MarkDispatchedAsync(OrgA, ConnectorA1, key, Guid.NewGuid())).Should().BeFalse();
        (await NewRepo().MarkDispatchFailedAsync(OrgA, ConnectorA1, key, Guid.NewGuid())).Should().BeFalse();
        (await NewRepo().AcquireSyncedRecordClaimAsync(OrgA, ConnectorA1, Model, "1", key, Guid.NewGuid(), Lease))
            .Status.Should().Be(OdooClaimAcquisitionStatus.InFlight);

        var row = await ReadClaimAsync(key);
        row.Status.Should().Be("claimed");
        row.Token.Should().BeNull();
    }

    [RequiresBothRlsConnectionsFact]
    public async Task ALegacyNullTokenClaim_PastItsLease_IsReclaimedWithAToken()
    {
        await ResetAsync();
        var key = Key("legacy-stale");
        await SeedClaimAsync(OrgA, ConnectorA1, key, "claimed", token: null, claimedMinutesAgo: 60);

        var result = await NewRepo().AcquireSyncedRecordClaimAsync(OrgA, ConnectorA1, Model, "1", key, Guid.NewGuid(), Lease);

        result.IsAcquired.Should().BeTrue();
        (await ReadClaimAsync(key)).Token.Should().Be(result.ClaimToken!.Value);
    }

    [RequiresBothRlsConnectionsFact]
    public async Task TerminalTransitions_ClearTheToken()
    {
        await ResetAsync();
        var repo = NewRepo();
        var dispatchedKey = Key("terminal-dispatched");
        var failedKey = Key("terminal-failed");

        var a = await repo.AcquireSyncedRecordClaimAsync(OrgA, ConnectorA1, Model, "1", dispatchedKey, Guid.NewGuid(), Lease);
        var b = await repo.AcquireSyncedRecordClaimAsync(OrgA, ConnectorA1, Model, "2", failedKey, Guid.NewGuid(), Lease);
        (await ReadClaimAsync(dispatchedKey)).Token.Should().Be(a.ClaimToken!.Value, "an acquired row carries its token");

        (await repo.MarkDispatchedAsync(OrgA, ConnectorA1, dispatchedKey, a.ClaimToken!.Value)).Should().BeTrue();
        (await repo.MarkDispatchFailedAsync(OrgA, ConnectorA1, failedKey, b.ClaimToken!.Value)).Should().BeTrue();

        (await ReadClaimAsync(dispatchedKey)).Should().Be(("dispatched", (Guid?)null));
        (await ReadClaimAsync(failedKey)).Should().Be(("failed", (Guid?)null));
    }

    // ══ RESET: one transaction ══════════════════════════════════════════════

    [RequiresBothRlsConnectionsFact]
    public async Task AReset_DeletesClaimsAndWritesTheTombstone_Together()
    {
        await ResetAsync();
        var repo = NewRepo();
        var key = Key("reset-claim");
        var other = Key("reset-other-model");
        await repo.AcquireSyncedRecordClaimAsync(OrgA, ConnectorA1, Model, "1", key, Guid.NewGuid(), Lease);
        await repo.AcquireSyncedRecordClaimAsync(OrgA, ConnectorA1, "account.move", "1", other, Guid.NewGuid(), Lease);
        await repo.TryInsertModelSyncStateAsync(OrgA, ConnectorA1, Model, Write("success", lastSeen: "2026-01-01 00:00:00"));

        var deleted = await repo.ClearSyncStateForModelsAsync(OrgA, ConnectorA1, [Model, Model]);

        deleted.Should().Be(1, "only the reset model's claims go, and a duplicated model name is harmless");
        (await ClaimExistsAsync(key)).Should().BeFalse();
        (await ClaimExistsAsync(other)).Should().BeTrue("another model's claims are untouched");
        var state = await repo.GetModelSyncStateAsync(OrgA, ConnectorA1, Model);
        state!.Status.Should().Be(OdooModelStateStatus.Reset);
        state.Version.Should().Be(2);
        state.LastSeenWriteDate.Should().BeNull();
        state.LastRunId.Should().BeNull();
    }

    [RequiresBothRlsConnectionsFact]
    public async Task AResetThatFailsBeforeCommit_LeavesClaimsAndStateExactlyAsTheyWere()
    {
        await ResetAsync();
        var repo = NewRepo();
        var key = Key("reset-rollback");
        await repo.AcquireSyncedRecordClaimAsync(OrgA, ConnectorA1, Model, "1", key, Guid.NewGuid(), Lease);
        await repo.TryInsertModelSyncStateAsync(OrgA, ConnectorA1, Model, Write("success", lastSeen: "2026-01-01 00:00:00"));

        var faulty = new PostgresOdooSyncHistoryRepository(Config())
        {
            BeforeResetCommitForTesting = _ => throw new InvalidOperationException("injected before commit"),
        };

        var act = () => faulty.ClearSyncStateForModelsAsync(OrgA, ConnectorA1, [Model]);

        await act.Should().ThrowAsync<InvalidOperationException>();
        (await ClaimExistsAsync(key)).Should().BeTrue("the claim delete rolled back with the tombstone");
        var state = await repo.GetModelSyncStateAsync(OrgA, ConnectorA1, Model);
        state!.Version.Should().Be(1, "the tombstone rolled back with the claim delete");
        state.Status.Should().Be("success");
        state.LastSeenWriteDate.Should().Be("2026-01-01 00:00:00");
    }

    // ══ TENANT / CONNECTOR ISOLATION ════════════════════════════════════════

    [RequiresBothRlsConnectionsFact]
    public async Task ACrossTenantMark_AffectsNothing_EvenWithTheRightToken()
    {
        await ResetAsync();
        var key = Key("cross-tenant-claim");
        var owned = await NewRepo().AcquireSyncedRecordClaimAsync(OrgA, ConnectorA1, Model, "1", key, Guid.NewGuid(), Lease);

        (await NewRepo().MarkDispatchedAsync(OrgB, ConnectorA1, key, owned.ClaimToken!.Value)).Should().BeFalse();
        (await NewRepo().MarkDispatchFailedAsync(OrgB, ConnectorA1, key, owned.ClaimToken!.Value)).Should().BeFalse();
        (await NewRepo().GetSyncedRecordClaimStateAsync(OrgB, ConnectorA1, key)).Should().Be(OdooClaimState.Absent,
            "another tenant cannot even see the row");

        (await ReadClaimAsync(key)).Should().Be(("claimed", (Guid?)owned.ClaimToken!.Value));
    }

    [RequiresBothRlsConnectionsFact]
    public async Task ACrossTenantAcquisition_NeverReturnsAnotherTenantsOwnership()
    {
        await ResetAsync();
        var key = Key("cross-tenant-acquire");
        await SeedClaimAsync(OrgA, ConnectorA1, key, "failed", null, claimedMinutesAgo: 60);

        // The idempotency key is a global primary key, so a second tenant presenting the SAME key conflicts
        // with a row its RLS context cannot see. PostgreSQL must refuse rather than hand over ownership.
        var act = () => NewRepo().AcquireSyncedRecordClaimAsync(OrgB, ConnectorA1, Model, "1", key, Guid.NewGuid(), Lease);

        await act.Should().ThrowAsync<PostgresException>();
        (await ReadClaimAsync(key)).Should().Be(("failed", (Guid?)null), "org A's row is untouched");
    }

    [RequiresBothRlsConnectionsFact]
    public async Task ACrossTenantStateWrite_AffectsNothing()
    {
        await ResetAsync();
        await NewRepo().TryInsertModelSyncStateAsync(OrgA, ConnectorA1, Model, Write("success"));

        (await NewRepo().GetModelSyncStateAsync(OrgB, ConnectorA1, Model)).Should().BeNull();
        (await NewRepo().TryAdvanceModelSyncStateAsync(OrgB, ConnectorA1, Model, 1, Write("success"))).Should().BeNull();
        (await NewRepo().ClearSyncStateForModelsAsync(OrgB, ConnectorA1, [Model])).Should().Be(0);

        (await ReadVersionAsync(ConnectorA1, Model)).Should().Be(1, "org A's state is unchanged by org B");
    }

    [RequiresBothRlsConnectionsFact]
    public async Task TheSameOrganizationsOtherConnector_IsIsolated()
    {
        await ResetAsync();
        var key = Key("sibling-connector");
        var owned = await NewRepo().AcquireSyncedRecordClaimAsync(OrgA, ConnectorA1, Model, "1", key, Guid.NewGuid(), Lease);
        await NewRepo().TryInsertModelSyncStateAsync(OrgA, ConnectorA1, Model, Write("success"));

        (await NewRepo().MarkDispatchedAsync(OrgA, ConnectorA2, key, owned.ClaimToken!.Value)).Should().BeFalse(
            "RLS cannot separate two connectors of one tenant; the connector predicate must");
        (await NewRepo().TryAdvanceModelSyncStateAsync(OrgA, ConnectorA2, Model, 1, Write("success"))).Should().BeNull();
        (await NewRepo().GetModelSyncStateAsync(OrgA, ConnectorA2, Model)).Should().BeNull();

        (await ReadClaimAsync(key)).Token.Should().Be(owned.ClaimToken!.Value);
        (await ReadVersionAsync(ConnectorA1, Model)).Should().Be(1);
    }

    // ══ THE PRODUCTION WRITER: SaveModelRunsAsync, end to end ═══════════════
    //
    // SaveModelRunsAsync upserts the per-model result into odoo_sync_run_models and only then writes the
    // version-fenced model state. The upsert's ON CONFLICT needs SELECT on its conflict target, and from the
    // 2026-08-17 runtime-role cutover until O1a the grant lacked it: every call was refused before the state
    // write, while the state primitives above all passed. These tests drive the real method as orqentra_api so
    // the whole chain has to work.

    [RequiresBothRlsConnectionsFact]
    public async Task SaveModelRuns_WritesStateThroughTheVersionFence_AndCarriesTheCursorThrough()
    {
        await ResetAsync();
        var repo = NewRepo();

        var first = await repo.StartRunAsync(ConnectorA1, OrgA, "real");
        await repo.SaveModelRunsAsync([ModelRun(first, "success", await ReadOwnershipAsync(ConnectorA1))]);
        (await ReadRunModelAsync(first)).Should().Be((1, OrgA, ConnectorA1, "success", 1, 1, 0),
            "the per-model result is persisted before the model state");
        var created = await repo.GetModelSyncStateAsync(OrgA, ConnectorA1, Model);
        created!.Version.Should().Be(1, "the first completed run inserts version 1");
        created.Status.Should().Be("success");
        created.LastRunId.Should().Be(first);
        created.LastSeenWriteDate.Should().BeNull("O1a never invents a cursor");

        await SetLastSeenWriteDateAsync(ConnectorA1, Model, "2026-01-01 00:00:00");

        var second = await repo.StartRunAsync(ConnectorA1, OrgA, "real");
        await repo.SaveModelRunsAsync([ModelRun(second, "partial_success", await ReadOwnershipAsync(ConnectorA1), eventsDispatched: 0, failedRecords: 1)]);
        (await ReadRunModelAsync(second)).Should().Be((1, OrgA, ConnectorA1, "partial_success", 1, 0, 1));
        var advanced = await repo.GetModelSyncStateAsync(OrgA, ConnectorA1, Model);
        advanced!.Version.Should().Be(2, "a later run advances exactly the generation it owns");
        advanced.Status.Should().Be("partial_success");
        advanced.LastRunId.Should().Be(second);
        advanced.LastSeenWriteDate.Should().Be("2026-01-01 00:00:00", "the stored cursor is carried through untouched");

        var failed = await repo.StartRunAsync(ConnectorA1, OrgA, "real");
        await repo.SaveModelRunsAsync([ModelRun(failed, "failed", await ReadOwnershipAsync(ConnectorA1), eventsDispatched: 0)]);
        (await ReadRunModelAsync(failed)).Status.Should().Be("failed", "a failed model's result is still recorded");
        (await ReadVersionAsync(ConnectorA1, Model)).Should().Be(2, "a run that did not complete writes no model state");
    }

    [RequiresBothRlsConnectionsFact]
    public async Task SaveModelRuns_ForTheSameRunAndModel_TakesTheUpsertBranch_AndAdvancesTheVersion()
    {
        await ResetAsync();
        var repo = NewRepo();
        var run = await repo.StartRunAsync(ConnectorA1, OrgA, "real");

        await repo.SaveModelRunsAsync([ModelRun(run, "partial_success", await ReadOwnershipAsync(ConnectorA1), eventsDispatched: 0, failedRecords: 1)]);
        (await ReadRunModelAsync(run)).Should().Be((1, OrgA, ConnectorA1, "partial_success", 1, 0, 1));

        // The same (sync_run_id, model_name) again: the INSERT conflicts and the DO UPDATE branch runs.
        await repo.SaveModelRunsAsync([ModelRun(run, "success", await ReadOwnershipAsync(ConnectorA1))]);

        (await ReadRunModelAsync(run)).Should().Be((1, OrgA, ConnectorA1, "success", 1, 1, 0),
            "one row per run and model, updated in place");
        var state = await repo.GetModelSyncStateAsync(OrgA, ConnectorA1, Model);
        state!.Version.Should().Be(2, "each completed save advances the generation it owns");
        state.Status.Should().Be("success");
        state.LastSeenWriteDate.Should().BeNull();
    }

    [RequiresBothRlsConnectionsFact]
    public async Task ASaveRacingAReset_NeverResurrectsThePreResetCursor()
    {
        for (var attempt = 0; attempt < 10; attempt++)
        {
            await ResetAsync();
            var repo = NewRepo();
            await repo.SaveModelRunsAsync([ModelRun(await repo.StartRunAsync(ConnectorA1, OrgA, "real"), "success", OdooModelStateOwnership.Absent)]);
            await SetLastSeenWriteDateAsync(ConnectorA1, Model, "2026-03-01 00:00:00");
            var racing = await repo.StartRunAsync(ConnectorA1, OrgA, "real");
            var owned = await ReadOwnershipAsync(ConnectorA1);   // what the racing run owned when it started

            await Task.WhenAll(
                NewRepo().SaveModelRunsAsync([ModelRun(racing, "success", owned)]),
                NewRepo().ClearSyncStateForModelsAsync(OrgA, ConnectorA1, [Model]));

            (await ReadRunModelAsync(racing)).Count.Should().Be(1, "the per-model result is recorded whatever the order");
            var final = await repo.GetModelSyncStateAsync(OrgA, ConnectorA1, Model);
            final!.LastSeenWriteDate.Should().BeNull("whatever the order, the pre-reset cursor must not survive");
            final.Status.Should().Be(OdooModelStateStatus.Reset,
                "the save never adopts the tombstone's generation: it committed before the reset, or lost to it");
            final.Version.Should().BeOneOf(new[] { 2L, 3L },
                "either the save lost its compare-and-set to the reset (v2) or committed before it (v3)");
        }
    }

    [RequiresBothRlsConnectionsFact]
    public async Task SaveModelRuns_WithoutAnOwnedGeneration_WritesHistoryOnly_AndNeverReacquiresTheState()
    {
        await ResetAsync();
        var repo = NewRepo();
        var first = await repo.StartRunAsync(ConnectorA1, OrgA, "real");
        await repo.SaveModelRunsAsync([ModelRun(first, "success", OdooModelStateOwnership.Absent)]);
        await SetLastSeenWriteDateAsync(ConnectorA1, Model, "2026-02-01 00:00:00");
        var before = await repo.GetModelSyncStateAsync(OrgA, ConnectorA1, Model);
        before!.Version.Should().Be(1);

        // Lost, and no ownership at all (only reachable by defeating the non-nullable contract), on an existing row
        // and on a model with no row. Each must write its history and nothing else — no read, no adopted version.
        foreach (var (label, ownership) in new[] { ("lost", OdooModelStateOwnership.Lost), ("none", null!) })
        {
            var run = await repo.StartRunAsync(ConnectorA1, OrgA, "real");
            await repo.SaveModelRunsAsync([ModelRun(run, "success", ownership)]);
            (await ReadRunModelAsync(run)).Should().Be((1, OrgA, ConnectorA1, "success", 1, 1, 0),
                "the {0} run's per-model history is still recorded", label);
            (await repo.GetModelSyncStateAsync(OrgA, ConnectorA1, Model)).Should().BeEquivalentTo(before,
                "the {0} run neither re-read nor advanced the existing generation", label);

            var absentRun = await repo.StartRunAsync(ConnectorA2, OrgA, "real");
            await repo.SaveModelRunsAsync([ModelRun(absentRun, "success", ownership, connectorId: ConnectorA2)]);
            (await ReadRunModelAsync(absentRun)).Should().Be((1, OrgA, ConnectorA2, "success", 1, 1, 0));
            (await repo.GetModelSyncStateAsync(OrgA, ConnectorA2, Model)).Should().BeNull(
                "the {0} run did not claim the absence it never observed", label);
        }
    }

    // ══ odoo_sync_run_models: the privilege its writer needs, and the read boundary it opens ═════

    [RequiresBothRlsConnectionsFact]
    public async Task TheRunModelUpsert_NeedsSelect_WhichThePlainInsertDoesNot()
    {
        await ResetAsync();
        var run = await NewRepo().StartRunAsync(ConnectorA1, OrgA, "real");

        await using var conn = await GenericPersistenceRlsFixture.OpenApiAsync(OrgA);
        await using (var who = conn.CreateCommand())
        {
            who.CommandText = @"
                SELECT session_user = 'orqentra_api' AND current_user = 'orqentra_api',
                       has_table_privilege('odoo_sync_run_models', 'SELECT'),
                       has_table_privilege('odoo_sync_run_models', 'INSERT'),
                       has_table_privilege('odoo_sync_run_models', 'UPDATE'),
                       has_table_privilege('odoo_sync_run_models', 'DELETE')";
            await using var reader = await who.ExecuteReaderAsync();
            (await reader.ReadAsync()).Should().BeTrue();
            reader.GetBoolean(0).Should().BeTrue("the proof must run as the runtime role itself");
            reader.GetBoolean(1).Should().BeTrue(
                "ON CONFLICT DO UPDATE requires SELECT on the conflict target; without it the writer is refused (42501)");
            reader.GetBoolean(2).Should().BeTrue();
            reader.GetBoolean(3).Should().BeTrue();
            reader.GetBoolean(4).Should().BeFalse("the API never deletes run history");
        }

        await using var tx = await conn.BeginTransactionAsync();

        // The plain INSERT needs INSERT alone.
        await using (var plain = conn.CreateCommand())
        {
            plain.Transaction = tx;
            plain.CommandText = RunModelInsertSql;
            BindRunModel(plain, run, "partial_success");
            (await plain.ExecuteNonQueryAsync()).Should().Be(1);
        }

        // SaveModelRunsAsync's statement shape, conflicting with the row just written: the DO UPDATE branch.
        await using (var upsert = conn.CreateCommand())
        {
            upsert.Transaction = tx;
            upsert.CommandText = RunModelInsertSql + RunModelOnConflictSql;
            BindRunModel(upsert, run, "success");
            (await upsert.ExecuteNonQueryAsync()).Should().Be(1);
        }

        await tx.RollbackAsync();
    }

    [RequiresBothRlsConnectionsFact]
    public async Task RunModelRows_AreReadableOnlyInsideTheirOwnOrganization()
    {
        await ResetAsync();
        var runA = await NewRepo().StartRunAsync(ConnectorA1, OrgA, "real");
        var runB = await NewRepo().StartRunAsync(ConnectorB1, OrgB, "real");
        await NewRepo().SaveModelRunsAsync([ModelRun(runA, "success", OdooModelStateOwnership.Absent)]);
        await NewRepo().SaveModelRunsAsync([ModelRun(runB, "success", OdooModelStateOwnership.Absent, organizationId: OrgB, connectorId: ConnectorB1)]);

        foreach (var (org, own, foreign) in new[] { (OrgA, runA, runB), (OrgB, runB, runA) })
        {
            await using var conn = await GenericPersistenceRlsFixture.OpenApiAsync(org);
            (await ApiScalarAsync(conn, "SELECT count(*) FROM odoo_sync_run_models WHERE sync_run_id = @run", own))
                .Should().Be(1, "an organization reads its own per-model results");
            (await ApiScalarAsync(conn, "SELECT count(*) FROM odoo_sync_run_models WHERE sync_run_id = @run", foreign))
                .Should().Be(0, "another organization's row is invisible even when addressed by its exact id");
            (await ApiScalarAsync(conn, $"SELECT count(*) FROM odoo_sync_run_models WHERE organization_id <> '{Guid.Parse(org)}'"))
                .Should().Be(0, "no row of any other organization is visible at all");
        }
    }

    [RequiresBothRlsConnectionsFact]
    public async Task RunModelRows_WithNoTenantContext_AreInvisible()
    {
        await ResetAsync();
        var run = await NewRepo().StartRunAsync(ConnectorA1, OrgA, "real");
        await NewRepo().SaveModelRunsAsync([ModelRun(run, "success", OdooModelStateOwnership.Absent)]);
        (await ReadRunModelAsync(run)).Count.Should().Be(1, "the row exists, so zero below is a real denial");

        // Pooling off: a recycled session could carry a reset-but-defined setting, which is a different case.
        var unpooled = new NpgsqlConnectionStringBuilder(RlsHarnessEnvironment.ApiConnectionString) { Pooling = false };
        await using var conn = new NpgsqlConnection(unpooled.ConnectionString);
        await conn.OpenAsync();

        await using (var setting = conn.CreateCommand())
        {
            setting.CommandText = "SELECT current_setting('app.current_organization_id', true) IS NULL";
            ((bool)(await setting.ExecuteScalarAsync())!).Should().BeTrue("this session has no tenant context");
        }
        (await ApiScalarAsync(conn, "SELECT count(*) FROM odoo_sync_run_models")).Should().Be(0);
    }

    /// <summary>
    /// TWO BAD CONTEXTS, TWO DIFFERENT CORRECT ANSWERS — AND V040 CHANGED EXACTLY ONE OF THEM.
    ///
    /// <para>
    /// This used to loop both contexts through a single <c>22P02</c> expectation, because V024's policy
    /// cast <c>current_setting(...)::uuid</c> without <c>NULLIF</c>: an empty string and a malformed
    /// string both reached the cast and both raised. That was fail-closed but inconsistent with every
    /// other tenant table, and this test's own comment recorded normalising it as deferred debt.
    /// </para>
    ///
    /// <para>
    /// V040 (Item 11, O5) normalised the policy to the canonical
    /// <c>NULLIF(current_setting(...), '')::uuid</c> form. That INTENTIONALLY changes the empty-string
    /// branch only: <c>NULLIF</c> turns <c>''</c> into NULL, the comparison yields NULL, and the row is
    /// simply invisible — a clean zero, not an error. A malformed NON-EMPTY string is not empty, so
    /// <c>NULLIF</c> passes it straight through to the cast and it still raises <c>22P02</c>.
    /// </para>
    ///
    /// <para>
    /// The branches are therefore asserted SEPARATELY. Collapsing them again would hide a real
    /// regression in either direction: an empty context that started raising would mean the
    /// normalisation was lost, and a malformed context that started returning rows would mean the cast
    /// had been weakened into something that silently admits garbage.
    /// </para>
    /// </summary>
    [RequiresBothRlsConnectionsFact]
    public async Task RunModelRows_WithAnEmptyOrInvalidContext_FailClosed()
    {
        await ResetAsync();
        var run = await NewRepo().StartRunAsync(ConnectorA1, OrgA, "real");
        await NewRepo().SaveModelRunsAsync([ModelRun(run, "success", OdooModelStateOwnership.Absent)]);

        // POSITIVE CONTROL FIRST. The row this test is about must genuinely be there and be visible
        // under its OWN context — otherwise every "no rows" assertion below would pass against an
        // empty table and prove nothing at all.
        await using (var owner = new NpgsqlConnection(RlsHarnessEnvironment.ApiConnectionString))
        {
            await owner.OpenAsync();
            await SetContextAsync(owner, OrgA);
            (await ApiScalarAsync(owner, "SELECT count(*) FROM odoo_sync_run_models"))
                .Should().Be(1, "the fixture row must exist and be visible to its own organization");
        }

        // A — EMPTY STRING. Since V040 this denies CLEANLY: NULLIF maps '' to NULL, so the policy
        // predicate is NULL and the row is invisible. No exception, no rows.
        await using (var empty = new NpgsqlConnection(RlsHarnessEnvironment.ApiConnectionString))
        {
            await empty.OpenAsync();
            await SetContextAsync(empty, string.Empty);

            (await ApiScalarAsync(empty, "SELECT count(*) FROM odoo_sync_run_models")).Should().Be(0,
                "an empty organization context must deny cleanly with zero rows, which is what V040's " +
                "NULLIF normalisation exists to produce");
        }

        // B — MALFORMED NON-EMPTY TEXT. NULLIF does not touch it, so it still reaches ''::uuid's
        // sibling cast and still raises. This half is UNCHANGED by V040 and must stay that way.
        await using (var invalid = new NpgsqlConnection(RlsHarnessEnvironment.ApiConnectionString))
        {
            await invalid.OpenAsync();
            await SetContextAsync(invalid, "not-a-uuid");

            var act = () => ApiScalarAsync(invalid, "SELECT count(*) FROM odoo_sync_run_models");
            (await act.Should().ThrowAsync<PostgresException>(
                    "a malformed organization context must never expose rows"))
                .Which.SqlState.Should().Be("22P02",
                    "NULLIF only neutralises the EMPTY string; malformed text still fails the uuid cast");
        }

        static async Task SetContextAsync(NpgsqlConnection conn, string context)
        {
            await using var set = conn.CreateCommand();
            set.CommandText = "SELECT set_config('app.current_organization_id', @context, false)";
            set.Parameters.AddWithValue("context", context);
            await set.ExecuteNonQueryAsync();
        }
    }

    [RequiresBothRlsConnectionsFact]
    public async Task ACrossTenantUpsert_OntoAnotherTenantsRunModel_IsRefused()
    {
        await ResetAsync();
        var runA = await NewRepo().StartRunAsync(ConnectorA1, OrgA, "real");
        await NewRepo().SaveModelRunsAsync([ModelRun(runA, "success", OdooModelStateOwnership.Absent)]);

        // Org B presents org A's run id. The conflict lands on a row org B's policy cannot see.
        var act = () => NewRepo().SaveModelRunsAsync(
            [ModelRun(runA, "failed", OdooModelStateOwnership.Absent, eventsDispatched: 9, failedRecords: 9, organizationId: OrgB, connectorId: ConnectorB1)]);

        (await act.Should().ThrowAsync<PostgresException>()).Which.SqlState.Should().Be("42501",
            "the DO UPDATE branch is refused by row-level security, not silently applied");
        (await ReadRunModelAsync(runA)).Should().Be((1, OrgA, ConnectorA1, "success", 1, 1, 0), "org A's row is untouched");
        (await NewRepo().GetModelSyncStateAsync(OrgB, ConnectorB1, Model)).Should().BeNull("the refused save wrote no state");
    }

    [RequiresBothRlsConnectionsFact]
    public async Task TheSameOrganizationsOtherConnector_KeepsItsOwnRunModelRowsAndState()
    {
        await ResetAsync();
        var runA1 = await NewRepo().StartRunAsync(ConnectorA1, OrgA, "real");
        var runA2 = await NewRepo().StartRunAsync(ConnectorA2, OrgA, "real");

        await NewRepo().SaveModelRunsAsync([ModelRun(runA1, "success", await ReadOwnershipAsync(ConnectorA1))]);
        await NewRepo().SaveModelRunsAsync([ModelRun(runA2, "partial_success", await ReadOwnershipAsync(ConnectorA2), eventsDispatched: 0, failedRecords: 1, connectorId: ConnectorA2)]);
        await NewRepo().SaveModelRunsAsync([ModelRun(runA2, "success", await ReadOwnershipAsync(ConnectorA2), connectorId: ConnectorA2)]);

        // RLS is the organization boundary, so both rows are visible inside org A; the row key is the run,
        // and each run belongs to exactly one connector.
        await using (var conn = await GenericPersistenceRlsFixture.OpenApiAsync(OrgA))
        {
            (await ApiScalarAsync(conn,
                $"SELECT count(*) FROM odoo_sync_run_models WHERE sync_run_id IN ('{runA1}', '{runA2}')")).Should().Be(2);
        }
        (await ReadRunModelAsync(runA1)).Should().Be((1, OrgA, ConnectorA1, "success", 1, 1, 0),
            "upserting the sibling connector's run never touched this one");
        (await ReadRunModelAsync(runA2)).Should().Be((1, OrgA, ConnectorA2, "success", 1, 1, 0));

        var a1 = await NewRepo().GetModelSyncStateAsync(OrgA, ConnectorA1, Model);
        var a2 = await NewRepo().GetModelSyncStateAsync(OrgA, ConnectorA2, Model);
        (a1!.Version, a1.LastRunId).Should().Be((1L, (Guid?)runA1));
        (a2!.Version, a2.LastRunId).Should().Be((2L, (Guid?)runA2), "each connector's model state advances on its own");
    }

    // ── Fixture ───────────────────────────────────────────────────────────────

    private static IConfiguration Config() =>
        new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:Postgres"] = RlsHarnessEnvironment.ApiConnectionString,
            })
            .Build();

    /// <summary>A FRESH instance each call, so a concurrency test really races separate connections.</summary>
    private static PostgresOdooSyncHistoryRepository NewRepo() => new(Config());

    private static OdooModelStateWrite Write(string status, string? lastSeen = null)
        => new(DateTimeOffset.UtcNow, lastSeen, Guid.NewGuid(), status);

    /// <summary>A per-model result. The generation it owns is always explicit, exactly as the orchestrator passes it.</summary>
    private static OdooSyncRunModel ModelRun(
        Guid syncRunId, string status, OdooModelStateOwnership ownership, int eventsDispatched = 1, int failedRecords = 0,
        string organizationId = OrgA, Guid? connectorId = null)
        => new(syncRunId, organizationId, connectorId ?? ConnectorA1, Model, status,
               RecordsFetched: 1, EventsDispatched: eventsDispatched, DuplicatesSkipped: 0, FailedRecords: failedRecords,
               SkippedReason: null, StartedAt: DateTimeOffset.UtcNow, FinishedAt: DateTimeOffset.UtcNow, Error: null,
               StateOwnership: ownership);

    /// <summary>What a run owns after the orchestrator's execution-start read: the absence, or the version read.</summary>
    private static async Task<OdooModelStateOwnership> ReadOwnershipAsync(Guid connectorId)
        => await NewRepo().GetModelSyncStateAsync(OrgA, connectorId, Model) is { } state
            ? OdooModelStateOwnership.AtVersion(state.Version, state.LastSeenWriteDate)
            : OdooModelStateOwnership.Absent;

    // Mirrors the statement in PostgresOdooSyncHistoryRepository.SaveModelRunsAsync, which the end-to-end
    // tests above execute for real; this copy exists only to show the INSERT and ON CONFLICT halves apart.
    private const string RunModelInsertSql = @"
        INSERT INTO odoo_sync_run_models
            (sync_run_id, organization_id, connector_id, model_name,
             status, records_fetched, events_dispatched, duplicates_skipped,
             failed_records, skipped_reason, started_at, finished_at, error)
        VALUES
            (@run_id, @org_id, @connector_id, @model_name,
             @status, 1, 1, 0, 0, NULL, NOW(), NOW(), NULL)";

    private const string RunModelOnConflictSql = @"
        ON CONFLICT (sync_run_id, model_name) DO UPDATE SET
            status             = EXCLUDED.status,
            records_fetched    = EXCLUDED.records_fetched,
            events_dispatched  = EXCLUDED.events_dispatched,
            duplicates_skipped = EXCLUDED.duplicates_skipped,
            failed_records     = EXCLUDED.failed_records,
            skipped_reason     = EXCLUDED.skipped_reason,
            finished_at        = EXCLUDED.finished_at,
            error              = EXCLUDED.error";

    private static void BindRunModel(NpgsqlCommand cmd, Guid syncRunId, string status)
    {
        cmd.Parameters.AddWithValue("run_id", syncRunId);
        cmd.Parameters.AddWithValue("org_id", Guid.Parse(OrgA));
        cmd.Parameters.AddWithValue("connector_id", ConnectorA1);
        cmd.Parameters.AddWithValue("model_name", Model);
        cmd.Parameters.AddWithValue("status", status);
    }

    private static async Task<long> ApiScalarAsync(NpgsqlConnection conn, string sql, Guid? run = null)
    {
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        if (run is not null) cmd.Parameters.AddWithValue("run", run.Value);
        return (long)(await cmd.ExecuteScalarAsync())!;
    }

    private static string Key(string label)
    {
        var bytes = System.Security.Cryptography.SHA256.HashData(
            System.Text.Encoding.UTF8.GetBytes($"o1a-fixture:{label}"));
        return Convert.ToHexString(bytes).ToLowerInvariant();
    }

    /// <summary>Clears only this suite's rows, as ADMIN (the runtime role holds no DELETE on model state).</summary>
    private static async Task ResetAsync()
    {
        await using var conn = await GenericPersistenceRlsFixture.OpenAdminAsync();
        foreach (var sql in new[]
                 {
                     "DELETE FROM odoo_synced_records WHERE organization_id = ANY(@orgs)",
                     "DELETE FROM odoo_model_sync_state WHERE organization_id = ANY(@orgs)",
                     // Cascades to odoo_sync_run_models.
                     "DELETE FROM odoo_sync_runs WHERE organization_id = ANY(@orgs)",
                 })
        {
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = sql;
            cmd.Parameters.AddWithValue("orgs", new[] { Guid.Parse(OrgA), Guid.Parse(OrgB) });
            await cmd.ExecuteNonQueryAsync();
        }
    }

    private static async Task SeedClaimAsync(
        string organizationId, Guid connectorId, string key, string status, Guid? token, int claimedMinutesAgo)
    {
        await using var conn = await GenericPersistenceRlsFixture.OpenAdminAsync();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = @"
            INSERT INTO odoo_synced_records
                (organization_id, connector_id, record_model, record_id, idempotency_key,
                 status, claimed_at, claim_token)
            VALUES (@org, @connector, @model, '1', @key, @status, NOW() - make_interval(mins => @ago), @token)";
        cmd.Parameters.AddWithValue("org", Guid.Parse(organizationId));
        cmd.Parameters.AddWithValue("connector", connectorId);
        cmd.Parameters.AddWithValue("model", Model);
        cmd.Parameters.AddWithValue("key", key);
        cmd.Parameters.AddWithValue("status", status);
        cmd.Parameters.AddWithValue("ago", claimedMinutesAgo);
        cmd.Parameters.Add(new NpgsqlParameter("token", NpgsqlTypes.NpgsqlDbType.Uuid) { Value = (object?)token ?? DBNull.Value });
        await cmd.ExecuteNonQueryAsync();
    }

    private static async Task<(string Status, Guid? Token)> ReadClaimAsync(string key)
    {
        await using var conn = await GenericPersistenceRlsFixture.OpenAdminAsync();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT status, claim_token FROM odoo_synced_records WHERE idempotency_key = @key";
        cmd.Parameters.AddWithValue("key", key);
        await using var reader = await cmd.ExecuteReaderAsync();
        (await reader.ReadAsync()).Should().BeTrue("the claim row must exist");
        return (reader.GetString(0), reader.IsDBNull(1) ? null : reader.GetGuid(1));
    }

    private static async Task<bool> ClaimExistsAsync(string key)
    {
        await using var conn = await GenericPersistenceRlsFixture.OpenAdminAsync();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT count(*) FROM odoo_synced_records WHERE idempotency_key = @key";
        cmd.Parameters.AddWithValue("key", key);
        return (long)(await cmd.ExecuteScalarAsync())! == 1;
    }

    /// <summary>Plants a cursor value as ADMIN, without touching the version — standing in for pre-O1a data.</summary>
    private static async Task SetLastSeenWriteDateAsync(Guid connectorId, string model, string value)
    {
        await using var conn = await GenericPersistenceRlsFixture.OpenAdminAsync();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = @"
            UPDATE odoo_model_sync_state SET last_seen_write_date = @value
             WHERE organization_id = @org AND connector_id = @connector AND model_name = @model";
        cmd.Parameters.AddWithValue("value", value);
        cmd.Parameters.AddWithValue("org", Guid.Parse(OrgA));
        cmd.Parameters.AddWithValue("connector", connectorId);
        cmd.Parameters.AddWithValue("model", model);
        (await cmd.ExecuteNonQueryAsync()).Should().Be(1);
    }

    /// <summary>The per-model result rows for one run, read raw as ADMIN.</summary>
    private static async Task<(int Count, string OrganizationId, Guid ConnectorId, string Status,
        int RecordsFetched, int EventsDispatched, int FailedRecords)> ReadRunModelAsync(Guid syncRunId)
    {
        await using var conn = await GenericPersistenceRlsFixture.OpenAdminAsync();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = @"
            SELECT count(*) OVER (), organization_id, connector_id, status,
                   records_fetched, events_dispatched, failed_records
              FROM odoo_sync_run_models
             WHERE sync_run_id = @run AND model_name = @model";
        cmd.Parameters.AddWithValue("run", syncRunId);
        cmd.Parameters.AddWithValue("model", Model);
        await using var reader = await cmd.ExecuteReaderAsync();
        if (!await reader.ReadAsync()) return (0, "", Guid.Empty, "", 0, 0, 0);
        return ((int)reader.GetInt64(0), reader.GetGuid(1).ToString(), reader.GetGuid(2), reader.GetString(3),
                reader.GetInt32(4), reader.GetInt32(5), reader.GetInt32(6));
    }

    private static async Task<long> ReadVersionAsync(Guid connectorId, string model)
    {
        await using var conn = await GenericPersistenceRlsFixture.OpenAdminAsync();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = @"
            SELECT version FROM odoo_model_sync_state
             WHERE organization_id = @org AND connector_id = @connector AND model_name = @model";
        cmd.Parameters.AddWithValue("org", Guid.Parse(OrgA));
        cmd.Parameters.AddWithValue("connector", connectorId);
        cmd.Parameters.AddWithValue("model", model);
        return (long)(await cmd.ExecuteScalarAsync())!;
    }
}
