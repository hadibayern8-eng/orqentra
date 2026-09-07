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
        Guid id, string name, string timezone, OrganizationActor actor,
        CancellationToken ct = default)
    {
        using var conn = CreateConnection();
        await conn.OpenAsync(ct);

        // ── Serialized against every other write in the organization-name key space ───────────
        //
        // A rename must not leave two ACTIVE organizations whose names normalize identically:
        // login resolves a tenant by normalized company name and refuses ambiguity, so a collision
        // locks the colliding companies out of the product.
        //
        // A bare "SELECT then UPDATE" does not achieve that. Two concurrent renames toward the same
        // name would both find no collision and both commit — the classic check-then-act race —
        // and with more than one API instance a process-local mutex would not help either. The lock
        // is therefore taken in PostgreSQL, keyed on the NORMALIZED TARGET NAME, and held for the
        // transaction so it is released on commit or rollback with no cleanup path to forget.
        //
        // Lock ordering is fixed: advisory lock on the target name FIRST, row lock SECOND. Two
        // transactions can therefore never hold one of the pair while waiting on the other, so this
        // cannot deadlock against itself.
        await using var tx = await conn.BeginTransactionAsync(ct);

        var normalized = CompanyName.Normalize(name);

        using (var lockCmd = conn.CreateCommand())
        {
            lockCmd.Transaction = tx;
            lockCmd.CommandText = "SELECT pg_advisory_xact_lock(@ns, hashtext(@normalized))";
            lockCmd.Parameters.AddWithValue("@ns", NpgsqlDbType.Integer, NameLockNamespace);
            lockCmd.Parameters.AddWithValue("@normalized", NpgsqlDbType.Text, normalized);
            await lockCmd.ExecuteNonQueryAsync(ct);
        }

        // The current row is read INSIDE the transaction and FOR UPDATE, so the "what changed"
        // comparison that the audit record reports is the state this write actually replaced —
        // not a value the controller read moments earlier that another writer may since have moved.
        string previousName;
        string previousTimezone;
        using (var current = conn.CreateCommand())
        {
            current.Transaction = tx;
            current.CommandText = @"
                SELECT name, timezone FROM organizations
                 WHERE id = @id AND deleted_at IS NULL
                 FOR UPDATE";
            current.Parameters.AddWithValue("@id", NpgsqlDbType.Uuid, id);

            await using var reader = await current.ExecuteReaderAsync(ct);
            if (!await reader.ReadAsync(ct))
            {
                await reader.CloseAsync();
                await tx.RollbackAsync(ct);
                return null;
            }
            previousName     = reader.GetString(0);
            previousTimezone = reader.GetString(1);
        }

        // Any OTHER active organization holding this normalized name is a conflict. The row's own
        // id is excluded so an organization may always restyle its own name — changing its case or
        // spacing must not be reported as colliding with itself.
        //
        // WHY THE COMPARISON IS DONE IN C# AND NOT IN SQL
        //   PostgreSQL's lower() follows the database collation while CompanyName.Normalize is
        //   locale-invariant, so a SQL predicate and the canonical normalizer can disagree on
        //   exotic input. In IAM's login lookup that same SQL expression is only a pre-filter and a
        //   disagreement can merely drop a candidate — a failed login, which fails safe.
        //
        //   Here it would be the decision, and the unsafe direction is the reachable one: a SQL
        //   predicate that under-matches lets a colliding rename through, which is precisely the
        //   ambiguity that locks both tenants out. So SQL selects the candidate set and the
        //   authoritative normalizer decides.
        //
        //   This costs a sequential scan of active organizations. So would the SQL predicate: no
        //   functional index on a normalized name exists, and none may be added in this phase. The
        //   names are read into memory to be compared and are never returned to the caller — the
        //   response carries only the conflict, never who holds the name.
        using (var clash = conn.CreateCommand())
        {
            clash.Transaction = tx;
            clash.CommandText = @"
                SELECT name FROM organizations
                 WHERE deleted_at IS NULL
                   AND id <> @id";
            clash.Parameters.AddWithValue("@id", NpgsqlDbType.Uuid, id);

            await using var reader = await clash.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                if (!string.Equals(CompanyName.Normalize(reader.GetString(0)), normalized,
                        StringComparison.Ordinal))
                    continue;

                await reader.CloseAsync();
                await tx.RollbackAsync(ct);
                throw new OrganizationNameConflictException(name);
            }
        }

        OrganizationRecord updated;
        using (var cmd = conn.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText = @"
                UPDATE organizations
                SET name = @name, timezone = @timezone
                WHERE id = @id AND deleted_at IS NULL
                RETURNING id, name, slug, timezone, region";
            cmd.Parameters.AddWithValue("@id",       NpgsqlDbType.Uuid, id);
            cmd.Parameters.AddWithValue("@name",     NpgsqlDbType.Text, name);
            cmd.Parameters.AddWithValue("@timezone", NpgsqlDbType.Text, timezone);

            await using var reader = await cmd.ExecuteReaderAsync(ct);
            if (!await reader.ReadAsync(ct))
            {
                await reader.CloseAsync();
                await tx.RollbackAsync(ct);
                return null;
            }

            updated = new OrganizationRecord(
                Id:       reader.GetGuid(0),
                Name:     reader.GetString(1),
                Slug:     reader.GetString(2),
                Timezone: reader.GetString(3),
                Region:   reader.GetString(4));
        }

        // Fail-closed, and atomic with the mutation it describes: a throw here rolls the rename
        // back rather than leaving an unaudited change to the tenant's login key.
        var changedFields = new List<string>(2);
        if (!string.Equals(previousName, name, StringComparison.Ordinal)) changedFields.Add("name");
        if (!string.Equals(previousTimezone, timezone, StringComparison.Ordinal)) changedFields.Add("timezone");

        await OrganizationAuditWriter.WriteUpdatedAsync(
            conn, tx, id, actor, changedFields,
            loginKeyChanged: !string.Equals(
                CompanyName.Normalize(previousName), normalized, StringComparison.Ordinal),
            ct);

        await tx.CommitAsync(ct);
        return updated;
    }

    /// <summary>
    /// Fixed namespace for pg_advisory_xact_lock. Any value works provided every caller uses the
    /// SAME one; it is written out here rather than derived so it cannot change accidentally.
    ///
    /// Public so the concurrency tests can take the lock the production code takes, rather than
    /// keeping a copy of the number that would silently stop matching if this one changed.
    /// </summary>
    public const int NameLockNamespace = 1_869_573_998;
}

/// <summary>
/// A rename was refused because another ACTIVE organization already holds that normalized name.
/// Surfaced to an authenticated, admin-authorized caller as 409 — safe here precisely because the
/// caller is already inside the tenant. The public login endpoint never exposes this distinction.
/// </summary>
public sealed class OrganizationNameConflictException(string attemptedName)
    : Exception("Another active organization already uses that company name.")
{
    public string AttemptedName { get; } = attemptedName;
}
