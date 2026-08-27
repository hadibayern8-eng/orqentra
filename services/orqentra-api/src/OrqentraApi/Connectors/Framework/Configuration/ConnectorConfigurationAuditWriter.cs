using System.Text.Json;
using Npgsql;
using NpgsqlTypes;
using OrqentraApi.Connectors.Odoo;

namespace OrqentraApi.Connectors.Framework.Configuration;

/// <summary>Who asked, and which request it was. Both come from the request envelope, never a body.</summary>
public readonly record struct ConnectorConfigurationActor(string? UserId, string RequestId);

/// <summary>
/// One secret field a request intends to act on: the KEY and the KIND of operation. Never a value,
/// never a length, never a hash.
/// </summary>
public readonly record struct ConnectorSecretAuditOperation(string Key, string Operation);

/// <summary>
/// The audit contract for the generic configuration write surface.
///
/// An interface rather than the concrete writer so the ORDERING — request audit before ANY Vault
/// contact, outcome audit after every terminal state — lives inside the service and cannot be got
/// wrong by a caller, while remaining drivable without a database.
/// </summary>
public interface IConnectorConfigurationAudit
{
    /// <summary>
    /// Throws <see cref="AuditLogWriteException"/> on failure; the caller MUST abort without
    /// contacting Vault and without advancing the epoch.
    /// </summary>
    Task WriteRequestedAsync(
        string organizationId,
        Guid connectorId,
        ConnectorConfigurationActor actor,
        string sourceSystem,
        long expectedRevision,
        int schemaVersion,
        IReadOnlyList<string> changedValueKeys,
        IReadOnlyList<ConnectorSecretAuditOperation> secretOperations,
        CancellationToken ct);

    /// <summary>Never throws.</summary>
    Task WriteCompletedBestEffortAsync(
        string organizationId,
        Guid connectorId,
        ConnectorConfigurationActor actor,
        long expectedRevision,
        long? resultingRevision,
        string outcome,
        bool configurationApplied,
        string secretApplicationStatus,
        bool? markerCleared,
        CancellationToken ct);
}

/// <summary>
/// Audit for the generic configuration write surface, written through the EXISTING <c>audit_log</c>
/// infrastructure (V014, RLS from V016, INSERT-only for <c>orqentra_api</c>). No new table, no
/// migration, no additional grant, and no read privilege is added anywhere.
///
/// GENERIC CONFIGURATION WRITES AUDIT FROM BIRTH. The legacy <c>POST /v1/connectors/odoo/configure</c>
/// route writes Vault credential material with NO audit record at all. That gap is the reason this
/// class exists on day one of the generic surface rather than as a follow-up: a credential-changing
/// route that ships without audit is a route that ships without anyone being able to answer who
/// changed a tenant's credentials, and retrofitting it later never covers the writes already made.
///
/// TWO EVENTS, WITH DELIBERATELY DIFFERENT FAILURE SEMANTICS
///
/// <c>connector_configuration_write_requested</c> is written BEFORE any Vault contact — before the
/// baseline read, not merely before the mutation — and FAILS CLOSED. That is safe precisely because
/// it precedes every side effect: nothing has happened yet, so aborting costs nothing and no
/// configuration write can ever run unrecorded.
///
/// <c>connector_configuration_write_completed</c> is written AFTER and is BEST EFFORT. It cannot
/// fail closed, and pretending otherwise would be worse than the gap it papers over: by then the
/// epoch may have advanced and Vault may hold new material, there is no rollback, and reporting
/// failure would push a client to REPLAY a credential change that already applied — on the strength
/// of an audit-database problem.
///
/// IT IS ATTEMPTED FOR EVERY TERMINAL OUTCOME after the request record exists, including the
/// unglamorous ones: an unreadable Vault baseline, a precondition conflict discovered after the
/// audit, a definite rejection, an unknown outcome, a marker that would not release, and success.
/// Without that, a routine failed attempt is indistinguishable in the trail from an operation that
/// crashed mid-flight — and the second needs an operator while the first does not.
///
/// NOTHING SECRET IS RECORDED. Not values, hashes, lengths or prefixes; not the credential
/// reference, the Vault path, the Vault version, the baseline, the coordination token or the pending
/// operation id. What IS recorded is schema-level: the KEYS of the non-secret fields that changed
/// and the KEYS plus operation kind of the secret fields — a field name is public metadata that
/// anyone entitled to read the schema already knows, and without it the trail cannot say what a
/// write actually did.
/// </summary>
public sealed class ConnectorConfigurationAuditWriter(
    IConfiguration configuration,
    ILogger<ConnectorConfigurationAuditWriter> logger) : IConnectorConfigurationAudit
{
    public const string RequestedAction = "connector_configuration_write_requested";
    public const string CompletedAction = "connector_configuration_write_completed";

    public Task WriteRequestedAsync(
        string organizationId,
        Guid connectorId,
        ConnectorConfigurationActor actor,
        string sourceSystem,
        long expectedRevision,
        int schemaVersion,
        IReadOnlyList<string> changedValueKeys,
        IReadOnlyList<ConnectorSecretAuditOperation> secretOperations,
        CancellationToken ct)
        => WriteAsync(organizationId, connectorId, actor.UserId, RequestedAction, new
        {
            source_system = sourceSystem,
            expected_configuration_revision = expectedRevision,
            schema_version = schemaVersion,
            changed_value_keys = changedValueKeys,
            secret_operations = secretOperations
                .Select(o => new { key = o.Key, operation = o.Operation })
                .ToList(),
            request_id = actor.RequestId,
        }, ct);

    public async Task WriteCompletedBestEffortAsync(
        string organizationId,
        Guid connectorId,
        ConnectorConfigurationActor actor,
        long expectedRevision,
        long? resultingRevision,
        string outcome,
        bool configurationApplied,
        string secretApplicationStatus,
        bool? markerCleared,
        CancellationToken ct)
    {
        try
        {
            await WriteAsync(organizationId, connectorId, actor.UserId, CompletedAction, new
            {
                expected_configuration_revision = expectedRevision,
                configuration_revision = resultingRevision,
                outcome,
                configuration_applied = configurationApplied,
                secret_application_status = secretApplicationStatus,
                marker_cleared = markerCleared,
                request_id = actor.RequestId,
            }, ct);
        }
        catch (Exception ex)
        {
            // Safe metadata only. The write itself already happened and is NOT reversed.
            logger.LogError(ex,
                "Configuration outcome audit write failed connector_id={ConnectorId} org={OrgId} " +
                "expected_epoch={Expected} epoch={Revision} outcome={Outcome} request_id={RequestId} " +
                "- the configuration write succeeded or failed independently of this record",
                connectorId, organizationId, expectedRevision, resultingRevision, outcome,
                actor.RequestId);
        }
    }

    private async Task WriteAsync(
        string organizationId, Guid connectorId, string? actorUserId,
        string action, object changes, CancellationToken ct)
    {
        if (!Guid.TryParse(organizationId, out var orgGuid))
            throw new AuditLogWriteException(
                "Cannot write the configuration audit entry: organization id is not a valid UUID.",
                new ArgumentException("organization_id is not a valid UUID", nameof(organizationId)));

        var cs = configuration.GetConnectionString("Postgres");
        if (string.IsNullOrEmpty(cs))
            throw new AuditLogWriteException(
                "Cannot write the configuration audit entry: PostgreSQL connection is not configured.",
                new InvalidOperationException("ConnectionStrings:Postgres is missing or empty."));

        try
        {
            // A DEDICATED connection. The audit row must be durable independently of whatever the
            // configuration write goes on to do, and sharing a connection would tie its fate to a
            // transaction that may yet roll back.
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
                "Configuration audit_log write failed org={OrganizationId} connector={ConnectorId} action={Action}",
                organizationId, connectorId, action);

            throw new AuditLogWriteException(
                "Failed to write the mandatory connector configuration audit log entry.", ex);
        }
    }
}
