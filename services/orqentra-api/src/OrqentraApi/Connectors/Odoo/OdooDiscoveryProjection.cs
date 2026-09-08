using OrqentraApi.Connectors.Framework;

namespace OrqentraApi.Connectors.Odoo;

/// <summary>
/// THE single Odoo -> generic discovery-entity mapping. Phase C+1-C2.
///
/// Both Odoo discovery paths project the SAME source type — <see cref="OdooSyncPlanResponse"/>,
/// always produced by <c>OdooDiscoveryService</c> — onto the same generic
/// <see cref="ConnectorDiscoveredEntity"/>:
///
///   - <see cref="OdooConnectorAdapter"/> live execution (<c>POST /v1/connectors/{id}/discovery</c>)
///     maps the sync plan of the snapshot <c>RunDiscoveryAsync</c> has just produced.
///   - <c>OdooDiscoveryReadProvider</c> persisted read (<c>GET /v1/connectors/{id}/discovery</c>)
///     maps the sync plan of the snapshot <c>GetLatestSnapshotAsync</c> has just read back.
///
/// Because the two inputs are the same type carrying the same fields with the same meaning, two
/// independently-maintained copies of this mapping would be two things that merely happen to agree
/// today and can silently diverge tomorrow. There is exactly one copy, and it lives here.
///
/// PURE BY CONSTRUCTION: static, no state, no database, no Vault, no HTTP, no controller, no
/// logging, no clock, no cancellation. It is Odoo-specific by placement — it reads Odoo's
/// domain/model vocabulary — and therefore contains NO source-system branching: a second connector
/// gets its own projection next to its own adapter, never a branch inside this one.
/// </summary>
public static class OdooDiscoveryProjection
{
    /// <summary>
    /// Flattens Odoo's domain-grouped model tree into the flat generic entity list, keeping the
    /// functional domain as the generic <see cref="ConnectorDiscoveredEntity.Group"/> so the
    /// grouping is not lost.
    ///
    /// <see cref="ConnectorDiscoveredEntity.FieldCount"/> is
    /// <see cref="OdooDiscoveryModelResult.AvailableFields"/>.Count — the count of fields discovery
    /// actually confirmed present on the tenant's instance. It is deliberately NOT
    /// available+missing: the generic concept is "fields available/discovered", and
    /// <c>MissingFields</c> names fields the model does NOT have.
    ///
    /// <see cref="ConnectorDiscoveredEntity.Warnings"/> and
    /// <see cref="ConnectorDiscoveredEntity.AccessError"/> are populated from the per-model values
    /// <c>OdooDiscoveryService</c> already computes on the single code path both callers share, so
    /// the two routes carry one domain meaning for them. This does NOT change what
    /// <c>POST /discovery</c> returns: that route serializes
    /// <c>ConnectorDiscoveredEntityResponse</c>, which exposes six fields and deliberately does not
    /// include either of these two. Domain completeness here, unchanged wire contract there.
    /// </summary>
    public static IReadOnlyList<ConnectorDiscoveredEntity> ToGenericEntities(OdooSyncPlanResponse syncPlan)
    {
        ArgumentNullException.ThrowIfNull(syncPlan);

        return syncPlan.Domains
            .SelectMany(domain => domain.Models.Select(model => new ConnectorDiscoveredEntity
            {
                Name = model.Model,
                Available = model.Available,
                Accessible = model.Accessible,
                RecommendedForSync = model.SyncEnabledRecommended,
                Group = domain.Domain,
                FieldCount = model.AvailableFields.Count,
                Warnings = model.Warnings,
                AccessError = model.AccessError,
            }))
            .ToList();
    }
}
