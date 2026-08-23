using System.Text.Json;
using Npgsql;
using NpgsqlTypes;
using OrqentraApi.Connectors.Odoo;

namespace OrqentraApi.Connectors.Framework.Configuration;

/// <summary>
/// The audit contract the recovery service depends on.
///
/// An interface rather than the concrete writer so that the ORDERING — request audit before any
/// Vault contact, outcome audit after — lives inside the service and cannot be got wrong by a
/// caller, while remaining drivable without a database.
/// </summary>
public interface IConnectorSecretRecoveryAudit
{
    /// <summary>Throws <see cref="AuditLogWriteException"/> on failure. The caller must abort.</summary>
    Task WriteRequestedAsync(
        string organizationId, Guid connectorId, string? actorUserId, string sourceSystem,
        long configurationRevision, DateTimeOffset? pendingSince, string requestId,
        CancellationToken ct);

    /// <summary>Never throws.</summary>
    Task WriteCompletedBestEffortAsync(
        string organizationId, Guid connectorId, string? actorUserId,
        long configurationRevision, string outcome, bool markerCleared, string requestId,
        CancellationToken ct);
}

/// <summary>
/// Who asked, and which request it was. Both come from the authenticated principal and the request
/// envelope — never from a body, of which this surface has none.
/// </summary>
public readonly record struct ConnectorRecoveryActor(string? UserId, string RequestId);

/// <summary>
/// Audit for the operator secret-recovery surface, written through the EXISTING <c>audit_log</c>
/// infrastructure (V014, RLS from V016, INSERT-only for <c>orqentra_api</c>). No new table, no
/// migration, no additional grant, and no read privilege is added anywhere.
///
/// TWO EVENTS, WITH DELIBERATELY DIFFERENT FAILURE SEMANTICS
///
/// <c>secret_mutation_recovery_requested</c> is written BEFORE any Vault contact and FAILS CLOSED,
/// exactly as <see cref="OdooBackfillService"/>'s pre-action entry does. That is safe precisely
/// because it precedes every side effect: nothing has happened yet, so aborting costs nothing and
/// no recovery can ever run unrecorded.
///
/// <c>secret_mutation_recovery_completed</c> is written AFTER and is BEST EFFORT. It cannot fail
/// closed, and pretending otherwise would be worse than the gap it papers over: by then the Vault
/// fence is established and the marker is released, there is no rollback, and reporting failure
/// would send an operator to re-recover a connector that is already resolved — on the strength of an
/// audit-database problem.
///
/// THERE IS NO TRANSACTION SPANNING VAULT AND POSTGRESQL, and none is claimed. What is guaranteed is
/// narrower and true: no recovery is attempted without a durable record of who authorised it, for
/// which tenant, on which connector, at which epoch. An outcome row may be lost; the record that the
/// action was authorised and attempted cannot be.
///
/// NOTHING SECRET IS RECORDED. Not values, hashes, lengths, prefixes; not the credential reference,
/// the Vault path, the stored base version, the observed version, the coordination token, or the
/// pending operation id. <c>request_id</c> correlates the pair — it is already in every response
/// envelope and is not a fencing token.
/// </summary>
public sealed class ConnectorSecretRecoveryAuditWriter(
    IConfiguration configuration,
    ILogger<ConnectorSecretRecoveryAuditWriter> logger) : IConnectorSecretRecoveryAudit
{
    public const string RequestedAction = "secret_mutation_recovery_requested";
    public const string CompletedAction = "secret_mutation_recovery_completed";

    /// <summary>
    /// Records the exact pending state the recovery transaction has already LOCKED — not a state
    /// that merely existed when the request arrived. Throws <see cref="AuditLogWriteException"/> on
    /// any failure; the caller must abort without contacting Vault.
    /// </summary>
    public Task WriteRequestedAsync(
        string organizationId, Guid connectorId, string? actorUserId, string sourceSystem,
        long configurationRevision, DateTimeOffset? pendingSince, string requestId,
        CancellationToken ct)
        => WriteAsync(organizationId, connectorId, actorUserId, RequestedAction, new
        {
            configuration_revision = configurationRevision,
            pending_since = pendingSince,
            source_system = sourceSystem,
            request_id = requestId,
        }, ct);

    /// <summary>
    /// Records the settled outcome. Never throws: a failure here is logged and swallowed so the
    /// caller reports the TRUE result of the recovery.
    /// </summary>
    public async Task WriteCompletedBestEffortAsync(
        string organizationId, Guid connectorId, string? actorUserId,
        long configurationRevision, string outcome, bool markerCleared, string requestId,
        CancellationToken ct)
    {
        try
        {
            await WriteAsync(organizationId, connectorId, actorUserId, CompletedAction, new
            {
                configuration_revision = configurationRevision,
                outcome,
                marker_cleared = markerCleared,
                request_id = requestId,
            }, ct);
        }
        catch (Exception ex)
        {
            // Safe metadata only. The recovery itself already happened and is NOT reversed.
            logger.LogError(ex,
                "Recovery outcome audit write failed connector_id={ConnectorId} org={OrgId} " +
                "epoch={Revision} outcome={Outcome} marker_cleared={Cleared} request_id={RequestId} " +
                "— the recovery itself succeeded or failed independently of this record",
                connectorId, organizationId, configurationRevision, outcome, markerCleared, requestId);
        }
    }

    private async Task WriteAsync(
        string organizationId, Guid connectorId, string? actorUserId,
        string action, object changes, CancellationToken ct)
    {
        if (!Guid.TryParse(organizationId, out var orgGuid))
            throw new AuditLogWriteException(
                "Cannot write the secret-recovery audit entry: organization id is not a valid UUID.",
                new ArgumentException("organization_id is not a valid UUID", nameof(organizationId)));

        var cs = configuration.GetConnectionString("Postgres");
        if (string.IsNullOrEmpty(cs))
            throw new AuditLogWriteException(
                "Cannot write the secret-recovery audit entry: PostgreSQL connection is not configured.",
                new InvalidOperationException("ConnectionStrings:Postgres is missing or empty."));

        try
        {
            // A DEDICATED connection, never the recovery lease's. The lease holds a row lock on
            // connectors for the whole action; borrowing it for audit would tie the audit row's
            // durability to whether that transaction later commits, and a rolled-back recovery must
            // still leave evidence that it was attempted.
            await using var conn = new NpgsqlConnection(cs);
            await conn.OpenAsync(ct);

            // The RLS tenant context must be established on THIS connection before the insert, so
            // audit_log's tenant_isolation WITH CHECK passes under a non-BYPASSRLS role.
            using (var rls = conn.CreateCommand())
            {
                rls.CommandText = "SELECT set_config('app.current_organization_id', @orgCtx, false)";
                rls.Parameters.AddWithValue("orgCtx", orgGuid.ToString());
                await rls.ExecuteNonQueryAsync(ct);
            }

            using var cmd = conn.CreateCommand();
            cmd.CommandText = @"
                INSERT INTO audit_log
                    (organization_id, actor_user_id, action, resource_type, resource_id, changes)
                VALUES
                    (@org_id, @actor, @action, 'connector', @resource_id, @changes::jsonb)";

            cmd.Parameters.AddWithValue("@org_id", NpgsqlDbType.Uuid, orgGuid);
            cmd.Parameters.Add(new NpgsqlParameter("@actor", NpgsqlDbType.Uuid)
            {
                Value = Guid.TryParse(actorUserId, out var actorGuid)
                    ? actorGuid : (object)DBNull.Value,
            });
            cmd.Parameters.AddWithValue("@action", action);
            cmd.Parameters.AddWithValue("@resource_id", connectorId.ToString());
            cmd.Parameters.AddWithValue("@changes", JsonSerializer.Serialize(changes));

            await cmd.ExecuteNonQueryAsync(ct);
        }
        catch (Exception ex) when (ex is not AuditLogWriteException)
        {
            logger.LogError(ex,
                "Recovery audit_log write failed org={OrganizationId} connector={ConnectorId} action={Action}",
                organizationId, connectorId, action);

            throw new AuditLogWriteException(
                "Failed to write the mandatory secret-recovery audit log entry; recovery aborted.", ex);
        }
    }
}
