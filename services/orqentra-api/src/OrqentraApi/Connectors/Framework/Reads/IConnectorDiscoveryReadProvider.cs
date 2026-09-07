using OrqentraApi.Connectors.Framework;

namespace OrqentraApi.Connectors.Framework.Reads;

/// <summary>
/// Reads the most recently PERSISTED generic discovery snapshot for one already-authorized
/// connector instance.
///
/// This does NOT run discovery. Live discovery execution stays entirely on
/// <see cref="IConnectorAdapter.DiscoverAsync"/> (reached via <c>POST /v1/connectors/{id}/discovery</c>);
/// this interface only reads whatever that execution already wrote. The two are deliberately
/// separate operations with different side effects, latency and authorization posture.
///
/// SEPARATE FROM IConnectorAdapter for the same reason as <see cref="IConnectorHistoryProvider"/>: a
/// persisted-state read is a different responsibility from "do the operation".
///
/// A PROVIDER IS OPTIONAL — same rule as <see cref="IConnectorHistoryProvider"/>. Absence of a
/// registered provider is the sole support signal; there is no
/// <c>ConnectorCapabilities.DiscoveryRead</c> flag.
///
/// NO GENERIC "DETAIL" PROVIDER EXISTS OR IS APPROVED. Source-specific discovery detail (e.g.
/// Odoo's <c>odoo_version</c>/<c>api_mode</c>/<c>timezone</c>/<c>date_format</c>) is never returned
/// through this interface and never will be through a shared polymorphic abstraction — a future
/// adapter that needs its own detail gets its own strongly typed route under its own namespace,
/// reviewed on its own. See <c>docs/06_CONNECTOR_FRAMEWORK.md</c>'s "Phase C+1" section.
///
/// TENANT SECURITY. Same binding precondition as <see cref="IConnectorHistoryProvider"/>: the
/// caller must supply a <see cref="ConnectorExecutionContext"/> whose
/// <see cref="ConnectorExecutionContext.ConnectorId"/> is the exact, already-authorized instance.
/// An implementation must never infer an instance from <see cref="SourceSystem"/>.
/// </summary>
public interface IConnectorDiscoveryReadProvider
{
    /// <summary>
    /// The adapter this reads discovery snapshots for. Must equal <c>connectors.source_system</c>
    /// exactly (ordinal) — the same canonical identity every other resolver in this framework uses.
    /// </summary>
    string SourceSystem { get; }

    /// <summary>
    /// Reads the latest persisted snapshot for the exact connector instance carried on
    /// <paramref name="context"/>, or <see langword="null"/> when no snapshot has ever been
    /// persisted for it. There is no synthetic "never run" status value — a snapshot object exists
    /// only when one has actually been persisted; absence is represented by returning null, and the
    /// eventual route maps that to 404 <c>NOT_FOUND</c> rather than to a manufactured status.
    /// </summary>
    Task<ConnectorDiscoverySnapshot?> GetLatestSnapshotAsync(
        ConnectorExecutionContext context, CancellationToken ct = default);
}
