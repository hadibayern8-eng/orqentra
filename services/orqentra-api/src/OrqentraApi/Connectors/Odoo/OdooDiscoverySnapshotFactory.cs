namespace OrqentraApi.Connectors.Odoo;

/// <summary>
/// The ONE way a failed Odoo discovery snapshot is shaped.
///
/// Two callers need it and they sit on opposite sides of the generic admission boundary:
/// <see cref="OdooDiscoveryExecutor"/> for source-execution failures it observes after admission
/// (no API key in the credential store, unreachable dialect, refused authentication), and
/// <see cref="OdooDiscoveryService"/> for a run the generic gate refused before any source code ran.
/// Copying the shape into both would leave two definitions that merely agree today, on the exact
/// response an operator sees when something is wrong — which is the worst place for a silent
/// divergence.
///
/// Pure and static: it reads nothing, persists nothing, and takes only values the caller already
/// holds. Deliberately not widened into a snapshot builder — a successful snapshot is assembled
/// from discovery results the executor alone has, and giving this helper a second responsibility
/// would be the unnecessary abstraction the programme keeps declining.
/// </summary>
internal static class OdooDiscoverySnapshotFactory
{
    /// <summary>
    /// THE STATUS OF AN INCOMPLETE BUT HONEST WALK (Item 11, O2b). Discovery that stopped at its own operation
    /// budget is neither "success" (models were never attempted) nor "failed" (what was read is real and the
    /// sync plan built from it is usable). Sync's fallback treats only "failed" as no snapshot at all, so a
    /// partial snapshot is used for the models it does contain.
    /// </summary>
    public const string PartialStatus = "partial";

    /// <summary>
    /// A failed snapshot carrying a SAFE operator-facing reason. The error text is either the
    /// generic layer's own bounded diagnostic or one of the source's fixed strings — never a
    /// credential, a configuration value, or internal exception text.
    /// </summary>
    public static OdooDiscoverySnapshot Failed(
        string organizationId, Guid connectorId, string error) =>
        new()
        {
            SnapshotId     = Guid.NewGuid(),
            OrganizationId = organizationId,
            ConnectorId    = connectorId.ToString(),
            Status         = "failed",
            Error          = error,
            DiscoveredAt   = DateTimeOffset.UtcNow,
            SyncPlan       = new OdooSyncPlanResponse
            {
                OrganizationId = organizationId,
                ConnectorId    = connectorId.ToString(),
            },
        };
}
