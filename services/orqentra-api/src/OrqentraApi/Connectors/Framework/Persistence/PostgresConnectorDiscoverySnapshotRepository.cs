using System.Text.Json;
using Npgsql;
using NpgsqlTypes;

namespace OrqentraApi.Connectors.Framework.Persistence;

/// <summary>
/// PostgreSQL implementation of the generic discovery-snapshot store (V038).
///
/// APPEND-ONLY, AND THE PRIVILEGE MATRIX AGREES: the runtime role holds SELECT and INSERT on this
/// table and nothing else, so there is no update path to write even by accident. Correcting a snapshot
/// means appending a newer one, and "latest" is decided by the read.
///
/// SUCCESS-ONLY BY CONSTRUCTION. A failed discovery is returned to the caller of the live operation and
/// stored nowhere, which is why the table has no status and no error column and why this class has no
/// method that could persist one.
/// </summary>
public sealed class PostgresConnectorDiscoverySnapshotRepository(IConfiguration config)
    : IConnectorDiscoverySnapshotRepository
{
    /// <summary>
    /// Default options on purpose: <see cref="ConnectorDiscoveredEntity"/> already carries explicit
    /// snake_case <c>JsonPropertyName</c> attributes, so the stored document uses the same field names
    /// as the wire contract and stays readable in psql.
    /// </summary>
    private static readonly JsonSerializerOptions JsonOpts = new();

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

    public async Task<Guid> AppendSuccessAsync(
        string organizationId, Guid connectorId, IReadOnlyList<ConnectorDiscoveredEntity> entities,
        string? sourceVersion, long configurationRevision, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(entities);

        if (configurationRevision < 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(configurationRevision), configurationRevision,
                "A configuration revision is a monotonic epoch and is never negative. 0 is legitimate.");
        }

        if (!Guid.TryParse(organizationId, out var orgGuid))
            throw new ArgumentException("organization_id is not a valid UUID", nameof(organizationId));

        using var conn = CreateConnection();
        await conn.OpenAsync(ct);
        await SetOrgContextAsync(conn, orgGuid, ct);

        using var cmd = conn.CreateCommand();
        // snapshot_id and discovered_at come from column defaults — both are OUR facts, so the database
        // clock is the authority. entities is bound explicitly and has no column default, so a binding
        // mistake is a NOT NULL violation rather than a silently persisted empty discovery.
        cmd.CommandText = @"
            INSERT INTO connector_discovery_snapshots
                (organization_id, connector_id, configuration_revision, source_version, entities)
            VALUES
                (@org_id, @connector_id, @configuration_revision, @source_version, @entities)
            RETURNING snapshot_id";

        cmd.Parameters.AddWithValue("@org_id", NpgsqlDbType.Uuid, orgGuid);
        cmd.Parameters.AddWithValue("@connector_id", NpgsqlDbType.Uuid, connectorId);
        cmd.Parameters.AddWithValue("@configuration_revision", NpgsqlDbType.Bigint, configurationRevision);
        cmd.Parameters.AddWithValue("@source_version", NpgsqlDbType.Text, (object?)sourceVersion ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@entities", NpgsqlDbType.Jsonb, JsonSerializer.Serialize(entities, JsonOpts));

        var returned = await cmd.ExecuteScalarAsync(ct);
        return returned is Guid id
            ? id
            : throw new InvalidOperationException("Appending a discovery snapshot returned no identifier.");
    }

    public async Task<ConnectorPersistedDiscoverySnapshot?> GetLatestAsync(
        string organizationId, Guid connectorId, CancellationToken ct = default)
    {
        // A malformed organization is "nothing here", not an exception: the read paths must never let a
        // caller distinguish a bad identifier from an absent snapshot.
        if (!Guid.TryParse(organizationId, out var orgGuid)) return null;

        using var conn = CreateConnection();
        await conn.OpenAsync(ct);
        await SetOrgContextAsync(conn, orgGuid, ct);

        using var cmd = conn.CreateCommand();
        // Ordering matches connector_discovery_snapshots_latest_idx exactly, including the snapshot_id
        // tiebreak — two snapshots can share a timestamp, and "latest" must be deterministic.
        cmd.CommandText = @"
            SELECT snapshot_id, organization_id, connector_id, discovered_at,
                   configuration_revision, source_version, entities
              FROM connector_discovery_snapshots
             WHERE organization_id = @org_id
               AND connector_id    = @connector_id
             ORDER BY discovered_at DESC, snapshot_id DESC
             LIMIT 1";

        cmd.Parameters.AddWithValue("@org_id", NpgsqlDbType.Uuid, orgGuid);
        cmd.Parameters.AddWithValue("@connector_id", NpgsqlDbType.Uuid, connectorId);

        await using var reader = await cmd.ExecuteReaderAsync(ct);
        if (!await reader.ReadAsync(ct)) return null;

        var json = reader.GetString(reader.GetOrdinal("entities"));
        var entities = JsonSerializer.Deserialize<List<ConnectorDiscoveredEntity>>(json, JsonOpts)
            ?? throw new InvalidOperationException(
                "A persisted discovery snapshot holds an entity document that is not a list. The " +
                "jsonb_typeof CHECK should have made that unreachable.");

        return new ConnectorPersistedDiscoverySnapshot
        {
            SnapshotId = reader.GetGuid(reader.GetOrdinal("snapshot_id")),
            OrganizationId = reader.GetGuid(reader.GetOrdinal("organization_id")).ToString(),
            ConnectorId = reader.GetGuid(reader.GetOrdinal("connector_id")),
            DiscoveredAt = reader.GetFieldValue<DateTimeOffset>(reader.GetOrdinal("discovered_at")),
            ConfigurationRevision = reader.GetInt64(reader.GetOrdinal("configuration_revision")),
            SourceVersion = reader.IsDBNull(reader.GetOrdinal("source_version"))
                ? null
                : reader.GetString(reader.GetOrdinal("source_version")),
            Entities = entities,
        };
    }
}
