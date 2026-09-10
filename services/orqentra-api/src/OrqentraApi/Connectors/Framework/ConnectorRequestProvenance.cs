namespace OrqentraApi.Connectors.Framework;

/// <summary>
/// DESCRIPTIVE request metadata for the audit trail. Never an authorization input.
///
/// THE DISTINCTION THIS TYPE EXISTS TO PRESERVE. <c>docs/08_SECURITY_RULES.md</c> requires every
/// audit entry to carry an <c>ip_address</c>, and an audited operation therefore needs somewhere to
/// carry one. But an address and a correlation id are REPORTING facts: being wrong in either is a
/// reporting defect, whereas being wrong in a security identity means an attacker chose it. IAM
/// already draws exactly this line — its <c>ipAddress</c> is recorded on sessions and audit rows,
/// while its rate-limit identity comes from a separate socket-only accessor that ignores every
/// forwarded header.
///
/// So both members here are inert by construction: nothing in eligibility, verification, tenant
/// resolution, connector identity or source-system identity reads them, and a structural test
/// asserts that neither name appears in the eligibility service, the verification candidate, any
/// runtime-configuration builder or any connection tester.
///
/// <see cref="RequestId"/> is caller-INFLUENCED on purpose: <c>RequestIdMiddleware</c> honours an
/// inbound <c>X-Request-ID</c> so a client can correlate its own trace, and echoes it on the
/// response. That is safe precisely because it decides nothing.
///
/// <see cref="IpAddress"/> is the immediate socket peer, never a forwarded header. See
/// <see cref="System"/> for what absence means.
/// </summary>
public readonly record struct ConnectorRequestProvenance(string? RequestId, string? IpAddress)
{
    /// <summary>
    /// Provenance for a non-HTTP caller — the background scheduler, an internal job, a test host.
    ///
    /// Both members null is a TRUTHFUL absence, not a placeholder: there is no request id because no
    /// request exists, and no peer address because no socket exists. <c>audit_log.ip_address</c> is
    /// nullable for exactly this case, and a sentinel like "unknown" would be worse than null — it
    /// is unqueryable as an address and indistinguishable from a real value.
    /// </summary>
    public static ConnectorRequestProvenance System => default;
}
