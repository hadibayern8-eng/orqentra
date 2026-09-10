namespace OrqentraApi.Connectors.Framework;

/// <summary>
/// The tenant-scoped context every generic connector operation executes under.
///
/// TENANT SECURITY — READ BEFORE CONSTRUCTING ONE
/// <see cref="OrganizationId"/> must originate from an already-trusted source:
///   - an HTTP caller's VALIDATED JWT <c>org</c> claim, via HttpContext.RequireOrganizationId()
///     (see TenantOrganizationResolver), or
///   - a trusted in-process execution context such as the background scheduler, which derives the
///     organization from the connector record it already loaded.
///
/// It must NEVER be bound from a request body, query string, or any connector-supplied payload.
/// That exact capability — a client naming its own organization_id — was removed from this service
/// in IAM Batch C2 and must not re-enter through a generic execution contract. This type carries
/// no [FromBody]/[JsonPropertyName] binding attributes for that reason: it is deliberately awkward
/// to model-bind and is not part of any public request DTO.
///
/// The empty/whitespace guard below is a fail-closed backstop, not the primary control. A missing
/// tenant context must never silently execute against "no organization" and inherit whatever RLS
/// context a pooled connection happened to carry.
/// </summary>
public sealed record ConnectorExecutionContext
{
    private ConnectorExecutionContext(string organizationId)
    {
        OrganizationId = organizationId;
    }

    /// <summary>The owning tenant. Always populated; see the type-level note on where it may come from.</summary>
    public string OrganizationId { get; }

    /// <summary>
    /// The specific connector, when the caller already resolved one. Null means "the adapter
    /// resolves the tenant's connector for this source system itself" — which is how every current
    /// Odoo entry point behaves (each service call takes an organizationId and looks the connector
    /// up internally).
    /// </summary>
    public Guid? ConnectorId { get; init; }

    /// <summary>
    /// Who triggered this, for audit trails on operations that record one (backfill). Null for
    /// unattended/scheduled execution. Never used for authorization — only for attribution.
    /// </summary>
    public string? ActorUserId { get; init; }

    /// <summary>
    /// DESCRIPTIVE request metadata for the audit trail — request id and socket peer address.
    ///
    /// It travels here rather than through a widened adapter contract because this context is
    /// already the ONE value that crosses controller to adapter to orchestrator, and it already
    /// carries <see cref="ActorUserId"/> for exactly the same reason. Adding a parameter to every
    /// generic operation signature to serve one action would make TestConnection the odd operation
    /// out and force every adapter and test double to change.
    ///
    /// DEFAULTS TO <see cref="ConnectorRequestProvenance.System"/>, so a non-HTTP caller records a
    /// truthful absence rather than being obliged to invent one. Populated ONLY at the HTTP
    /// boundary; nothing below a controller may read HttpContext.
    ///
    /// NEVER AN AUTHORIZATION INPUT. See <see cref="ConnectorRequestProvenance"/>.
    /// </summary>
    public ConnectorRequestProvenance Provenance { get; init; } = ConnectorRequestProvenance.System;

    /// <summary>
    /// Builds a context for a tenant. Throws rather than defaulting, so a caller that lost its
    /// organization context fails loudly at the boundary instead of executing unscoped.
    /// </summary>
    public static ConnectorExecutionContext ForOrganization(
        string organizationId,
        Guid? connectorId = null,
        string? actorUserId = null,
        ConnectorRequestProvenance provenance = default)
    {
        if (string.IsNullOrWhiteSpace(organizationId))
        {
            throw new ArgumentException(
                "A connector execution context requires a non-empty organization id. It must come " +
                "from the validated JWT 'org' claim or a trusted internal execution context, never " +
                "from client-supplied input.",
                nameof(organizationId));
        }

        return new ConnectorExecutionContext(organizationId)
        {
            ConnectorId = connectorId,
            ActorUserId = actorUserId,
            Provenance = provenance,
        };
    }
}
