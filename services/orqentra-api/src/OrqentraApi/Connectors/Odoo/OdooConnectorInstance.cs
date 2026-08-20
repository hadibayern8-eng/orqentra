using OrqentraApi.Connectors.Models;

namespace OrqentraApi.Connectors.Odoo;

/// <summary>
/// Thrown when a legacy Odoo route that carries no connector id is used by an organization that
/// owns more than one Odoo connector instance.
///
/// Selecting one arbitrarily is the defect this whole phase exists to remove: with "Odoo Lebanon"
/// and "Odoo UAE" registered, an arbitrary pick means an operation intended for one silently
/// executes against the other — wrong credentials, wrong sync state, wrong audit identity. Failing
/// is the only honest outcome, and the caller resolves it by addressing a specific connector.
/// </summary>
public sealed class AmbiguousConnectorInstanceException : Exception
{
    public string OrganizationId { get; }
    public IReadOnlyList<Guid> CandidateConnectorIds { get; }

    public AmbiguousConnectorInstanceException(string organizationId, IReadOnlyList<Guid> candidates)
        : base($"This organization owns {candidates.Count} Odoo connector instances, so a request " +
               "that does not name one cannot be resolved. Address a specific connector instead of " +
               "relying on there being only one.")
    {
        OrganizationId = organizationId;
        CandidateConnectorIds = candidates;
    }
}

/// <summary>
/// The single place Odoo execution decides WHICH connector instance it is operating on.
///
/// THE RULE: source_system selects CODE, connector_id selects DATA.
///
/// Before this existed, three call sites independently did
/// <c>ListByOrgAsync(org).FirstOrDefault(c => c.SourceSystem == "odoo")</c> — resolving a tenant's
/// connector by adapter TYPE and arbitrarily taking the first row. For an organization owning two
/// Odoo instances that silently operates the wrong one. Centralising resolution here means the
/// arbitrary-pick shape exists nowhere, so it cannot be reintroduced by copying a neighbouring
/// method.
///
/// Two entry points, and only two:
///   <see cref="RequireAsync"/>      — a connector id IS known. Authoritative. Always preferred.
///   <see cref="ResolveSoleAsync"/>  — a legacy route with no connector id. Tolerated, never
///                                     arbitrary: exactly one match is used, more than one fails.
/// </summary>
public static class OdooConnectorInstance
{
    /// <summary>The canonical adapter identity. Ordinal, case-sensitive — see Phase B.</summary>
    public const string SourceSystem = "odoo";

    /// <summary>
    /// Loads one explicitly identified connector instance, tenant-safely.
    ///
    /// Lookup is by (connectorId, organizationId) TOGETHER — never a global lookup followed by an
    /// ownership check, which would leak another tenant's connector existence through timing or
    /// error shape. A connector owned by another organization is indistinguishable from one that
    /// does not exist: both are KeyNotFoundException → 404, matching the established convention.
    ///
    /// Then asserts the instance really is an Odoo connector. Without this, passing a Slack or
    /// WinCC connector id to an Odoo route would run Odoo logic against another adapter's
    /// instance — reading its config, resolving its credential_ref, and writing Odoo state keyed
    /// to it.
    /// </summary>
    public static async Task<ConnectorRecord> RequireAsync(
        IConnectorRepository repository,
        string organizationId,
        Guid connectorId,
        CancellationToken ct = default)
    {
        var connector = await repository.FindAsync(connectorId, organizationId, ct);
        if (connector is null)
        {
            throw new KeyNotFoundException($"Connector {connectorId} not found");
        }

        AssertIsOdoo(connector);
        return connector;
    }

    /// <summary>
    /// Resolves the organization's ONLY Odoo connector, for legacy routes that carry no connector
    /// id.
    ///
    ///   0 matches  → KeyNotFoundException  (unchanged not-found behaviour)
    ///   1 match    → that instance          (today's single-instance tenants keep working)
    ///   2+ matches → AmbiguousConnectorInstanceException — NEVER an arbitrary pick
    ///
    /// This is a compatibility shim, not a resolution strategy. Any caller that can supply a
    /// connector id must use <see cref="RequireAsync"/> instead.
    /// </summary>
    public static async Task<ConnectorRecord> ResolveSoleAsync(
        IConnectorRepository repository,
        string organizationId,
        CancellationToken ct = default)
    {
        var candidates = await FindAllAsync(repository, organizationId, ct);

        return candidates.Count switch
        {
            0 => throw new KeyNotFoundException(
                $"No Odoo connector registered for organization {organizationId}"),
            1 => candidates[0],
            _ => throw new AmbiguousConnectorInstanceException(
                organizationId, candidates.Select(c => c.ConnectorId).ToList()),
        };
    }

    /// <summary>
    /// Every Odoo connector instance the organization owns. Used by callers that legitimately deal
    /// in "all of them" (presence checks), never to then pick one.
    /// </summary>
    public static async Task<IReadOnlyList<ConnectorRecord>> FindAllAsync(
        IConnectorRepository repository,
        string organizationId,
        CancellationToken ct = default)
    {
        var all = await repository.ListByOrgAsync(organizationId, ct);
        return all
            .Where(c => string.Equals(c.SourceSystem, SourceSystem, StringComparison.Ordinal))
            .ToList();
    }

    /// <summary>
    /// Ordinal, case-sensitive — the Phase B canonical identity rule. No trimming, no case folding,
    /// no aliasing.
    /// </summary>
    public static void AssertIsOdoo(ConnectorRecord connector)
    {
        if (!string.Equals(connector.SourceSystem, SourceSystem, StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                $"Connector {connector.ConnectorId} has source_system '{connector.SourceSystem}' " +
                "and cannot be operated by the Odoo connector. Each adapter operates only its own " +
                "connector instances.");
        }
    }
}
