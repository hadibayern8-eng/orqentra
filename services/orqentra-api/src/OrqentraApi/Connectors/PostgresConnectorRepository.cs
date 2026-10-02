using System.Globalization;
using System.Text.Json;
using Npgsql;
using NpgsqlTypes;
using OrqentraApi.Connectors.Framework.Configuration;
using OrqentraApi.Connectors.Framework.EventTypeCoverage;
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
    : IConnectorRepository, IConnectorConfigurationRepository, IConnectorHealthWriter, IConnectorDeclarationStore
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

        // event_type_definitions is DELIBERATELY ABSENT (Runtime Event-Type H1c). The declaration is written only by
        // TryReplaceDeclarationAsync — coverage-checked, CAS-guarded and audited. Naming it here would let any whole-row
        // write (a declaration-free PUT, enable, disable) carry its earlier read back over a committed replacement:
        // V042 would see the revert as a widening, keep the generation, and nothing would be audited.
        cmd.CommandText = @"
            UPDATE connectors SET
                connector_type            = @connector_type,
                source_system             = @source_system,
                credential_ref            = @credential_ref,
                auth_method               = @auth_method,
                transport_mode            = @transport_mode,
                polling_interval_sec      = @polling_interval_sec,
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


    public async Task<ConnectorConfigurationSnapshot?> GetConfigurationSnapshotAsync(
        string organizationId, Guid connectorId, CancellationToken ct = default)
    {
        if (!Guid.TryParse(organizationId, out var orgGuid))
            return null;

        using var conn = CreateConnection();
        await conn.OpenAsync(ct);
        await SetOrgContextAsync(conn, orgGuid, ct);
        using var cmd = conn.CreateCommand();

        // ONE statement, so the document, the epoch, the verification and the marker are all read
        // from the SAME row version. See the interface comment for why two reads would be wrong
        // rather than merely slower.
        cmd.CommandText = @"
            SELECT c.configuration,
                   c.configuration_schema_version,
                   c.configuration_revision,
                   c.verified_configuration_revision,
                   c.pending_secret_mutation_id,
                   c.pending_secret_mutation_started_at
              FROM connectors c
             WHERE c.id = @id AND c.organization_id = @org_id";
        cmd.Parameters.AddWithValue("@id", NpgsqlDbType.Uuid, connectorId);
        cmd.Parameters.AddWithValue("@org_id", NpgsqlDbType.Uuid, orgGuid);

        await using var reader = await cmd.ExecuteReaderAsync(ct);
        if (!await reader.ReadAsync(ct))
            return null;   // missing OR another tenant, deliberately the same answer

        var schemaCol   = reader.GetOrdinal("configuration_schema_version");
        var verifiedCol = reader.GetOrdinal("verified_configuration_revision");
        var pendingCol  = reader.GetOrdinal("pending_secret_mutation_id");
        var startedCol  = reader.GetOrdinal("pending_secret_mutation_started_at");

        return new ConnectorConfigurationSnapshot
        {
            State = new ConnectorConfigurationState
            {
                Configuration = ConnectorConfigurationJson.Deserialize(
                    reader.GetString(reader.GetOrdinal("configuration"))),
                SchemaVersion    = reader.IsDBNull(schemaCol) ? null : reader.GetInt32(schemaCol),
                Revision         = reader.GetInt64(reader.GetOrdinal("configuration_revision")),
                VerifiedRevision = reader.IsDBNull(verifiedCol) ? null : reader.GetInt64(verifiedCol),
            },
            // The operation id itself is deliberately NOT surfaced: it is a fencing coordinate, and
            // nothing above this layer is allowed to act on one.
            HasPendingSecretMutation = !reader.IsDBNull(pendingCol),
            PendingSince = reader.IsDBNull(startedCol)
                ? null
                : reader.GetFieldValue<DateTimeOffset>(startedCol),
        };
    }

    // ── D5: ownership ─────────────────────────────────────────────────────────

    public async Task<ConnectorOwnershipRow?> GetOwnershipRowAsync(
        string organizationId, Guid connectorId, CancellationToken ct = default)
    {
        if (!Guid.TryParse(organizationId, out var orgGuid))
            return null;

        using var conn = CreateConnection();
        await conn.OpenAsync(ct);
        await SetOrgContextAsync(conn, orgGuid, ct);
        using var cmd = conn.CreateCommand();

        // ONE statement. The seven-state derivation reads the four durable values AND the presence
        // of the legacy snapshot inside ues_mapping; splitting them across two reads would let
        // ownership be derived across a row-version boundary. The three reserved subtrees are
        // extracted here rather than deserializing the whole mapping, so an unrelated UES mapping
        // entry can never affect what this returns.
        cmd.CommandText = @"
            SELECT c.source_system,
                   c.credential_ref,
                   c.configuration,
                   c.configuration_schema_version,
                   c.configuration_revision,
                   c.verified_configuration_revision,
                   c.pending_secret_mutation_id,
                   c.pending_secret_mutation_started_at,
                   c.ues_mapping -> '_odoo_config'          AS legacy_snapshot,
                   c.ues_mapping -> '_odoo_runtime_legacy'  AS legacy_hint,
                   c.ues_mapping -> '_odoo_runtime_generic' AS generic_hint,
                   c.event_type_fence_generation            AS event_type_fence_generation,
                   c.event_type_definitions::text           AS event_type_definitions
              FROM connectors c
             WHERE c.id = @id AND c.organization_id = @org_id";
        cmd.Parameters.AddWithValue("@id", NpgsqlDbType.Uuid, connectorId);
        cmd.Parameters.AddWithValue("@org_id", NpgsqlDbType.Uuid, orgGuid);

        await using var reader = await cmd.ExecuteReaderAsync(ct);
        if (!await reader.ReadAsync(ct))
            return null;   // missing OR another tenant, deliberately the same answer

        var schemaCol   = reader.GetOrdinal("configuration_schema_version");
        var verifiedCol = reader.GetOrdinal("verified_configuration_revision");
        var pendingCol  = reader.GetOrdinal("pending_secret_mutation_id");
        var startedCol  = reader.GetOrdinal("pending_secret_mutation_started_at");
        var credCol     = reader.GetOrdinal("credential_ref");

        return new ConnectorOwnershipRow
        {
            ConnectorId    = connectorId,
            OrganizationId = organizationId,
            SourceSystem   = reader.GetString(reader.GetOrdinal("source_system")),
            CredentialRef  = reader.IsDBNull(credCol) ? null : reader.GetString(credCol),
            Configuration  = ConnectorConfigurationJson.Deserialize(
                                 reader.GetString(reader.GetOrdinal("configuration"))),
            ConfigurationSchemaVersion    = reader.IsDBNull(schemaCol) ? null : reader.GetInt32(schemaCol),
            ConfigurationRevision         = reader.GetInt64(reader.GetOrdinal("configuration_revision")),
            VerifiedConfigurationRevision = reader.IsDBNull(verifiedCol) ? null : reader.GetInt64(verifiedCol),
            PendingSecretMutationId       = reader.IsDBNull(pendingCol) ? null : reader.GetGuid(pendingCol),
            PendingSecretMutationStartedAt = reader.IsDBNull(startedCol)
                ? null
                : reader.GetFieldValue<DateTimeOffset>(startedCol),
            LegacySnapshot     = ReadStringMap(reader, "legacy_snapshot"),
            LegacyRuntimeHint  = ReadStringMap(reader, "legacy_hint"),
            GenericRuntimeHint = ReadStringMap(reader, "generic_hint"),
            // H1c-F3: the fence generation from THIS statement, beside the declaration it belongs to. Materialized
            // as stored (a null or non-positive value is refused when a fence is made, never defaulted here).
            EventTypeFenceGeneration = reader.IsDBNull(reader.GetOrdinal("event_type_fence_generation"))
                ? null
                : reader.GetFieldValue<long>(reader.GetOrdinal("event_type_fence_generation")),
            EventTypeDefinitionsJson = reader.IsDBNull(reader.GetOrdinal("event_type_definitions"))
                ? null
                : reader.GetString(reader.GetOrdinal("event_type_definitions")),
        };
    }

    /// <summary>
    /// A reserved ues_mapping subtree as a flat string map, or null when the key is absent.
    ///
    /// NULL AND EMPTY ARE DIFFERENT HERE and the difference decides ownership: an absent
    /// _odoo_config means "never legacy" (states 5 and 7), while a present-but-empty one is still a
    /// legacy connector. A malformed subtree is treated as ABSENT rather than throwing — this read
    /// sits underneath every execution decision, and a single corrupt entry must not take the
    /// connector offline for reads.
    /// </summary>
    private static IReadOnlyDictionary<string, string>? ReadStringMap(
        NpgsqlDataReader reader, string column)
    {
        var ordinal = reader.GetOrdinal(column);
        if (reader.IsDBNull(ordinal)) return null;

        var raw = reader.GetString(ordinal);
        if (string.IsNullOrWhiteSpace(raw) || raw == "null") return null;

        try
        {
            return JsonSerializer.Deserialize<Dictionary<string, string>>(raw, JsonOpts);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public async Task<bool> TryPatchGenericRuntimeHintAsync(
        string organizationId, Guid connectorId, long testedRevision,
        IReadOnlyDictionary<string, string> hint, CancellationToken ct = default)
    {
        // The stamp is written INSIDE the hint as well as being the CAS predicate, so a later
        // reader can tell what the hint describes even if it forgets to compare revisions.
        var stamped = new Dictionary<string, string>(hint, StringComparer.Ordinal)
        {
            [OdooRuntimeHintKeys.ConfigurationRevision] =
                testedRevision.ToString(CultureInfo.InvariantCulture),
        };

        return await PatchRuntimeHintAsync(
            organizationId, connectorId,
            ReservedConnectorMetadataKeys.OdooRuntimeGeneric, stamped,
            extraPredicates: @"
               AND c.configuration_revision      = @tested_revision
               AND c.pending_secret_mutation_id IS NULL",
            bind: cmd => cmd.Parameters.AddWithValue(
                "@tested_revision", NpgsqlDbType.Bigint, testedRevision),
            ct);
    }

    public async Task<bool> TryPatchLegacyRuntimeHintAsync(
        string organizationId, Guid connectorId,
        IReadOnlyDictionary<string, string> hint, CancellationToken ct = default)
        => await PatchRuntimeHintAsync(
            organizationId, connectorId,
            ReservedConnectorMetadataKeys.OdooRuntimeLegacy, hint,
            // The latch unset + snapshot present is exactly "legacy may still own execution"
            // (states 4 and 6). The marker clause is separate and load-bearing: recovery has
            // precedence over every ownership state, so a connector holding a marker must not
            // receive a hint even though its ownership columns still look legacy.
            extraPredicates: @"
               AND c.verified_configuration_revision IS NULL
               AND c.ues_mapping ? '_odoo_config'
               AND c.pending_secret_mutation_id      IS NULL",
            bind: null,
            ct);

    /// <summary>
    /// Patches exactly ONE top-level ues_mapping key and nothing else.
    ///
    /// jsonb_set on a single-element path cannot reach _odoo_config, the sibling runtime hint, any
    /// other mapping entry, credential_ref, or any of the seven generic configuration columns —
    /// which is the whole reason this exists instead of routing through UpdateAsync, whose
    /// whole-row rewrite would carry an in-memory ues_mapping read at some earlier moment.
    /// </summary>
    private async Task<bool> PatchRuntimeHintAsync(
        string organizationId, Guid connectorId, string reservedKey,
        IReadOnlyDictionary<string, string> hint, string extraPredicates,
        Action<NpgsqlCommand>? bind, CancellationToken ct)
    {
        if (!Guid.TryParse(organizationId, out var orgGuid))
            return false;

        using var conn = CreateConnection();
        await conn.OpenAsync(ct);
        await SetOrgContextAsync(conn, orgGuid, ct);
        using var cmd = conn.CreateCommand();

        // The reserved key is a compile-time constant from ReservedConnectorMetadataKeys, never
        // caller input — but it is still passed as a PARAMETER inside a jsonb path array rather
        // than interpolated, so this statement has no string-built identifier at all.
        cmd.CommandText = $@"
            UPDATE connectors c
               SET ues_mapping = jsonb_set(
                       COALESCE(c.ues_mapping, '{{}}'::jsonb),
                       ARRAY[@reserved_key],
                       @hint::jsonb,
                       true)
             WHERE c.id              = @id
               AND c.organization_id = @org_id
               {extraPredicates}
            RETURNING c.id";

        cmd.Parameters.AddWithValue("@id", NpgsqlDbType.Uuid, connectorId);
        cmd.Parameters.AddWithValue("@org_id", NpgsqlDbType.Uuid, orgGuid);
        cmd.Parameters.AddWithValue("@reserved_key", NpgsqlDbType.Text, reservedKey);
        cmd.Parameters.AddWithValue("@hint", NpgsqlDbType.Jsonb,
            JsonSerializer.Serialize(hint, JsonOpts));
        bind?.Invoke(cmd);

        // No rows updated is the ordinary "this hint is stale" answer, not a fault.
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        return await reader.ReadAsync(ct);
    }

    public async Task<ConnectorSecretMutationState?> GetSecretMutationStateAsync(
        string organizationId, Guid connectorId, CancellationToken ct = default)
    {
        if (!Guid.TryParse(organizationId, out var orgGuid))
            return null;

        using var conn = CreateConnection();
        await conn.OpenAsync(ct);
        await SetOrgContextAsync(conn, orgGuid, ct);
        using var cmd = conn.CreateCommand();

        cmd.CommandText = @"
            SELECT c.configuration_revision,
                   c.pending_secret_mutation_id,
                   c.pending_secret_mutation_started_at,
                   c.pending_secret_mutation_vault_base_version
              FROM connectors c
             WHERE c.id = @id AND c.organization_id = @org_id";
        cmd.Parameters.AddWithValue("@id", NpgsqlDbType.Uuid, connectorId);
        cmd.Parameters.AddWithValue("@org_id", NpgsqlDbType.Uuid, orgGuid);

        await using var reader = await cmd.ExecuteReaderAsync(ct);
        if (!await reader.ReadAsync(ct))
            return null;

        var pendingCol  = reader.GetOrdinal("pending_secret_mutation_id");
        var startedCol  = reader.GetOrdinal("pending_secret_mutation_started_at");
        var baseVerCol  = reader.GetOrdinal("pending_secret_mutation_vault_base_version");

        return new ConnectorSecretMutationState
        {
            Revision           = reader.GetInt64(reader.GetOrdinal("configuration_revision")),
            PendingOperationId = reader.IsDBNull(pendingCol) ? null : reader.GetGuid(pendingCol),
            PendingStartedAt   = reader.IsDBNull(startedCol)
                ? null
                : reader.GetFieldValue<DateTimeOffset>(startedCol),
            PendingVaultBaseVersion = reader.IsDBNull(baseVerCol) ? null : reader.GetInt64(baseVerCol),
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
        //
        // pending_secret_mutation_id IS NULL is load-bearing, not hygiene. Without it:
        //
        //     secret mutation opens at epoch 11 (marker X)
        //       -> a non-secret write advances 11 -> 12
        //       -> the mutation's completion CAS pins epoch 11 and now matches nothing
        //       -> the marker is stranded AND the secret change has landed against an epoch that
        //          did not exist when the mutation began
        //
        // Blocking the write is the cheaper half of that trade: the caller retries once the
        // mutation resolves.
        const string sql = @"
            WITH target AS MATERIALIZED (
                SELECT c.id, c.configuration_revision, c.pending_secret_mutation_id
                  FROM connectors c
                 WHERE c.id = @id AND c.organization_id = @org_id
            ),
            updated AS (
                UPDATE connectors c
                   SET configuration                = @configuration,
                       configuration_schema_version = @schema_version,
                       configuration_revision       = c.configuration_revision + 1
                  FROM target t
                 WHERE c.id                          = t.id
                   AND c.organization_id             = @org_id
                   AND c.configuration_revision      = @expected_revision
                   AND c.pending_secret_mutation_id IS NULL
                RETURNING c.configuration_revision AS new_revision
            )
            SELECT (SELECT count(*)                       FROM target)    AS target_visible,
                   (SELECT t.configuration_revision       FROM target t)  AS observed_revision,
                   (SELECT t.pending_secret_mutation_id   FROM target t)  AS observed_pending,
                   (SELECT u.new_revision                 FROM updated u) AS new_revision";

        return await ExecuteConfigurationCasAsync(
            sql, organizationId, connectorId, expectedRevision, requireAdoption: false, cmd =>
            {
                cmd.Parameters.AddWithValue("@configuration", NpgsqlDbType.Jsonb,
                    ConnectorConfigurationJson.Serialize(document));
                cmd.Parameters.AddWithValue("@schema_version", NpgsqlDbType.Integer, schemaVersion);
                cmd.Parameters.AddWithValue("@expected_revision", NpgsqlDbType.Bigint, expectedRevision);
            }, ct);
    }

    public async Task<ConnectorConfigurationWriteOutcome> TryReplaceConfigurationAndBeginSecretMutationAsync(
        string organizationId, Guid connectorId, long expectedRevision, int schemaVersion,
        ConnectorConfigurationDocument document, Guid? secretMutationOperationId,
        long? vaultBaseVersion, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(document);

        if (secretMutationOperationId == Guid.Empty)
            throw new ArgumentException(
                "The empty GUID cannot own a marker. Pass null for a write that changes no secret " +
                "material, or a real operation id.", nameof(secretMutationOperationId));

        // A marker with no baseline is a mutation no compare-and-set fence can ever exclude: that is
        // exactly the legacy unfenceable state V037 exists to stop being created. Refused here, in
        // the one method that can create one.
        if (secretMutationOperationId is not null && vaultBaseVersion is null)
            throw new ArgumentException(
                "A secret mutation must be bound to a Vault concurrency baseline; a marker without " +
                "one is unfenceable and unrecoverable.", nameof(vaultBaseVersion));

        if (secretMutationOperationId is null && vaultBaseVersion is not null)
            throw new ArgumentException(
                "A Vault baseline without an operation id describes no mutation.", nameof(vaultBaseVersion));

        if (vaultBaseVersion < 0)
            throw new ArgumentOutOfRangeException(nameof(vaultBaseVersion),
                "A Vault base version is 0 (path never existed) or a real KV v2 version.");

        // THE DOCUMENT, THE SCHEMA VERSION, THE EPOCH AND THE MARKER ARE ONE ROW IMAGE.
        //
        // Two consequences follow, and both are why this statement exists:
        //
        //   one epoch per request  - a mixed write never produces the intermediate N+1 that a
        //                            replace-then-begin sequence publishes and nobody asked for
        //   revision 0 is writable - the new image carries revision 1 AND the marker, so V036
        //                            "pending_secret_mutation_id IS NULL OR configuration_revision > 0"
        //                            is satisfied by the row as written. The separate begin
        //                            primitive cannot do this: its predicate reads the OLD epoch,
        //                            which is 0.
        //
        // There is deliberately no configuration_schema_version predicate - see the interface
        // comment. pending_secret_mutation_id IS NULL is load-bearing for the same reason it is in
        // TryReplaceConfigurationAsync: a write landing on top of an in-flight mutation would
        // strand that marker at an epoch which no longer exists.
        const string sql = @"
            WITH target AS MATERIALIZED (
                SELECT c.id, c.configuration_revision, c.pending_secret_mutation_id
                  FROM connectors c
                 WHERE c.id = @id AND c.organization_id = @org_id
            ),
            updated AS (
                UPDATE connectors c
                   SET configuration                = @configuration,
                       configuration_schema_version = @schema_version,
                       configuration_revision       = c.configuration_revision + 1,
                       pending_secret_mutation_id   = @operation_id,
                       pending_secret_mutation_started_at =
                           CASE WHEN @operation_id IS NULL THEN NULL ELSE now() END,
                       pending_secret_mutation_vault_base_version = @vault_base_version
                  FROM target t
                 WHERE c.id                          = t.id
                   AND c.organization_id             = @org_id
                   AND c.configuration_revision      = @expected_revision
                   AND c.pending_secret_mutation_id IS NULL
                RETURNING c.configuration_revision AS new_revision
            )
            SELECT (SELECT count(*)                       FROM target)    AS target_visible,
                   (SELECT t.configuration_revision       FROM target t)  AS observed_revision,
                   (SELECT t.pending_secret_mutation_id   FROM target t)  AS observed_pending,
                   (SELECT u.new_revision                 FROM updated u) AS new_revision";

        return await ExecuteConfigurationCasAsync(
            sql, organizationId, connectorId, expectedRevision, requireAdoption: false, cmd =>
            {
                cmd.Parameters.AddWithValue("@configuration", NpgsqlDbType.Jsonb,
                    ConnectorConfigurationJson.Serialize(document));
                cmd.Parameters.AddWithValue("@schema_version", NpgsqlDbType.Integer, schemaVersion);
                cmd.Parameters.AddWithValue("@expected_revision", NpgsqlDbType.Bigint, expectedRevision);
                cmd.Parameters.Add(new NpgsqlParameter("@operation_id", NpgsqlDbType.Uuid)
                {
                    Value = (object?)secretMutationOperationId ?? DBNull.Value,
                });
                cmd.Parameters.Add(new NpgsqlParameter("@vault_base_version", NpgsqlDbType.Bigint)
                {
                    Value = (object?)vaultBaseVersion ?? DBNull.Value,
                });
            }, ct);
    }

    public async Task<ConnectorConfigurationWriteOutcome> TryBeginSecretMutationAsync(
        string organizationId, Guid connectorId, long expectedRevision, int expectedSchemaVersion,
        Guid operationId, long vaultBaseVersion, CancellationToken ct = default)
    {
        if (vaultBaseVersion < 0)
            throw new ArgumentOutOfRangeException(nameof(vaultBaseVersion),
                "A Vault base version is 0 (path never existed) or a real KV v2 version.");

        if (operationId == Guid.Empty)
            throw new ArgumentException(
                "A secret mutation needs a non-empty operation id; the empty GUID cannot own a marker.",
                nameof(operationId));

        // THE EPOCH ADVANCE AND THE MARKER ARE ONE STATEMENT. That is the entire mechanism, and it
        // is why this is not two calls: a verifier that can see epoch N+1 necessarily sees the
        // marker, because they are the same row version. Split them and the window reopens.
        //
        // configuration_revision > 0 is NOT redundant with the schema predicate. V035 deliberately
        // permits the shadow state `{...} / schema 1 / revision 0`, which this must exclude — and it
        // is what keeps the live Odoo connector (epoch 0) structurally out of generic secret
        // routing.
        //
        // The document is untouched: a replaced credential changes the effective configuration
        // without changing one character of the JSON, which is exactly why the epoch — not the
        // document — is the change token.
        const string sql = @"
            WITH target AS MATERIALIZED (
                SELECT c.id, c.configuration_revision, c.pending_secret_mutation_id
                  FROM connectors c
                 WHERE c.id = @id AND c.organization_id = @org_id
            ),
            updated AS (
                UPDATE connectors c
                   SET configuration_revision                     = c.configuration_revision + 1,
                       pending_secret_mutation_id                 = @operation_id,
                       pending_secret_mutation_started_at         = now(),
                       pending_secret_mutation_vault_base_version = @vault_base_version
                  FROM target t
                 WHERE c.id                           = t.id
                   AND c.organization_id              = @org_id
                   AND c.configuration_revision       = @expected_revision
                   AND c.configuration_schema_version = @expected_schema_version
                   AND c.configuration_revision       > 0
                   AND c.pending_secret_mutation_id  IS NULL
                RETURNING c.configuration_revision AS new_revision
            )
            SELECT (SELECT count(*)                       FROM target)    AS target_visible,
                   (SELECT t.configuration_revision       FROM target t)  AS observed_revision,
                   (SELECT t.pending_secret_mutation_id   FROM target t)  AS observed_pending,
                   (SELECT u.new_revision                 FROM updated u) AS new_revision";

        return await ExecuteConfigurationCasAsync(
            sql, organizationId, connectorId, expectedRevision, requireAdoption: true, cmd =>
            {
                cmd.Parameters.AddWithValue("@expected_revision", NpgsqlDbType.Bigint, expectedRevision);
                cmd.Parameters.AddWithValue("@expected_schema_version", NpgsqlDbType.Integer, expectedSchemaVersion);
                cmd.Parameters.AddWithValue("@operation_id", NpgsqlDbType.Uuid, operationId);
                cmd.Parameters.AddWithValue("@vault_base_version", NpgsqlDbType.Bigint, vaultBaseVersion);
            }, ct);
    }

    public async Task<ConnectorSecretMutationCompletionOutcome> TryCompleteSecretMutationAsync(
        string organizationId, Guid connectorId, long mutationRevision, Guid operationId,
        CancellationToken ct = default)
    {
        if (operationId == Guid.Empty)
            throw new ArgumentException(
                "A completion needs the operation id that opened the mutation.", nameof(operationId));

        // BOTH predicates are required. Operation-id alone would let a retry of a superseded attempt
        // unblock a connector whose epoch has since moved; epoch alone would let any operation clear
        // any other's marker. There is no force-clear variant of this method anywhere.
        const string sql = @"
            WITH target AS MATERIALIZED (
                SELECT c.id, c.configuration_revision, c.pending_secret_mutation_id
                  FROM connectors c
                 WHERE c.id = @id AND c.organization_id = @org_id
            ),
            updated AS (
                UPDATE connectors c
                   SET pending_secret_mutation_id                 = NULL,
                       pending_secret_mutation_started_at         = NULL,
                       pending_secret_mutation_vault_base_version = NULL
                  FROM target t
                 WHERE c.id                          = t.id
                   AND c.organization_id             = @org_id
                   AND c.configuration_revision      = @mutation_revision
                   AND c.pending_secret_mutation_id  = @operation_id
                RETURNING c.configuration_revision AS new_revision
            )
            SELECT (SELECT count(*)                     FROM target)    AS target_visible,
                   (SELECT t.configuration_revision     FROM target t)  AS observed_revision,
                   (SELECT t.pending_secret_mutation_id FROM target t)  AS observed_pending,
                   (SELECT u.new_revision               FROM updated u) AS new_revision";

        if (!Guid.TryParse(organizationId, out var orgGuid))
            return ConnectorSecretMutationCompletionOutcome.NotFound();

        using var conn = CreateConnection();
        await conn.OpenAsync(ct);
        await SetOrgContextAsync(conn, orgGuid, ct);
        using var cmd = conn.CreateCommand();

        cmd.CommandText = sql;
        cmd.Parameters.AddWithValue("@id", NpgsqlDbType.Uuid, connectorId);
        cmd.Parameters.AddWithValue("@org_id", NpgsqlDbType.Uuid, orgGuid);
        cmd.Parameters.AddWithValue("@mutation_revision", NpgsqlDbType.Bigint, mutationRevision);
        cmd.Parameters.AddWithValue("@operation_id", NpgsqlDbType.Uuid, operationId);

        await using var reader = await cmd.ExecuteReaderAsync(ct);
        if (!await reader.ReadAsync(ct))
            return ConnectorSecretMutationCompletionOutcome.NotFound();

        if (reader.GetInt64(reader.GetOrdinal("target_visible")) == 0)
            return ConnectorSecretMutationCompletionOutcome.NotFound();

        var observedCol = reader.GetOrdinal("observed_revision");
        var observed = reader.IsDBNull(observedCol) ? (long?)null : reader.GetInt64(observedCol);

        return reader.IsDBNull(reader.GetOrdinal("new_revision"))
            ? ConnectorSecretMutationCompletionOutcome.NotOwned(observed)
            : ConnectorSecretMutationCompletionOutcome.Succeeded(observed ?? 0);
    }

    public async Task<ConnectorVerificationWriteOutcome> TryMarkConfigurationVerifiedAsync(
        string organizationId, Guid connectorId, long expectedRevision, int expectedSchemaVersion,
        CancellationToken ct = default)
    {
        // THE ONLY VALUE THIS STATEMENT CAN ASSIGN IS @expected_revision — the epoch that was
        // actually tested. It is assignable only while that epoch is still the stored one AND no
        // secret mutation owns the marker:
        //
        //     epoch 7 -> test starts
        //             -> configuration changes, epoch becomes 8
        //             -> the old (epoch-7) test succeeds
        //             -> WHERE configuration_revision = 7 matches nothing        [stale]
        //
        //     epoch 10 -> secret mutation opens: epoch 11, marker X
        //              -> a verifier reads epoch 11 and tests the not-yet-changed secret
        //              -> WHERE pending_secret_mutation_id IS NULL matches nothing   [in progress]
        //
        // The second predicate is the one this phase exists for. Without it the verifier certifies
        // epoch 11 against the OLD secret, and the writer then changes the secret underneath a
        // "verified" epoch.
        //
        // On the schema predicate and SQL NULL: if configuration_schema_version were NULL the
        // comparison is never true and this always reports stale — correct, since a connector with
        // no generic configuration cannot be verified. It is also unreachable in practice, because
        // connectors_configuration_revision_has_schema guarantees a non-NULL schema whenever the
        // epoch is above 0, and a real verification always tests an epoch above 0.
        const string sql = @"
            WITH target AS MATERIALIZED (
                SELECT c.id, c.configuration_revision, c.pending_secret_mutation_id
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
                   AND c.pending_secret_mutation_id  IS NULL
                RETURNING c.verified_configuration_revision AS new_revision
            )
            SELECT (SELECT count(*)                       FROM target)    AS target_visible,
                   (SELECT t.configuration_revision       FROM target t)  AS observed_revision,
                   (SELECT t.pending_secret_mutation_id   FROM target t)  AS observed_pending,
                   (SELECT u.new_revision                 FROM updated u) AS new_revision";

        var outcome = await ExecuteConfigurationCasAsync(
            sql, organizationId, connectorId, expectedRevision, requireAdoption: false, cmd =>
            {
                cmd.Parameters.AddWithValue("@expected_revision", NpgsqlDbType.Bigint, expectedRevision);
                cmd.Parameters.AddWithValue("@expected_schema_version", NpgsqlDbType.Integer, expectedSchemaVersion);
            }, ct);

        // Same shapes, different vocabulary — see ConnectorVerificationWriteStatus for why "stale"
        // and "conflict" must not share a name, and why "in progress" is a third thing again.
        return outcome.Status switch
        {
            ConnectorConfigurationWriteStatus.Success =>
                ConnectorVerificationWriteOutcome.Succeeded(expectedRevision),
            ConnectorConfigurationWriteStatus.NotFound =>
                ConnectorVerificationWriteOutcome.NotFound(),
            ConnectorConfigurationWriteStatus.SecretMutationInProgress =>
                ConnectorVerificationWriteOutcome.MutationInProgress(outcome.ObservedRevision ?? 0),
            _ => ConnectorVerificationWriteOutcome.Stale(outcome.ObservedRevision ?? 0),
        };
    }

    /// <summary>
    /// Runs one compare-and-set statement and classifies the result.
    ///
    /// A zero-row UPDATE is ambiguous on its own — inaccessible connector, epoch conflict, pending
    /// mutation, or unadopted configuration? The CTE resolves it INSIDE the same statement rather
    /// than with a follow-up SELECT, so there is no window in which the row could appear, vanish or
    /// change between two queries and produce the wrong classification.
    ///
    ///     target_visible = 0            -> NotFound   (missing OR cross-tenant, one answer)
    ///     new_revision present          -> Success
    ///     observed_revision ≠ expected  -> RevisionConflict
    ///     observed_pending ≠ null       -> SecretMutationInProgress
    ///     observed_revision = 0         -> ConfigurationNotAdopted   (adoption-gated calls only)
    ///     otherwise                     -> RevisionConflict (schema mismatch)
    ///
    /// The order is deliberate: a caller holding a stale epoch is told about the epoch first, since
    /// that is the fact it must act on, and only a caller whose epoch is genuinely current learns
    /// that a mutation is in flight.
    ///
    /// `target` is itself filtered by organization_id and evaluated under the RLS context, so the
    /// NotFound case discloses nothing a cross-tenant caller could not already infer from a 404.
    /// </summary>
    private async Task<ConnectorConfigurationWriteOutcome> ExecuteConfigurationCasAsync(
        string sql,
        string organizationId,
        Guid connectorId,
        long expectedRevision,
        bool requireAdoption,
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
        var pendingCol  = reader.GetOrdinal("observed_pending");
        var newCol      = reader.GetOrdinal("new_revision");

        // Every part of the statement sees one snapshot, so `target` reports the PRE-update epoch
        // even on success — which is exactly the previous revision the caller wants back.
        var observed = reader.IsDBNull(observedCol) ? 0L : reader.GetInt64(observedCol);
        var pending  = !reader.IsDBNull(pendingCol);

        if (!reader.IsDBNull(newCol))
            return ConnectorConfigurationWriteOutcome.Succeeded(observed, reader.GetInt64(newCol));

        if (observed != expectedRevision)
            return ConnectorConfigurationWriteOutcome.Conflict(observed);

        if (pending)
            return ConnectorConfigurationWriteOutcome.MutationInProgress(observed);

        if (requireAdoption && observed == 0)
            return ConnectorConfigurationWriteOutcome.NotAdopted(observed);

        // The epoch matches, nothing is pending, adoption is satisfied — the only predicate left is
        // the schema version. Reported as a conflict because the caller's view of the connector is
        // out of date in exactly the same way.
        return ConnectorConfigurationWriteOutcome.Conflict(observed);
    }

    // -- Event-type declaration replacement (IConnectorDeclarationStore, Runtime Event-Type H1c) ------------
    //
    // ONE CONNECTION, ONE TRANSACTION, ONE ROW LOCK. The declaration, every V042 trigger effect it causes and the
    // success audit commit together or not at all.
    //
    // THE CAS IS THE DECLARATION AND THE FENCE, NOTHING ELSE. The locked row's event_type_definitions::text and
    // event_type_fence_generation must still be what the operation observed; otherwise a concurrent declaration writer
    // won and this one is a Conflict. updated_at, health, configuration_revision and every other column are NOT part
    // of the token, so a health observation or a configuration write never makes a declaration edit fail.
    //
    // SUPPLIED FIELDS ONLY. The UPDATE names the declaration plus exactly the descriptive fields the request carried.
    // It never names a health column, enabled, credential_ref, configuration, verification, pending-mutation or sync
    // timestamp column, so it cannot carry a stale value over a concurrent writer of those. Server-owned ues_mapping
    // entries are carried forward from the LOCKED row, not from an earlier read.
    //
    // V042 OWNS THE FENCE. Nothing here writes event_type_fence_generation or the history table (this role holds no
    // history privilege at all). The resulting generation is READ BACK and checked against the change's
    // classification; a disagreement rolls everything back.

    /// <summary>The audit action of a successful, persisted declaration change.</summary>
    public const string DeclarationUpdatedAuditAction = "connector.event_type_definitions.updated";

    private const string DeclarationLockSql = @"
        SELECT c.event_type_definitions::text                                                    AS declaration,
               c.event_type_fence_generation                                                     AS generation,
               encode(sha256(convert_to(c.event_type_definitions::text, 'UTF8')), 'hex')         AS declaration_sha256,
               (@candidate::jsonb)::text = c.event_type_definitions::text                          AS unchanged
          FROM connectors c
         WHERE c.id = @id AND c.organization_id = @org_id
           FOR UPDATE";

    private static readonly string[] ReservedUesMappingKeys = [.. ReservedConnectorMetadataKeys.All.Order(StringComparer.Ordinal)];

    public async Task<ConnectorDeclarationReplacementOutcome> TryReplaceDeclarationAsync(
        ConnectorDeclarationReplacementCommand command, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        if (!Guid.TryParse(command.OrganizationId, out var orgGuid))
            return ConnectorDeclarationReplacementOutcome.NotFound();

        await using var conn = CreateConnection();
        await conn.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);

        // Transaction-local tenant context: V042's record trigger inherits it and refuses a mismatch.
        await using (var ctx = new NpgsqlCommand("SELECT set_config('app.current_organization_id', @org, true)", conn, tx))
        {
            ctx.Parameters.AddWithValue("@org", NpgsqlDbType.Text, orgGuid.ToString());
            await ctx.ExecuteNonQueryAsync(ct);
        }

        // ── 1. LOCK AND OBSERVE ────────────────────────────────────────────────────────────────────────────────
        string? lockedDeclaration;
        long lockedGeneration;
        string oldSha;
        bool unchanged;
        await using (var lockCmd = new NpgsqlCommand(DeclarationLockSql, conn, tx))
        {
            lockCmd.Parameters.AddWithValue("@id", NpgsqlDbType.Uuid, command.ConnectorId);
            lockCmd.Parameters.AddWithValue("@org_id", NpgsqlDbType.Uuid, orgGuid);
            lockCmd.Parameters.AddWithValue("@candidate", NpgsqlDbType.Text, command.CandidateDeclarationJson);
            await using var reader = await lockCmd.ExecuteReaderAsync(ct);
            if (!await reader.ReadAsync(ct))
                return ConnectorDeclarationReplacementOutcome.NotFound(); // the transaction rolls back on dispose

            lockedDeclaration = reader.IsDBNull(0) ? null : reader.GetString(0);
            lockedGeneration = reader.GetInt64(1);
            oldSha = reader.GetString(2);
            unchanged = reader.GetBoolean(3);
        }

        // ── 2. CAS: still the declaration and fence this operation observed? ────────────────────────────────────
        if (!string.Equals(lockedDeclaration, command.ObservedDeclarationJson, StringComparison.Ordinal)
            || lockedGeneration != command.ObservedGeneration)
        {
            return ConnectorDeclarationReplacementOutcome.Conflicted();
        }

        // ── 3. THE SUPPLIED-FIELD UPDATE (V042's triggers fire here) ────────────────────────────────────────────
        long newGeneration;
        string newSha;
        await using (var update = new NpgsqlCommand { Connection = conn, Transaction = tx })
        {
            var sets = new List<string> { "event_type_definitions = @candidate::jsonb" };
            BindSuppliedFields(update, command.OtherFields, sets);

            update.CommandText = $@"
                UPDATE connectors c SET
                    {string.Join(",\n                    ", sets)}
                 WHERE c.id = @id AND c.organization_id = @org_id
                   AND c.event_type_definitions::text = @observed
                   AND c.event_type_fence_generation  = @observed_generation
                RETURNING c.event_type_fence_generation                                             AS generation,
                          encode(sha256(convert_to(c.event_type_definitions::text, 'UTF8')), 'hex') AS declaration_sha256";
            update.Parameters.AddWithValue("@id", NpgsqlDbType.Uuid, command.ConnectorId);
            update.Parameters.AddWithValue("@org_id", NpgsqlDbType.Uuid, orgGuid);
            update.Parameters.AddWithValue("@candidate", NpgsqlDbType.Text, command.CandidateDeclarationJson);
            update.Parameters.AddWithValue("@observed", NpgsqlDbType.Text, (object?)lockedDeclaration ?? DBNull.Value);
            update.Parameters.AddWithValue("@observed_generation", NpgsqlDbType.Bigint, lockedGeneration);

            await using var reader = await update.ExecuteReaderAsync(ct);
            if (!await reader.ReadAsync(ct))
                return ConnectorDeclarationReplacementOutcome.Conflicted();
            newGeneration = reader.GetInt64(0);
            newSha = reader.GetString(1);
        }

        // ── 4. VERIFY WHAT V042 DID ─────────────────────────────────────────────────────────────────────────────
        var expected = unchanged
            ? lockedGeneration
            : lockedGeneration + (command.ExpectGenerationAdvance ? 1 : 0);
        if (newGeneration != expected)
            throw new ConnectorDeclarationFenceInvariantException(); // disposal rolls back every effect

        if (unchanged)
        {
            // The exact stored declaration: no history change, no generation change, no audit. Other supplied fields
            // (if any) still apply, exactly as a PUT without a declaration would.
            await tx.CommitAsync(ct);
            return new ConnectorDeclarationReplacementOutcome(
                ConnectorDeclarationReplacementStatus.DeclarationUnchanged, lockedGeneration, newGeneration);
        }

        // ── 5. THE SUCCESS AUDIT, SAME CONNECTION, SAME TRANSACTION ─────────────────────────────────────────────
        // Safe facts only: generations, canonical-text hashes, counts and the approved catalog identifiers. Never the
        // declaration JSON, its default_* metadata, configuration, URLs or credentials.
        var audit = command.Audit;
        var changes = JsonSerializer.Serialize(new
        {
            old_fence_generation = lockedGeneration,
            new_fence_generation = newGeneration,
            old_declaration_sha256 = oldSha,
            new_declaration_sha256 = newSha,
            old_event_type_count = audit.OldEventTypeCount,
            new_event_type_count = audit.NewEventTypeCount,
            added_count = audit.AddedEventTypes.Count,
            removed_count = audit.RemovedEventTypes.Count,
            added_event_types = audit.AddedEventTypes,
            removed_event_types = audit.RemovedEventTypes,
            request_id = audit.Actor.RequestId,
        });

        await using (var insert = new NpgsqlCommand(@"
                INSERT INTO audit_log
                    (organization_id, actor_user_id, action, resource_type, resource_id, changes)
                VALUES
                    (@org_id, @actor, @action, 'connector', @resource_id, @changes::jsonb)", conn, tx))
        {
            insert.Parameters.AddWithValue("@org_id", NpgsqlDbType.Uuid, orgGuid);
            insert.Parameters.Add(new NpgsqlParameter("@actor", NpgsqlDbType.Uuid)
            {
                Value = Guid.TryParse(audit.Actor.UserId, out var actorGuid) ? actorGuid : DBNull.Value,
            });
            insert.Parameters.AddWithValue("@action", NpgsqlDbType.Text, DeclarationUpdatedAuditAction);
            insert.Parameters.AddWithValue("@resource_id", NpgsqlDbType.Text, command.ConnectorId.ToString());
            insert.Parameters.AddWithValue("@changes", NpgsqlDbType.Text, changes);
            await insert.ExecuteNonQueryAsync(ct);
        }

        await tx.CommitAsync(ct);
        return new ConnectorDeclarationReplacementOutcome(
            ConnectorDeclarationReplacementStatus.Replaced, lockedGeneration, newGeneration);
    }

    /// <summary>
    /// Appends a SET clause for each SUPPLIED descriptive field. Column names are fixed literals here; every value is a
    /// bound parameter. ues_mapping keeps the PUT's documented semantics — the caller's map replaces the previous one —
    /// while the server-owned reserved entries are carried forward from the locked row.
    /// </summary>
    private static void BindSuppliedFields(NpgsqlCommand cmd, ConnectorSuppliedFieldUpdate f, List<string> sets)
    {
        if (f.AuthMethod is not null)
        {
            sets.Add("auth_method = @auth_method");
            cmd.Parameters.AddWithValue("@auth_method", NpgsqlDbType.Text, f.AuthMethod);
        }
        if (f.TransportMode is not null)
        {
            sets.Add("transport_mode = @transport_mode");
            cmd.Parameters.AddWithValue("@transport_mode", NpgsqlDbType.Text, f.TransportMode);
        }
        if (f.PollingIntervalSec is not null)
        {
            sets.Add("polling_interval_sec = @polling_interval_sec");
            cmd.Parameters.AddWithValue("@polling_interval_sec", NpgsqlDbType.Integer, f.PollingIntervalSec.Value);
        }
        if (f.UesMapping is not null)
        {
            sets.Add(@"ues_mapping = (@ues_mapping::jsonb) || COALESCE(
                        (SELECT jsonb_object_agg(e.key, e.value) FROM jsonb_each(c.ues_mapping) e
                          WHERE e.key = ANY(@reserved_keys)), '{}'::jsonb)");
            cmd.Parameters.AddWithValue("@ues_mapping", NpgsqlDbType.Text, JsonSerializer.Serialize(f.UesMapping, JsonOpts));
            cmd.Parameters.AddWithValue("@reserved_keys", NpgsqlDbType.Array | NpgsqlDbType.Text, ReservedUesMappingKeys);
        }
        if (f.RetryPolicy is not null)
        {
            sets.Add("retry_policy = @retry_policy::jsonb");
            cmd.Parameters.AddWithValue("@retry_policy", NpgsqlDbType.Text, JsonSerializer.Serialize(f.RetryPolicy, JsonOpts));
        }
        if (f.RateLimitPolicy is not null)
        {
            sets.Add("rate_limit_policy = @rate_limit_policy::jsonb");
            cmd.Parameters.AddWithValue("@rate_limit_policy", NpgsqlDbType.Text, JsonSerializer.Serialize(f.RateLimitPolicy, JsonOpts));
        }
        if (f.Version is not null)
        {
            sets.Add("version = @version");
            cmd.Parameters.AddWithValue("@version", NpgsqlDbType.Text, f.Version);
        }
        if (f.BackfillSupported is not null)
        {
            sets.Add("backfill_supported = @backfill_supported");
            cmd.Parameters.AddWithValue("@backfill_supported", NpgsqlDbType.Boolean, f.BackfillSupported.Value);
        }
        if (f.IncrementalSyncSupported is not null)
        {
            sets.Add("incremental_sync_supported = @incremental_sync_supported");
            cmd.Parameters.AddWithValue("@incremental_sync_supported", NpgsqlDbType.Boolean, f.IncrementalSyncSupported.Value);
        }
        if (f.DataRetentionPolicy is not null)
        {
            sets.Add("data_retention_policy = @data_retention_policy");
            cmd.Parameters.AddWithValue("@data_retention_policy", NpgsqlDbType.Text, f.DataRetentionPolicy);
        }
        if (f.SyncLogRetentionDays is not null)
        {
            sets.Add("sync_log_retention_days = @sync_log_retention_days");
            cmd.Parameters.AddWithValue("@sync_log_retention_days", NpgsqlDbType.Integer, f.SyncLogRetentionDays.Value);
        }
    }

// -- Runtime health (IConnectorHealthWriter) --------------------------------
    //
    // FIVE COLUMNS, NAMED EXPLICITLY, AND NEVER A SIXTH. Each statement below writes only from
    // {health_status, last_error, last_error_occurred_at, consecutive_failures,
    // last_successful_sync_at}. None of them reads a ConnectorRecord, so none of them can carry a
    // stale in-memory ues_mapping, credential_ref, enabled flag or configuration column back into
    // the row the way the whole-row UpdateAsync above does. That is the entire reason this region
    // exists beside UpdateAsync rather than inside it.
    //
    // updated_at MOVES, AND IS PURELY DESCRIPTIVE. V007's set_updated_at trigger stamps it on every
    // UPDATE, so a health observation advances it. It is NOT a concurrency token: nothing compares
    // it, no ETag is derived from it, and configuration concurrency is decided by
    // configuration_revision, which no statement here touches.
    //
    // THE PREDICATE IS TENANT-SAFE AND LIFECYCLE-SAFE, AND NOTHING ELSE. (id, organization_id)
    // together, plus "not disabled" so the control plane keeps ownership of that status.
    // Deliberately NO source_system clause and NO revision clause: health is not verification, and
    // making a reporting write depend on a verified epoch would couple the two.

    /// <summary>
    /// A reachability success resolves everything a source failure can record. It does NOT advance
    /// last_successful_sync_at: that column means a sync cycle completed, and a test connection must
    /// not be able to claim it.
    /// </summary>
    public Task<bool> RecordSourceReachableAsync(
        string organizationId, Guid connectorId, CancellationToken ct = default)
        => ExecuteHealthWriteAsync(organizationId, connectorId, @"
            UPDATE connectors
               SET health_status          = 'healthy',
                   last_error             = NULL,
                   last_error_occurred_at = NULL,
                   consecutive_failures   = 0
             WHERE id              = @id
               AND organization_id = @org_id
               AND health_status  <> 'disabled'", bind: null, ct: ct);

    /// <summary>
    /// THE INCREMENT AND THE THRESHOLD ARE ONE STATEMENT, AND THAT IS THE SAFETY PROPERTY.
    ///
    /// Every reference to consecutive_failures on the right-hand side of a SET list sees the row as
    /// it was BEFORE this statement, so "consecutive_failures + 1" inside the CASE is the same value
    /// assigned to the column - one expression, evaluated once, against one row version.
    ///
    /// NO INCREMENT CAN BE LOST. Under READ COMMITTED a second concurrent UPDATE of the same row
    /// blocks on the first one's row lock, then re-checks its WHERE against the committed new
    /// version and re-evaluates its SET expressions against it - so two concurrent failures from 0
    /// land on 2, not 1. A C# read, add, write would read 0 twice and store 1. No retry loop is
    /// needed because nothing here retries.
    ///
    /// The re-check cannot silently drop the second write: the only statuses this statement can
    /// produce are healthy, degraded and failed, and none of them fails the "not disabled" clause.
    /// </summary>
    public Task<bool> RecordSourceUnreachableAsync(
        string organizationId, Guid connectorId, string errorMessage,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(errorMessage);

        return ExecuteHealthWriteAsync(organizationId, connectorId, @"
            UPDATE connectors
               SET consecutive_failures   = consecutive_failures + 1,
                   last_error             = @error,
                   last_error_occurred_at = NOW(),
                   health_status = CASE
                       WHEN health_status = 'failed'                 THEN 'failed'
                       WHEN consecutive_failures + 1 >= @failed_at   THEN 'failed'
                       WHEN consecutive_failures + 1 >= @degraded_at THEN 'degraded'
                       ELSE 'healthy'
                   END
             WHERE id              = @id
               AND organization_id = @org_id
               AND health_status  <> 'disabled'",
            bind: cmd =>
            {
                cmd.Parameters.AddWithValue("@error", NpgsqlDbType.Text, errorMessage);
                cmd.Parameters.AddWithValue(
                    "@failed_at", NpgsqlDbType.Integer, ConnectorHealthThresholds.FailedAt);
                cmd.Parameters.AddWithValue(
                    "@degraded_at", NpgsqlDbType.Integer, ConnectorHealthThresholds.DegradedAt);
            },
            ct: ct);
    }

    /// <summary>
    /// Failed immediately, and the failure STREAK is deliberately left alone - it counts source
    /// reachability, and a connector with an absent secret never reached a source.
    /// </summary>
    public Task<bool> RecordConfigurationFaultAsync(
        string organizationId, Guid connectorId, string errorMessage,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(errorMessage);

        return ExecuteHealthWriteAsync(organizationId, connectorId, @"
            UPDATE connectors
               SET health_status          = 'failed',
                   last_error             = @error,
                   last_error_occurred_at = NOW()
             WHERE id              = @id
               AND organization_id = @org_id
               AND health_status  <> 'disabled'",
            bind: cmd => cmd.Parameters.AddWithValue("@error", NpgsqlDbType.Text, errorMessage),
            ct: ct);
    }

    /// <summary>
    /// ONE COLUMN. A clean cycle is what this records, so it asserts nothing about status and
    /// nothing about the failure streak - the reachability observation earlier in the same run
    /// already did.
    /// </summary>
    public Task<bool> RecordSuccessfulSyncAsync(
        string organizationId, Guid connectorId, CancellationToken ct = default)
        => ExecuteHealthWriteAsync(organizationId, connectorId, @"
            UPDATE connectors
               SET last_successful_sync_at = NOW()
             WHERE id              = @id
               AND organization_id = @org_id
               AND health_status  <> 'disabled'", bind: null, ct: ct);

    /// <summary>
    /// The one execution shape all four share: tenant context on the same physical connection as the
    /// statement, then exactly one UPDATE.
    ///
    /// AFFECTED ROWS, NOT RETURNING. RETURNING could not distinguish "missing" from "another
    /// tenant's" from "disabled" anyway - a statement matching zero rows returns zero rows - so it
    /// would buy nothing and would want SELECT on a path that only writes. Zero affected rows is the
    /// complete answer this layer needs: the observation was not applied.
    ///
    /// An unparseable organization string is not-applied rather than a throw, matching FindAsync: a
    /// caller learns nothing about whether any connector exists.
    /// </summary>
    private async Task<bool> ExecuteHealthWriteAsync(
        string organizationId, Guid connectorId, string sql,
        Action<NpgsqlCommand>? bind, CancellationToken ct)
    {
        if (!Guid.TryParse(organizationId, out var orgGuid))
            return false;

        using var conn = CreateConnection();
        await conn.OpenAsync(ct);
        await SetOrgContextAsync(conn, orgGuid, ct);
        using var cmd = conn.CreateCommand();

        cmd.CommandText = sql;
        cmd.Parameters.AddWithValue("@id", NpgsqlDbType.Uuid, connectorId);
        cmd.Parameters.AddWithValue("@org_id", NpgsqlDbType.Uuid, orgGuid);
        bind?.Invoke(cmd);

        return await cmd.ExecuteNonQueryAsync(ct) > 0;
    }

}
