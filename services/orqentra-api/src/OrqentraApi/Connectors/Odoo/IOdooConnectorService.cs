using OrqentraApi.Connectors.Models;

namespace OrqentraApi.Connectors.Odoo;

/// <summary>
/// Odoo connector execution.
///
/// TWO TIERS, AND THE DISTINCTION IS THE POINT
///
///   INSTANCE-SAFE CORE      every operation takes a REQUIRED <c>Guid connectorId</c>. This is what
///                           the adapter, the scheduler, and any future generic route must use.
///
///   LEGACY COMPATIBILITY    <see cref="RequireSoleConnectorIdAsync"/>, for the four legacy
///                           /v1/connectors/odoo/* execution POSTs that carry no connector id. It
///                           resolves the organization's SOLE Odoo connector; the caller then calls
///                           a core method with that concrete id. The source-wide READS that also
///                           needed it were retired in C+1 and resolve nothing.
///
/// WHY connectorId IS NOT NULLABLE HERE
/// A nullable id would be behaviourally safe today — null resolves the sole instance — but it is a
/// latent footgun. A new execution path that forgot to pass an id would work perfectly in
/// development and in every single-instance tenant, then start operating the wrong connector the
/// day a customer adds a second one. Making the id required moves that failure from "silent, in
/// production, months later" to "compile error, immediately". Legacy callers must therefore say
/// out loud that they are resolving a sole instance; they cannot drift into it by omission.
///
/// Never reintroduce <c>FirstOrDefault(c =&gt; c.SourceSystem == "odoo")</c>. Resolution belongs to
/// <see cref="OdooConnectorInstance"/> and nowhere else.
/// </summary>
public interface IOdooConnectorService
{
    // ── INSTANCE-SAFE CORE — connectorId required ─────────────────────────────────────────────

    /// <summary>
    /// The addressed connector. Throws KeyNotFoundException when it does not exist or belongs to
    /// another organization (indistinguishable by design), and InvalidOperationException when it is
    /// not an Odoo connector.
    /// </summary>
    Task<ConnectorRecord> GetConnectorAsync(
        string organizationId, Guid connectorId, CancellationToken ct = default);

    // ConfigureAsync WAS HERE AND IS RETIRED (D5-B).
    //
    // It was the last unaudited writer of credential material in the system: it wrote
    // ues_mapping["_odoo_config"], reassigned credential_ref bypassing the immutability guard in
    // ConnectorService, and stored an api_key into Vault — with no epoch, no marker, no
    // compare-and-set and no audit record. Configuration now goes through
    // PUT /v1/connectors/{connectorId}/configuration, and the legacy route is a tombstone that
    // writes nothing.
    //
    // It is DELETED rather than left unused so that no future caller can re-wire itself to it.

    /// <summary>Validates connectivity for THIS instance using THIS instance's credential.</summary>
    Task<OdooTestResult> TestConnectionAsync(
        string organizationId, Guid connectorId, CancellationToken ct = default);

    /// <summary>
    /// Runs the external Odoo test against an ALREADY-RESOLVED configuration.
    ///
    /// On the contract rather than the implementation because first activation must prove the
    /// candidate the SAME way ordinary test-connection proves anything else. A forked verification
    /// path is the worst possible place for a divergence, and depending on the concrete service
    /// would also make every test double for this interface unusable from the activation path.
    /// </summary>
    Task<OdooTestResult> RunTestAsync(
        OrqentraApi.Connectors.Models.ConnectorRecord connector, string organizationId,
        OdooExecutionResolution resolution, CancellationToken ct = default);

    /// <summary>
    /// Syncs the instance named on the trusted context, using its credentials, its sync state and its
    /// idempotency scope.
    ///
    /// THE CONTEXT ARRIVES WHOLE. Organization, connector, actor and request provenance all travel on
    /// one trusted value built at the boundary that actually knows them, so no caller reconstructs a
    /// thinner one and none of the attribution is lost between the route and the audit trail.
    ///
    /// THE TRIGGER IS A CLOSED ENUM. It was a <c>string trigger = "manual"</c> default, which meant a
    /// caller could pass any text and sync history could record any value — including a manual run
    /// that claimed to be the scheduler. <see cref="ConnectorSyncTrigger"/> is server-minted at each
    /// entry point and converted to its persisted label at the persistence boundary.
    /// </summary>
    Task<OdooSyncResult> SyncNowAsync(
        OrqentraApi.Connectors.Framework.ConnectorExecutionContext context,
        OrqentraApi.Connectors.Framework.ConnectorSyncRequest request,
        CancellationToken ct = default);

    // GetConfigAsync WAS HERE AND IS RETIRED (D5-B).
    //
    // It read the legacy snapshot directly, so from the adoption candidate onwards it would have
    // returned the FROZEN legacy document while GET /v1/connectors/{id}/configuration returned the
    // authoritative one — two representations of the same thing, disagreeing. That is the second
    // source of truth this phase exists to remove.

    // GetSyncHistoryAsync WAS HERE AND IS RETIRED (C+1).
    //
    // Its only caller was GET /v1/connectors/odoo/sync-history, now a 410 tombstone. History is read
    // through GET /v1/connectors/{connectorId}/sync-history and OdooConnectorHistoryProvider, which
    // pages the history repository directly. Deleted rather than left unused, so nothing can re-wire
    // a sole-instance history read to it.

    // ── LEGACY COMPATIBILITY — sole-instance resolution, for id-less routes only ───────────────

    // TryResolveSoleConnectorIdAsync WAS HERE AND IS RETIRED (C+1). It served the id-less routes
    // that tolerated "no connector" — the connector record, sync-history, discovery and sync-plan
    // reads — and every one of them is now deleted or an inert tombstone. What remains below is the
    // single sanctioned escape hatch the four legacy execution POSTs still need.

    /// <summary>
    /// LEGACY ONLY. The organization's sole Odoo connector id. Throws KeyNotFoundException when it
    /// owns none (→ 404) and <see cref="AmbiguousConnectorInstanceException"/> when it owns several —
    /// an arbitrary pick is never made. The adapter, the scheduler and generic routes must NOT call
    /// this.
    /// </summary>
    Task<Guid> RequireSoleConnectorIdAsync(
        string organizationId, CancellationToken ct = default);
}
