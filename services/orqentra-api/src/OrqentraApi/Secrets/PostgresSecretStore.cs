using Npgsql;

namespace OrqentraApi.Secrets;

/// <summary>
/// PostgreSQL-backed secret store. Secrets are encrypted before INSERT and decrypted after SELECT.
/// RLS (app.current_organization_id) enforces tenant isolation for every query.
///
/// Legacy store, kept active through Phase A and Phase B preparation. Extracts
/// OrganizationId/ConnectorId from the validated <see cref="CredentialReference"/>; the
/// reference's Environment segment is not used here — Postgres environments are already
/// separated by database/connection string, not by an in-row path segment.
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
        NpgsqlConnection conn, Guid organizationId, CancellationToken ct)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT set_config('app.current_organization_id', @orgId, false)";
        cmd.Parameters.AddWithValue("orgId", organizationId.ToString());
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task StoreSecretAsync(
        CredentialReference reference, string secretName, string secretValue,
        CancellationToken ct = default)
    {
        var encrypted = encryptor.Encrypt(secretValue);

        using var conn = CreateConnection();
        await conn.OpenAsync(ct);
        await SetOrgContextAsync(conn, reference.OrganizationId, ct);

        using var cmd = conn.CreateCommand();
        cmd.CommandText = @"
            INSERT INTO connector_secrets
                (organization_id, connector_id, secret_name, encrypted_value, encryption_version, updated_at)
            VALUES
                (@org_id, @connector_id, @secret_name, @encrypted_value, 'v1', now())
            ON CONFLICT (organization_id, connector_id, secret_name)
            DO UPDATE SET
                encrypted_value    = EXCLUDED.encrypted_value,
                encryption_version = EXCLUDED.encryption_version,
                updated_at         = now()";

        cmd.Parameters.AddWithValue("org_id",          reference.OrganizationId);
        cmd.Parameters.AddWithValue("connector_id",    reference.ConnectorId);
        cmd.Parameters.AddWithValue("secret_name",     secretName);
        cmd.Parameters.AddWithValue("encrypted_value", encrypted);

        await cmd.ExecuteNonQueryAsync(ct);

        logger.LogDebug(
            "Stored secret secret_name={SecretName} connector_id={ConnectorId}",
            secretName, reference.ConnectorId);
    }

    public async Task<string?> GetSecretAsync(
        CredentialReference reference, string secretName,
        CancellationToken ct = default)
    {
        using var conn = CreateConnection();
        await conn.OpenAsync(ct);
        await SetOrgContextAsync(conn, reference.OrganizationId, ct);

        using var cmd = conn.CreateCommand();
        cmd.CommandText = @"
            SELECT encrypted_value FROM connector_secrets
            WHERE organization_id = @org_id
              AND connector_id    = @connector_id
              AND secret_name     = @secret_name";

        cmd.Parameters.AddWithValue("org_id",       reference.OrganizationId);
        cmd.Parameters.AddWithValue("connector_id", reference.ConnectorId);
        cmd.Parameters.AddWithValue("secret_name",  secretName);

        await using var reader = await cmd.ExecuteReaderAsync(ct);
        if (!await reader.ReadAsync(ct)) return null;

        var encrypted = reader.GetString(0);
        return encryptor.Decrypt(encrypted);
    }

    public async Task DeleteSecretAsync(
        CredentialReference reference, string secretName,
        CancellationToken ct = default)
    {
        using var conn = CreateConnection();
        await conn.OpenAsync(ct);
        await SetOrgContextAsync(conn, reference.OrganizationId, ct);

        using var cmd = conn.CreateCommand();
        cmd.CommandText = @"
            DELETE FROM connector_secrets
            WHERE organization_id = @org_id
              AND connector_id    = @connector_id
              AND secret_name     = @secret_name";

        cmd.Parameters.AddWithValue("org_id",       reference.OrganizationId);
        cmd.Parameters.AddWithValue("connector_id", reference.ConnectorId);
        cmd.Parameters.AddWithValue("secret_name",  secretName);

        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task<bool> HasSecretAsync(
        CredentialReference reference, string secretName,
        CancellationToken ct = default)
    {
        using var conn = CreateConnection();
        await conn.OpenAsync(ct);
        await SetOrgContextAsync(conn, reference.OrganizationId, ct);

        using var cmd = conn.CreateCommand();
        cmd.CommandText = @"
            SELECT 1 FROM connector_secrets
            WHERE organization_id = @org_id
              AND connector_id    = @connector_id
              AND secret_name     = @secret_name
            LIMIT 1";

        cmd.Parameters.AddWithValue("org_id",       reference.OrganizationId);
        cmd.Parameters.AddWithValue("connector_id", reference.ConnectorId);
        cmd.Parameters.AddWithValue("secret_name",  secretName);

        var result = await cmd.ExecuteScalarAsync(ct);
        return result is not null;
    }
}
