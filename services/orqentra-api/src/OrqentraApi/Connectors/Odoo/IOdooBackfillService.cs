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
    Task<OdooBackfillResult> RunBackfillAsync(
        string organizationId,
        Guid connectorId,
        OdooBackfillRequest request,
        string? actorUserId = null,
        CancellationToken ct = default);
}
