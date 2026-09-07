using OrqentraApi.Connectors.Framework;

namespace OrqentraApi.Connectors.Framework.Reads;

/// <summary>
/// Reads PERSISTED synchronization history for one already-authorized connector instance.
///
/// This is a READ of prior state, not an operation. It is NOT connector execution (that is
/// <see cref="IConnectorAdapter"/>), NOT adapter identity/capability metadata (that is
/// <see cref="ConnectorAdapterDescriptor"/>), NOT connector configuration (that is
/// <see cref="Configuration.IConnectorConfigurationProvider"/>), and it has no scheduler behavior.
///
/// SEPARATE FROM IConnectorAdapter ON PURPOSE, following the same reasoning that already separates
/// configuration from execution: a history read is a different responsibility from "do the
/// operation", and folding it onto IConnectorAdapter would grow that interface toward a god
/// interface and force every adapter — including one with nothing to read — to answer history
/// questions.
///
/// A PROVIDER IS OPTIONAL. An adapter with no history surface simply has none registered, and the
/// ABSENCE of a provider is the authoritative signal — see
/// <see cref="IConnectorHistoryProviderResolver"/>. There is deliberately no
/// <c>ConnectorCapabilities.History</c> flag: a flag would be a second truth source able to
/// contradict the registry, exactly the failure the capability model already avoids elsewhere.
///
/// TENANT SECURITY. <see cref="ConnectorExecutionContext"/> already carries the validated
/// organization and, when supplied, an exact connector id. A caller of this interface MUST supply a
/// context whose <see cref="ConnectorExecutionContext.ConnectorId"/> is populated with the exact,
/// already-authorized instance — the same (connectorId, organization) pair a caller resolved BEFORE
/// reaching this provider. This interface has no way to enforce that at the type level (the context
/// type is shared with execution, where a null ConnectorId legitimately means something else), so it
/// is stated here as a binding precondition: an implementation must never infer an instance from
/// <see cref="SourceSystem"/>, and a caller must never invoke this with a context whose ConnectorId
/// came from anywhere but an already-tenant-scoped connector lookup.
/// </summary>
public interface IConnectorHistoryProvider
{
    /// <summary>
    /// The adapter this reads history for. Must equal <c>connectors.source_system</c> exactly
    /// (ordinal) — the same canonical identity <see cref="IConnectorAdapterResolver"/> and
    /// <see cref="Configuration.IConnectorConfigurationProviderResolver"/> already use, so execution,
    /// configuration and history reads can never disagree about which adapter a connector belongs to.
    /// </summary>
    string SourceSystem { get; }

    /// <summary>
    /// Reads one page of persisted history for the exact connector instance carried on
    /// <paramref name="context"/>. Ordered newest first (<c>started_at DESC</c>, with
    /// <c>sync_run_id</c> as the deterministic tiebreak for equal timestamps). Must scope every read
    /// to <see cref="ConnectorExecutionContext.OrganizationId"/> and
    /// <see cref="ConnectorExecutionContext.ConnectorId"/> together — never a global read filtered
    /// afterward.
    /// </summary>
    Task<ConnectorHistoryPage> GetHistoryAsync(
        ConnectorExecutionContext context, ConnectorHistoryQuery query, CancellationToken ct = default);
}
