using Npgsql;
using NpgsqlTypes;

namespace OrqentraApi.Memberships;

/// <summary>
/// PostgreSQL-backed membership repository — read-only for Step 6E2.
/// Sets app.current_organization_id before every query to satisfy V030 RLS.
/// Joins users only through u.id = m.user_id AND u.organization_id = m.organization_id
/// because users remains org-scoped during this legacy transition.
/// Never returns password_hash, mfa_secret, session tokens, or invitation data.
/// </summary>
public sealed class PostgresMembershipRepository(IConfiguration config) : IMembershipRepository
{
    private const string SafeSelect = @"
        SELECT m.id, m.user_id, m.organization_id, u.email, m.role,
               m.joined_at, m.created_at, m.deactivated_at
        FROM   organization_memberships m
        JOIN   users u ON u.id = m.user_id
                      AND u.organization_id = m.organization_id";

    private NpgsqlConnection CreateConnection()
    {
        var cs = config.GetConnectionString("Postgres")
            ?? throw new InvalidOperationException("ConnectionStrings:Postgres is not configured.");
        return new NpgsqlConnection(cs);
    }

    public async Task<IReadOnlyList<MembershipRecord>> ListByOrganizationAsync(
        Guid              organizationId,
        bool              includeDeactivated = false,
        CancellationToken ct                 = default)
    {
        using var conn = CreateConnection();
        await conn.OpenAsync(ct);

        await SetRlsContextAsync(conn, organizationId, ct);

        using var cmd = conn.CreateCommand();
        cmd.CommandText = SafeSelect +
            (includeDeactivated
                ? "\n        WHERE  m.organization_id = @orgId\n        ORDER BY m.joined_at"
                : "\n        WHERE  m.organization_id = @orgId\n          AND  m.deactivated_at IS NULL\n        ORDER BY m.joined_at");

        cmd.Parameters.AddWithValue("@orgId", NpgsqlDbType.Uuid, organizationId);

        return await ReadRowsAsync(cmd, ct);
    }

    public async Task<MembershipRecord?> GetByIdAsync(
        Guid              membershipId,
        Guid              organizationId,
        CancellationToken ct             = default)
    {
        using var conn = CreateConnection();
        await conn.OpenAsync(ct);

        await SetRlsContextAsync(conn, organizationId, ct);

        using var cmd = conn.CreateCommand();
        cmd.CommandText = SafeSelect + @"
        WHERE  m.id              = @membershipId
          AND  m.organization_id = @orgId";

        cmd.Parameters.AddWithValue("@membershipId", NpgsqlDbType.Uuid, membershipId);
        cmd.Parameters.AddWithValue("@orgId",        NpgsqlDbType.Uuid, organizationId);

        var rows = await ReadRowsAsync(cmd, ct);
        return rows.Count > 0 ? rows[0] : null;
    }

    private static async Task SetRlsContextAsync(
        NpgsqlConnection conn, Guid organizationId, CancellationToken ct)
    {
        using var rls = conn.CreateCommand();
        rls.CommandText = "SELECT set_config('app.current_organization_id', @orgId, false)";
        rls.Parameters.AddWithValue("orgId", organizationId.ToString());
        await rls.ExecuteNonQueryAsync(ct);
    }

    private static async Task<List<MembershipRecord>> ReadRowsAsync(
        NpgsqlCommand cmd, CancellationToken ct)
    {
        var results = new List<MembershipRecord>();
        using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            results.Add(new MembershipRecord(
                Id:             reader.GetGuid(0),
                UserId:         reader.GetGuid(1),
                OrganizationId: reader.GetGuid(2),
                Email:          reader.GetString(3),
                Role:           reader.GetString(4),
                JoinedAt:       reader.GetFieldValue<DateTimeOffset>(5),
                CreatedAt:      reader.GetFieldValue<DateTimeOffset>(6),
                DeactivatedAt:  reader.IsDBNull(7)
                                    ? null
                                    : reader.GetFieldValue<DateTimeOffset>(7)));
        }
        return results;
    }
}
