using OrqentraApi.Connectors.Framework;

namespace OrqentraApi.Common;

/// <summary>
/// WHERE HttpContext ENDS for connector execution.
///
/// Descriptive audit metadata is turned into a plain value HERE, at the controller boundary, and
/// nothing below a controller sees a request object. There is deliberately no
/// <c>IHttpContextAccessor</c> anywhere in this service.
///
/// ONE DEFINITION, TWO CALLERS. The generic connector-id routes and the legacy Odoo sole-instance
/// routes both originate from real authenticated HTTP requests, so both must describe their request
/// the same way. This lived as a private helper on <c>ConnectorExecutionController</c> while only
/// one route needed it; the moment a second HTTP entry point built an execution context, two copies
/// that merely agreed today became the wrong shape — an audit trail where the same request looks
/// different depending on which route it arrived through is worse than no trail.
///
/// REQUEST ID is the middleware's, which is also what the response envelope and the
/// <c>X-Request-ID</c> response header return — so an audit row correlates with what the client
/// actually saw. <c>HttpContext.TraceIdentifier</c> is deliberately NOT used: it is a different
/// value the caller never receives.
///
/// IP ADDRESS is the immediate socket peer. <c>X-Forwarded-For</c>, <c>Forwarded</c> and
/// <c>X-Real-IP</c> are deliberately NOT read: no trusted ForwardedHeaders configuration exists in
/// this service, so honouring them would let any caller assert its own address into the permanent
/// audit trail. LIMITATION, recorded rather than hidden: behind an unconfigured gateway this records
/// the gateway, not an asserted end client.
///
/// A dual-stack socket reports IPv4 peers as IPv4-mapped IPv6 (<c>::ffff:10.0.0.1</c>); mapping
/// those back keeps one address in one form. Null stays null — <c>audit_log.ip_address</c> is
/// nullable and a sentinel would be unqueryable as an address.
///
/// DESCRIPTIVE ONLY. Neither field may influence authentication, authorization, tenant identity,
/// connector identity, source identity or operational eligibility. That is not a convention here: a
/// structural guard proves neither identifier appears in the eligibility service, the verification
/// candidate, the approved facts, any runtime builder or any connection tester. See
/// <see cref="ConnectorRequestProvenance"/>.
/// </summary>
public static class ConnectorRequestProvenanceExtensions
{
    /// <summary>
    /// The trusted, descriptive provenance of THIS HTTP request.
    ///
    /// For an actual non-HTTP caller — a background service, an internal scheduled execution —
    /// there is no request to describe, and <see cref="ConnectorRequestProvenance.System"/> remains
    /// the truthful value. This method exists so an HTTP request never has to settle for it.
    /// </summary>
    public static ConnectorRequestProvenance GetConnectorRequestProvenance(this HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        var remote = context.Connection.RemoteIpAddress;
        if (remote is not null && remote.IsIPv4MappedToIPv6)
            remote = remote.MapToIPv4();

        return new ConnectorRequestProvenance(
            context.Items[RequestIdMiddlewareKeys.RequestId] as string,
            remote?.ToString());
    }
}
