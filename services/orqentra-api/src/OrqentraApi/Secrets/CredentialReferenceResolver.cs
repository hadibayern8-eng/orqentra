using OrqentraApi.Connectors.Models;

namespace OrqentraApi.Secrets;

/// <summary>
/// Resolves a connector's already-established <see cref="CredentialReference"/> from its stored
/// <c>credential_ref</c>, validating it against the org/connector that record belongs to.
///
/// Returns null when the connector has no credential reference yet (<c>credential_ref</c> is
/// empty — the existing "not configured" sentinel, consistent with
/// <c>ConnectorResponse.CredentialsConfigured</c>). Callers must treat a null result the same way
/// they treat "no secret configured" today — they must not call <see cref="ISecretStore"/> at all
/// in that case.
///
/// This resolver is READ-ONLY: it never rewrites <c>credential_ref</c>. Since Phase D it accepts
/// ONLY the canonical reference shape. The legacy Odoo form is no longer tolerated at runtime -
/// it fails closed with a CredentialReferenceException. Converting such a row remains the job of
/// the standalone operator migration tool, not of the running API.
/// </summary>
public static class CredentialReferenceResolver
{
    public static CredentialReference? TryResolve(
        ConnectorRecord connector, IConfiguration configuration, string organizationId)
        => TryResolve(connector.CredentialRef, configuration, organizationId, connector.ConnectorId);

    /// <summary>
    /// Same resolution, for callers holding the stored reference and the connector identity without
    /// a whole <see cref="ConnectorRecord"/> — the recovery lease reads exactly the columns it needs
    /// under its row lock rather than loading the full row.
    ///
    /// The identity arguments are still the AUTHORITATIVE ones from the connector's own row, so a
    /// parsed reference can only ever address that connector's path.
    /// </summary>
    public static CredentialReference? TryResolve(
        string? credentialRef, IConfiguration configuration, string organizationId, Guid connectorId)
    {
        if (string.IsNullOrEmpty(credentialRef))
            return null;

        var environment = VaultEnvironmentSegment.Resolve(configuration);
        var organization = Guid.Parse(organizationId);

        return CredentialReference.Parse(credentialRef, environment, organization, connectorId);
    }
}
