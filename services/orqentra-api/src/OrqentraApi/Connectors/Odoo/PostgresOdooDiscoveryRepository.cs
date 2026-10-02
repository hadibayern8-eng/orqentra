using System.Text.Json;
using Npgsql;
using NpgsqlTypes;

namespace OrqentraApi.Connectors.Odoo;

/// <summary>
/// PostgreSQL-backed implementation of IOdooDiscoveryRepository.
/// Follows the RLS pattern: every query is preceded by SET app.current_organization_id.
/// Snapshot JSON is stored as JSONB in odoo_discovery_snapshots.
/// </summary>
public sealed class PostgresOdooDiscoveryRepository(IConfiguration config)
    : IOdooDiscoveryRepository
{
    internal static readonly JsonSerializerOptions JsonOpts = new(JsonSerializerDefaults.Web);

    /// <summary>
    /// THE definition of "latest" for a connector's discovery snapshot: newest <c>discovered_at</c>, tenant- and
    /// connector-bound. Shared with <see cref="OdooDiscoveryReadOnlyScanReader"/> so the fleet coverage preflight (H1d)
    /// and every run's plan freeze can never disagree about which snapshot is current.
    /// </summary>
    internal const string LatestSnapshotFilter = @"
            WHERE organization_id = @org_id AND connector_id = @connector_id
            ORDER BY discovered_at DESC
            LIMIT 1";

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

    public async Task<Guid> SaveSnapshotAsync(
        OdooDiscoverySnapshot snapshot, CancellationToken ct = default)
    {
        if (!Guid.TryParse(snapshot.OrganizationId, out var orgGuid))
            return snapshot.SnapshotId;
        if (!Guid.TryParse(snapshot.ConnectorId, out var connGuid))
            connGuid = Guid.Empty;

        using var conn = CreateConnection();
        await conn.OpenAsync(ct);
        await SetOrgContextAsync(conn, orgGuid, ct);

        using var cmd = conn.CreateCommand();
        cmd.CommandText = @"
            INSERT INTO odoo_discovery_snapshots
                (snapshot_id, organization_id, connector_id,
                 odoo_version, api_mode, timezone, date_format,
                 modules, sync_plan, status, error, discovered_at)
            VALUES
                (@snapshot_id, @org_id, @connector_id,
                 @odoo_version, @api_mode, @timezone, @date_format,
                 @modules::jsonb, @sync_plan::jsonb, @status, @error, @discovered_at)
            ON CONFLICT (snapshot_id) DO NOTHING
            RETURNING snapshot_id";

        cmd.Parameters.AddWithValue("@snapshot_id",   NpgsqlDbType.Uuid, snapshot.SnapshotId);
        cmd.Parameters.AddWithValue("@org_id",        NpgsqlDbType.Uuid, orgGuid);
        cmd.Parameters.AddWithValue("@connector_id",  NpgsqlDbType.Uuid, connGuid);
        cmd.Parameters.Add(new NpgsqlParameter("@odoo_version", NpgsqlDbType.Text)
            { Value = (object?)snapshot.OdooVersion ?? DBNull.Value });
        cmd.Parameters.Add(new NpgsqlParameter("@api_mode", NpgsqlDbType.Text)
            { Value = (object?)snapshot.ApiMode ?? DBNull.Value });
        cmd.Parameters.Add(new NpgsqlParameter("@timezone", NpgsqlDbType.Text)
            { Value = (object?)snapshot.Timezone ?? DBNull.Value });
        cmd.Parameters.Add(new NpgsqlParameter("@date_format", NpgsqlDbType.Text)
            { Value = (object?)snapshot.DateFormat ?? DBNull.Value });
        cmd.Parameters.AddWithValue("@modules",
            JsonSerializer.Serialize(snapshot.Modules, JsonOpts));
        cmd.Parameters.AddWithValue("@sync_plan",
            JsonSerializer.Serialize(snapshot.SyncPlan, JsonOpts));
        cmd.Parameters.AddWithValue("@status",        snapshot.Status);
        cmd.Parameters.Add(new NpgsqlParameter("@error", NpgsqlDbType.Text)
            { Value = (object?)snapshot.Error ?? DBNull.Value });
        cmd.Parameters.AddWithValue("@discovered_at",
            NpgsqlDbType.TimestampTz, snapshot.DiscoveredAt);

        await cmd.ExecuteNonQueryAsync(ct);
        return snapshot.SnapshotId;
    }

    public async Task<OdooDiscoverySnapshot?> GetLatestSnapshotAsync(
        string organizationId, Guid connectorId, CancellationToken ct = default)
    {
        if (!Guid.TryParse(organizationId, out var orgGuid))
            return null;

        using var conn = CreateConnection();
        await conn.OpenAsync(ct);
        await SetOrgContextAsync(conn, orgGuid, ct);

        using var cmd = conn.CreateCommand();
        cmd.CommandText = @"
            SELECT snapshot_id, organization_id, connector_id,
                   odoo_version, api_mode, timezone, date_format,
                   modules, sync_plan, status, error, discovered_at
            FROM odoo_discovery_snapshots" + LatestSnapshotFilter;
        cmd.Parameters.AddWithValue("@org_id",       NpgsqlDbType.Uuid, orgGuid);
        cmd.Parameters.AddWithValue("@connector_id", NpgsqlDbType.Uuid, connectorId);

        await using var reader = await cmd.ExecuteReaderAsync(ct);
        if (!await reader.ReadAsync(ct)) return null;

        var modulesJson  = reader.GetString(reader.GetOrdinal("modules"));
        var syncPlanJson = reader.GetString(reader.GetOrdinal("sync_plan"));
        var errOrd       = reader.GetOrdinal("error");
        var tzOrd        = reader.GetOrdinal("timezone");
        var verOrd       = reader.GetOrdinal("odoo_version");
        var modeOrd      = reader.GetOrdinal("api_mode");
        var fmtOrd       = reader.GetOrdinal("date_format");

        return new OdooDiscoverySnapshot
        {
            SnapshotId     = reader.GetGuid(reader.GetOrdinal("snapshot_id")),
            OrganizationId = reader.GetGuid(reader.GetOrdinal("organization_id")).ToString(),
            ConnectorId    = reader.GetGuid(reader.GetOrdinal("connector_id")).ToString(),
            OdooVersion    = reader.IsDBNull(verOrd)  ? null : reader.GetString(verOrd),
            ApiMode        = reader.IsDBNull(modeOrd) ? null : reader.GetString(modeOrd),
            Timezone       = reader.IsDBNull(tzOrd)   ? null : reader.GetString(tzOrd),
            DateFormat     = reader.IsDBNull(fmtOrd)  ? null : reader.GetString(fmtOrd),
            Modules        = JsonSerializer.Deserialize<List<string>>(modulesJson, JsonOpts) ?? [],
            SyncPlan       = JsonSerializer.Deserialize<OdooSyncPlanResponse>(syncPlanJson, JsonOpts)
                             ?? new OdooSyncPlanResponse(),
            Status         = reader.GetString(reader.GetOrdinal("status")),
            Error          = reader.IsDBNull(errOrd)  ? null : reader.GetString(errOrd),
            DiscoveredAt   = reader.GetFieldValue<DateTimeOffset>(reader.GetOrdinal("discovered_at")),
        };
    }
}
