using System.Text.RegularExpressions;

namespace OrqentraApi.Secrets;

/// <summary>
/// Validated reference to a connector's secret location. This is the only way callers may
/// address a secret in <see cref="ISecretStore"/> — no raw organization/connector strings are
/// accepted by the store contract.
///
/// Canonical format:
///   vault:secret/orqentra/{environment}/organizations/{organization_id}/connectors/{connector_id}
///
/// <c>environment</c> is server-side deployment configuration only (never client input) and must
/// be one of <see cref="ValidEnvironments"/>. <c>organization_id</c> and <c>connector_id</c> must
/// come from trusted server values (the authenticated request's organization context and a
/// connector record already loaded for that organization) — never from an arbitrary client-
/// supplied path.
///
/// Two construction paths, intentionally asymmetric:
///   - <see cref="Create"/> mints a brand-new reference from trusted values. Used exactly once,
///     when a connector is configured for the first time and no stored reference exists yet.
///   - <see cref="Parse"/> re-validates a reference already stored on a connector record,
///     asserting it matches the environment/organization/connector that record claims to belong
///     to. This is the only path used afterward — it fails closed if the stored string has been
///     tampered with, copied across environments, or otherwise diverged from the connector it is
///     attached to.
/// </summary>
public sealed class CredentialReference
{
    private const string Scheme = "vault:secret/orqentra";

    public static readonly IReadOnlySet<string> ValidEnvironments =
        new HashSet<string>(StringComparer.Ordinal) { "development", "staging", "production" };

    private static readonly Regex Pattern = new(
        @"^vault:secret/orqentra/(?<env>[a-z]+)/organizations/(?<org>[0-9a-fA-F\-]{36})/connectors/(?<conn>[0-9a-fA-F\-]{36})$",
        RegexOptions.Compiled);

    // Exact legacy Odoo reference shape emitted by earlier builds:
    //   vault:secret/orqentra/{organization_id}/connectors/odoo
    // It has no environment segment and a literal "odoo" instead of a connector UUID. This is
    // Since Phase D this shape is NOT accepted by any runtime path. The parsing helpers below
    // are retained solely for the standalone operator migration tool, which must still recognise
    // and convert such rows when upgrading a pre-Vault deployment.
    private static readonly Regex LegacyOdooPattern = new(
        @"^vault:secret/orqentra/(?<org>[0-9a-fA-F\-]{36})/connectors/odoo$",
        RegexOptions.Compiled);

    public string Environment    { get; }
    public Guid   OrganizationId { get; }
    public Guid   ConnectorId    { get; }

    /// <summary>
    /// True when this reference originated from the legacy Odoo <c>credential_ref</c> shape.
    /// No runtime store accepts it - VaultSecretStore refuses it outright. Only the operator
    /// migration tool constructs legacy-flagged references. Canonical references are always false.
    /// </summary>
    public bool IsLegacy { get; }

    private CredentialReference(string environment, Guid organizationId, Guid connectorId, bool isLegacy = false)
    {
        Environment    = environment;
        OrganizationId = organizationId;
        ConnectorId    = connectorId;
        IsLegacy       = isLegacy;
    }

    public static bool IsValidEnvironment(string? environment) =>
        environment is not null && ValidEnvironments.Contains(environment);

    /// <summary>
    /// Mints a new reference from trusted server-side values. Throws
    /// <see cref="CredentialReferenceException"/> if <paramref name="environment"/> is not one
    /// of <see cref="ValidEnvironments"/>.
    /// </summary>
    public static CredentialReference Create(string environment, Guid organizationId, Guid connectorId)
    {
        if (!IsValidEnvironment(environment))
            throw new CredentialReferenceException(
                $"Cannot create a credential reference: environment '{environment}' is not approved. " +
                $"Allowed values: {string.Join(", ", ValidEnvironments)}.");

        return new CredentialReference(environment, organizationId, connectorId);
    }

    /// <summary>
    /// Parses and validates a reference previously stored on a connector record, asserting it
    /// matches the environment, organization, and connector it is expected to belong to. Throws
    /// <see cref="CredentialReferenceException"/> (never logs or includes the raw value beyond
    /// its already-non-secret structural shape) on any malformed input or mismatch.
    /// </summary>
    public static CredentialReference Parse(
        string raw, string expectedEnvironment, Guid expectedOrganizationId, Guid expectedConnectorId)
    {
        if (string.IsNullOrWhiteSpace(raw))
            throw new CredentialReferenceException(
                "Cannot parse credential reference: value is empty.");

        var match = Pattern.Match(raw);
        if (!match.Success)
            throw new CredentialReferenceException(
                "Cannot parse credential reference: value does not match the canonical " +
                "vault:secret/orqentra/{environment}/organizations/{organization_id}/connectors/{connector_id} format.");

        var parsedEnv = match.Groups["env"].Value;
        if (!Guid.TryParse(match.Groups["org"].Value, out var parsedOrg))
            throw new CredentialReferenceException(
                "Cannot parse credential reference: organization segment is not a valid UUID.");
        if (!Guid.TryParse(match.Groups["conn"].Value, out var parsedConn))
            throw new CredentialReferenceException(
                "Cannot parse credential reference: connector segment is not a valid UUID.");

        if (!IsValidEnvironment(parsedEnv))
            throw new CredentialReferenceException(
                $"Cannot parse credential reference: environment '{parsedEnv}' is not approved.");

        if (!string.Equals(parsedEnv, expectedEnvironment, StringComparison.Ordinal))
            throw new CredentialReferenceException(
                "Credential reference environment does not match the expected deployment environment.");

        if (parsedOrg != expectedOrganizationId)
            throw new CredentialReferenceException(
                "Credential reference organization does not match the expected organization.");

        if (parsedConn != expectedConnectorId)
            throw new CredentialReferenceException(
                "Credential reference connector does not match the expected connector.");

        return new CredentialReference(parsedEnv, parsedOrg, parsedConn);
    }

    // ── Legacy Odoo reference parsing (OPERATOR MIGRATION TOOL ONLY) ────────

    /// <summary>
    /// True only for the exact legacy Odoo shape
    /// <c>vault:secret/orqentra/{organization_id}/connectors/odoo</c>. Any other non-canonical
    /// string is not "legacy" — it is simply invalid and must still be rejected.
    /// </summary>
    public static bool IsLegacyOdooReference(string? raw) =>
        raw is not null && LegacyOdooPattern.IsMatch(raw);

    /// <summary>
    /// Builds a reference from a legacy Odoo <c>credential_ref</c>. The organization encoded in
    /// the legacy string must match <paramref name="expectedOrganizationId"/> (fail-closed on any
    /// tenant mismatch). The resulting reference carries the connector's real id and the
    /// server-side environment and is flagged <see cref="IsLegacy"/>. MIGRATION TOOL ONLY - no
    /// runtime path calls this. Throws <see cref="CredentialReferenceException"/> on a malformed
    /// legacy string, an unapproved environment, or an organization mismatch.
    /// </summary>
    public static CredentialReference FromLegacyOdooReference(
        string raw, string environment, Guid expectedOrganizationId, Guid connectorId)
    {
        var match = LegacyOdooPattern.Match(raw ?? "");
        if (!match.Success)
            throw new CredentialReferenceException(
                "Cannot parse legacy Odoo credential reference: value does not match the " +
                "vault:secret/orqentra/{organization_id}/connectors/odoo format.");

        if (!Guid.TryParse(match.Groups["org"].Value, out var parsedOrg))
            throw new CredentialReferenceException(
                "Cannot parse legacy Odoo credential reference: organization segment is not a valid UUID.");

        if (!IsValidEnvironment(environment))
            throw new CredentialReferenceException(
                $"Cannot resolve legacy Odoo credential reference: environment '{environment}' is not approved.");

        if (parsedOrg != expectedOrganizationId)
            throw new CredentialReferenceException(
                "Legacy Odoo credential reference organization does not match the expected organization.");

        return new CredentialReference(environment, expectedOrganizationId, connectorId, isLegacy: true);
    }

    /// <summary>Vault KV path, without the "vault:secret/" scheme prefix.</summary>
    public string VaultPath => $"orqentra/{Environment}/organizations/{OrganizationId}/connectors/{ConnectorId}";

    public override string ToString() =>
        $"{Scheme}/{Environment}/organizations/{OrganizationId}/connectors/{ConnectorId}";
}
