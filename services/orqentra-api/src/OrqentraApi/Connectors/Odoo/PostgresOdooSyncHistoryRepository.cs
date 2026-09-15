using Npgsql;
using NpgsqlTypes;
using OrqentraApi.Connectors.Odoo.Adapters;

namespace OrqentraApi.Connectors.Odoo;

/// <summary>
/// PostgreSQL-backed implementation of IOdooSyncHistoryRepository.
/// Mirrors the RLS pattern from PostgresConnectorRepository:
/// every query is preceded by SET app.current_organization_id = '&lt;uuid&gt;'.
/// </summary>
public sealed class PostgresOdooSyncHistoryRepository(
    IConfiguration config,
    ILogger<PostgresOdooSyncHistoryRepository>? logger = null)
    : IOdooSyncHistoryRepository
{
    /// <summary>
    /// TEST SEAM for the reset-atomicity proof: invoked inside the reset transaction after both
    /// statements have run and before COMMIT. Production never sets it. A throwing hook must leave
    /// neither the claim delete nor the tombstone committed.
    /// </summary>
    public Func<CancellationToken, Task>? BeforeResetCommitForTesting { get; init; }

    private NpgsqlConnection CreateConnection()
    {
        var cs = config.GetConnectionString("Postgres")
            ?? throw new InvalidOperationException(
                "ConnectionStrings:Postgres is not configured.");
        return new NpgsqlConnection(cs);
    }

    private static async Task SetOrgContextAsync(
        NpgsqlConnection conn, Guid orgGuid, CancellationToken ct)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = $"SET app.current_organization_id = '{orgGuid}'";
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task<Guid> StartRunAsync(
        Guid connectorId, string organizationId, string mode, string trigger = "manual",
        CancellationToken ct = default)
    {
        if (!Guid.TryParse(organizationId, out var orgGuid))
            return Guid.NewGuid();

        using var conn = CreateConnection();
        await conn.OpenAsync(ct);
        await SetOrgContextAsync(conn, orgGuid, ct);

        using var cmd = conn.CreateCommand();
        cmd.CommandText = @"
            INSERT INTO odoo_sync_runs (connector_id, organization_id, mode, trigger, status)
            VALUES (@connector_id, @org_id, @mode, @trigger, 'running')
            RETURNING sync_run_id";
        cmd.Parameters.AddWithValue("@connector_id", NpgsqlDbType.Uuid, connectorId);
        cmd.Parameters.AddWithValue("@org_id",        NpgsqlDbType.Uuid, orgGuid);
        cmd.Parameters.AddWithValue("@mode",          mode);
        cmd.Parameters.AddWithValue("@trigger",       trigger);

        var result = await cmd.ExecuteScalarAsync(ct);
        return result is Guid g ? g : Guid.NewGuid();
    }

    public async Task FinishRunAsync(
        Guid syncRunId, string organizationId, string status,
        int recordsFetched, int eventsDispatched, int duplicatesSkipped,
        int failedRecords, string? errorMessage,
        CancellationToken ct = default)
    {
        if (!Guid.TryParse(organizationId, out var orgGuid)) return;

        using var conn = CreateConnection();
        await conn.OpenAsync(ct);
        await SetOrgContextAsync(conn, orgGuid, ct);

        using var cmd = conn.CreateCommand();
        cmd.CommandText = @"
            UPDATE odoo_sync_runs SET
                finished_at        = NOW(),
                status             = @status,
                records_fetched    = @records_fetched,
                events_dispatched  = @events_dispatched,
                duplicates_skipped = @duplicates_skipped,
                failed_records     = @failed_records,
                error_message      = @error_message
            WHERE sync_run_id = @run_id AND organization_id = @org_id";

        cmd.Parameters.AddWithValue("@run_id",  NpgsqlDbType.Uuid, syncRunId);
        cmd.Parameters.AddWithValue("@org_id",  NpgsqlDbType.Uuid, orgGuid);
        cmd.Parameters.AddWithValue("@status",  status);
        cmd.Parameters.AddWithValue("@records_fetched",    recordsFetched);
        cmd.Parameters.AddWithValue("@events_dispatched",  eventsDispatched);
        cmd.Parameters.AddWithValue("@duplicates_skipped", duplicatesSkipped);
        cmd.Parameters.AddWithValue("@failed_records",     failedRecords);
        cmd.Parameters.Add(new NpgsqlParameter("@error_message",
            (object?)errorMessage ?? DBNull.Value));

        await cmd.ExecuteNonQueryAsync(ct);
    }

    // ── Dispatch claims (O1a: token-fenced, lease-recovered) ─────────────────

    /// <summary>
    /// The one reclaim rule. A failed row is retryable; a claimed row is reclaimable only once its lease
    /// has expired on the DATABASE clock. A dispatched row satisfies neither, which is what makes it
    /// terminal. Legacy claimed rows with a NULL token fall under the same lease rule.
    /// </summary>
    private const string ReclaimablePredicate = @"
        (   odoo_synced_records.status = 'failed'
         OR (odoo_synced_records.status = 'claimed'
             AND odoo_synced_records.claimed_at < NOW() - @lease) )";

    /// <inheritdoc />
    public async Task<OdooClaimAcquisition> AcquireSyncedRecordClaimAsync(
        string organizationId, Guid connectorId, string recordModel,
        string recordId, string idempotencyKey,
        Guid candidateClaimToken, TimeSpan lease,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(idempotencyKey);

        if (candidateClaimToken == Guid.Empty)
        {
            throw new ArgumentException(
                "A claim needs a real ownership token; the empty GUID would be indistinguishable from " +
                "'unset' and could match a token nobody minted.",
                nameof(candidateClaimToken));
        }

        if (lease <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(
                nameof(lease), lease,
                "A lease of zero or less makes every live claim instantly reclaimable, so two workers " +
                "could own the same record at the same moment.");
        }

        var orgGuid = RequireOrganization(organizationId);

        using var conn = CreateConnection();
        await conn.OpenAsync(ct);
        await SetOrgContextAsync(conn, orgGuid, ct);

        using var cmd = conn.CreateCommand();
        // A CONDITIONAL CONFLICT ACTION, NOT THE GENERIC "ALWAYS UPDATE" FORM, ON PURPOSE.
        //
        // Every already-dispatched record a scan meets would otherwise have its row rewritten just to be
        // told it is a duplicate, and O1b's full current-state reconciliation meets a great many of them.
        // So the update fires only when the row is reclaimable, and a losing attempt returns no row and
        // is then classified by a read. The read may observe a later state than the conflict did; every
        // answer other than "dispatched" is classified InFlight, which is the conservative reading, so the
        // race can only ever make a caller wait — never treat an unfinished record as finished.
        //
        // PostgreSQL locks the conflicting row for DO UPDATE and re-checks the WHERE clause against its
        // latest version, so two concurrent reclaimers can never both win.
        cmd.CommandText = $@"
            INSERT INTO odoo_synced_records
                (organization_id, connector_id, record_model, record_id,
                 idempotency_key, status, claimed_at, claim_token)
            VALUES
                (@org_id, @connector_id, @model, @record_id,
                 @key, 'claimed', NOW(), @claim_token)
            ON CONFLICT (idempotency_key) DO UPDATE
                SET status      = 'claimed',
                    claimed_at  = NOW(),
                    claim_token = EXCLUDED.claim_token
                WHERE {ReclaimablePredicate}
            RETURNING claim_token";

        cmd.Parameters.AddWithValue("@org_id",       NpgsqlDbType.Uuid, orgGuid);
        cmd.Parameters.AddWithValue("@connector_id", NpgsqlDbType.Uuid, connectorId);
        cmd.Parameters.AddWithValue("@model",        NpgsqlDbType.Text, recordModel);
        cmd.Parameters.AddWithValue("@record_id",    NpgsqlDbType.Text, recordId);
        cmd.Parameters.AddWithValue("@key",          NpgsqlDbType.Text, idempotencyKey);
        cmd.Parameters.AddWithValue("@claim_token",  NpgsqlDbType.Uuid, candidateClaimToken);
        cmd.Parameters.AddWithValue("@lease",        NpgsqlDbType.Interval, lease);

        var returned = await cmd.ExecuteScalarAsync(ct);
        if (returned is Guid committed)
        {
            // The committed token, read back. Equal to the candidate by construction; requiring the round
            // trip is what keeps every later mark honest if that ever stopped being true.
            return committed == candidateClaimToken
                ? OdooClaimAcquisition.Acquired(committed)
                : OdooClaimAcquisition.InFlight();
        }

        var state = await ReadClaimStateAsync(conn, orgGuid, connectorId, idempotencyKey, ct);
        return state == OdooClaimState.Dispatched
            ? OdooClaimAcquisition.AlreadyDispatched()
            : OdooClaimAcquisition.InFlight();
    }

    /// <inheritdoc />
    public Task<bool> MarkDispatchedAsync(
        string organizationId, Guid connectorId, string idempotencyKey, Guid claimToken,
        CancellationToken ct = default)
        => FencedClaimUpdateAsync(
            organizationId, connectorId, idempotencyKey, claimToken,
            "status = 'dispatched', last_synced_at = NOW(), claim_token = NULL", ct);

    /// <inheritdoc />
    public Task<bool> MarkDispatchFailedAsync(
        string organizationId, Guid connectorId, string idempotencyKey, Guid claimToken,
        CancellationToken ct = default)
        => FencedClaimUpdateAsync(
            organizationId, connectorId, idempotencyKey, claimToken,
            "status = 'failed', dispatch_failed_at = NOW(), claim_token = NULL", ct);

    /// <summary>
    /// EVERY OWNER MUTATION GOES THROUGH HERE. The token predicate is the fence: a worker whose claim was
    /// reclaimed after its lease, deleted by a reset, or already finished affects zero rows. A NULL token
    /// never equals anything, so a legacy claim is unmarkable by construction. The terminal transition
    /// clears the token, so no finished row still "belongs" to anyone.
    /// </summary>
    private async Task<bool> FencedClaimUpdateAsync(
        string organizationId, Guid connectorId, string idempotencyKey, Guid claimToken,
        string assignments, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrEmpty(idempotencyKey);
        if (claimToken == Guid.Empty)
            throw new ArgumentException("A fenced mark needs the owned claim token.", nameof(claimToken));

        var orgGuid = RequireOrganization(organizationId);

        using var conn = CreateConnection();
        await conn.OpenAsync(ct);
        await SetOrgContextAsync(conn, orgGuid, ct);

        using var cmd = conn.CreateCommand();
        cmd.CommandText = $@"
            UPDATE odoo_synced_records
               SET {assignments}
             WHERE organization_id = @org_id
               AND connector_id    = @connector_id
               AND idempotency_key = @key
               AND status          = 'claimed'
               AND claim_token     = @claim_token";
        cmd.Parameters.AddWithValue("@org_id",       NpgsqlDbType.Uuid, orgGuid);
        cmd.Parameters.AddWithValue("@connector_id", NpgsqlDbType.Uuid, connectorId);
        cmd.Parameters.AddWithValue("@key",          NpgsqlDbType.Text, idempotencyKey);
        cmd.Parameters.AddWithValue("@claim_token",  NpgsqlDbType.Uuid, claimToken);

        return await cmd.ExecuteNonQueryAsync(ct) > 0;
    }

    /// <inheritdoc />
    public async Task<OdooClaimState> GetSyncedRecordClaimStateAsync(
        string organizationId, Guid connectorId, string idempotencyKey,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(idempotencyKey);
        var orgGuid = RequireOrganization(organizationId);

        using var conn = CreateConnection();
        await conn.OpenAsync(ct);
        await SetOrgContextAsync(conn, orgGuid, ct);
        return await ReadClaimStateAsync(conn, orgGuid, connectorId, idempotencyKey, ct);
    }

    private static async Task<OdooClaimState> ReadClaimStateAsync(
        NpgsqlConnection conn, Guid orgGuid, Guid connectorId, string idempotencyKey, CancellationToken ct)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = @"
            SELECT status FROM odoo_synced_records
             WHERE organization_id = @org_id
               AND connector_id    = @connector_id
               AND idempotency_key = @key";
        cmd.Parameters.AddWithValue("@org_id",       NpgsqlDbType.Uuid, orgGuid);
        cmd.Parameters.AddWithValue("@connector_id", NpgsqlDbType.Uuid, connectorId);
        cmd.Parameters.AddWithValue("@key",          NpgsqlDbType.Text, idempotencyKey);

        return await cmd.ExecuteScalarAsync(ct) switch
        {
            null or DBNull => OdooClaimState.Absent,
            "dispatched"   => OdooClaimState.Dispatched,
            "failed"       => OdooClaimState.Failed,
            // 'claimed', and anything unrecognised, is "somebody else's and not finished" — the
            // conservative reading.
            _              => OdooClaimState.Claimed,
        };
    }

    /// <summary>
    /// An unparseable organization id must fail loudly here. The pre-O1a claim methods returned "not
    /// claimed" for it, which a caller would read as a duplicate and skip a record forever.
    /// </summary>
    private static Guid RequireOrganization(string organizationId)
        => Guid.TryParse(organizationId, out var orgGuid)
            ? orgGuid
            : throw new ArgumentException(
                "The organization id must be a GUID; odoo_synced_records is tenant-scoped.",
                nameof(organizationId));


    // GetRecentRunsAsync is RETIRED (C+1) — see IOdooSyncHistoryRepository.

    /// <summary>
    /// Cursor keyset page backing the generic connector-ID history route. See the interface doc for
    /// the has_more/fetchLimit contract. The row-value comparison below is the standard PostgreSQL
    /// idiom for a two-column keyset predicate: it is exactly
    /// <c>started_at &lt; cursor.started_at OR (started_at = cursor.started_at AND sync_run_id &lt;
    /// cursor.sync_run_id)</c>, expressed as one indexable comparison instead of that OR.
    /// </summary>
    public async Task<IReadOnlyList<OdooSyncRun>> GetHistoryPageAsync(
        string organizationId, Guid connectorId, int fetchLimit,
        DateTimeOffset? cursorStartedAt, Guid? cursorSyncRunId,
        CancellationToken ct = default)
    {
        if (!Guid.TryParse(organizationId, out var orgGuid))
            return [];

        using var conn = CreateConnection();
        await conn.OpenAsync(ct);
        await SetOrgContextAsync(conn, orgGuid, ct);

        var hasCursor = cursorStartedAt.HasValue && cursorSyncRunId.HasValue;

        using var cmd = conn.CreateCommand();
        cmd.CommandText = hasCursor
            ? @"
                SELECT sync_run_id, connector_id, organization_id, mode, trigger,
                       started_at, finished_at, status,
                       records_fetched, events_dispatched, duplicates_skipped,
                       failed_records, error_message
                FROM odoo_sync_runs
                WHERE organization_id = @org_id AND connector_id = @connector_id
                  AND (started_at, sync_run_id) < (@cursor_started_at, @cursor_sync_run_id)
                ORDER BY started_at DESC, sync_run_id DESC
                LIMIT @limit"
            : @"
                SELECT sync_run_id, connector_id, organization_id, mode, trigger,
                       started_at, finished_at, status,
                       records_fetched, events_dispatched, duplicates_skipped,
                       failed_records, error_message
                FROM odoo_sync_runs
                WHERE organization_id = @org_id AND connector_id = @connector_id
                ORDER BY started_at DESC, sync_run_id DESC
                LIMIT @limit";

        cmd.Parameters.AddWithValue("@org_id",       NpgsqlDbType.Uuid, orgGuid);
        cmd.Parameters.AddWithValue("@connector_id", NpgsqlDbType.Uuid, connectorId);
        cmd.Parameters.AddWithValue("@limit",        fetchLimit);
        if (hasCursor)
        {
            cmd.Parameters.AddWithValue("@cursor_started_at",  NpgsqlDbType.TimestampTz, cursorStartedAt!.Value);
            cmd.Parameters.AddWithValue("@cursor_sync_run_id", NpgsqlDbType.Uuid, cursorSyncRunId!.Value);
        }

        var runs = new List<OdooSyncRun>();
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            runs.Add(MapRun(reader));
        }

        return runs;
    }

    private static OdooSyncRun MapRun(NpgsqlDataReader reader)
    {
        var finishedAtCol = reader.GetOrdinal("finished_at");
        var errorCol      = reader.GetOrdinal("error_message");

        return new OdooSyncRun(
            SyncRunId:         reader.GetGuid(reader.GetOrdinal("sync_run_id")),
            ConnectorId:       reader.GetGuid(reader.GetOrdinal("connector_id")),
            OrganizationId:    reader.GetGuid(reader.GetOrdinal("organization_id")).ToString(),
            Mode:              reader.GetString(reader.GetOrdinal("mode")),
            Trigger:           reader.GetString(reader.GetOrdinal("trigger")),
            StartedAt:         reader.GetFieldValue<DateTimeOffset>(reader.GetOrdinal("started_at")),
            FinishedAt:        reader.IsDBNull(finishedAtCol) ? null
                                   : reader.GetFieldValue<DateTimeOffset>(finishedAtCol),
            Status:            reader.GetString(reader.GetOrdinal("status")),
            RecordsFetched:    reader.GetInt32(reader.GetOrdinal("records_fetched")),
            EventsDispatched:  reader.GetInt32(reader.GetOrdinal("events_dispatched")),
            DuplicatesSkipped: reader.GetInt32(reader.GetOrdinal("duplicates_skipped")),
            FailedRecords:     reader.GetInt32(reader.GetOrdinal("failed_records")),
            ErrorMessage:      reader.IsDBNull(errorCol) ? null : reader.GetString(errorCol)
        );
    }

    public async Task<DateTimeOffset?> GetLastSuccessfulModelSyncAtAsync(
        string organizationId, Guid connectorId, string modelName,
        CancellationToken ct = default)
    {
        if (!Guid.TryParse(organizationId, out var orgGuid))
            return null;

        using var conn = CreateConnection();
        await conn.OpenAsync(ct);
        await SetOrgContextAsync(conn, orgGuid, ct);

        using var cmd = conn.CreateCommand();
        cmd.CommandText = @"
            SELECT last_successful_sync_at
              FROM odoo_model_sync_state
             WHERE organization_id = @org_id
               AND connector_id    = @connector_id
               AND model_name      = @model_name
               AND status          = 'success'";
        cmd.Parameters.AddWithValue("@org_id",       NpgsqlDbType.Uuid, orgGuid);
        cmd.Parameters.AddWithValue("@connector_id", NpgsqlDbType.Uuid, connectorId);
        cmd.Parameters.AddWithValue("@model_name",   modelName);

        var result = await cmd.ExecuteScalarAsync(ct);
        if (result is DateTimeOffset dto) return dto;
        if (result is DateTime dt) return new DateTimeOffset(dt, TimeSpan.Zero);
        return null;
    }

    public async Task SaveModelRunsAsync(
        IReadOnlyList<OdooSyncRunModel> modelRuns,
        CancellationToken ct = default)
    {
        if (modelRuns.Count == 0) return;

        // Group by org for RLS context (all runs in one call share the same org)
        foreach (var run in modelRuns)
        {
            if (!Guid.TryParse(run.OrganizationId, out var orgGuid)) continue;

            using var conn = CreateConnection();
            await conn.OpenAsync(ct);
            await SetOrgContextAsync(conn, orgGuid, ct);

            // Insert into odoo_sync_run_models
            using var insertCmd = conn.CreateCommand();
            insertCmd.CommandText = @"
                INSERT INTO odoo_sync_run_models
                    (sync_run_id, organization_id, connector_id, model_name,
                     status, records_fetched, events_dispatched, duplicates_skipped,
                     failed_records, skipped_reason, started_at, finished_at, error)
                VALUES
                    (@run_id, @org_id, @connector_id, @model_name,
                     @status, @records_fetched, @events_dispatched, @duplicates_skipped,
                     @failed_records, @skipped_reason, @started_at, @finished_at, @error)
                ON CONFLICT (sync_run_id, model_name) DO UPDATE SET
                    status             = EXCLUDED.status,
                    records_fetched    = EXCLUDED.records_fetched,
                    events_dispatched  = EXCLUDED.events_dispatched,
                    duplicates_skipped = EXCLUDED.duplicates_skipped,
                    failed_records     = EXCLUDED.failed_records,
                    skipped_reason     = EXCLUDED.skipped_reason,
                    finished_at        = EXCLUDED.finished_at,
                    error              = EXCLUDED.error";

            insertCmd.Parameters.AddWithValue("@run_id",       NpgsqlDbType.Uuid, run.SyncRunId);
            insertCmd.Parameters.AddWithValue("@org_id",       NpgsqlDbType.Uuid, orgGuid);
            insertCmd.Parameters.AddWithValue("@connector_id", NpgsqlDbType.Uuid, run.ConnectorId);
            insertCmd.Parameters.AddWithValue("@model_name",   run.ModelName);
            insertCmd.Parameters.AddWithValue("@status",       run.Status);
            insertCmd.Parameters.AddWithValue("@records_fetched",    run.RecordsFetched);
            insertCmd.Parameters.AddWithValue("@events_dispatched",  run.EventsDispatched);
            insertCmd.Parameters.AddWithValue("@duplicates_skipped", run.DuplicatesSkipped);
            insertCmd.Parameters.AddWithValue("@failed_records",     run.FailedRecords);
            insertCmd.Parameters.Add(new NpgsqlParameter("@skipped_reason",
                (object?)run.SkippedReason ?? DBNull.Value));
            insertCmd.Parameters.AddWithValue("@started_at",  NpgsqlDbType.TimestampTz, run.StartedAt);
            insertCmd.Parameters.Add(new NpgsqlParameter("@finished_at",
                NpgsqlDbType.TimestampTz) { Value = (object?)run.FinishedAt ?? DBNull.Value });
            insertCmd.Parameters.Add(new NpgsqlParameter("@error",
                (object?)run.Error ?? DBNull.Value));
            await insertCmd.ExecuteNonQueryAsync(ct);

            // Record odoo_model_sync_state only for runs that completed (not skipped). VERSION-FENCED, and the
            // written cursor is the one the owned generation already holds, so the next run's cursor is
            // unchanged. A lost write is contention: logged, never retried.
            if (run.Status is "success" or "partial_success")
            {
                // OWNED GENERATION ONLY (Item 11, O1b). State ownership is never reacquired: the row is never
                // read here. A run that does not own a generation — lost, or no ownership at all — writes history
                // only, because a newer version it could find belongs to a worker that is still progressing, and
                // bumping it would make that worker lose its next compare-and-set.
                if (run.StateOwnership is not { Owned: true } owned)
                {
                    logger?.LogInformation(
                        "Odoo model state completion skipped — this run does not own the state generation " +
                        "connector_id={ConnectorId} model={Model} run_id={RunId}",
                        run.ConnectorId, run.ModelName, run.SyncRunId);
                    continue;
                }

                var write = new OdooModelStateWrite(
                    LastSuccessfulSyncAt: run.FinishedAt ?? run.StartedAt,
                    LastSeenWriteDate:    owned.LastSeenWriteDate,
                    LastRunId:            run.SyncRunId,
                    Status:               run.Status);

                // Absent → the version-1 insert only; AtVersion(v) → the compare-and-set on v only.
                var newVersion = owned.Version is { } expected
                    ? await AdvanceModelStateAsync(
                        conn, orgGuid, run.ConnectorId, run.ModelName, expected, write, ct)
                    : await InsertModelStateAsync(conn, orgGuid, run.ConnectorId, run.ModelName, write, ct);

                if (newVersion is null)
                {
                    logger?.LogWarning(
                        "Odoo model state write lost its version check — another writer or a reset changed " +
                        "the row first; not retried connector_id={ConnectorId} model={Model} run_id={RunId}",
                        run.ConnectorId, run.ModelName, run.SyncRunId);
                }
            }
        }
    }

    public async Task<IReadOnlyDictionary<Guid, (int RecordsFetchedToday, int DuplicatesSkippedToday)>> GetTodaySyncTotalsGroupedAsync(
        string organizationId, CancellationToken ct = default)
    {
        if (!Guid.TryParse(organizationId, out var orgGuid))
            return new Dictionary<Guid, (int, int)>();

        using var conn = CreateConnection();
        await conn.OpenAsync(ct);
        await SetOrgContextAsync(conn, orgGuid, ct);

        using var cmd = conn.CreateCommand();
        cmd.CommandText = @"
            SELECT connector_id,
                   COALESCE(SUM(records_fetched), 0)::int    AS records_fetched_today,
                   COALESCE(SUM(duplicates_skipped), 0)::int AS duplicates_skipped_today
            FROM odoo_sync_runs
            WHERE organization_id = @org_id
              AND started_at >= CURRENT_DATE
            GROUP BY connector_id";
        cmd.Parameters.AddWithValue("@org_id", NpgsqlDbType.Uuid, orgGuid);

        var result = new Dictionary<Guid, (int RecordsFetchedToday, int DuplicatesSkippedToday)>();
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            var cid     = reader.GetGuid(reader.GetOrdinal("connector_id"));
            var fetched = reader.GetInt32(reader.GetOrdinal("records_fetched_today"));
            var skipped = reader.GetInt32(reader.GetOrdinal("duplicates_skipped_today"));
            result[cid] = (fetched, skipped);
        }
        return result;
    }

    public async Task<int> ClearSyncStateForModelsAsync(
        string organizationId, Guid connectorId,
        IReadOnlyList<string> modelNames,
        CancellationToken ct = default)
    {
        if (modelNames.Count == 0 || !Guid.TryParse(organizationId, out var orgGuid))
            return 0;

        // Duplicates would make the tombstone upsert touch one row twice in a single statement, which
        // PostgreSQL refuses. Ordinal, because model names are case-sensitive identifiers.
        var models = modelNames.Distinct(StringComparer.Ordinal).ToArray();

        using var conn = CreateConnection();
        await conn.OpenAsync(ct);
        await SetOrgContextAsync(conn, orgGuid, ct);

        // ONE TRANSACTION. There must never be a committed state where the claims are gone but the old
        // model state (and its version) survives: a worker holding that version could then advance it and
        // quietly undo the reset for everything before its watermark.
        await using var tx = await conn.BeginTransactionAsync(ct);

        // Delete idempotency records for these models so next sync treats them as new.
        int deleted;
        await using (var delCmd = conn.CreateCommand())
        {
            delCmd.Transaction = tx;
            delCmd.CommandText = @"
                DELETE FROM odoo_synced_records
                 WHERE organization_id = @org_id
                   AND connector_id    = @connector_id
                   AND record_model    = ANY(@models)";
            delCmd.Parameters.AddWithValue("@org_id",       NpgsqlDbType.Uuid, orgGuid);
            delCmd.Parameters.AddWithValue("@connector_id", NpgsqlDbType.Uuid, connectorId);
            // An array parameter must name its ELEMENT type. Bound as a bare array flag, Npgsql 8 refuses
            // the parameter outright, so a real reset_sync_state had never succeeded against PostgreSQL -
            // it surfaced as a 400 carrying the driver's own message. Found by the backfill real-PG gate.
            delCmd.Parameters.AddWithValue("@models",       NpgsqlDbType.Array | NpgsqlDbType.Text, models);
            deleted = await delCmd.ExecuteNonQueryAsync(ct);
        }

        // THE RESET TOMBSTONE. Replaces the old DELETE: the cursor fields are cleared so the next sync
        // does a full snapshot (the incremental read only trusts status 'success'), and the version moves
        // forward instead of disappearing. Inserted at version 1 for a model that had no row, so a worker
        // that saw "absent" loses its first insert rather than recreating pre-reset progress.
        await using (var tombstone = conn.CreateCommand())
        {
            tombstone.Transaction = tx;
            tombstone.CommandText = @"
                INSERT INTO odoo_model_sync_state
                    (organization_id, connector_id, model_name,
                     last_successful_sync_at, last_seen_write_date, last_run_id,
                     status, version, updated_at)
                SELECT @org_id, @connector_id, m, NULL, NULL, NULL, @reset_status, 1, NOW()
                  FROM unnest(@models) AS m
                ON CONFLICT (organization_id, connector_id, model_name) DO UPDATE
                   SET last_successful_sync_at = NULL,
                       last_seen_write_date    = NULL,
                       last_run_id             = NULL,
                       status                  = EXCLUDED.status,
                       version                 = odoo_model_sync_state.version + 1,
                       updated_at              = NOW()";
            tombstone.Parameters.AddWithValue("@org_id",       NpgsqlDbType.Uuid, orgGuid);
            tombstone.Parameters.AddWithValue("@connector_id", NpgsqlDbType.Uuid, connectorId);
            tombstone.Parameters.AddWithValue("@models",       NpgsqlDbType.Array | NpgsqlDbType.Text, models);
            tombstone.Parameters.AddWithValue("@reset_status", NpgsqlDbType.Text, OdooModelStateStatus.Reset);
            await tombstone.ExecuteNonQueryAsync(ct);
        }

        if (BeforeResetCommitForTesting is { } hook)
            await hook(ct);

        await tx.CommitAsync(ct);
        return deleted;
    }

    // ── Model state ownership (O1a) ──────────────────────────────────────────

    /// <inheritdoc />
    public async Task<OdooModelSyncState?> GetModelSyncStateAsync(
        string organizationId, Guid connectorId, string modelName,
        CancellationToken ct = default)
    {
        var orgGuid = RequireOrganization(organizationId);

        using var conn = CreateConnection();
        await conn.OpenAsync(ct);
        await SetOrgContextAsync(conn, orgGuid, ct);
        return await ReadModelStateAsync(conn, orgGuid, connectorId, modelName, ct);
    }

    /// <inheritdoc />
    public async Task<long?> TryInsertModelSyncStateAsync(
        string organizationId, Guid connectorId, string modelName, OdooModelStateWrite write,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(write);
        var orgGuid = RequireOrganization(organizationId);

        using var conn = CreateConnection();
        await conn.OpenAsync(ct);
        await SetOrgContextAsync(conn, orgGuid, ct);
        return await InsertModelStateAsync(conn, orgGuid, connectorId, modelName, write, ct);
    }

    /// <inheritdoc />
    public async Task<long?> TryAdvanceModelSyncStateAsync(
        string organizationId, Guid connectorId, string modelName, long expectedVersion,
        OdooModelStateWrite write, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(write);
        var orgGuid = RequireOrganization(organizationId);

        using var conn = CreateConnection();
        await conn.OpenAsync(ct);
        await SetOrgContextAsync(conn, orgGuid, ct);
        return await AdvanceModelStateAsync(conn, orgGuid, connectorId, modelName, expectedVersion, write, ct);
    }

    private static async Task<OdooModelSyncState?> ReadModelStateAsync(
        NpgsqlConnection conn, Guid orgGuid, Guid connectorId, string modelName, CancellationToken ct)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = @"
            SELECT organization_id, connector_id, model_name, last_successful_sync_at,
                   last_seen_write_date, last_run_id, status, updated_at, version
              FROM odoo_model_sync_state
             WHERE organization_id = @org_id
               AND connector_id    = @connector_id
               AND model_name      = @model_name";
        cmd.Parameters.AddWithValue("@org_id",       NpgsqlDbType.Uuid, orgGuid);
        cmd.Parameters.AddWithValue("@connector_id", NpgsqlDbType.Uuid, connectorId);
        cmd.Parameters.AddWithValue("@model_name",   NpgsqlDbType.Text, modelName);

        await using var reader = await cmd.ExecuteReaderAsync(ct);
        if (!await reader.ReadAsync(ct))
            return null;

        int Ord(string name) => reader.GetOrdinal(name);

        return new OdooModelSyncState(
            OrganizationId:       reader.GetGuid(Ord("organization_id")).ToString(),
            ConnectorId:          reader.GetGuid(Ord("connector_id")),
            ModelName:            reader.GetString(Ord("model_name")),
            LastSuccessfulSyncAt: reader.IsDBNull(Ord("last_successful_sync_at"))
                                      ? null : reader.GetFieldValue<DateTimeOffset>(Ord("last_successful_sync_at")),
            LastSeenWriteDate:    reader.IsDBNull(Ord("last_seen_write_date"))
                                      ? null : reader.GetString(Ord("last_seen_write_date")),
            LastRunId:            reader.IsDBNull(Ord("last_run_id")) ? null : reader.GetGuid(Ord("last_run_id")),
            Status:               reader.GetString(Ord("status")),
            UpdatedAt:            reader.GetFieldValue<DateTimeOffset>(Ord("updated_at")),
            Version:              reader.GetInt64(Ord("version")));
    }

    private static async Task<long?> InsertModelStateAsync(
        NpgsqlConnection conn, Guid orgGuid, Guid connectorId, string modelName,
        OdooModelStateWrite write, CancellationToken ct)
    {
        using var cmd = conn.CreateCommand();
        // FIRST WRITER ONLY. DO NOTHING on conflict and no fallback update: a row that exists was created
        // by someone this caller did not see — a concurrent writer or a reset tombstone — and writing over
        // it would be exactly the stale write the version exists to prevent.
        cmd.CommandText = @"
            INSERT INTO odoo_model_sync_state
                (organization_id, connector_id, model_name,
                 last_successful_sync_at, last_seen_write_date, last_run_id,
                 status, version, updated_at)
            VALUES
                (@org_id, @connector_id, @model_name,
                 @last_sync, @last_seen, @last_run_id,
                 @status, 1, NOW())
            ON CONFLICT (organization_id, connector_id, model_name) DO NOTHING
            RETURNING version";
        BindStateWrite(cmd, orgGuid, connectorId, modelName, write);

        return await cmd.ExecuteScalarAsync(ct) is long version ? version : null;
    }

    private static async Task<long?> AdvanceModelStateAsync(
        NpgsqlConnection conn, Guid orgGuid, Guid connectorId, string modelName, long expectedVersion,
        OdooModelStateWrite write, CancellationToken ct)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = @"
            UPDATE odoo_model_sync_state
               SET last_successful_sync_at = @last_sync,
                   last_seen_write_date    = @last_seen,
                   last_run_id             = @last_run_id,
                   status                  = @status,
                   version                 = version + 1,
                   updated_at              = NOW()
             WHERE organization_id = @org_id
               AND connector_id    = @connector_id
               AND model_name      = @model_name
               AND version         = @expected_version
            RETURNING version";
        BindStateWrite(cmd, orgGuid, connectorId, modelName, write);
        cmd.Parameters.AddWithValue("@expected_version", NpgsqlDbType.Bigint, expectedVersion);

        return await cmd.ExecuteScalarAsync(ct) is long version ? version : null;
    }

    private static void BindStateWrite(
        NpgsqlCommand cmd, Guid orgGuid, Guid connectorId, string modelName, OdooModelStateWrite write)
    {
        cmd.Parameters.AddWithValue("@org_id",       NpgsqlDbType.Uuid, orgGuid);
        cmd.Parameters.AddWithValue("@connector_id", NpgsqlDbType.Uuid, connectorId);
        cmd.Parameters.AddWithValue("@model_name",   NpgsqlDbType.Text, modelName);
        cmd.Parameters.Add(new NpgsqlParameter("@last_sync", NpgsqlDbType.TimestampTz)
            { Value = (object?)write.LastSuccessfulSyncAt ?? DBNull.Value });
        cmd.Parameters.Add(new NpgsqlParameter("@last_seen", NpgsqlDbType.Text)
            { Value = (object?)write.LastSeenWriteDate ?? DBNull.Value });
        cmd.Parameters.Add(new NpgsqlParameter("@last_run_id", NpgsqlDbType.Uuid)
            { Value = (object?)write.LastRunId ?? DBNull.Value });
        cmd.Parameters.AddWithValue("@status", NpgsqlDbType.Text, write.Status);
    }
}
