using System.Text.Json;
using Npgsql;
using NpgsqlTypes;
using OrqentraApi.Connectors.Framework;
using OrqentraApi.Connectors.Framework.Execution;

namespace OrqentraApi.Connectors.Odoo;

/// <summary>
/// SaaS-safe event recovery for the Odoo connector: the shared funnel both the generic connector-id
/// route and the legacy sole-instance route reach.
///
/// LIVE ON THE GENERIC OPERATIONAL ORCHESTRATOR — THE LAST ORDINARY OPERATION TO MIGRATE. It resolves
/// no eligibility of its own, reads no credential, contacts no source and mutates no dedup state. It
/// hands a trusted <see cref="ConnectorExecutionContext"/> and a typed
/// <see cref="OdooBackfillExecution"/> to
/// <see cref="IConnectorOperationOrchestrator{TConfiguration, TRequest, TResult}"/>, which performs the
/// one ownership read, applies the generic operational invariant, proves the executor's source identity
/// against the PERSISTED one, and only then reaches <see cref="OdooBackfillExecutor"/>.
///
/// THE GATE NOW COVERS reset_sync_state, WHICH IS THE POINT OF THIS SLICE. That mode used to return
/// from this method BEFORE the only eligibility call existed, so a connector awaiting secret recovery,
/// holding an unverified epoch, or storing an unsupported schema version could still have its durable
/// dedup state DELETED — weaker than every other operation in the platform. Every mode now goes through
/// one orchestrator call, so the property is structural rather than a branch someone must remember.
///
/// THE AUDIT STAYS HERE, AND STAYS BEFORE ELIGIBILITY. <c>backfill_started</c> records the privileged
/// action an operator REQUESTED, which is true whether or not connector state later permits execution.
/// Moving it after the gate would lose every refused privileged request from the trail, and moving it
/// into the executor would make it unreachable for exactly the requests most worth recording. It is
/// fail-closed: if the audit cannot be written, nothing else happens.
///
/// IT NO LONGER READS THE CONNECTOR ROW. That read's only live use was <c>connector.ConnectorId</c> —
/// echoing back the id the caller supplied. Its incidental benefits are both supplied upstream: the
/// generic route already selected the adapter from the persisted <c>source_system</c> and the legacy
/// route already filtered ordinally on "odoo", while the gate reports a missing or cross-tenant
/// connector as not-found from the same ownership row it uses for eligibility.
/// </summary>
public sealed class OdooBackfillService(
    IOdooDiscoveryRepository    discoveryRepository,
    IConfiguration              configuration,
    IConnectorOperationOrchestrator<
        OdooRuntimeConfiguration, OdooBackfillExecution, OdooBackfillResult> backfill,
    ILogger<OdooBackfillService> logger) : IOdooBackfillService
{
    private static readonly JsonSerializerOptions JsonOpts = new(JsonSerializerDefaults.Web);

    /// <summary>
    /// THE ONE BACKFILL FUNNEL. Both HTTP entry points arrive here, which is why validation, the frozen
    /// plan and the audit sit here rather than in either of them.
    ///
    /// THE ORDER IS THE SAFETY PROPERTY, AND IT IS DELIBERATELY UNUSUAL:
    ///
    ///   1. validate the mode and the force-republish confirmation   ← cheap, before any side effect
    ///   2. freeze the target-model plan                             ← the audit must name it
    ///   3. write the fail-closed backfill_started audit             ← BEFORE eligibility
    ///   4. generic operational eligibility, then the executor
    ///
    /// Step 3 before step 4 is the load-bearing part. The audit records what a ConnectorManage holder
    /// ASKED FOR; whether connector state then permits it is a different fact, and a trail that only
    /// contained permitted requests would be missing exactly the ones worth reviewing.
    /// </summary>
    public async Task<OdooBackfillResult> RunBackfillAsync(
        ConnectorExecutionContext context,
        ConnectorBackfillRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(request);

        var organizationId = context.OrganizationId;

        // Named for the caller's benefit only — the gate reads the connector id off the context itself
        // and refuses a context without one rather than inferring a sole instance.
        var connectorId = context.ConnectorId
            ?? throw new ArgumentException(
                "An Odoo backfill requires an explicit ConnectorId on the execution context. An "
                + "organization may own several Odoo connector instances, so the instance cannot be "
                + "inferred from the organization alone.",
                nameof(context));

        // force_republish requires explicit opt-in to prevent accidental mass-republish. Checked here,
        // before the audit, because a request that was never admissible should not be recorded as one.
        if (request.Mode == ConnectorBackfillMode.ForceRepublish && !request.ConfirmForceRepublish)
            throw new ArgumentException(
                "force_republish requires confirm_force_republish = true. " +
                "Set this field explicitly to confirm you intend to re-dispatch all records " +
                "regardless of what is already stored in ClickHouse.");

        // ── THE FROZEN PLAN ───────────────────────────────────────────────────
        // Resolved ONCE. The audit names these models and the executor uses these field sets, so there
        // is no window in which a concurrent discovery run makes the trail describe a different plan
        // from the one that ran.
        var plan = await ResolveBackfillPlanAsync(organizationId, connectorId, request, ct);

        // Date range sanity warning (> 90 days is allowed but expensive).
        var warnings = new List<string>(plan.Warnings);
        if (request.From is { } fromDate && request.To is { } toDate
            && (toDate - fromDate).TotalDays > 90)
        {
            warnings.Add(
                $"Date range spans {(int)(toDate - fromDate).TotalDays} days. " +
                "Each model is paged through the whole range, but a model that reaches its page or time " +
                "ceiling stops early and reports partial_success. Consider narrowing the range.");
        }

        plan = plan with { Warnings = warnings };

        // ── FAIL-CLOSED AUDIT, BEFORE ELIGIBILITY ─────────────────────────────
        // Throws AuditLogWriteException on any failure, which reaches the caller as a 500. Nothing
        // below runs: no eligibility, no executor, no Vault, no network, no mutation.
        await WriteAuditLogAsync(
            organizationId, connectorId, context.ActorUserId,
            OdooBackfillModes.ToWire(request.Mode), plan.Models, request.DryRun,
            request.From?.ToString("yyyy-MM-dd"), request.To?.ToString("yyyy-MM-dd"), ct);

        var run = await backfill.RunAsync(
            context,
            new OdooBackfillExecution
            {
                Mode   = request.Mode,
                DryRun = request.DryRun,
                From   = request.From,
                To     = request.To,
                Plan   = plan,
            },
            ct);

        // ── NOT FOUND: missing, or another tenant's. Deliberately the same answer ──
        // The gate already established this from its own ownership read, so recovering the 404 costs no
        // second read. The audit row above SURVIVES: it records that the action was requested, not that
        // it executed, and suppressing it would require exactly the connector read this slice removed.
        if (run.Eligibility == ConnectorExecutionEligibility.NotFound)
            throw new KeyNotFoundException($"Connector {connectorId} not found");

        // ── REFUSED BY STATE ──────────────────────────────────────────────────
        // The executor was never reached, so Vault, the source network, ingest and every durable
        // mutation are untouched — including the reset delete, which is the gap this slice closed.
        //
        // InvalidOperationException is the EXISTING mechanism: GlobalExceptionFilter maps it to
        // 409 CONFLICT on the generic route, and the legacy controller catches it and answers
        // 400 BACKFILL_FAILED. That divergence is pre-existing route-level mapping and is deliberately
        // left alone here rather than normalised inside a cutover.
        if (!run.Ran)
        {
            logger.LogWarning(
                "Odoo backfill blocked by state org={OrgId} connector={ConnectorId} reason={Reason}",
                organizationId, connectorId, run.BlockedReason);

            throw new InvalidOperationException(
                run.Reason ?? "Configuration is not eligible for execution.");
        }

        return run.Result!;
    }

    // reset_sync_state, rebuild_missing_events / force_republish and source authentication now live in
    // OdooBackfillExecutor, behind the gate.

    // ── Helpers ───────────────────────────────────────────────────────────────

    /// <summary>
    /// Resolves and FREEZES the backfill plan: which models, which warnings, and the available source
    /// fields per model — all from ONE discovery-snapshot read.
    ///
    /// WHY ONE READ, AND WHY THAT IS A CORRECTION. Before this cutover the service resolved target
    /// models for the audit (reading the snapshot only when the caller named no models) and the rebuild
    /// path then read the snapshot AGAIN for its field lists. Two reads of a table another request can
    /// change in between meant the audit could name one plan while execution used a different
    /// snapshot's fields. Freezing here closes that window and makes the read count deterministic: one,
    /// always, rather than one or two depending on the request shape.
    ///
    /// FIELD SETS TRAVEL, THE SNAPSHOT DOES NOT. The snapshot's only use downstream was
    /// "which fields does this model expose", so that is what the plan carries. Passing the document
    /// itself would put a repository-sourced row across the generic execution boundary and let a future
    /// edit read something else off it.
    ///
    /// Explicitly requested models are honoured as-is — including models the snapshot does not list,
    /// which then get an empty field set exactly as the previous per-model lookup returned.
    /// </summary>
    private async Task<OdooBackfillPlan> ResolveBackfillPlanAsync(
        string organizationId, Guid connectorId,
        ConnectorBackfillRequest request, CancellationToken ct)
    {
        var warnings = new List<string>();

        // Tenant-safe: always THIS tenant's snapshot, and read once whatever the request looks like.
        var snapshot = await discoveryRepository.GetLatestSnapshotAsync(
            organizationId, connectorId, ct);

        var fields = new Dictionary<string, IReadOnlySet<string>>(StringComparer.Ordinal);
        if (snapshot is not null)
        {
            foreach (var domain in snapshot.SyncPlan.Domains)
            {
                foreach (var m in domain.Models)
                {
                    fields[m.Model] = new HashSet<string>(m.AvailableFields, StringComparer.Ordinal);
                }
            }
        }

        IReadOnlyList<string> models;

        if (request.Entities is { Count: > 0 })
        {
            models = request.Entities;
        }
        else if (snapshot is null || snapshot.Status == "failed")
        {
            warnings.Add(
                "No discovery snapshot found for this connector. Falling back to sale.order only. " +
                "Run Discovery first to enable multi-model backfill.");
            models = ["sale.order"];
        }
        else
        {
            var recommended = new List<string>();
            foreach (var domain in snapshot.SyncPlan.Domains)
            {
                foreach (var m in domain.Models)
                {
                    if (m.SyncEnabledRecommended && m.Accessible)
                        recommended.Add(m.Model);
                }
            }

            if (recommended.Count == 0)
            {
                warnings.Add(
                    "Discovery snapshot exists but no models are marked accessible and recommended. " +
                    "Falling back to sale.order only.");
                models = ["sale.order"];
            }
            else
            {
                models = recommended;
            }
        }

        return new OdooBackfillPlan
        {
            Models = models,
            Warnings = warnings,
            AvailableFieldsByModel = fields,
        };
    }

    // GetOdooConfig was REMOVED in D5-B — see OdooDiscoveryService for the reasoning.

    // ── Audit log ─────────────────────────────────────────────────────────────

    private async Task WriteAuditLogAsync(
        string organizationId, Guid connectorId,
        string? actorUserId,
        string mode, IReadOnlyList<string> models, bool dryRun,
        string? from, string? to, CancellationToken ct)
    {
        if (!Guid.TryParse(organizationId, out var orgGuid))
            throw new AuditLogWriteException(
                "Cannot write backfill audit log entry: organization id is not a valid UUID.",
                new ArgumentException("organization_id is not a valid UUID", nameof(organizationId)));

        var cs = configuration.GetConnectionString("Postgres");
        if (string.IsNullOrEmpty(cs))
            throw new AuditLogWriteException(
                "Cannot write backfill audit log entry: PostgreSQL connection is not configured.",
                new InvalidOperationException("ConnectionStrings:Postgres is missing or empty."));

        try
        {
            using var conn = new NpgsqlConnection(cs);
            await conn.OpenAsync(ct);

            // Establish the RLS tenant context on THIS connection before the insert so the
            // audit_log tenant_isolation WITH CHECK passes under a non-BYPASSRLS role.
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
                    (@org_id, @actor, 'backfill_started', 'connector', @resource_id, @changes::jsonb)";

            cmd.Parameters.AddWithValue("@org_id", NpgsqlDbType.Uuid, orgGuid);
            cmd.Parameters.Add(new NpgsqlParameter("@actor", NpgsqlDbType.Uuid)
            {
                Value = Guid.TryParse(actorUserId, out var actorGuid)
                    ? actorGuid : (object)DBNull.Value,
            });
            cmd.Parameters.AddWithValue("@resource_id", connectorId.ToString());

            var changes = JsonSerializer.Serialize(new
            {
                mode,
                models,
                dry_run = dryRun,
                from,
                to,
            });
            cmd.Parameters.AddWithValue("@changes", changes);

            await cmd.ExecuteNonQueryAsync(ct);
        }
        catch (Exception ex) when (ex is not AuditLogWriteException)
        {
            // Audit integrity is mandatory. Log safe metadata only — never the connection
            // string, credentials, tokens, or payload — then fail the operation. The caller
            // must not report a successful or degraded backfill when the audit entry is missing.
            logger.LogError(
                ex,
                "Backfill audit_log write failed org={OrganizationId} connector={ConnectorId} action={Action}",
                organizationId, connectorId, "backfill_started");

            throw new AuditLogWriteException(
                "Failed to write the mandatory backfill audit log entry; backfill aborted.", ex);
        }
    }
}
