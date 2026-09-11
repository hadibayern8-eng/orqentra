using Microsoft.AspNetCore.Authorization;
using OrqentraApi.Auth;
using Microsoft.AspNetCore.Mvc;
using OrqentraApi.Common;
using OrqentraApi.Connectors.Dto;
using OrqentraApi.Connectors.Framework;
using OrqentraApi.Connectors.Odoo;

namespace OrqentraApi.Controllers;

/// <summary>
/// Odoo-specific connector management endpoints.
/// Every endpoint operates on the organization in the caller's validated JWT 'org' claim; the
/// client cannot name a different one.
/// Credentials are never returned in any response body.
///
/// LEGACY INSTANCE ADDRESSING — these routes carry NO connector id.
/// An organization may own several Odoo connector instances ("Odoo Lebanon", "Odoo UAE"), so a
/// route that names none is only unambiguous while exactly one exists. The rule, applied by
/// <see cref="OdooConnectorInstance"/> rather than by each action:
///
///   0 Odoo connectors → 404 NOT_FOUND                     (unchanged behaviour)
///   1 Odoo connector  → that instance                     (today's tenants keep working)
///   2+ Odoo connectors→ 409 AMBIGUOUS_CONNECTOR_INSTANCE  (NEVER an arbitrary pick)
///
/// The services underneath all accept an explicit connectorId; these routes simply have none to
/// pass. Instance-addressed execution routes are Phase C2 — they are deliberately NOT added here.
/// </summary>
[ApiController]
[Route("v1/connectors/odoo")]
// DEFAULT = READ, because this legacy controller mixes reads, execution and the single most
// sensitive write in the connector surface. Each non-read action names its own stricter policy.
[Authorize(Policy = ConnectorAuthorization.ReadPolicyName)]
public sealed class OdooConnectorController(
    IOdooConnectorService  odooService,
    IOdooDiscoveryService  discoveryService,
    IOdooBackfillService   backfillService,
    ILogger<OdooConnectorController> logger) : ControllerBase
{
    /// <summary>
    /// RETIRED (D5-B). Was: the non-secret Odoo config, used to pre-fill the Configure form.
    ///
    /// Kept as a TOMBSTONE rather than deleted. A cached browser bundle or an open tab will call
    /// this after deployment, and a deleted route answers with a generic 404 — indistinguishable
    /// from "wrong tenant", "no Odoo connector" and "typo". A named 410 says the endpoint existed
    /// and is intentionally gone, which is what an operator reading logs during a cutover needs.
    ///
    /// It also had to go rather than merely be deprecated: it read the legacy snapshot directly, so
    /// from the adoption candidate onwards it would have returned the FROZEN document while
    /// GET /v1/connectors/{id}/configuration returned the authoritative one — two representations
    /// of the same thing, disagreeing.
    /// </summary>
    [HttpGet("config")]
    public IActionResult GetConfig() => RetiredLegacyConfigurationRoute("GET /v1/connectors/odoo/config");

    /// <summary>Returns the Odoo connector record for the organization.</summary>
    [HttpGet]
    public async Task<IActionResult> Get()
    {
        var orgId = RequireOrgId();
        var connectorId = await ResolveSoleInstanceAsync(orgId);
        var connector = connectorId is { } id ? await odooService.GetConnectorAsync(orgId, id) : null;
        if (connector is null)
            return NotFound(ResponseHelper.Error(HttpContext,
                new ApiError("NOT_FOUND", "No Odoo connector registered for this organization")));

        return Ok(ResponseHelper.Ok(ConnectorResponse.From(connector), HttpContext));
    }

    /// <summary>
    /// Configures Odoo connection credentials.
    /// Non-secret fields (URL, database, username) are stored on the connector record.
    /// The API key goes to Vault — never written to the database or returned in responses.
    /// </summary>
    // MANAGE. This is the only route in the whole connector surface that WRITES CREDENTIAL
    // MATERIAL to Vault: it stores api_key and sets credential_ref, and it still owns the real
    // Odoo configuration path until the D5 cutover. Its runtime behaviour is untouched by D3D --
    // only who may call it changes.
    [Authorize(Policy = ConnectorAuthorization.ManagePolicyName)]
    [HttpPost("configure")]
    public IActionResult Configure()
        => RetiredLegacyConfigurationRoute("POST /v1/connectors/odoo/configure");

    /// <summary>
    /// The tombstone. Writes NOTHING — not the legacy snapshot, not credential_ref, not Vault, not
    /// generic configuration, not the epoch, not health.
    ///
    /// AUTHORIZATION STILL RUNS FIRST. The class-level Read policy and, for configure, the Manage
    /// override are evaluated before this method is reached, so an unauthenticated caller still
    /// gets 401 and an under-privileged one still gets 403. Retirement must not become a
    /// disclosure of which routes exist.
    ///
    /// NO CONNECTOR LOOKUP. These routes carry no connector id and the tombstone resolves no sole
    /// instance, so there is no connector id to log — and inventing one, or reintroducing a lookup
    /// purely to populate telemetry, would put a database read back on a path that must do nothing.
    ///
    /// TELEMETRY, NOT AUDIT. A retired endpoint mutates nothing, and D4 deliberately does not audit
    /// true no-ops. There is no rate limiter anywhere in this codebase, so one audit_log row per
    /// 410 would let a single looping stale tab append without bound to an INSERT-only table with
    /// no read surface. A structured log line answers the only question that matters — are there
    /// stale clients still calling this? — and is bounded by log retention.
    /// </summary>
    private IActionResult RetiredLegacyConfigurationRoute(string route)
    {
        logger.LogWarning(
            "Retired legacy Odoo configuration route called route={Route} org={OrgId} actor={Actor} request_id={RequestId}",
            route,
            HttpContext.User.FindFirst("org")?.Value,
            HttpContext.User.FindFirst("sub")?.Value,
            HttpContext.TraceIdentifier);

        return StatusCode(StatusCodes.Status410Gone, ResponseHelper.Error(HttpContext,
            new ApiError(
                "ODOO_LEGACY_CONFIGURATION_RETIRED",
                "Odoo configuration has moved to PUT /v1/connectors/{connectorId}/configuration. " +
                "This endpoint no longer reads or writes anything.")));
    }

    /// <summary>
    /// Tests connectivity to the configured Odoo instance.
    /// Returns mock_mode=true when the connector has not been configured with a real API key.
    /// </summary>
    // OPERATE: resolves the stored credential and authenticates to the live Odoo instance.
    // It never returns the secret, but it lets a caller exercise a configured external identity.
    [Authorize(Policy = ConnectorAuthorization.OperatePolicyName)]
    [HttpPost("test-connection")]
    public async Task<IActionResult> TestConnection()
    {
        var orgId = RequireOrgId();
        var result = await odooService.TestConnectionAsync(orgId, await RequireSoleInstanceAsync(orgId));
        return Ok(ResponseHelper.Ok(result, HttpContext));
    }

    /// <summary>
    /// Triggers an immediate Odoo sync.
    /// Fetches sale.order records (or uses mock data when not yet configured with real credentials)
    /// and dispatches only new or changed records to orqentra-ingest.
    /// Returns sync_run_id, records_fetched, events_dispatched, duplicates_skipped, failed_records.
    /// </summary>
    // OPERATE: external fetch plus Kafka production plus ingestion-state movement.
    [Authorize(Policy = ConnectorAuthorization.OperatePolicyName)]
    [HttpPost("sync-now")]
    public async Task<IActionResult> SyncNow()
    {
        var orgId = RequireOrgId();

        // The legacy route carries no connector id, so the SOLE instance is resolved first and the
        // trusted context is built entirely from values this controller already holds: the validated
        // tenant, that exact resolved instance, the subject claim, and the request's own provenance —
        // through the SAME helper the generic connector-id routes use, so one request cannot look
        // different depending on which route it arrived through.
        //
        // THE TRIGGER IS MINTED HERE AND IS ALWAYS MANUAL. This route reads no trigger from the body,
        // query or headers: "scheduled" is the background poller's to claim, and sync history uses it
        // to distinguish automated runs from user-initiated ones.
        var soleConnectorId = await RequireSoleInstanceAsync(orgId);
        var context = ConnectorExecutionContext.ForOrganization(
            orgId,
            soleConnectorId,
            HttpContext.User.FindFirst("sub")?.Value,
            HttpContext.GetConnectorRequestProvenance());

        var result = await odooService.SyncNowAsync(
            context,
            new ConnectorSyncRequest { Trigger = ConnectorSyncTrigger.Manual },
            HttpContext.RequestAborted);

        return Ok(ResponseHelper.Ok(result, HttpContext));
    }

    /// <summary>
    /// Returns the most recent Odoo sync run history for the organization (up to 20 runs).
    /// </summary>
    [HttpGet("sync-history")]
    public async Task<IActionResult> SyncHistory()
    {
        var orgId = RequireOrgId();
        var connectorId = await ResolveSoleInstanceAsync(orgId);
        var runs = connectorId is { } id
            ? await odooService.GetSyncHistoryAsync(orgId, id)
            : Array.Empty<OdooSyncRun>();
        return Ok(ResponseHelper.Ok(runs, HttpContext));
    }

    /// <summary>
    /// Returns the latest persisted Odoo discovery snapshot for the organization.
    /// Returns 404 when discovery has never been run.
    /// </summary>
    [HttpGet("discovery")]
    public async Task<IActionResult> GetDiscovery()
    {
        var orgId = RequireOrgId();
        var soleId = await ResolveSoleInstanceAsync(orgId);
        var snapshot = soleId is { } sid ? await discoveryService.GetLatestSnapshotAsync(orgId, sid) : null;
        if (snapshot is null)
            return NotFound(ResponseHelper.Error(HttpContext,
                new ApiError("NOT_FOUND", "No discovery snapshot found — run discovery first")));

        return Ok(ResponseHelper.Ok(snapshot, HttpContext));
    }

    /// <summary>
    /// Runs Odoo discovery now, persists the snapshot, and returns the result.
    /// Authenticates with stored credentials — never exposes the API key in the response.
    /// </summary>
    // OPERATE: external enumeration that persists a discovery snapshot.
    [Authorize(Policy = ConnectorAuthorization.OperatePolicyName)]
    [HttpPost("discovery/run")]
    public async Task<IActionResult> RunDiscovery()
    {
        var orgId = RequireOrgId();

        // The legacy route carries no connector id, so the SOLE instance is resolved first and the
        // trusted context is built entirely from values this controller already holds: the validated
        // tenant, that exact resolved instance, the subject claim, and the request's own provenance.
        //
        // PROVENANCE IS THE REQUEST'S, NOT System. This is a real authenticated HTTP request and its
        // trusted metadata is available right here, so recording ConnectorRequestProvenance.System
        // would make an HTTP call describe itself as internal execution. Discovery writes no audit
        // today, which is exactly why the meaning had to be fixed now rather than when a consumer
        // appears. System stays correct for actual non-HTTP callers.
        //
        // The SAME helper the generic connector-id routes use, so one request cannot look different
        // depending on which route it arrived through.
        var soleConnectorId = await RequireSoleInstanceAsync(orgId);
        var context = ConnectorExecutionContext.ForOrganization(
            orgId,
            soleConnectorId,
            HttpContext.User.FindFirst("sub")?.Value,
            HttpContext.GetConnectorRequestProvenance());

        var snapshot = await discoveryService.RunDiscoveryAsync(context, HttpContext.RequestAborted);
        return Ok(ResponseHelper.Ok(snapshot, HttpContext));
    }

    /// <summary>
    /// Returns the sync plan derived from the latest discovery snapshot.
    /// Returns 404 when discovery has never been run.
    /// </summary>
    [HttpGet("sync-plan")]
    public async Task<IActionResult> GetSyncPlan()
    {
        var orgId = RequireOrgId();
        var planId = await ResolveSoleInstanceAsync(orgId);
        var plan = planId is { } pid ? await discoveryService.GetSyncPlanAsync(orgId, pid) : null;
        if (plan is null)
            return NotFound(ResponseHelper.Error(HttpContext,
                new ApiError("NOT_FOUND", "No sync plan available — run discovery first")));

        return Ok(ResponseHelper.Ok(plan, HttpContext));
    }

    /// <summary>
    /// Runs a backfill / rebuild-events operation for the Odoo connector.
    /// Three modes (see OdooBackfillRequest.Mode for full description):
    ///   rebuild_missing_events — check ClickHouse, republish only missing events (safe default)
    ///   force_republish        — republish all records regardless of ClickHouse state
    ///   reset_sync_state       — clear dedup tables so next sync re-ingests everything
    /// Credentials are never returned. Audit log entry is written before the operation starts.
    /// </summary>
    // MANAGE: same unbounded republish and dedup-reset reasoning as the generic route.
    [Authorize(Policy = ConnectorAuthorization.ManagePolicyName)]
    [HttpPost("backfill")]
    public async Task<IActionResult> Backfill([FromBody] OdooBackfillRequest request)
    {
        var orgId = RequireOrgId();

        var actorUserId = HttpContext.User.FindFirst("sub")?.Value;

        try
        {
            // The legacy route carries no connector id, so the SOLE instance is resolved first and the
            // trusted context is built entirely from values this controller already holds: the validated
            // tenant, that exact resolved instance, the subject claim, and the request's own provenance
            // — through the SAME helper the generic connector-id routes use, so one request cannot look
            // different depending on which route it arrived through.
            //
            // THE MODE CONVERTS EXACTLY ONCE, HERE. OdooBackfillRequest.Mode is a frozen public wire
            // string; everything past this line speaks the closed ConnectorBackfillMode. An unknown
            // value throws the same ArgumentException it always did, so this route still answers 400
            // INVALID_MODE with the identical message.
            var soleConnectorId = await RequireSoleInstanceAsync(orgId);
            var context = ConnectorExecutionContext.ForOrganization(
                orgId,
                soleConnectorId,
                actorUserId,
                HttpContext.GetConnectorRequestProvenance());

            var contract = new ConnectorBackfillRequest
            {
                Mode = OdooBackfillModes.FromWire(request.Mode),
                Entities = request.Models,
                // The legacy DTO documents these as ISO-8601 DATES used for write_date scoping.
                From = ParseLegacyBackfillDate(request.From),
                To = ParseLegacyBackfillDate(request.To),
                DryRun = request.DryRun,
                ConfirmForceRepublish = request.ConfirmForceRepublish,
            };

            var result = await backfillService.RunBackfillAsync(
                context, contract, HttpContext.RequestAborted);
            return Ok(ResponseHelper.Ok(result, HttpContext));
        }
        catch (KeyNotFoundException ex)
        {
            return NotFound(ResponseHelper.Error(HttpContext,
                new ApiError("NOT_FOUND", ex.Message)));
        }
        catch (ArgumentException ex)
        {
            return BadRequest(ResponseHelper.Error(HttpContext,
                new ApiError("INVALID_MODE", ex.Message)));
        }
        catch (InvalidOperationException ex)
        {
            return BadRequest(ResponseHelper.Error(HttpContext,
                new ApiError("BACKFILL_FAILED", ex.Message)));
        }
    }

    // The organization comes from the validated token and nowhere else.
    // See TenantOrganizationResolver.
    private string RequireOrgId() => HttpContext.RequireOrganizationId();

    // ── LEGACY SOLE-INSTANCE RESOLUTION ───────────────────────────────────────
    // These two helpers are the ONLY sanctioned way to reach sole-instance behaviour, and they
    // exist only because these particular routes carry no connector id. Every service call above
    // passes a CONCRETE Guid; none of them is nullable. That is deliberate — a future generic
    // route, the adapter, or the scheduler cannot slip into "the organization's Odoo connector" by
    // omitting an argument, because there is no argument to omit.
    //
    // Both raise AmbiguousConnectorInstanceException (→ 409 AMBIGUOUS_CONNECTOR_INSTANCE) when the
    // organization owns several Odoo connectors. Neither ever picks one.

    /// <summary>
    /// Sole Odoo connector id, or null when the organization owns none — for routes whose current
    /// behaviour tolerates absence (NOT_CONFIGURED, an empty history list, a 404 body they build
    /// themselves).
    /// </summary>
    private Task<Guid?> ResolveSoleInstanceAsync(string organizationId)
        => odooService.TryResolveSoleConnectorIdAsync(organizationId, HttpContext.RequestAborted);

    /// <summary>
    /// Sole Odoo connector id, throwing KeyNotFoundException (→ 404) when the organization owns
    /// none — for routes that already 404 in that case.
    /// </summary>
    /// <summary>
    /// The legacy backfill DTO carries dates as text. Unparseable text becomes null — the same
    /// tolerance the previous <c>TryParseDate</c> applied, so a malformed date still means "no bound"
    /// rather than a new 400 this route never returned.
    /// </summary>
    private static DateTimeOffset? ParseLegacyBackfillDate(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        return DateTimeOffset.TryParse(value, out var parsed) ? parsed : null;
    }

    private Task<Guid> RequireSoleInstanceAsync(string organizationId)
        => odooService.RequireSoleConnectorIdAsync(organizationId, HttpContext.RequestAborted);
}
