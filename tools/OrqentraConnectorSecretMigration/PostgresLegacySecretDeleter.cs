using Npgsql;

namespace OrqentraTools.ConnectorSecretMigration;

/// <summary>
/// The ONLY component in the codebase that deletes from connector_secrets, and it is part of the
/// isolated operator tooling - never the API runtime.
///
/// Safety properties:
///   * Deletes by EXACT identity (organization_id + connector_id + secret_name). There is no code
///     path here that can issue an unqualified DELETE.
///   * Runs inside an explicit transaction and COMMITS only when exactly one row was affected;
///     any other count rolls back, so an over-broad predicate can never destroy extra rows.
///   * Returns the affected count so the caller can refuse and report.
/// </summary>
public sealed class PostgresLegacySecretDeleter(string connectionString) : ILegacySecretDeleter
{
    public async Task<int> DeleteExactAsync(
        Guid organizationId, Guid connectorId, string secretName, CancellationToken ct)
    {
        await using var conn = new NpgsqlConnection(connectionString);
        await conn.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);

        await using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = @"
            DELETE FROM connector_secrets
            WHERE organization_id = @org
              AND connector_id    = @conn
              AND secret_name     = @name";
        cmd.Parameters.AddWithValue("org",  organizationId);
        cmd.Parameters.AddWithValue("conn", connectorId);
        cmd.Parameters.AddWithValue("name", secretName);

        var affected = await cmd.ExecuteNonQueryAsync(ct);

        if (affected == 1)
        {
            await tx.CommitAsync(ct);
        }
        else
        {
            // 0 rows (already gone / wrong identity) or >1 (predicate too broad) - neither is
            // acceptable, so nothing is committed.
            await tx.RollbackAsync(ct);
        }

        return affected;
    }
}
