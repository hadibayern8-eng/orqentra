using Npgsql;

namespace OrqentraTools.ConnectorSecretMigration;

/// <summary>
/// PostgreSQL-backed <see cref="ILegacySecretRepository"/>. Connects with the operator/migrator
/// database identity supplied by the caller (which must be able to read connector_secrets and
/// connectors across tenants — i.e. BYPASSRLS or a dedicated migrator role). This repository only
/// READS connector_secrets; it never inserts, updates, or deletes it.
/// </summary>
public sealed class PostgresLegacySecretRepository(string connectionString) : ILegacySecretRepository
{
    public async Task<IReadOnlyList<LegacySecretRow>> ListLegacySecretsAsync(CancellationToken ct)
    {
        await using var conn = new NpgsqlConnection(connectionString);
        await conn.OpenAsync(ct);

        await using var cmd = conn.CreateCommand();
        cmd.CommandText = @"
            SELECT organization_id, connector_id, secret_name, encrypted_value, encryption_version
            FROM connector_secrets
            ORDER BY organization_id, connector_id, secret_name";

        var rows = new List<LegacySecretRow>();
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            rows.Add(new LegacySecretRow(
                reader.GetGuid(0),
                reader.GetGuid(1),
                reader.GetString(2),
                reader.GetString(3),
                reader.GetString(4)));
        }
        return rows;
    }

    public async Task<ConnectorRefInfo?> GetConnectorRefAsync(
        Guid organizationId, Guid connectorId, CancellationToken ct)
    {
        await using var conn = new NpgsqlConnection(connectionString);
        await conn.OpenAsync(ct);

        await using var cmd = conn.CreateCommand();
        cmd.CommandText = @"
            SELECT credential_ref
            FROM connectors
            WHERE id = @id AND organization_id = @org";
        cmd.Parameters.AddWithValue("id",  connectorId);
        cmd.Parameters.AddWithValue("org", organizationId);

        await using var reader = await cmd.ExecuteReaderAsync(ct);
        if (!await reader.ReadAsync(ct)) return null;
        return new ConnectorRefInfo(true, reader.GetString(0));
    }

    /// <summary>
    /// Read-only preflight. The SELECT list deliberately excludes <c>encrypted_value</c> — the
    /// real credential is never read, decrypted, or transmitted by this path.
    /// </summary>
    public async Task<IReadOnlyList<PreflightRawRow>> ListPreflightRowsAsync(CancellationToken ct)
    {
        await using var conn = new NpgsqlConnection(connectionString);
        await conn.OpenAsync(ct);

        await using var cmd = conn.CreateCommand();
        cmd.CommandText = @"
            SELECT
                cs.organization_id,
                cs.connector_id,
                cs.secret_name,
                (c.id IS NOT NULL)        AS connector_exists,
                COALESCE(c.credential_ref, '') AS credential_ref
            FROM connector_secrets cs
            LEFT JOIN connectors c
              ON c.id = cs.connector_id
             AND c.organization_id = cs.organization_id
            ORDER BY cs.organization_id, cs.connector_id, cs.secret_name";

        var rows = new List<PreflightRawRow>();
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            rows.Add(new PreflightRawRow(
                reader.GetGuid(0),
                reader.GetGuid(1),
                reader.GetString(2),
                reader.GetBoolean(3),
                reader.GetString(4)));
        }
        return rows;
    }
}
