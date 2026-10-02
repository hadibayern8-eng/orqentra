using System.Data;
using Npgsql;

namespace OrqentraTools.EventTypeDeclarationPreflight;

/// <summary>
/// Reads the classification inputs — and only those — inside an explicitly READ ONLY transaction.
///
/// READ ONLY IS ENFORCED BY POSTGRESQL, NOT BY CONVENTION. Every read runs inside
/// <see cref="BeginReadOnlyTransactionAsync"/>, which issues SET TRANSACTION READ ONLY before any query
/// and then confirms transaction_read_only is on, so a write reaching this transaction is refused by the
/// server whatever the calling code does.
///
/// Two modes, two identities:
///   Tenant — the restricted API identity (NOSUPERUSER, NOBYPASSRLS), with the tenant set through the
///            transaction-local app.current_organization_id context. Row-Level Security is the only
///            filter, and a row from any other tenant fails the scan.
///   Fleet  — a separately supplied operator identity that bypasses Row-Level Security. A restricted
///            identity is refused: without a tenant context it would see zero rows, and zero rows would
///            read as "every row is VALID".
/// </summary>
public static class PostgresDeclarationReader
{
    /// <summary>
    /// The five columns classification needs. credential_ref, configuration, ues_mapping and every
    /// other column are never selected, so they cannot reach the output.
    /// </summary>
    public const string SelectDeclarationsSql =
        "SELECT id, organization_id, source_system, enabled, event_type_definitions::text " +
        "FROM connectors ORDER BY organization_id, id";

    public static async Task<NpgsqlTransaction> BeginReadOnlyTransactionAsync(
        NpgsqlConnection connection, CancellationToken ct = default)
    {
        var transaction = await connection.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);

        await using (var readOnly = new NpgsqlCommand("SET TRANSACTION READ ONLY", connection, transaction))
        {
            await readOnly.ExecuteNonQueryAsync(ct);
        }

        await using (var check = new NpgsqlCommand(
            "SELECT current_setting('transaction_read_only')", connection, transaction))
        {
            if (await check.ExecuteScalarAsync(ct) as string != "on")
            {
                await transaction.DisposeAsync();
                throw new PreflightConfigurationException(
                    "The scan transaction is not read only; refusing to read.");
            }
        }

        return transaction;
    }

    public static async Task<IReadOnlyList<StoredDeclaration>> ReadTenantAsync(
        string connectionString, Guid organizationId, CancellationToken ct = default)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(ct);
        await using var transaction = await BeginReadOnlyTransactionAsync(connection, ct);

        if (await IsPrivilegedAsync(connection, transaction, ct))
        {
            throw new PreflightConfigurationException(
                "Tenant mode requires the restricted API identity (NOSUPERUSER, NOBYPASSRLS). " +
                "The supplied identity is not scoped by Row-Level Security.");
        }

        await using (var context = new NpgsqlCommand(
            "SELECT set_config('app.current_organization_id', @org, true)", connection, transaction))
        {
            context.Parameters.AddWithValue("org", organizationId.ToString());
            await context.ExecuteNonQueryAsync(ct);
        }

        var rows = await ReadRowsAsync(connection, transaction, ct);
        if (rows.Any(r => r.OrganizationId != organizationId))
        {
            throw new PreflightConfigurationException(
                "Row-Level Security returned a connector outside the requested tenant; the scan is not trustworthy.");
        }

        return rows;
    }

    public static async Task<IReadOnlyList<StoredDeclaration>> ReadFleetAsync(
        string connectionString, CancellationToken ct = default)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(ct);
        await using var transaction = await BeginReadOnlyTransactionAsync(connection, ct);

        if (!await IsPrivilegedAsync(connection, transaction, ct))
        {
            throw new PreflightConfigurationException(
                "Fleet mode requires an operator identity that bypasses Row-Level Security. A restricted " +
                "identity would see no rows and report a false all-VALID result.");
        }

        return await ReadRowsAsync(connection, transaction, ct);
    }

    internal static async Task<bool> IsPrivilegedAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand(
            "SELECT r.rolsuper OR r.rolbypassrls FROM pg_roles r WHERE r.rolname = current_user",
            connection, transaction);
        return await cmd.ExecuteScalarAsync(ct) is true;
    }

    private static async Task<List<StoredDeclaration>> ReadRowsAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand(SelectDeclarationsSql, connection, transaction);
        await using var reader = await cmd.ExecuteReaderAsync(ct);

        var rows = new List<StoredDeclaration>();
        while (await reader.ReadAsync(ct))
        {
            rows.Add(new StoredDeclaration(
                reader.GetGuid(0),
                reader.GetGuid(1),
                reader.GetString(2),
                reader.GetBoolean(3),
                reader.IsDBNull(4) ? null : reader.GetString(4)));
        }

        return rows;
    }
}
