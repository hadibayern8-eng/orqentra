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
///   LEGACY COMPATIBILITY    <see cref="TryResolveSoleConnectorIdAsync"/> /
///                           <see cref="RequireSoleConnectorIdAsync"/>, for the existing
///                           /v1/connectors/odoo/* routes that carry no connector id. They resolve
///                           the organization's SOLE Odoo connector and then call a core method
///                           with a concrete id.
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

    /// <summary>
    /// Stores non-secret Odoo config on THIS instance and sets its credential_ref to THIS
    /// instance's canonical Vault path. The API key goes to Vault under that same instance-specific
    /// reference — never to the database.
    ///
    /// Configures an EXISTING connector; it does not create one.
    /// </summary>
    Task<ConnectorRecord> ConfigureAsync(
        string organizationId, Guid connectorId, OdooConfigureRequest req,
        CancellationToken ct = default);

    /// <summary>Validates connectivity for THIS instance using THIS instance's credential.</summary>
    Task<OdooTestResult> TestConnectionAsync(
        string organizationId, Guid connectorId, CancellationToken ct = default);

    /// <summary>
    /// Syncs THIS instance, using its credentials, its sync state and its idempotency scope.
    /// trigger: "manual" (user-initiated) or "scheduled" (background poller).
    /// </summary>
    Task<OdooSyncResult> SyncNowAsync(
        string organizationId, Guid connectorId,
        string trigger = "manual", CancellationToken ct = default);

    /// <summary>
    /// Non-secret config for THIS instance, or null when it has not been configured yet.
    /// api_key is never returned.
    /// </summary>
    Task<OdooConfigResponse?> GetConfigAsync(
        string organizationId, Guid connectorId, CancellationToken ct = default);

    /// <summary>Up to 20 most recent sync runs for THIS instance.</summary>
    Task<IReadOnlyList<OdooSyncRun>> GetSyncHistoryAsync(
        string organizationId, Guid connectorId, CancellationToken ct = default);

    // ── LEGACY COMPATIBILITY — sole-instance resolution, for id-less routes only ───────────────

    /// <summary>
    /// LEGACY ONLY. The organization's sole Odoo connector id, or null when it owns none.
    /// Throws <see cref="AmbiguousConnectorInstanceException"/> when it owns several — an arbitrary
    /// pick is never made.
    ///
    /// For id-less routes whose current behaviour tolerates "no connector" (returning an empty list
    /// or a NOT_CONFIGURED body). The adapter, the scheduler and generic routes must NOT call this.
    /// </summary>
    Task<Guid?> TryResolveSoleConnectorIdAsync(
        string organizationId, CancellationToken ct = default);

    /// <summary>
    /// LEGACY ONLY. As <see cref="TryResolveSoleConnectorIdAsync"/>, but throws
    /// KeyNotFoundException when the organization owns no Odoo connector — for id-less routes whose
    /// current behaviour is 404 in that case.
    /// </summary>
    Task<Guid> RequireSoleConnectorIdAsync(
        string organizationId, CancellationToken ct = default);
}
