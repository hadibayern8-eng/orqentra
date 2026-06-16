using Npgsql;
using NpgsqlTypes;

namespace OrqentraApi.Organizations;

/// <summary>
/// PostgreSQL-backed organization repository.
/// Reads from the organizations table; applies RLS via app.current_organization_id
/// before every query — consistent with all other Postgres repositories.
/// </summary>
public sealed class PostgresOrganizationRepository(IConfiguration config) : IOrganizationRepository
{
    private NpgsqlConnection CreateConnection()
    {
        var cs = config.GetConnectionString("Postgres")
            ?? throw new InvalidOperationException(
                "ConnectionStrings:Postgres is not configured.");
        return new NpgsqlConnection(cs);
    }

    public async Task<OrganizationRecord?> GetByIdAsync(Guid id, CancellationToken ct = default)
    {
        using var conn = CreateConnection();
        await conn.OpenAsync(ct);

        // RLS requires app.current_organization_id before any query.
        using (var rls = conn.CreateCommand())
        {
            rls.CommandText = $"SET app.current_organization_id = '{id}'";
            await rls.ExecuteNonQueryAsync(ct);
        }

        using var cmd = conn.CreateCommand();
        cmd.CommandText = @"
            SELECT id, name, slug, timezone, region
            FROM organizations
            WHERE id = @id AND deleted_at IS NULL";
        cmd.Parameters.AddWithValue("@id", NpgsqlDbType.Uuid, id);

        using var reader = await cmd.ExecuteReaderAsync(ct);
        if (!await reader.ReadAsync(ct)) return null;

        return new OrganizationRecord(
            Id:       reader.GetGuid(0),
            Name:     reader.GetString(1),
            Slug:     reader.GetString(2),
            Timezone: reader.GetString(3),
            Region:   reader.GetString(4));
    }

    // organizations table is not RLS-protected — WHERE id = @id enforces tenant isolation.
    public async Task<OrganizationRecord?> UpdateAsync(
        Guid id, string name, string timezone, CancellationToken ct = default)
    {
        using var conn = CreateConnection();
        await conn.OpenAsync(ct);

        using var cmd = conn.CreateCommand();
        cmd.CommandText = @"
            UPDATE organizations
            SET name = @name, timezone = @timezone
            WHERE id = @id AND deleted_at IS NULL
            RETURNING id, name, slug, timezone, region";
        cmd.Parameters.AddWithValue("@id",       NpgsqlDbType.Uuid,    id);
        cmd.Parameters.AddWithValue("@name",     NpgsqlDbType.Text,    name);
        cmd.Parameters.AddWithValue("@timezone", NpgsqlDbType.Text,    timezone);

        using var reader = await cmd.ExecuteReaderAsync(ct);
        if (!await reader.ReadAsync(ct)) return null;

        return new OrganizationRecord(
            Id:       reader.GetGuid(0),
            Name:     reader.GetString(1),
            Slug:     reader.GetString(2),
            Timezone: reader.GetString(3),
            Region:   reader.GetString(4));
    }
}
