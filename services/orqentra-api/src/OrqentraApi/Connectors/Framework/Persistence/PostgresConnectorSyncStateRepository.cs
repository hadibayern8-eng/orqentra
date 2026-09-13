using Npgsql;
using NpgsqlTypes;

namespace OrqentraApi.Connectors.Framework.Persistence;

/// <summary>
/// PostgreSQL implementation of the generic execution-state store (V038).
///
/// ONE STATEMENT PER OPERATION. Every method below issues exactly one SQL statement, so each is atomic
/// without an explicit transaction and none holds a lock across a round trip. That is what lets S5 do
/// claim → ingest HTTP → mark without a distributed transaction and without an open transaction during
/// the network call.
///
/// TENANT CONTEXT ON THE SAME PHYSICAL CONNECTION as the statement, matching
/// <c>PostgresConnectorRepository</c>. Row-level security separates tenants; the explicit
/// <c>connector_id</c> predicate on every statement separates two connectors inside one tenant, which
/// RLS cannot do.
///
/// AFFECTED ROWS, NOT RESULT SHAPE. Conditional writes report success from
/// <c>ExecuteNonQueryAsync() &gt; 0</c>, the established convention here — never from the truthiness or
/// length of a driver result object. A statement whose predicate did not match affects zero rows, and
/// that is the complete answer.
///
/// A MALFORMED ORGANIZATION ID is a caller bug on the write paths and throws, matching
/// <c>PostgresConnectorRepository.CreateAsync</c>; on the read paths it returns "nothing", matching
/// <c>FindAsync</c>, so no caller can use it to probe for existence.
/// </summary>
public sealed class PostgresConnectorSyncStateRepository(IConfiguration config)
    : IConnectorSyncStateRepository
{
    private NpgsqlConnection CreateConnection()
    {
        var cs = config.GetConnectionString("Postgres")
            ?? throw new InvalidOperationException(
                "ConnectionStrings:Postgres is not configured. " +
                "Set it via environment variable ConnectionStrings__Postgres.");
        return new NpgsqlConnection(cs);
    }

    private static async Task SetOrgContextAsync(NpgsqlConnection conn, Guid orgGuid, CancellationToken ct)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = $"SET app.current_organization_id = '{orgGuid}'";
        await cmd.ExecuteNonQueryAsync(ct);
    }

    // ── Vocabulary. The database stores text; the framework speaks enums; these two methods are the
    //    ONLY translation, and both are exhaustive so a new member is a compile error rather than a
    //    silently unpersisted state. ────────────────────────────────────────────

    private static string Label(ConnectorSyncTrigger trigger) => trigger switch
    {
        ConnectorSyncTrigger.Manual => "manual",
        ConnectorSyncTrigger.Scheduled => "scheduled",
        _ => throw new ArgumentOutOfRangeException(
            nameof(trigger), trigger,
            "Unknown sync trigger. History distinguishes automated runs from user-initiated ones, so " +
            "an unmapped trigger must not be persisted under either label."),
    };

    private static string Label(ConnectorRunStatus status) => status switch
    {
        ConnectorRunStatus.Running => "running",
        ConnectorRunStatus.Success => "success",
        ConnectorRunStatus.PartiallySucceeded => "partial_success",
        ConnectorRunStatus.Failed => "failed",
        ConnectorRunStatus.Skipped => "skipped",
        _ => throw new ArgumentOutOfRangeException(nameof(status), status, "Unknown run status."),
    };

    private static ConnectorRunStatus ParseStatus(string stored) => stored switch
    {
        "running" => ConnectorRunStatus.Running,
        "success" => ConnectorRunStatus.Success,
        "partial_success" => ConnectorRunStatus.PartiallySucceeded,
        "failed" => ConnectorRunStatus.Failed,
        "skipped" => ConnectorRunStatus.Skipped,
        // Unreachable while the CHECK constraint holds. Throwing rather than defaulting means a
        // schema/code drift surfaces here instead of being reported as some other run's outcome.
        _ => throw new InvalidOperationException(
            "connector_sync_runs.status holds a value outside the approved vocabulary."),
    };

    private static ConnectorSyncTrigger ParseTrigger(string stored) => stored switch
    {
        "manual" => ConnectorSyncTrigger.Manual,
        "scheduled" => ConnectorSyncTrigger.Scheduled,
        _ => throw new InvalidOperationException(
            "connector_sync_runs.trigger holds a value outside the approved vocabulary."),
    };

    private static string Label(ConnectorClaimFailureClass failureClass) => failureClass switch
    {
        ConnectorClaimFailureClass.Transient => "transient",
        ConnectorClaimFailureClass.Permanent => "permanent",
        _ => throw new ArgumentOutOfRangeException(
            nameof(failureClass), failureClass,
            "Unknown claim failure class. Transient and permanent have opposite consequences, so an " +
            "unmapped class must not be persisted as either."),
    };

    // ── Runs ──────────────────────────────────────────────────────────────────

    public async Task<Guid> BeginRunAsync(
        string organizationId, Guid connectorId, ConnectorSyncTrigger trigger,
        long configurationRevision, CancellationToken ct = default)
    {
        var orgGuid = RequireOrganization(organizationId);

        if (configurationRevision < 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(configurationRevision), configurationRevision,
                "A configuration revision is a monotonic epoch and is never negative. 0 is legitimate.");
        }

        using var conn = CreateConnection();
        await conn.OpenAsync(ct);
        await SetOrgContextAsync(conn, orgGuid, ct);

        using var cmd = conn.CreateCommand();
        // status and started_at come from column defaults: a run always begins running, and the START
        // time is the database's, not the application's.
        cmd.CommandText = @"
            INSERT INTO connector_sync_runs
                (organization_id, connector_id, trigger, configuration_revision)
            VALUES
                (@org_id, @connector_id, @trigger, @configuration_revision)
            RETURNING sync_run_id";

        cmd.Parameters.AddWithValue("@org_id", NpgsqlDbType.Uuid, orgGuid);
        cmd.Parameters.AddWithValue("@connector_id", NpgsqlDbType.Uuid, connectorId);
        cmd.Parameters.AddWithValue("@trigger", NpgsqlDbType.Text, Label(trigger));
        cmd.Parameters.AddWithValue("@configuration_revision", NpgsqlDbType.Bigint, configurationRevision);

        var returned = await cmd.ExecuteScalarAsync(ct);
        return returned is Guid id
            ? id
            : throw new InvalidOperationException("Starting a connector sync run returned no identifier.");
    }

    public async Task<bool> CompleteRunAsync(
        string organizationId, Guid connectorId, Guid syncRunId, ConnectorRunStatus status,
        ConnectorRunCounters counters, string? errorMessage, CancellationToken ct = default)
    {
        if (status == ConnectorRunStatus.Running)
        {
            throw new ArgumentOutOfRangeException(
                nameof(status), status,
                "Completing a run transitions it to a TERMINAL status. 'running' is the state it is " +
                "leaving, and offering it here would make the compare-and-set a no-op that reported success.");
        }

        counters.Validate();
        var orgGuid = RequireOrganization(organizationId);

        using var conn = CreateConnection();
        await conn.OpenAsync(ct);
        await SetOrgContextAsync(conn, orgGuid, ct);

        using var cmd = conn.CreateCommand();
        // status = 'running' in the predicate is the compare-and-set: a second completion, or a race
        // with one, affects zero rows instead of overwriting a terminal outcome.
        cmd.CommandText = @"
            UPDATE connector_sync_runs
               SET status             = @status,
                   finished_at        = now(),
                   records_fetched    = @records_fetched,
                   events_dispatched  = @events_dispatched,
                   duplicates_skipped = @duplicates_skipped,
                   failed_records     = @failed_records,
                   error_message      = @error_message
             WHERE organization_id = @org_id
               AND connector_id    = @connector_id
               AND sync_run_id     = @sync_run_id
               AND status          = 'running'";

        cmd.Parameters.AddWithValue("@org_id", NpgsqlDbType.Uuid, orgGuid);
        cmd.Parameters.AddWithValue("@connector_id", NpgsqlDbType.Uuid, connectorId);
        cmd.Parameters.AddWithValue("@sync_run_id", NpgsqlDbType.Uuid, syncRunId);
        cmd.Parameters.AddWithValue("@status", NpgsqlDbType.Text, Label(status));
        cmd.Parameters.AddWithValue("@records_fetched", NpgsqlDbType.Integer, counters.RecordsFetched);
        cmd.Parameters.AddWithValue("@events_dispatched", NpgsqlDbType.Integer, counters.EventsDispatched);
        cmd.Parameters.AddWithValue("@duplicates_skipped", NpgsqlDbType.Integer, counters.DuplicatesSkipped);
        cmd.Parameters.AddWithValue("@failed_records", NpgsqlDbType.Integer, counters.FailedRecords);
        cmd.Parameters.AddWithValue("@error_message", NpgsqlDbType.Text, (object?)errorMessage ?? DBNull.Value);

        return await cmd.ExecuteNonQueryAsync(ct) > 0;
    }

    public async Task<ConnectorPersistedSyncRunPage> GetHistoryPageAsync(
        string organizationId, Guid connectorId, int limit,
        DateTimeOffset? afterStartedAt = null, Guid? afterSyncRunId = null,
        CancellationToken ct = default)
    {
        if (limit < 1)
            throw new ArgumentOutOfRangeException(nameof(limit), limit, "A page holds at least one run.");

        if ((afterStartedAt is null) != (afterSyncRunId is null))
        {
            throw new ArgumentException(
                "A keyset continuation needs BOTH ordering values: started_at alone is not unique, and " +
                "resuming on a partial key would silently skip or repeat runs sharing a timestamp.",
                nameof(afterStartedAt));
        }

        var empty = new ConnectorPersistedSyncRunPage { Items = [], HasMore = false };
        if (!Guid.TryParse(organizationId, out var orgGuid)) return empty;

        using var conn = CreateConnection();
        await conn.OpenAsync(ct);
        await SetOrgContextAsync(conn, orgGuid, ct);

        using var cmd = conn.CreateCommand();
        // The row comparison is one indexable predicate rather than the equivalent OR, and it matches
        // connector_sync_runs_history_idx exactly. limit + 1 is fetched so "is there another page" is
        // answered by what actually exists rather than by a second COUNT.
        var keyset = afterStartedAt is null
            ? string.Empty
            : " AND (started_at, sync_run_id) < (@after_started_at, @after_sync_run_id)";

        cmd.CommandText = $@"
            SELECT sync_run_id, organization_id, connector_id, trigger, status,
                   started_at, finished_at,
                   records_fetched, events_dispatched, duplicates_skipped, failed_records,
                   error_message, configuration_revision
              FROM connector_sync_runs
             WHERE organization_id = @org_id
               AND connector_id    = @connector_id{keyset}
             ORDER BY started_at DESC, sync_run_id DESC
             LIMIT @limit";

        cmd.Parameters.AddWithValue("@org_id", NpgsqlDbType.Uuid, orgGuid);
        cmd.Parameters.AddWithValue("@connector_id", NpgsqlDbType.Uuid, connectorId);
        cmd.Parameters.AddWithValue("@limit", NpgsqlDbType.Integer, limit + 1);
        if (afterStartedAt is { } startedAt)
        {
            cmd.Parameters.AddWithValue("@after_started_at", NpgsqlDbType.TimestampTz, startedAt);
            cmd.Parameters.AddWithValue("@after_sync_run_id", NpgsqlDbType.Uuid, afterSyncRunId!.Value);
        }

        var items = new List<ConnectorPersistedSyncRun>();
        await using (var reader = await cmd.ExecuteReaderAsync(ct))
        {
            while (await reader.ReadAsync(ct))
                items.Add(ReadRun(reader));
        }

        var hasMore = items.Count > limit;
        if (hasMore) items.RemoveAt(items.Count - 1);

        var last = items.Count > 0 ? items[^1] : null;

        return new ConnectorPersistedSyncRunPage
        {
            Items = items,
            HasMore = hasMore,
            // Derived from the last item ACTUALLY RETURNED, never from the extra probe row.
            NextStartedAt = hasMore ? last!.StartedAt : null,
            NextSyncRunId = hasMore ? last!.SyncRunId : null,
        };
    }

    private static ConnectorPersistedSyncRun ReadRun(NpgsqlDataReader reader) => new()
    {
        SyncRunId = reader.GetGuid(reader.GetOrdinal("sync_run_id")),
        OrganizationId = reader.GetGuid(reader.GetOrdinal("organization_id")).ToString(),
        ConnectorId = reader.GetGuid(reader.GetOrdinal("connector_id")),
        Trigger = ParseTrigger(reader.GetString(reader.GetOrdinal("trigger"))),
        Status = ParseStatus(reader.GetString(reader.GetOrdinal("status"))),
        StartedAt = reader.GetFieldValue<DateTimeOffset>(reader.GetOrdinal("started_at")),
        FinishedAt = reader.IsDBNull(reader.GetOrdinal("finished_at"))
            ? null
            : reader.GetFieldValue<DateTimeOffset>(reader.GetOrdinal("finished_at")),
        Counters = new ConnectorRunCounters(
            reader.GetInt32(reader.GetOrdinal("records_fetched")),
            reader.GetInt32(reader.GetOrdinal("events_dispatched")),
            reader.GetInt32(reader.GetOrdinal("duplicates_skipped")),
            reader.GetInt32(reader.GetOrdinal("failed_records"))),
        ErrorMessage = reader.IsDBNull(reader.GetOrdinal("error_message"))
            ? null
            : reader.GetString(reader.GetOrdinal("error_message")),
        ConfigurationRevision = reader.GetInt64(reader.GetOrdinal("configuration_revision")),
    };

    // ── Checkpoints ───────────────────────────────────────────────────────────

    public async Task<ConnectorSyncCheckpoint?> GetCheckpointAsync(
        string organizationId, Guid connectorId, string streamKey, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(streamKey);

        if (!Guid.TryParse(organizationId, out var orgGuid)) return null;

        using var conn = CreateConnection();
        await conn.OpenAsync(ct);
        await SetOrgContextAsync(conn, orgGuid, ct);

        using var cmd = conn.CreateCommand();
        cmd.CommandText = @"
            SELECT organization_id, connector_id, stream_key, watermark_at, tie_breaker_key,
                   version, last_sync_run_id, updated_at
              FROM connector_sync_checkpoints
             WHERE organization_id = @org_id
               AND connector_id    = @connector_id
               AND stream_key      = @stream_key";

        cmd.Parameters.AddWithValue("@org_id", NpgsqlDbType.Uuid, orgGuid);
        cmd.Parameters.AddWithValue("@connector_id", NpgsqlDbType.Uuid, connectorId);
        cmd.Parameters.AddWithValue("@stream_key", NpgsqlDbType.Text, streamKey);

        await using var reader = await cmd.ExecuteReaderAsync(ct);
        if (!await reader.ReadAsync(ct)) return null;

        return new ConnectorSyncCheckpoint
        {
            OrganizationId = reader.GetGuid(reader.GetOrdinal("organization_id")).ToString(),
            ConnectorId = reader.GetGuid(reader.GetOrdinal("connector_id")),
            StreamKey = reader.GetString(reader.GetOrdinal("stream_key")),
            WatermarkAt = reader.GetFieldValue<DateTimeOffset>(reader.GetOrdinal("watermark_at")),
            TieBreakerKey = reader.IsDBNull(reader.GetOrdinal("tie_breaker_key"))
                ? null
                : reader.GetString(reader.GetOrdinal("tie_breaker_key")),
            Version = reader.GetInt64(reader.GetOrdinal("version")),
            LastSyncRunId = reader.GetGuid(reader.GetOrdinal("last_sync_run_id")),
            UpdatedAt = reader.GetFieldValue<DateTimeOffset>(reader.GetOrdinal("updated_at")),
        };
    }

    public async Task<bool> TryAdvanceCheckpointAsync(
        string organizationId, Guid connectorId, string streamKey, long expectedVersion,
        DateTimeOffset watermarkAt, string? tieBreakerKey, Guid syncRunId,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(streamKey);

        if (expectedVersion < 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(expectedVersion), expectedVersion,
                "Expected version is 0 for 'expect no row', or the exact version previously read.");
        }

        var orgGuid = RequireOrganization(organizationId);

        using var conn = CreateConnection();
        await conn.OpenAsync(ct);
        await SetOrgContextAsync(conn, orgGuid, ct);

        using var cmd = conn.CreateCommand();
        // ONE statement covering both create and advance.
        //
        //   absent   → the INSERT applies, version 1. An expectedVersion of 0 is what the caller passes
        //              for this case, and because stored versions are always >= 1 it can never match an
        //              existing row, so the two cases cannot be confused.
        //   present  → the conflict action applies ONLY if the stored version is exactly the expected
        //              one AND the new watermark does not move backwards.
        //
        // The watermark guard is safe to express generically because timestamps are comparable across
        // every source system. Ordering at EQUAL timestamps is not — that needs the tie-breaker key,
        // whose semantics are source-specific — so the caller decides that before calling.
        cmd.CommandText = @"
            INSERT INTO connector_sync_checkpoints
                (organization_id, connector_id, stream_key, watermark_at, tie_breaker_key,
                 version, last_sync_run_id, updated_at)
            VALUES
                (@org_id, @connector_id, @stream_key, @watermark_at, @tie_breaker_key,
                 1, @sync_run_id, now())
            ON CONFLICT (organization_id, connector_id, stream_key) DO UPDATE
               SET watermark_at     = EXCLUDED.watermark_at,
                   tie_breaker_key  = EXCLUDED.tie_breaker_key,
                   version          = connector_sync_checkpoints.version + 1,
                   last_sync_run_id = EXCLUDED.last_sync_run_id,
                   updated_at       = now()
             WHERE connector_sync_checkpoints.version = @expected_version
               AND EXCLUDED.watermark_at >= connector_sync_checkpoints.watermark_at";

        cmd.Parameters.AddWithValue("@org_id", NpgsqlDbType.Uuid, orgGuid);
        cmd.Parameters.AddWithValue("@connector_id", NpgsqlDbType.Uuid, connectorId);
        cmd.Parameters.AddWithValue("@stream_key", NpgsqlDbType.Text, streamKey);
        cmd.Parameters.AddWithValue("@watermark_at", NpgsqlDbType.TimestampTz, watermarkAt);
        cmd.Parameters.AddWithValue("@tie_breaker_key", NpgsqlDbType.Text, (object?)tieBreakerKey ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@sync_run_id", NpgsqlDbType.Uuid, syncRunId);
        cmd.Parameters.AddWithValue("@expected_version", NpgsqlDbType.Bigint, expectedVersion);

        return await cmd.ExecuteNonQueryAsync(ct) > 0;
    }

    // ── Dispatch claims ───────────────────────────────────────────────────────

    /// <summary>
    /// The reclaim test, written once and substituted into all seven conditional assignments below so
    /// the seven can never drift apart. A permanently failed row and a dispatched row satisfy neither
    /// arm, which is what makes them terminal.
    /// </summary>
    private const string ReclaimablePredicate = @"
        (   (connector_dispatch_claims.status = 'failed'
             AND connector_dispatch_claims.failure_class = 'transient')
         OR (connector_dispatch_claims.status = 'claimed'
             AND connector_dispatch_claims.claimed_at < now() - @stale_after) )";

    public async Task<ConnectorClaimAcquisitionResult> AcquireClaimAsync(
        string organizationId, Guid connectorId, Guid syncRunId, string idempotencyKey,
        Guid candidateClaimToken, TimeSpan staleAfter, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(idempotencyKey);

        if (candidateClaimToken == Guid.Empty)
        {
            throw new ArgumentException(
                "A claim needs a real ownership token; the empty GUID would be indistinguishable from " +
                "'unset' and every worker would appear to own every claim.",
                nameof(candidateClaimToken));
        }

        if (staleAfter <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(
                nameof(staleAfter), staleAfter,
                "A stale-after interval of zero or less would make every live claim instantly " +
                "reclaimable, so two workers could dispatch the same record at the same moment.");
        }

        var orgGuid = RequireOrganization(organizationId);

        using var conn = CreateConnection();
        await conn.OpenAsync(ct);
        await SetOrgContextAsync(conn, orgGuid, ct);

        using var cmd = conn.CreateCommand();
        // THE CONFLICT ACTION CARRIES NO WHERE CLAUSE, ON PURPOSE.
        //
        // The obvious form — DO UPDATE ... WHERE reclaimable — returns no row for a terminal conflict
        // AND no row for a fresh in-flight conflict, so the caller could not tell "already finished
        // with" from "somebody else is dispatching it right now". Treating the second as the first
        // advances a checkpoint past a record still in flight, and if that dispatch then fails the
        // record is skipped forever.
        //
        // So the update always fires and each column is assigned CONDITIONALLY: reclaimable takes the
        // new value, otherwise the column takes its own current value. Exactly one row therefore always
        // comes back and carries the complete truth about what was found. The cost is a rewritten row
        // version on the losing path; the table has no trigger, so it is a semantic no-op.
        cmd.CommandText = $@"
            INSERT INTO connector_dispatch_claims
                (organization_id, connector_id, idempotency_key, sync_run_id,
                 status, failure_class, claim_token, claimed_at, dispatched_at, failed_at)
            VALUES
                (@org_id, @connector_id, @idempotency_key, @sync_run_id,
                 'claimed', NULL, @claim_token, now(), NULL, NULL)
            ON CONFLICT (organization_id, connector_id, idempotency_key) DO UPDATE
               SET status        = CASE WHEN {ReclaimablePredicate}
                                        THEN 'claimed'
                                        ELSE connector_dispatch_claims.status END,
                   failure_class = CASE WHEN {ReclaimablePredicate}
                                        THEN NULL
                                        ELSE connector_dispatch_claims.failure_class END,
                   claim_token   = CASE WHEN {ReclaimablePredicate}
                                        THEN EXCLUDED.claim_token
                                        ELSE connector_dispatch_claims.claim_token END,
                   sync_run_id   = CASE WHEN {ReclaimablePredicate}
                                        THEN EXCLUDED.sync_run_id
                                        ELSE connector_dispatch_claims.sync_run_id END,
                   claimed_at    = CASE WHEN {ReclaimablePredicate}
                                        THEN now()
                                        ELSE connector_dispatch_claims.claimed_at END,
                   dispatched_at = CASE WHEN {ReclaimablePredicate}
                                        THEN NULL
                                        ELSE connector_dispatch_claims.dispatched_at END,
                   failed_at     = CASE WHEN {ReclaimablePredicate}
                                        THEN NULL
                                        ELSE connector_dispatch_claims.failed_at END
            RETURNING status, failure_class, claim_token, sync_run_id";

        cmd.Parameters.AddWithValue("@org_id", NpgsqlDbType.Uuid, orgGuid);
        cmd.Parameters.AddWithValue("@connector_id", NpgsqlDbType.Uuid, connectorId);
        cmd.Parameters.AddWithValue("@idempotency_key", NpgsqlDbType.Text, idempotencyKey);
        cmd.Parameters.AddWithValue("@sync_run_id", NpgsqlDbType.Uuid, syncRunId);
        cmd.Parameters.AddWithValue("@claim_token", NpgsqlDbType.Uuid, candidateClaimToken);
        cmd.Parameters.AddWithValue("@stale_after", NpgsqlDbType.Interval, staleAfter);

        await using var reader = await cmd.ExecuteReaderAsync(ct);
        if (!await reader.ReadAsync(ct))
        {
            // Unreachable: the conflict action has no WHERE, so the statement either inserts or
            // updates, and either way returns a row. If it ever happens the safe reading is "somebody
            // else has it", never "it is finished with".
            throw new InvalidOperationException(
                "A dispatch-claim attempt returned no row. The acquisition statement must always " +
                "return exactly one row, because classification depends on it.");
        }

        var status = reader.GetString(reader.GetOrdinal("status"));
        var failureClass = reader.IsDBNull(reader.GetOrdinal("failure_class"))
            ? null
            : reader.GetString(reader.GetOrdinal("failure_class"));
        var storedToken = reader.GetGuid(reader.GetOrdinal("claim_token"));
        var storedRunId = reader.GetGuid(reader.GetOrdinal("sync_run_id"));

        return Classify(status, failureClass, storedToken, storedRunId, candidateClaimToken, syncRunId);
    }

    /// <summary>
    /// TERMINAL STATE IS TESTED FIRST, AND THE ORDER IS THE POINT.
    ///
    /// Token equality must NOT be the first question. A row this worker previously owned still carries
    /// this worker's token after it became dispatched or permanently failed — so a caller that reused a
    /// token (a retry loop, a replayed message, a bug) would be told "Acquired" about a record that is
    /// finished with, and would dispatch it a second time or, worse, re-dispatch something the source
    /// permanently rejected. Terminality is a property of the row, never of who is asking.
    /// </summary>
    private static ConnectorClaimAcquisitionResult Classify(
        string status, string? failureClass, Guid storedToken, Guid storedRunId,
        Guid candidateToken, Guid requestedRunId)
    {
        if (status == "dispatched")
            return ConnectorClaimAcquisitionResult.AlreadyDispatched();

        if (status == "failed" && failureClass == "permanent")
            return ConnectorClaimAcquisitionResult.PermanentlyFailed();

        // A successful insert and a successful reclaim both leave exactly this shape: claimed, with
        // THIS caller's token and THIS caller's run. Anything else claimed belongs to someone else.
        if (status == "claimed" && storedToken == candidateToken && storedRunId == requestedRunId)
            return ConnectorClaimAcquisitionResult.Acquired(storedToken);

        // Everything remaining is a live claim held elsewhere. A transient failure cannot reach here —
        // it is always reclaimable — so this is the fresh-claim case, and it is NOT terminal.
        return ConnectorClaimAcquisitionResult.InFlight();
    }

    public Task<bool> MarkDispatchedAsync(
        string organizationId, Guid connectorId, string idempotencyKey, Guid claimToken,
        CancellationToken ct = default)
        => MarkAsync(organizationId, connectorId, idempotencyKey, claimToken, @"
            UPDATE connector_dispatch_claims
               SET status        = 'dispatched',
                   dispatched_at = now(),
                   failure_class = NULL,
                   failed_at     = NULL
             WHERE organization_id = @org_id
               AND connector_id    = @connector_id
               AND idempotency_key = @idempotency_key
               AND claim_token     = @claim_token
               AND status          = 'claimed'", bind: null, ct);

    public Task<bool> MarkFailedAsync(
        string organizationId, Guid connectorId, string idempotencyKey, Guid claimToken,
        ConnectorClaimFailureClass failureClass, CancellationToken ct = default)
        => MarkAsync(organizationId, connectorId, idempotencyKey, claimToken, @"
            UPDATE connector_dispatch_claims
               SET status        = 'failed',
                   failure_class = @failure_class,
                   failed_at     = now(),
                   dispatched_at = NULL
             WHERE organization_id = @org_id
               AND connector_id    = @connector_id
               AND idempotency_key = @idempotency_key
               AND claim_token     = @claim_token
               AND status          = 'claimed'",
            bind: cmd => cmd.Parameters.AddWithValue(
                "@failure_class", NpgsqlDbType.Text, Label(failureClass)),
            ct);

    /// <summary>
    /// The ownership predicate both marks share: the exact key, the CURRENT token, and a claim that is
    /// still claimed. Zero affected rows means the lease expired and another worker now owns it — the
    /// caller reports that and never re-issues the write as a different owner.
    /// </summary>
    private async Task<bool> MarkAsync(
        string organizationId, Guid connectorId, string idempotencyKey, Guid claimToken,
        string sql, Action<NpgsqlCommand>? bind, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrEmpty(idempotencyKey);

        if (claimToken == Guid.Empty)
        {
            throw new ArgumentException(
                "Marking a claim requires the ownership token the database returned on acquisition.",
                nameof(claimToken));
        }

        var orgGuid = RequireOrganization(organizationId);

        using var conn = CreateConnection();
        await conn.OpenAsync(ct);
        await SetOrgContextAsync(conn, orgGuid, ct);

        using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        cmd.Parameters.AddWithValue("@org_id", NpgsqlDbType.Uuid, orgGuid);
        cmd.Parameters.AddWithValue("@connector_id", NpgsqlDbType.Uuid, connectorId);
        cmd.Parameters.AddWithValue("@idempotency_key", NpgsqlDbType.Text, idempotencyKey);
        cmd.Parameters.AddWithValue("@claim_token", NpgsqlDbType.Uuid, claimToken);
        bind?.Invoke(cmd);

        return await cmd.ExecuteNonQueryAsync(ct) > 0;
    }

    private static Guid RequireOrganization(string organizationId)
        => Guid.TryParse(organizationId, out var orgGuid)
            ? orgGuid
            : throw new ArgumentException(
                "organization_id is not a valid UUID", nameof(organizationId));
}
