using System.Text.Json;
using Npgsql;
using NpgsqlTypes;
using OrqentraApi.Connectors.Framework.Configuration;
using OrqentraApi.Connectors.Models;

namespace OrqentraApi.Connectors;

/// <summary>
/// PostgreSQL-backed connector repository using Npgsql.
/// Connection string is read from ConnectionStrings:Postgres — never hardcoded.
/// organization_id is UUID in the database; invalid org strings silently return not-found
/// to avoid existence leakage (requirement: preserve 404 for cross-org access).
///
/// Implements TWO interfaces. <see cref="IConnectorRepository"/> is ordinary connector CRUD;
/// <see cref="IConnectorConfigurationRepository"/> is the compare-and-set configuration surface.
/// They are separate contracts sharing one implementation so that the connection factory and the
/// RLS-context helper exist once — and, critically, so that the CRUD path stays structurally unable
/// to touch configuration state: <see cref="SelectBase"/>, <see cref="BindAll"/>, the INSERT and
/// the UPDATE below name their columns explicitly and none of them names a configuration column.
/// </summary>
public sealed class PostgresConnectorRepository(IConfiguration config)
    : IConnectorRepository, IConnectorConfigurationRepository
{
    private static readonly JsonSerializerOptions JsonOpts = new();

    private NpgsqlConnection CreateConnection()
    {
        var cs = config.GetConnectionString("Postgres")
            ?? throw new InvalidOperationException(
                "ConnectionStrings:Postgres is not configured. " +
                "Set it via environment variable ConnectionStrings__Postgres.");
        return new NpgsqlConnection(cs);
    }

    // ── Write operations ──────────────────────────────────────────────────────

    public async Task<ConnectorRecord> CreateAsync(ConnectorRecord record, CancellationToken ct = default)
    {
        if (!Guid.TryParse(record.OrganizationId, out var orgGuid))
            throw new ArgumentException("organization_id is not a valid UUID", nameof(record));

        using var conn = CreateConnection();
        await conn.OpenAsync(ct);
        await SetOrgContextAsync(conn, orgGuid, ct);
        using var cmd = conn.CreateCommand();

        cmd.CommandText = @"
            INSERT INTO connectors (
                id, organization_id, connector_type, source_system, credential_ref, auth_method,
                transport_mode, polling_interval_sec, event_type_definitions, ues_mapping,
                retry_policy, rate_limit_policy, version, enabled,
                backfill_supported, incremental_sync_supported, data_retention_policy,
                sync_log_retention_days, health_status, last_successful_sync_at,
                last_error, last_error_occurred_at, events_ingested_today, consecutive_failures,
                created_at, updated_at
            ) VALUES (
                @id, @org_id, @connector_type, @source_system, @credential_ref, @auth_method,
                @transport_mode, @polling_interval_sec, @event_type_defs, @ues_mapping,
                @retry_policy, @rate_limit_policy, @version, @enabled,
                @backfill_supported, @incremental_sync_supported, @data_retention_policy,
                @sync_log_retention_days, @health_status, @last_successful_sync_at,
                @last_error, @last_error_occurred_at, @events_ingested_today, @consecutive_failures,
                @created_at, @updated_at
            )
            RETURNING created_at, updated_at";

        BindAll(cmd, record, orgGuid);

        await using var reader = await cmd.ExecuteReaderAsync(ct);
        if (await reader.ReadAsync(ct))
        {
            record.UpdatedAt = reader.GetFieldValue<DateTimeOffset>(reader.GetOrdinal("updated_at"));
        }

        return record;
    }

    public async Task<ConnectorRecord> UpdateAsync(ConnectorRecord record, CancellationToken ct = default)
    {
        if (!Guid.TryParse(record.OrganizationId, out var orgGuid))
            throw new ArgumentException("organization_id is not a valid UUID", nameof(record));

        using var conn = CreateConnection();
        await conn.OpenAsync(ct);
        await SetOrgContextAsync(conn, orgGuid, ct);
        using var cmd = conn.CreateCommand();

        cmd.CommandText = @"
            UPDATE connectors SET
                connector_type            = @connector_type,
                source_system             = @source_system,
                credential_ref            = @credential_ref,
                auth_method               = @auth_method,
                transport_mode            = @transport_mode,
                polling_interval_sec      = @polling_interval_sec,
                event_type_definitions    = @event_type_defs,
                ues_mapping               = @ues_mapping,
                retry_policy              = @retry_policy,
                rate_limit_policy         = @rate_limit_policy,
                version                   = @version,
                enabled                   = @enabled,
                backfill_supported        = @backfill_supported,
                incremental_sync_supported = @incremental_sync_supported,
                data_retention_policy     = @data_retention_policy,
                sync_log_retention_days   = @sync_log_retention_days,
                health_status             = @health_status,
                last_successful_sync_at   = @last_successful_sync_at,
                last_error                = @last_error,
                last_error_occurred_at    = @last_error_occurred_at,
                events_ingested_today     = @events_ingested_today,
                consecutive_failures      = @consecutive_failures
            WHERE id = @id AND organization_id = @org_id
            RETURNING updated_at";

        BindAll(cmd, record, orgGuid);

        await using var reader = await cmd.ExecuteReaderAsync(ct);
        if (await reader.ReadAsync(ct))
            record.UpdatedAt = reader.GetFieldValue<DateTimeOffset>(reader.GetOrdinal("updated_at"));

        return record;
    }

    // ── Read operations ───────────────────────────────────────────────────────

    public async Task<ConnectorRecord?> FindAsync(Guid connectorId, string organizationId, CancellationToken ct = default)
    {
        if (!Guid.TryParse(organizationId, out var orgGuid))
            return null;

        using var conn = CreateConnection();
        await conn.OpenAsync(ct);
        await SetOrgContextAsync(conn, orgGuid, ct);
        using var cmd = conn.CreateCommand();

        cmd.CommandText = SelectBase + " WHERE c.id = @id AND c.organization_id = @org_id";
        cmd.Parameters.AddWithValue("@id", NpgsqlDbType.Uuid, connectorId);
        cmd.Parameters.AddWithValue("@org_id", NpgsqlDbType.Uuid, orgGuid);

        await using var reader = await cmd.ExecuteReaderAsync(ct);
        return await reader.ReadAsync(ct) ? MapRow(reader) : null;
    }

    public async Task<IReadOnlyList<ConnectorRecord>> ListByOrgAsync(string organizationId, CancellationToken ct = default)
    {
        if (!Guid.TryParse(organizationId, out var orgGuid))
            return [];

        using var conn = CreateConnection();
        await conn.OpenAsync(ct);
        await SetOrgContextAsync(conn, orgGuid, ct);
        using var cmd = conn.CreateCommand();

        cmd.CommandText = SelectBase + " WHERE c.organization_id = @org_id ORDER BY c.created_at ASC";
        cmd.Parameters.AddWithValue("@org_id", NpgsqlDbType.Uuid, orgGuid);

        await using var reader = await cmd.ExecuteReaderAsync(ct);
        var result = new List<ConnectorRecord>();
        while (await reader.ReadAsync(ct))
            result.Add(MapRow(reader));

        return result;
    }

    // Cross-tenant connector enumeration is UNCONDITIONALLY rejected.
    //
    // This path previously read connectors across every tenant and depended on a BYPASSRLS
    // database role. That is incompatible with the non-superuser, non-BYPASSRLS orqentra_api
    // runtime role and unsafe under real Row-Level Security. The fence is deliberately
    // unconditional: it does not consult configuration, the current database user, or the
    // environment, so it cannot be re-enabled by changing settings later. Cross-tenant polling
    // must be owned by a dedicated scheduler service/identity, which is deferred.
    public Task<IReadOnlyList<ConnectorRecord>> ListAllEnabledBySourceSystemAsync(
        string sourceSystem, CancellationToken ct = default)
        => throw new NotSupportedException(
            "Cross-tenant connector enumeration (ListAllEnabledBySourceSystemAsync) is disabled: " +
            "cross-tenant scheduler enumeration is deferred pending a dedicated scheduler " +
            "service/identity. The resource API runtime role must never read connectors across tenants.");

    // ── Helpers ───────────────────────────────────────────────────────────────

    // RLS policies in V016 require app.current_organization_id to be set before any query.
    // orgGuid is already validated by Guid.TryParse, so interpolation is safe.
    private static async Task SetOrgContextAsync(NpgsqlConnection conn, Guid orgGuid, CancellationToken ct)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = $"SET app.current_organization_id = '{orgGuid}'";
        await cmd.ExecuteNonQueryAsync(ct);
    }

    private const string SelectBase = @"
        SELECT c.id, c.organization_id, c.connector_type, c.source_system, c.credential_ref,
               c.auth_method, c.transport_mode, c.polling_interval_sec,
               c.event_type_definitions, c.ues_mapping, c.retry_policy, c.rate_limit_policy,
               c.version, c.enabled, c.backfill_supported, c.incremental_sync_supported,
               c.data_retention_policy, c.sync_log_retention_days,
               c.health_status, c.last_successful_sync_at, c.last_error, c.last_error_occurred_at,
               c.events_ingested_today, c.consecutive_failures,
               c.created_at, c.updated_at
        FROM connectors c";

    private void BindAll(NpgsqlCommand cmd, ConnectorRecord r, Guid orgGuid)
    {
        cmd.Parameters.AddWithValue("@id", NpgsqlDbType.Uuid, r.ConnectorId);
        cmd.Parameters.AddWithValue("@org_id", NpgsqlDbType.Uuid, orgGuid);
        cmd.Parameters.AddWithValue("@connector_type", r.ConnectorType);
        cmd.Parameters.AddWithValue("@source_system", r.SourceSystem);
        cmd.Parameters.AddWithValue("@credential_ref", r.CredentialRef);
        cmd.Parameters.AddWithValue("@auth_method", r.AuthMethod);
        cmd.Parameters.AddWithValue("@transport_mode", r.TransportMode);
        cmd.Parameters.Add(new NpgsqlParameter("@polling_interval_sec",
            (object?)r.PollingIntervalSec ?? DBNull.Value));
        cmd.Parameters.AddWithValue("@event_type_defs", NpgsqlDbType.Jsonb,
            JsonSerializer.Serialize(r.EventTypeDefinitions, JsonOpts));
        cmd.Parameters.AddWithValue("@ues_mapping", NpgsqlDbType.Jsonb,
            JsonSerializer.Serialize(r.UesMapping, JsonOpts));
        cmd.Parameters.AddWithValue("@retry_policy", NpgsqlDbType.Jsonb,
            JsonSerializer.Serialize(r.RetryPolicy, JsonOpts));
        cmd.Parameters.AddWithValue("@rate_limit_policy", NpgsqlDbType.Jsonb,
            JsonSerializer.Serialize(r.RateLimitPolicy, JsonOpts));
        cmd.Parameters.AddWithValue("@version", r.Version);
        cmd.Parameters.AddWithValue("@enabled", r.Enabled);
        cmd.Parameters.Add(new NpgsqlParameter("@backfill_supported",
            (object?)r.BackfillSupported ?? DBNull.Value));
        cmd.Parameters.Add(new NpgsqlParameter("@incremental_sync_supported",
            (object?)r.IncrementalSyncSupported ?? DBNull.Value));
        cmd.Parameters.Add(new NpgsqlParameter("@data_retention_policy",
            (object?)r.DataRetentionPolicy ?? DBNull.Value));
        cmd.Parameters.Add(new NpgsqlParameter("@sync_log_retention_days",
            (object?)r.SyncLogRetentionDays ?? DBNull.Value));
        cmd.Parameters.AddWithValue("@health_status", r.Health.HealthStatus);
        cmd.Parameters.Add(new NpgsqlParameter("@last_successful_sync_at",
            (object?)r.Health.LastSuccessfulSyncAt ?? DBNull.Value));
        cmd.Parameters.Add(new NpgsqlParameter("@last_error",
            (object?)r.Health.LastError?.Message ?? DBNull.Value));
        cmd.Parameters.Add(new NpgsqlParameter("@last_error_occurred_at",
            (object?)r.Health.LastError?.OccurredAt ?? DBNull.Value));
        cmd.Parameters.AddWithValue("@events_ingested_today", r.Health.EventsIngestedToday);
        cmd.Parameters.AddWithValue("@consecutive_failures", r.Health.ConsecutiveFailures);
        cmd.Parameters.AddWithValue("@created_at", NpgsqlDbType.TimestampTz, r.CreatedAt);
        cmd.Parameters.AddWithValue("@updated_at", NpgsqlDbType.TimestampTz, r.UpdatedAt);
    }

    private static ConnectorRecord MapRow(NpgsqlDataReader r)
    {
        ConnectorLastError? lastError = null;
        var lastErrorCol = r.GetOrdinal("last_error");
        if (!r.IsDBNull(lastErrorCol))
        {
            var occurredAtCol = r.GetOrdinal("last_error_occurred_at");
            lastError = new ConnectorLastError(
                Message: r.GetString(lastErrorCol),
                OccurredAt: r.IsDBNull(occurredAtCol)
                    ? DateTimeOffset.UtcNow
                    : r.GetFieldValue<DateTimeOffset>(occurredAtCol));
        }

        var pollingCol     = r.GetOrdinal("polling_interval_sec");
        var backfillCol    = r.GetOrdinal("backfill_supported");
        var incrementalCol = r.GetOrdinal("incremental_sync_supported");
        var retentionCol   = r.GetOrdinal("data_retention_policy");
        var syncLogCol     = r.GetOrdinal("sync_log_retention_days");
        var lastSyncCol    = r.GetOrdinal("last_successful_sync_at");

        return new ConnectorRecord
        {
            ConnectorId    = r.GetGuid(r.GetOrdinal("id")),
            OrganizationId = r.GetGuid(r.GetOrdinal("organization_id")).ToString(),
            ConnectorType  = r.GetString(r.GetOrdinal("connector_type")),
            SourceSystem   = r.GetString(r.GetOrdinal("source_system")),
            CredentialRef  = r.GetString(r.GetOrdinal("credential_ref")),
            AuthMethod     = r.GetString(r.GetOrdinal("auth_method")),
            TransportMode  = r.GetString(r.GetOrdinal("transport_mode")),
            PollingIntervalSec = r.IsDBNull(pollingCol) ? null : r.GetInt32(pollingCol),
            EventTypeDefinitions = JsonSerializer.Deserialize<List<EventTypeDefinition>>(
                r.GetString(r.GetOrdinal("event_type_definitions")), JsonOpts) ?? [],
            UesMapping = JsonSerializer.Deserialize<Dictionary<string, Dictionary<string, string>>>(
                r.GetString(r.GetOrdinal("ues_mapping")), JsonOpts) ?? new(),
            RetryPolicy = JsonSerializer.Deserialize<RetryPolicy>(
                r.GetString(r.GetOrdinal("retry_policy")), JsonOpts) ?? new(),
            RateLimitPolicy = JsonSerializer.Deserialize<RateLimitPolicy>(
                r.GetString(r.GetOrdinal("rate_limit_policy")), JsonOpts) ?? new(),
            Version   = r.GetString(r.GetOrdinal("version")),
            Enabled   = r.GetBoolean(r.GetOrdinal("enabled")),
            BackfillSupported        = r.IsDBNull(backfillCol) ? null : r.GetBoolean(backfillCol),
            IncrementalSyncSupported = r.IsDBNull(incrementalCol) ? null : r.GetBoolean(incrementalCol),
            DataRetentionPolicy   = r.IsDBNull(retentionCol) ? null : r.GetString(retentionCol),
            SyncLogRetentionDays  = r.IsDBNull(syncLogCol) ? null : r.GetInt32(syncLogCol),
            CreatedAt = r.GetFieldValue<DateTimeOffset>(r.GetOrdinal("created_at")),
            UpdatedAt = r.GetFieldValue<DateTimeOffset>(r.GetOrdinal("updated_at")),
            Health = new ConnectorHealth
            {
                HealthStatus         = r.GetString(r.GetOrdinal("health_status")),
                LastSuccessfulSyncAt = r.IsDBNull(lastSyncCol) ? null : r.GetFieldValue<DateTimeOffset>(lastSyncCol),
                LastError            = lastError,
                EventsIngestedToday  = r.GetInt32(r.GetOrdinal("events_ingested_today")),
                ConsecutiveFailures  = r.GetInt32(r.GetOrdinal("consecutive_failures")),
            },
        };
    }

    // ══ IConnectorConfigurationRepository ═════════════════════════════════════
    //
    // Every write below is ONE statement. The document, the schema version and the epoch advance
    // cannot become partially inconsistent, and there is no window between checking the epoch and
    // acting on it — the check IS the UPDATE's predicate.
    //
    // The read-then-write shape this replaces is worth naming, because it looks correct:
    //
    //     SELECT configuration_revision ...      -- observe 7
    //     if (observed == expected)              -- decide in application memory
    //         UPDATE ... SET configuration = ... -- act, with the row now possibly at 8
    //
    // Nothing in this class can express that, because no method accepts a revision to store.

    public async Task<ConnectorConfigurationState?> GetConfigurationStateAsync(
        string organizationId, Guid connectorId, CancellationToken ct = default)
    {
        if (!Guid.TryParse(organizationId, out var orgGuid))
            return null;

        using var conn = CreateConnection();
        await conn.OpenAsync(ct);
        await SetOrgContextAsync(conn, orgGuid, ct);
        using var cmd = conn.CreateCommand();

        cmd.CommandText = @"
            SELECT c.configuration,
                   c.configuration_schema_version,
                   c.configuration_revision,
                   c.verified_configuration_revision
              FROM connectors c
             WHERE c.id = @id AND c.organization_id = @org_id";
        cmd.Parameters.AddWithValue("@id", NpgsqlDbType.Uuid, connectorId);
        cmd.Parameters.AddWithValue("@org_id", NpgsqlDbType.Uuid, orgGuid);

        await using var reader = await cmd.ExecuteReaderAsync(ct);
        if (!await reader.ReadAsync(ct))
            return null;   // missing OR another tenant's — deliberately the same answer

        var schemaCol   = reader.GetOrdinal("configuration_schema_version");
        var verifiedCol = reader.GetOrdinal("verified_configuration_revision");

        return new ConnectorConfigurationState
        {
            Configuration = ConnectorConfigurationJson.Deserialize(
                reader.GetString(reader.GetOrdinal("configuration"))),
            SchemaVersion    = reader.IsDBNull(schemaCol) ? null : reader.GetInt32(schemaCol),
            Revision         = reader.GetInt64(reader.GetOrdinal("configuration_revision")),
            VerifiedRevision = reader.IsDBNull(verifiedCol) ? null : reader.GetInt64(verifiedCol),
        };
    }

    public async Task<ConnectorConfigurationWriteOutcome> TryReplaceConfigurationAsync(
        string organizationId, Guid connectorId, long expectedRevision, int schemaVersion,
        ConnectorConfigurationDocument document, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(document);

        // verified_configuration_revision is ABSENT from the SET list, and that absence is the
        // mechanism: the epoch moves past the verified one, so IsCurrentRevisionVerified stops
        // being true without anything having to invalidate it. The record of what was last proven
        // good survives, which is useful and costs nothing.
        const string sql = @"
            WITH target AS MATERIALIZED (
                SELECT c.id, c.configuration_revision
                  FROM connectors c
                 WHERE c.id = @id AND c.organization_id = @org_id
            ),
            updated AS (
                UPDATE connectors c
                   SET configuration                = @configuration,
                       configuration_schema_version = @schema_version,
                       configuration_revision       = c.configuration_revision + 1
                  FROM target t
                 WHERE c.id                     = t.id
                   AND c.organization_id        = @org_id
                   AND c.configuration_revision = @expected_revision
                RETURNING c.configuration_revision AS new_revision
            )
            SELECT (SELECT count(*)                     FROM target)      AS target_visible,
                   (SELECT t.configuration_revision     FROM target t)    AS observed_revision,
                   (SELECT u.new_revision               FROM updated u)   AS new_revision";

        return await ExecuteConfigurationCasAsync(sql, organizationId, connectorId, cmd =>
        {
            cmd.Parameters.AddWithValue("@configuration", NpgsqlDbType.Jsonb,
                ConnectorConfigurationJson.Serialize(document));
            cmd.Parameters.AddWithValue("@schema_version", NpgsqlDbType.Integer, schemaVersion);
            cmd.Parameters.AddWithValue("@expected_revision", NpgsqlDbType.Bigint, expectedRevision);
        }, ct);
    }

    public async Task<ConnectorConfigurationWriteOutcome> TryAdvanceConfigurationRevisionAsync(
        string organizationId, Guid connectorId, long expectedRevision, int expectedSchemaVersion,
        CancellationToken ct = default)
    {
        // The configuration document is untouched — byte-for-byte identical afterwards — yet the
        // epoch advances. That is the whole point: a replaced credential changes the effective
        // configuration without changing one character of this JSON.
        const string sql = @"
            WITH target AS MATERIALIZED (
                SELECT c.id, c.configuration_revision
                  FROM connectors c
                 WHERE c.id = @id AND c.organization_id = @org_id
            ),
            updated AS (
                UPDATE connectors c
                   SET configuration_revision = c.configuration_revision + 1
                  FROM target t
                 WHERE c.id                           = t.id
                   AND c.organization_id              = @org_id
                   AND c.configuration_revision       = @expected_revision
                   AND c.configuration_schema_version = @expected_schema_version
                RETURNING c.configuration_revision AS new_revision
            )
            SELECT (SELECT count(*)                 FROM target)    AS target_visible,
                   (SELECT t.configuration_revision FROM target t)  AS observed_revision,
                   (SELECT u.new_revision           FROM updated u) AS new_revision";

        return await ExecuteConfigurationCasAsync(sql, organizationId, connectorId, cmd =>
        {
            cmd.Parameters.AddWithValue("@expected_revision", NpgsqlDbType.Bigint, expectedRevision);
            cmd.Parameters.AddWithValue("@expected_schema_version", NpgsqlDbType.Integer, expectedSchemaVersion);
        }, ct);
    }

    public async Task<ConnectorVerificationWriteOutcome> TryMarkConfigurationVerifiedAsync(
        string organizationId, Guid connectorId, long expectedRevision, int expectedSchemaVersion,
        CancellationToken ct = default)
    {
        // THE ONLY VALUE THIS STATEMENT CAN ASSIGN IS @expected_revision — the epoch that was
        // actually tested. It is assignable only while that epoch is still the stored one, so:
        //
        //     epoch 7 -> test starts
        //             -> configuration changes, epoch becomes 8
        //             -> the old (epoch-7) test succeeds
        //             -> WHERE configuration_revision = 7 matches nothing
        //
        // verified_configuration_revision = 8 is not merely avoided by checking first; it is
        // unreachable from this statement.
        //
        // On the schema predicate and SQL NULL: if configuration_schema_version were NULL, the
        // comparison is never true and this always reports stale — correct, since a connector with
        // no generic configuration cannot be verified. It is also unreachable in practice:
        // connectors_configuration_revision_has_schema guarantees a non-NULL schema whenever the
        // epoch is above 0, and a real verification always tests an epoch above 0.
        const string sql = @"
            WITH target AS MATERIALIZED (
                SELECT c.id, c.configuration_revision
                  FROM connectors c
                 WHERE c.id = @id AND c.organization_id = @org_id
            ),
            updated AS (
                UPDATE connectors c
                   SET verified_configuration_revision = @expected_revision
                  FROM target t
                 WHERE c.id                           = t.id
                   AND c.organization_id              = @org_id
                   AND c.configuration_revision       = @expected_revision
                   AND c.configuration_schema_version = @expected_schema_version
                RETURNING c.verified_configuration_revision AS new_revision
            )
            SELECT (SELECT count(*)                 FROM target)    AS target_visible,
                   (SELECT t.configuration_revision FROM target t)  AS observed_revision,
                   (SELECT u.new_revision           FROM updated u) AS new_revision";

        var outcome = await ExecuteConfigurationCasAsync(sql, organizationId, connectorId, cmd =>
        {
            cmd.Parameters.AddWithValue("@expected_revision", NpgsqlDbType.Bigint, expectedRevision);
            cmd.Parameters.AddWithValue("@expected_schema_version", NpgsqlDbType.Integer, expectedSchemaVersion);
        }, ct);

        // Same three shapes, different vocabulary — see ConnectorVerificationWriteStatus for why
        // "stale" and "conflict" must not share a name.
        return outcome.Status switch
        {
            ConnectorConfigurationWriteStatus.Success =>
                ConnectorVerificationWriteOutcome.Succeeded(expectedRevision),
            ConnectorConfigurationWriteStatus.NotFound =>
                ConnectorVerificationWriteOutcome.NotFound(),
            _ => ConnectorVerificationWriteOutcome.Stale(outcome.ObservedRevision ?? 0),
        };
    }

    /// <summary>
    /// Runs one compare-and-set statement and classifies the result.
    ///
    /// A zero-row UPDATE is ambiguous on its own — inaccessible connector, or epoch conflict? The
    /// CTE resolves it INSIDE the same statement rather than with a follow-up SELECT, so there is
    /// no window in which the row could appear, vanish or change between the two queries and
    /// produce the wrong classification.
    ///
    ///     target_visible = 0                 -> NotFound   (missing OR cross-tenant, one answer)
    ///     target_visible = 1, new_revision ∅ -> Conflict    (with the epoch actually stored)
    ///     new_revision present               -> Success
    ///
    /// `target` is itself filtered by organization_id and evaluated under the RLS context, so the
    /// NotFound case discloses nothing a cross-tenant caller could not already infer from a 404.
    /// </summary>
    private async Task<ConnectorConfigurationWriteOutcome> ExecuteConfigurationCasAsync(
        string sql,
        string organizationId,
        Guid connectorId,
        Action<NpgsqlCommand> bindExtra,
        CancellationToken ct)
    {
        if (!Guid.TryParse(organizationId, out var orgGuid))
            return ConnectorConfigurationWriteOutcome.NotFound();

        using var conn = CreateConnection();
        await conn.OpenAsync(ct);
        await SetOrgContextAsync(conn, orgGuid, ct);
        using var cmd = conn.CreateCommand();

        cmd.CommandText = sql;
        cmd.Parameters.AddWithValue("@id", NpgsqlDbType.Uuid, connectorId);
        cmd.Parameters.AddWithValue("@org_id", NpgsqlDbType.Uuid, orgGuid);
        bindExtra(cmd);

        await using var reader = await cmd.ExecuteReaderAsync(ct);
        if (!await reader.ReadAsync(ct))
            return ConnectorConfigurationWriteOutcome.NotFound();

        var visible = reader.GetInt64(reader.GetOrdinal("target_visible"));
        if (visible == 0)
            return ConnectorConfigurationWriteOutcome.NotFound();

        var observedCol = reader.GetOrdinal("observed_revision");
        var newCol      = reader.GetOrdinal("new_revision");

        // Every part of the statement sees one snapshot, so `target` reports the PRE-update epoch
        // even on success — which is exactly the previous revision the caller wants back.
        var observed = reader.IsDBNull(observedCol) ? (long?)null : reader.GetInt64(observedCol);

        if (reader.IsDBNull(newCol))
            return ConnectorConfigurationWriteOutcome.Conflict(observed ?? 0);

        return ConnectorConfigurationWriteOutcome.Succeeded(observed ?? 0, reader.GetInt64(newCol));
    }
}
