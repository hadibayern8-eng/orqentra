using Npgsql;
using NpgsqlTypes;

namespace OrqentraApi.Invitations;

/// <summary>
/// PostgreSQL-backed invitation repository — read-only for the current Step 6D scope.
/// Sets app.current_organization_id before every query to satisfy RLS policies in V027.
/// Never returns token_hash; it is omitted from all SELECT projections.
/// </summary>
public sealed class PostgresInvitationRepository(IConfiguration config) : IInvitationRepository
{
    private NpgsqlConnection CreateConnection()
    {
        var cs = config.GetConnectionString("Postgres")
            ?? throw new InvalidOperationException("ConnectionStrings:Postgres is not configured.");
        return new NpgsqlConnection(cs);
    }

    public async Task<IReadOnlyList<InvitationRecord>> ListByOrganizationAsync(
        Guid              organizationId,
        string?           status            = null,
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

        if (status is not null)
        {
            cmd.CommandText = @"
                SELECT id, organization_id, email, role, status,
                       expires_at, accepted_at, revoked_at, created_at
                FROM   invitations
                WHERE  organization_id = @orgId
                  AND  status          = @status
                ORDER BY created_at DESC";
            cmd.Parameters.AddWithValue("@orgId",  NpgsqlDbType.Uuid, organizationId);
            cmd.Parameters.AddWithValue("@status", NpgsqlDbType.Text, status);
        }
        else
        {
            cmd.CommandText = @"
                SELECT id, organization_id, email, role, status,
                       expires_at, accepted_at, revoked_at, created_at
                FROM   invitations
                WHERE  organization_id = @orgId
                ORDER BY created_at DESC";
            cmd.Parameters.AddWithValue("@orgId", NpgsqlDbType.Uuid, organizationId);
        }

        var results = new List<InvitationRecord>();
        using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            results.Add(new InvitationRecord(
                Id:             reader.GetGuid(0),
                OrganizationId: reader.GetGuid(1),
                Email:          reader.GetString(2),
                Role:           reader.GetString(3),
                Status:         reader.GetString(4),
                ExpiresAt:      reader.GetFieldValue<DateTimeOffset>(5),
                AcceptedAt:     reader.IsDBNull(6) ? null : reader.GetFieldValue<DateTimeOffset>(6),
                RevokedAt:      reader.IsDBNull(7) ? null : reader.GetFieldValue<DateTimeOffset>(7),
                CreatedAt:      reader.GetFieldValue<DateTimeOffset>(8)));
        }

        return results;
    }
}
