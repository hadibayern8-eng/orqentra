using Npgsql;
using NpgsqlTypes;

namespace OrqentraApi.Users;

/// <summary>
/// PostgreSQL-backed user repository — read-only for the current Step 6B scope.
/// Sets app.current_organization_id before every query to satisfy RLS policies
/// defined in V016. Never returns password_hash, mfa_secret, or session tokens.
/// </summary>
public sealed class PostgresUserRepository(IConfiguration config) : IUserRepository
{
    private NpgsqlConnection CreateConnection()
    {
        var cs = config.GetConnectionString("Postgres")
            ?? throw new InvalidOperationException("ConnectionStrings:Postgres is not configured.");
        return new NpgsqlConnection(cs);
    }

    public async Task<IReadOnlyList<UserRecord>> ListByOrganizationAsync(
        Guid             organizationId,
        bool             includeDeactivated = false,
        CancellationToken ct                = default)
    {
        using var conn = CreateConnection();
        await conn.OpenAsync(ct);

        // RLS requires app.current_organization_id before any tenant-scoped query.
        using (var rls = conn.CreateCommand())
        {
            rls.CommandText = "SELECT set_config('app.current_organization_id', @orgId, false)";
            rls.Parameters.AddWithValue("orgId", organizationId.ToString());
            await rls.ExecuteNonQueryAsync(ct);
        }

        using var cmd = conn.CreateCommand();
        cmd.CommandText = includeDeactivated
            ? @"SELECT id, organization_id, email, role, mfa_enabled, created_at, deactivated_at
                FROM users
                WHERE organization_id = @orgId
                ORDER BY created_at"
            : @"SELECT id, organization_id, email, role, mfa_enabled, created_at, deactivated_at
                FROM users
                WHERE organization_id = @orgId
                  AND deactivated_at IS NULL
                ORDER BY created_at";

        cmd.Parameters.AddWithValue("orgId", NpgsqlDbType.Uuid, organizationId);

        var results = new List<UserRecord>();
        using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            results.Add(new UserRecord(
                Id:             reader.GetGuid(0),
                OrganizationId: reader.GetGuid(1),
                Email:          reader.GetString(2),
                Role:           reader.GetString(3),
                MfaEnabled:     reader.GetBoolean(4),
                CreatedAt:      reader.GetFieldValue<DateTimeOffset>(5),
                DeactivatedAt:  reader.IsDBNull(6)
                                    ? null
                                    : reader.GetFieldValue<DateTimeOffset>(6)));
        }

        return results;
    }
}
