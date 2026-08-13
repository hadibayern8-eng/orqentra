using Npgsql;

namespace OrqentraTools.ConnectorSecretMigration;

/// <summary>
/// Owns the single, narrow PostgreSQL transaction that converts <c>connectors.credential_ref</c>
/// to canonical — the ONLY write the migration utility makes to PostgreSQL. It is deliberately a
/// separate seam so a test can force it to fail after a successful Vault write (proving the
/// failed_reference_update path leaves Vault intact and is safe to retry).
/// </summary>
public interface IConnectorReferenceUpdater
{
    /// <summary>
    /// Updates credential_ref to <paramref name="canonicalRef"/> only when it currently equals
    /// <paramref name="expectedCurrentRef"/> (optimistic, retry-safe). Returns true when exactly
    /// one row was updated; false when nothing matched (e.g. concurrent change). Throws on a
    /// database error, which the migrator classifies as <see cref="MigrationStatus.FailedReferenceUpdate"/>.
    /// </summary>
    Task<bool> TryUpdateAsync(
        Guid organizationId, Guid connectorId, string expectedCurrentRef, string canonicalRef,
        CancellationToken ct);
}

/// <summary>
/// PostgreSQL implementation. Sets the tenant RLS context and runs one UPDATE inside one narrow
/// transaction. Never touches connector_secrets.
/// </summary>
public sealed class PostgresConnectorReferenceUpdater(string connectionString) : IConnectorReferenceUpdater
{
    public async Task<bool> TryUpdateAsync(
        Guid organizationId, Guid connectorId, string expectedCurrentRef, string canonicalRef,
        CancellationToken ct)
    {
        await using var conn = new NpgsqlConnection(connectionString);
        await conn.OpenAsync(ct);

        await using var tx = await conn.BeginTransactionAsync(ct);

        // Establish the tenant RLS context so the UPDATE passes connectors' FORCE RLS policy even
        // under a non-BYPASSRLS migrator role. organizationId is a validated Guid — safe to inline.
        await using (var ctxCmd = conn.CreateCommand())
        {
            ctxCmd.Transaction = tx;
            ctxCmd.CommandText = $"SET LOCAL app.current_organization_id = '{organizationId}'";
            await ctxCmd.ExecuteNonQueryAsync(ct);
        }

        int rows;
        await using (var cmd = conn.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText = @"
                UPDATE connectors
                SET credential_ref = @canonical
                WHERE id = @id
                  AND organization_id = @org
                  AND credential_ref = @expected";
            cmd.Parameters.AddWithValue("canonical", canonicalRef);
            cmd.Parameters.AddWithValue("id",        connectorId);
            cmd.Parameters.AddWithValue("org",       organizationId);
            cmd.Parameters.AddWithValue("expected",  expectedCurrentRef);
            rows = await cmd.ExecuteNonQueryAsync(ct);
        }

        await tx.CommitAsync(ct);
        return rows == 1;
    }
}
