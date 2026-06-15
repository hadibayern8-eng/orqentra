using Npgsql;

namespace OrqentraApi.Secrets;

/// <summary>
/// PostgreSQL-backed secret store. Secrets are encrypted before INSERT and decrypted after SELECT.
/// RLS (app.current_organization_id) enforces tenant isolation for every query.
/// </summary>
public sealed class PostgresSecretStore(
    IConfiguration config,
    ISecretEncryptor encryptor,
    ILogger<PostgresSecretStore> logger) : ISecretStore
{
    private NpgsqlConnection CreateConnection()
    {
        var cs = config.GetConnectionString("Postgres")
            ?? throw new InvalidOperationException(
                "ConnectionStrings:Postgres is not configured.");
        return new NpgsqlConnection(cs);
    }

    private static async Task SetOrgContextAsync(
        NpgsqlConnection conn, string organizationId, CancellationToken ct)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT set_config('app.current_organization_id', @orgId, false)";
        cmd.Parameters.AddWithValue("orgId", organizationId);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task StoreSecretAsync(
        string organizationId, string connectorId, string secretName, string secretValue,
        CancellationToken ct = default)
    {
        var encrypted = encryptor.Encrypt(secretValue);

        using var conn = CreateConnection();
        await conn.OpenAsync(ct);
        await SetOrgContextAsync(conn, organizationId, ct);

        using var cmd = conn.CreateCommand();
        cmd.CommandText = @"
            INSERT INTO connector_secrets
                (organization_id, connector_id, secret_name, encrypted_value, encryption_version, updated_at)
            VALUES
                (@org_id::uuid, @connector_id::uuid, @secret_name, @encrypted_value, 'v1', now())
            ON CONFLICT (organization_id, connector_id, secret_name)
            DO UPDATE SET
                encrypted_value    = EXCLUDED.encrypted_value,
                encryption_version = EXCLUDED.encryption_version,
                updated_at         = now()";

        cmd.Parameters.AddWithValue("org_id",          organizationId);
        cmd.Parameters.AddWithValue("connector_id",    connectorId);
        cmd.Parameters.AddWithValue("secret_name",     secretName);
        cmd.Parameters.AddWithValue("encrypted_value", encrypted);

        await cmd.ExecuteNonQueryAsync(ct);

        logger.LogDebug(
            "Stored secret secret_name={SecretName} connector_id={ConnectorId}",
            secretName, connectorId);
    }

    public async Task<string?> GetSecretAsync(
        string organizationId, string connectorId, string secretName,
        CancellationToken ct = default)
    {
        using var conn = CreateConnection();
        await conn.OpenAsync(ct);
        await SetOrgContextAsync(conn, organizationId, ct);

        using var cmd = conn.CreateCommand();
        cmd.CommandText = @"
            SELECT encrypted_value FROM connector_secrets
            WHERE organization_id = @org_id::uuid
              AND connector_id    = @connector_id::uuid
              AND secret_name     = @secret_name";

        cmd.Parameters.AddWithValue("org_id",       organizationId);
        cmd.Parameters.AddWithValue("connector_id", connectorId);
        cmd.Parameters.AddWithValue("secret_name",  secretName);

        await using var reader = await cmd.ExecuteReaderAsync(ct);
        if (!await reader.ReadAsync(ct)) return null;

        var encrypted = reader.GetString(0);
        return encryptor.Decrypt(encrypted);
    }

    public async Task DeleteSecretAsync(
        string organizationId, string connectorId, string secretName,
        CancellationToken ct = default)
    {
        using var conn = CreateConnection();
        await conn.OpenAsync(ct);
        await SetOrgContextAsync(conn, organizationId, ct);

        using var cmd = conn.CreateCommand();
        cmd.CommandText = @"
            DELETE FROM connector_secrets
            WHERE organization_id = @org_id::uuid
              AND connector_id    = @connector_id::uuid
              AND secret_name     = @secret_name";

        cmd.Parameters.AddWithValue("org_id",       organizationId);
        cmd.Parameters.AddWithValue("connector_id", connectorId);
        cmd.Parameters.AddWithValue("secret_name",  secretName);

        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task<bool> HasSecretAsync(
        string organizationId, string connectorId, string secretName,
        CancellationToken ct = default)
    {
        using var conn = CreateConnection();
        await conn.OpenAsync(ct);
        await SetOrgContextAsync(conn, organizationId, ct);

        using var cmd = conn.CreateCommand();
        cmd.CommandText = @"
            SELECT 1 FROM connector_secrets
            WHERE organization_id = @org_id::uuid
              AND connector_id    = @connector_id::uuid
              AND secret_name     = @secret_name
            LIMIT 1";

        cmd.Parameters.AddWithValue("org_id",       organizationId);
        cmd.Parameters.AddWithValue("connector_id", connectorId);
        cmd.Parameters.AddWithValue("secret_name",  secretName);

        var result = await cmd.ExecuteScalarAsync(ct);
        return result is not null;
    }
}
