using System.Text.Json;
using Npgsql;
using NpgsqlTypes;
using OrqentraApi.Connectors.Odoo;

namespace OrqentraApi.Entities;

/// <summary>
/// The mandatory audit record of a merge-proposal decision, written through the EXISTING audit_log infrastructure
/// (V014, RLS from V016, INSERT-only for orqentra_api) — no new table, migration or grant.
///
/// It ENLISTS IN THE DECISION'S TRANSACTION, exactly like <c>OrganizationAuditWriter</c>: a decision is one PostgreSQL
/// transaction, so the record and the mutation are atomic — either both are durable or neither happened. A merge can
/// never commit unaudited, and no audit row can describe a merge that rolled back.
///
/// IDS AND COUNTS ONLY (docs/05 "Step 13"): no entity name, no source id, no payload, and never the evidence
/// fingerprint, the alias evidence digest or the attributed alias.
/// </summary>
internal static class EntityMergeAuditWriter
{
    internal const string ApprovedAction = "entity.merge_proposal.approved";
    internal const string RejectedAction = "entity.merge_proposal.rejected";
    internal const string ResourceType = "entity_merge_proposal";

    internal static Task WriteApprovedAsync(
        NpgsqlConnection conn, NpgsqlTransaction tx, Guid organizationId, Guid proposalId, EntityReviewActor actor,
        string survivorEntityId, string retiredEntityId, int aliasesMoved, int supersededCount, double confidenceScore,
        CancellationToken ct)
        => WriteAsync(conn, tx, organizationId, proposalId, actor, ApprovedAction, new
        {
            survivor_entity_id = survivorEntityId,
            retired_entity_id = retiredEntityId,
            aliases_moved = aliasesMoved,
            superseded_count = supersededCount,
            confidence_score = confidenceScore,
            request_id = actor.RequestId,
        }, ct);

    internal static Task WriteRejectedAsync(
        NpgsqlConnection conn, NpgsqlTransaction tx, Guid organizationId, Guid proposalId, EntityReviewActor actor,
        string sourceEntityId, string targetEntityId, double confidenceScore, CancellationToken ct)
        => WriteAsync(conn, tx, organizationId, proposalId, actor, RejectedAction, new
        {
            source_entity_id = sourceEntityId,
            target_entity_id = targetEntityId,
            confidence_score = confidenceScore,
            request_id = actor.RequestId,
        }, ct);

    /// <summary>Throws <see cref="AuditLogWriteException"/> on failure; the caller's transaction then rolls back.</summary>
    private static async Task WriteAsync(
        NpgsqlConnection conn, NpgsqlTransaction tx, Guid organizationId, Guid proposalId, EntityReviewActor actor,
        string action, object changes, CancellationToken ct)
    {
        try
        {
            // The tenant context is already set transaction-locally on this connection by the caller; audit_log's
            // FORCE RLS WITH CHECK holds because organization_id is that same tenant.
            await using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = @"
                INSERT INTO audit_log
                    (organization_id, actor_user_id, action, resource_type, resource_id, changes)
                VALUES
                    (@org_id, @actor, @action, @resource_type, @resource_id, @changes::jsonb)";
            cmd.Parameters.AddWithValue("@org_id", NpgsqlDbType.Uuid, organizationId);
            cmd.Parameters.AddWithValue("@actor", NpgsqlDbType.Uuid, actor.UserId);
            cmd.Parameters.AddWithValue("@action", NpgsqlDbType.Text, action);
            cmd.Parameters.AddWithValue("@resource_type", NpgsqlDbType.Text, ResourceType);
            cmd.Parameters.AddWithValue("@resource_id", NpgsqlDbType.Text, proposalId.ToString());
            cmd.Parameters.AddWithValue("@changes", NpgsqlDbType.Text, JsonSerializer.Serialize(changes));
            await cmd.ExecuteNonQueryAsync(ct);
        }
        catch (Exception ex) when (ex is not AuditLogWriteException)
        {
            throw new AuditLogWriteException("Failed to write the mandatory entity merge decision audit log entry.", ex);
        }
    }
}
