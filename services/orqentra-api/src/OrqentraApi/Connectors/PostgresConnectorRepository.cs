using System.Text.Json;
using Npgsql;
using NpgsqlTypes;
using OrqentraApi.Connectors.Models;

namespace OrqentraApi.Connectors;

/// <summary>
/// PostgreSQL-backed connector repository using Npgsql.
/// Connection string is read from ConnectionStrings:Postgres — never hardcoded.
/// organization_id is UUID in the database; invalid org strings silently return not-found
/// to avoid existence leakage (requirement: preserve 404 for cross-org access).
/// </summary>
public sealed class PostgresConnectorRepository(IConfiguration config) : IConnectorRepository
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
}
