using Npgsql;
using NpgsqlTypes;
using OrqentraApi.Connectors.Odoo.Adapters;

namespace OrqentraApi.Connectors.Odoo;

/// <summary>
/// PostgreSQL-backed implementation of IOdooSyncHistoryRepository.
/// Mirrors the RLS pattern from PostgresConnectorRepository:
/// every query is preceded by SET app.current_organization_id = '&lt;uuid&gt;'.
/// </summary>
public sealed class PostgresOdooSyncHistoryRepository(IConfiguration config)
    : IOdooSyncHistoryRepository
{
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

    /// <inheritdoc />
    public async Task<bool> TryClaimSyncedRecordAsync(
        string organizationId, Guid connectorId, string recordModel,
        string recordId, string idempotencyKey,
        CancellationToken ct = default)
    {
        if (!Guid.TryParse(organizationId, out var orgGuid))
            return false;

        using var conn = CreateConnection();
        await conn.OpenAsync(ct);
        await SetOrgContextAsync(conn, orgGuid, ct);

        using var cmd = conn.CreateCommand();
        // Atomic claim via INSERT ON CONFLICT:
        //   • New key → INSERT succeeds → RETURNING returns the key → true.
        //   • Existing key with status='failed' → UPDATE re-claims it → RETURNING returns key → true.
        //   • Existing key with status='claimed'/'dispatched' → condition false → silent drop → no row → false.
        cmd.CommandText = @"
            INSERT INTO odoo_synced_records
                (organization_id, connector_id, record_model, record_id,
                 idempotency_key, status, claimed_at)
            VALUES
                (@org_id, @connector_id, @model, @record_id,
                 @key, 'claimed', NOW())
            ON CONFLICT (idempotency_key) DO UPDATE
                SET status = 'claimed', claimed_at = NOW()
                WHERE odoo_synced_records.status = 'failed'
            RETURNING idempotency_key";

        cmd.Parameters.AddWithValue("@org_id",       NpgsqlDbType.Uuid, orgGuid);
        cmd.Parameters.AddWithValue("@connector_id", NpgsqlDbType.Uuid, connectorId);
        cmd.Parameters.AddWithValue("@model",        recordModel);
        cmd.Parameters.AddWithValue("@record_id",    recordId);
        cmd.Parameters.AddWithValue("@key",          idempotencyKey);

        var returned = await cmd.ExecuteScalarAsync(ct);
        return returned is not null;
    }

    /// <inheritdoc />
    public async Task MarkDispatchedAsync(
        string organizationId, string idempotencyKey,
        CancellationToken ct = default)
    {
        if (!Guid.TryParse(organizationId, out var orgGuid)) return;

        using var conn = CreateConnection();
        await conn.OpenAsync(ct);
        await SetOrgContextAsync(conn, orgGuid, ct);

        using var cmd = conn.CreateCommand();
        cmd.CommandText = @"
            UPDATE odoo_synced_records
               SET status        = 'dispatched',
                   last_synced_at = NOW()
             WHERE organization_id = @org_id
               AND idempotency_key = @key
               AND status          = 'claimed'";
        cmd.Parameters.AddWithValue("@org_id", NpgsqlDbType.Uuid, orgGuid);
        cmd.Parameters.AddWithValue("@key",    idempotencyKey);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    /// <inheritdoc />
    public async Task MarkDispatchFailedAsync(
        string organizationId, string idempotencyKey,
        CancellationToken ct = default)
    {
        if (!Guid.TryParse(organizationId, out var orgGuid)) return;

        using var conn = CreateConnection();
        await conn.OpenAsync(ct);
        await SetOrgContextAsync(conn, orgGuid, ct);

        using var cmd = conn.CreateCommand();
        cmd.CommandText = @"
            UPDATE odoo_synced_records
               SET status             = 'failed',
                   dispatch_failed_at  = NOW()
             WHERE organization_id = @org_id
               AND idempotency_key  = @key
               AND status           = 'claimed'";
        cmd.Parameters.AddWithValue("@org_id", NpgsqlDbType.Uuid, orgGuid);
        cmd.Parameters.AddWithValue("@key",    idempotencyKey);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task<IReadOnlyList<OdooSyncRun>> GetRecentRunsAsync(
        string organizationId, Guid connectorId, int limit,
        CancellationToken ct = default)
    {
        if (!Guid.TryParse(organizationId, out var orgGuid))
            return [];

        using var conn = CreateConnection();
        await conn.OpenAsync(ct);
        await SetOrgContextAsync(conn, orgGuid, ct);

        using var cmd = conn.CreateCommand();
        cmd.CommandText = @"
            SELECT sync_run_id, connector_id, organization_id, mode, trigger,
                   started_at, finished_at, status,
                   records_fetched, events_dispatched, duplicates_skipped,
                   failed_records, error_message
            FROM odoo_sync_runs
            WHERE organization_id = @org_id AND connector_id = @connector_id
            ORDER BY started_at DESC
            LIMIT @limit";
        cmd.Parameters.AddWithValue("@org_id",       NpgsqlDbType.Uuid, orgGuid);
        cmd.Parameters.AddWithValue("@connector_id", NpgsqlDbType.Uuid, connectorId);
        cmd.Parameters.AddWithValue("@limit",        limit);

        var runs = new List<OdooSyncRun>();
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            runs.Add(MapRun(reader));
        }

        return runs;
    }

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

            // Upsert odoo_model_sync_state only for runs that completed (not skipped)
            if (run.Status is "success" or "partial_success")
            {
                using var upsertCmd = conn.CreateCommand();
                upsertCmd.CommandText = @"
                    INSERT INTO odoo_model_sync_state
                        (organization_id, connector_id, model_name,
                         last_successful_sync_at, last_run_id, status, updated_at)
                    VALUES
                        (@org_id, @connector_id, @model_name,
                         @last_sync, @last_run_id, @status, NOW())
                    ON CONFLICT (organization_id, connector_id, model_name) DO UPDATE SET
                        last_successful_sync_at = EXCLUDED.last_successful_sync_at,
                        last_run_id             = EXCLUDED.last_run_id,
                        status                  = EXCLUDED.status,
                        updated_at              = NOW()";

                upsertCmd.Parameters.AddWithValue("@org_id",       NpgsqlDbType.Uuid, orgGuid);
                upsertCmd.Parameters.AddWithValue("@connector_id", NpgsqlDbType.Uuid, run.ConnectorId);
                upsertCmd.Parameters.AddWithValue("@model_name",   run.ModelName);
                upsertCmd.Parameters.AddWithValue("@last_sync",    NpgsqlDbType.TimestampTz,
                    run.FinishedAt ?? run.StartedAt);
                upsertCmd.Parameters.AddWithValue("@last_run_id",  NpgsqlDbType.Uuid, run.SyncRunId);
                upsertCmd.Parameters.AddWithValue("@status",       run.Status);
                await upsertCmd.ExecuteNonQueryAsync(ct);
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

        using var conn = CreateConnection();
        await conn.OpenAsync(ct);
        await SetOrgContextAsync(conn, orgGuid, ct);

        // Delete idempotency records for these models so next sync treats them as new.
        using var delCmd = conn.CreateCommand();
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
        delCmd.Parameters.AddWithValue("@models",       NpgsqlDbType.Array | NpgsqlDbType.Text,
            modelNames.ToArray());

        var deleted = await delCmd.ExecuteNonQueryAsync(ct);

        // Reset model sync state so next sync does a full snapshot, not incremental.
        using var resetCmd = conn.CreateCommand();
        resetCmd.CommandText = @"
            DELETE FROM odoo_model_sync_state
             WHERE organization_id = @org_id
               AND connector_id    = @connector_id
               AND model_name      = ANY(@models)";
        resetCmd.Parameters.AddWithValue("@org_id",       NpgsqlDbType.Uuid, orgGuid);
        resetCmd.Parameters.AddWithValue("@connector_id", NpgsqlDbType.Uuid, connectorId);
        resetCmd.Parameters.AddWithValue("@models",       NpgsqlDbType.Array | NpgsqlDbType.Text,
            modelNames.ToArray());

        await resetCmd.ExecuteNonQueryAsync(ct);

        return deleted;
    }
}
