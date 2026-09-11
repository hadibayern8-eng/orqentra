namespace OrqentraApi.Connectors.Odoo;

/// <summary>
/// Provides SaaS-safe event recovery for the Odoo connector.
/// Three modes:
///   rebuild_missing_events — check ClickHouse first, republish only missing events (safe default)
///   force_republish        — republish regardless of ClickHouse state
///   reset_sync_state       — clear deduplication tables so next sync does a full re-ingest
/// Tenant isolation: always scoped by organization_id. Never uses one tenant's data for another.
/// </summary>
public interface IOdooBackfillService
{
    /// <summary>
    /// Runs a backfill for the instance named on the trusted context.
    ///
    /// THE CONTEXT ARRIVES WHOLE. Organization, connector, actor and request provenance travel on one
    /// trusted value built where they are actually known, so no caller reconstructs a thinner one and
    /// the actor the audit records is the authenticated subject rather than a separately passed string.
    ///
    /// THE MODE IS THE CLOSED <see cref="Framework.ConnectorBackfillMode"/>. The legacy route's
    /// <see cref="OdooBackfillRequest"/> keeps its wire string — it is a frozen public DTO — and
    /// converts exactly once, at that controller, before crossing this boundary.
    /// </summary>
    Task<OdooBackfillResult> RunBackfillAsync(
        OrqentraApi.Connectors.Framework.ConnectorExecutionContext context,
        OrqentraApi.Connectors.Framework.ConnectorBackfillRequest request,
        CancellationToken ct = default);
}
