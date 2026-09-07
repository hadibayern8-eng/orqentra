using System.Text.Json;
using Npgsql;
using NpgsqlTypes;
using OrqentraApi.Connectors.Odoo;

namespace OrqentraApi.Organizations;

/// <summary>Who asked, and which request it was. Both come from the request envelope, never a body.</summary>
public readonly record struct OrganizationActor(string? UserId, string RequestId);

/// <summary>
/// Audit for organization mutations, written through the EXISTING audit_log infrastructure
/// (V014, RLS from V016, INSERT-only for orqentra_api). No new table, no migration, no new grant.
///
/// WHY THIS WRITER ENLISTS IN THE CALLER'S TRANSACTION
///   The connector audit writers deliberately use a DEDICATED connection, because a connector
///   configuration write is not one database transaction — it also talks to Vault, so the audit row
///   has to be durable independently of a database transaction that may still roll back.
///
///   A rename is different: it is a single transaction. Writing the audit row inside it makes the
///   record and the mutation atomic — either both are durable or neither happened. That is strictly
///   stronger than the dedicated-connection ordering, and it removes both failure modes the
///   dedicated connection would introduce here: a rename that commits with no audit row, and an
///   audit row describing a rename that rolled back.
/// </summary>
internal static class OrganizationAuditWriter
{
    internal const string RenamedAction = "organization.updated";
    internal const string ResourceType  = "organization";

    /// <summary>
    /// Writes the mandatory record of a successful organization update.
    ///
    /// FIELD KEYS ONLY. The company name itself is never written here. An audit row is read by more
    /// people, and kept far longer, than the row it describes; what an investigation needs is WHICH
    /// security-relevant field an admin changed and whether the tenant's login key moved, not the
    /// literal text. The organizations row already holds the current value.
    ///
    /// Throws <see cref="AuditLogWriteException"/> on failure. The caller MUST abort the transaction
    /// — an unaudited rename of the login key is exactly what this record exists to prevent.
    /// </summary>
    internal static async Task WriteUpdatedAsync(
        NpgsqlConnection conn,
        NpgsqlTransaction tx,
        Guid organizationId,
        OrganizationActor actor,
        IReadOnlyList<string> changedFieldKeys,
        bool loginKeyChanged,
        CancellationToken ct)
    {
        try
        {
            // audit_log has RLS FORCED, so the tenant context must exist on THIS connection before
            // the insert or the WITH CHECK fails under the non-BYPASSRLS runtime role.
            //
            // is_local: true — scoped to this transaction and discarded at commit or rollback. The
            // connection is pooled, and a session-level setting would outlive the request and be
            // inherited by whoever draws the connection next.
            using (var rls = conn.CreateCommand())
            {
                rls.Transaction = tx;
                rls.CommandText = "SELECT set_config('app.current_organization_id', @orgCtx, true)";
                rls.Parameters.AddWithValue("orgCtx", organizationId.ToString());
                await rls.ExecuteNonQueryAsync(ct);
            }

            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = @"
                INSERT INTO audit_log
                    (organization_id, actor_user_id, action, resource_type, resource_id, changes)
                VALUES
                    (@org_id, @actor, @action, @resource_type, @resource_id, @changes::jsonb)";

            cmd.Parameters.AddWithValue("@org_id", NpgsqlDbType.Uuid, organizationId);
            cmd.Parameters.Add(new NpgsqlParameter("@actor", NpgsqlDbType.Uuid)
            {
                Value = Guid.TryParse(actor.UserId, out var actorGuid)
                    ? actorGuid : (object)DBNull.Value,
            });
            cmd.Parameters.AddWithValue("@action", RenamedAction);
            cmd.Parameters.AddWithValue("@resource_type", ResourceType);
            cmd.Parameters.AddWithValue("@resource_id", organizationId.ToString());
            cmd.Parameters.AddWithValue("@changes", JsonSerializer.Serialize(new
            {
                changed_fields = changedFieldKeys,
                // Whether the tenant's login-resolution key actually moved. A case- or
                // spacing-only restyle leaves it false: the name changed, the key did not.
                login_key_changed = loginKeyChanged,
                request_id = actor.RequestId,
            }));

            await cmd.ExecuteNonQueryAsync(ct);
        }
        catch (Exception ex) when (ex is not AuditLogWriteException)
        {
            throw new AuditLogWriteException(
                "Failed to write the mandatory organization update audit log entry.", ex);
        }
    }
}
