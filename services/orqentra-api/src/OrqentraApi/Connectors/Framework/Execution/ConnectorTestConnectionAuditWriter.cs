using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Npgsql;
using NpgsqlTypes;
using OrqentraApi.Connectors.Odoo;

namespace OrqentraApi.Connectors.Framework.Execution;

/// <summary>
/// Audit for the generic Test Connection surface, written through the EXISTING <c>audit_log</c>
/// infrastructure (V014, RLS from V016, INSERT-only for <c>orqentra_api</c>). No new table, no
/// migration, no additional grant, and no read privilege is added anywhere.
///
/// TWO EVENTS, WITH DELIBERATELY DIFFERENT FAILURE SEMANTICS — the same model
/// <c>ConnectorConfigurationAuditWriter</c> established, for the same reasons. See
/// <see cref="IConnectorTestConnectionAudit"/>.
///
/// IT WRITES ip_address, WHICH IS NOT MERELY A DETAIL. <c>docs/08_SECURITY_RULES.md</c> requires
/// every audit entry to carry one, and every existing <c>orqentra-api</c> writer omits the column
/// from its INSERT entirely — recorded as security debt rather than fixed here. A NEW audited path
/// must not join that set. Note the distinction the column preserves: naming it and binding NULL
/// (no socket peer, e.g. an in-process test host) is a truthful record; omitting it is not a record
/// at all.
///
/// NO RETURNING, AND THAT IS LOAD-BEARING. <c>orqentra_api</c> holds INSERT and nothing else on
/// <c>audit_log</c>, and PostgreSQL's RETURNING requires SELECT on every column it names. IAM shipped
/// exactly that defect: an ORM emitted <c>INSERT … RETURNING</c>, every audit write failed once
/// least-privilege went live, and a catch() swallowed it. Nothing here needs the generated id back;
/// <c>id</c> and <c>created_at</c> come from the database's own defaults, which is where that
/// responsibility belongs for an append-only trail.
/// </summary>
public sealed class ConnectorTestConnectionAuditWriter(
    IConfiguration configuration,
    ILogger<ConnectorTestConnectionAuditWriter> logger) : IConnectorTestConnectionAudit
{
    public const string RequestedAction = "connector_test_connection_requested";
    public const string CompletedAction = "connector_test_connection_completed";

    public Task WriteRequestedAsync(ConnectorExecutionContext context, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(context);

        return WriteAsync(context, RequestedAction, new
        {
            request_id = context.Provenance.RequestId,
        }, ct);
    }

    public async Task WriteCompletedBestEffortAsync(
        ConnectorExecutionContext context,
        ConnectorTestConnectionAuditFacts facts,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(context);

        try
        {
            await WriteAsync(context, CompletedAction, new
            {
                request_id = context.Provenance.RequestId,
                source_test = DescribeSourceTest(facts.Status),
                verification = DescribeVerification(facts.Status),
                tested_configuration_revision = facts.TestedConfigurationRevision,
                tested_schema_version = facts.TestedSchemaVersion,
                blocked_reason = facts.BlockedReason?.ToString().ToLowerInvariant(),
            }, ct);
        }
        catch (Exception ex)
        {
            // Safe metadata only, and NOTHING is rethrown: the test already happened and is not
            // reversed. Reporting failure here would misreport an applied verification as failed.
            logger.LogError(ex,
                "Test-connection outcome audit write failed connector_id={ConnectorId} org={OrgId} " +
                "status={Status} request_id={RequestId} - the test and any verification succeeded " +
                "or failed independently of this record",
                context.ConnectorId, context.OrganizationId, facts.Status, context.Provenance.RequestId);
        }
    }

    /// <summary>Did the REAL source connection test answer? Independent of certification.</summary>
    private static string DescribeSourceTest(ConnectorTestConnectionStatus? status) => status switch
    {
        null => "not_attempted",
        ConnectorTestConnectionStatus.EligibilityBlocked => "not_attempted",
        ConnectorTestConnectionStatus.SourceTestFailed => "failed",
        _ => "succeeded",
    };

    /// <summary>
    /// What became of the certification — a different fact from whether the source answered.
    ///
    /// <c>applied_or_confirmed</c> is deliberately one value. The compare-and-set returns the same
    /// Success whether it moved the latch or reaffirmed an already-verified epoch, and the
    /// resolution that produced the candidate does not carry
    /// <c>verified_configuration_revision</c> — the eligibility foundation removed it on purpose.
    /// Distinguishing them would need a read this design forbids, so the trail says what the system
    /// actually knew rather than inventing a transition it never observed.
    /// </summary>
    private static string DescribeVerification(ConnectorTestConnectionStatus? status) => status switch
    {
        null => "not_attempted",
        ConnectorTestConnectionStatus.EligibilityBlocked => "not_attempted",
        ConnectorTestConnectionStatus.SourceTestFailed => "not_attempted",
        ConnectorTestConnectionStatus.SucceededWithoutVerification => "not_applicable",
        ConnectorTestConnectionStatus.Verified => "applied_or_confirmed",
        ConnectorTestConnectionStatus.VerificationStale => "blocked_stale",
        ConnectorTestConnectionStatus.VerificationBlockedByMutation => "blocked_secret_mutation",
        ConnectorTestConnectionStatus.VerificationConnectorMissing => "connector_missing",
        _ => "not_attempted",
    };

    private async Task WriteAsync(
        ConnectorExecutionContext context, string action, object changes, CancellationToken ct)
    {
        if (!Guid.TryParse(context.OrganizationId, out var orgGuid))
            throw new AuditLogWriteException(
                "Cannot write the test-connection audit entry: organization id is not a valid UUID.",
                new ArgumentException("organization_id is not a valid UUID", nameof(context)));

        if (context.ConnectorId is not { } connectorId)
            throw new AuditLogWriteException(
                "Cannot write the test-connection audit entry: no connector id is present.",
                new ArgumentException("ConnectorId is required", nameof(context)));

        var cs = configuration.GetConnectionString("Postgres");
        if (string.IsNullOrEmpty(cs))
            throw new AuditLogWriteException(
                "Cannot write the test-connection audit entry: PostgreSQL connection is not configured.",
                new InvalidOperationException("ConnectionStrings:Postgres is missing or empty."));

        try
        {
            // A DEDICATED connection. The audit row's durability must not depend on any transaction
            // the operation itself may later abandon.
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
                    (organization_id, actor_user_id, action, resource_type, resource_id,
                     changes, ip_address)
                VALUES
                    (@org_id, @actor, @action, 'connector', @resource_id,
                     @changes::jsonb, @ip_address)";

            cmd.Parameters.AddWithValue("@org_id", NpgsqlDbType.Uuid, orgGuid);
            cmd.Parameters.Add(new NpgsqlParameter("@actor", NpgsqlDbType.Uuid)
            {
                Value = Guid.TryParse(context.ActorUserId, out var actorGuid)
                    ? actorGuid : (object)DBNull.Value,
            });
            cmd.Parameters.AddWithValue("@action", action);
            cmd.Parameters.AddWithValue("@resource_id", connectorId.ToString());
            cmd.Parameters.AddWithValue("@changes", JsonSerializer.Serialize(changes));
            cmd.Parameters.Add(new NpgsqlParameter("@ip_address", NpgsqlDbType.Text)
            {
                Value = (object?)context.Provenance.IpAddress ?? DBNull.Value,
            });

            await cmd.ExecuteNonQueryAsync(ct);
        }
        catch (Exception ex) when (ex is not AuditLogWriteException)
        {
            logger.LogError(ex,
                "Test-connection audit_log write failed org={OrganizationId} connector={ConnectorId} action={Action}",
                context.OrganizationId, connectorId, action);

            throw new AuditLogWriteException(
                "Failed to write the mandatory test-connection audit log entry.", ex);
        }
    }
}
