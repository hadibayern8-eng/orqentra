using OrqentraApi.Connectors.Framework.Execution;
using Keys = OrqentraApi.Connectors.Dynamics365BusinessCentral.BusinessCentralConfigurationProvider.Keys;
using Rules = OrqentraApi.Connectors.Dynamics365BusinessCentral.BusinessCentralConfigurationRules;

namespace OrqentraApi.Connectors.Dynamics365BusinessCentral;

/// <summary>
/// Business Central's runtime-configuration builder.
///
/// PURE PROJECTION, NO ELIGIBILITY. It runs only after the generic eligibility service has enforced
/// the pending-mutation fence, the verification latch, revision equality, schema matching and
/// credential-reference validity — and it holds no repository, no secret store, no HTTP client and
/// no connector id, so it has nothing to bypass any of that WITH. Its only input is
/// <see cref="ApprovedExecutionFacts"/>.
///
/// DEFENCE IN DEPTH, NOT TRUST. The provider validated the document when it was written; this
/// validates it AGAIN, with the same rules, because an approved document is still just stored data.
/// Anything wrong — an identifier that is not canonical, an environment name that could not be a
/// path segment, no stream enabled, a lookback out of range, a value of the wrong kind — is refused
/// with a reason that names the field and never its value.
///
/// NO FALLBACK. Business Central never registered a source-managed configuration fallback, so one
/// arriving here is not interpreted: it is refused outright.
/// </summary>
public sealed class BusinessCentralRuntimeConfigurationBuilder
    : IConnectorRuntimeConfigurationBuilder<BusinessCentralRuntimeConfiguration>
{
    /// <summary>
    /// Exactly <see cref="BusinessCentralSourceIdentity.SourceSystem"/>. The eligibility service
    /// compares it ordinally against the connector's persisted source system and refuses to run a
    /// mismatched builder.
    /// </summary>
    public string SourceSystem => BusinessCentralSourceIdentity.SourceSystem;

    public ConnectorRuntimeConfigurationBuildResult<BusinessCentralRuntimeConfiguration> Build(
        ApprovedExecutionFacts facts)
    {
        ArgumentNullException.ThrowIfNull(facts);

        if (facts.SourceManagedFallback is not null)
            return Failed(
                "Business Central has no source-managed configuration fallback, so one is never interpreted.");

        var document = facts.Configuration;

        if (!TryGuid(Rules.StringOf(document, Keys.EntraTenantId), out var tenantId))
            return Invalid(Keys.EntraTenantId);

        if (!TryGuid(Rules.StringOf(document, Keys.ClientId), out var clientId))
            return Invalid(Keys.ClientId);

        if (!TryGuid(Rules.StringOf(document, Keys.CompanyId), out var companyId))
            return Invalid(Keys.CompanyId);

        var environment = Rules.StringOf(document, Keys.EnvironmentName);
        if (!Rules.IsValidEnvironmentName(environment))
            return Invalid(Keys.EnvironmentName);

        // Stored documents carry their defaults (the validator applies them before persisting), so an
        // ABSENT toggle or lookback is a malformed document, not a request for the default.
        if (Rules.BooleanOf(document, Keys.SyncSalesOrders) is not { } salesOrders)
            return Invalid(Keys.SyncSalesOrders);

        if (Rules.BooleanOf(document, Keys.SyncInventoryLedgerEntries) is not { } ledgerEntries)
            return Invalid(Keys.SyncInventoryLedgerEntries);

        if (!salesOrders && !ledgerEntries)
            return Failed("The stored configuration enables no Business Central sync stream.");

        var lookback = Rules.IntegerOf(document, Keys.InitialLookbackDays);
        if (!Rules.IsValidLookback(lookback))
            return Invalid(Keys.InitialLookbackDays);

        return ConnectorRuntimeConfigurationBuildResult<BusinessCentralRuntimeConfiguration>.Built(
            new BusinessCentralRuntimeConfiguration
            {
                OrganizationId = facts.OrganizationId,
                ConnectorId = facts.ConnectorId,
                EntraTenantId = tenantId,
                ClientId = clientId,
                EnvironmentName = environment!,
                CompanyId = companyId,
                SyncSalesOrders = salesOrders,
                SyncInventoryLedgerEntries = ledgerEntries,
                InitialLookbackDays = (int)lookback!.Value,
                CredentialReference = facts.CredentialReference,
                ConfigurationRevision = facts.ConfigurationRevision,
            });
    }

    /// <summary>Canonical text FIRST, then the parse — Guid.TryParse alone would accept braces and uppercase.</summary>
    private static bool TryGuid(string? raw, out Guid value)
    {
        value = default;
        return Rules.IsCanonicalGuid(raw) && Guid.TryParseExact(raw, "D", out value);
    }

    private static ConnectorRuntimeConfigurationBuildResult<BusinessCentralRuntimeConfiguration> Invalid(string key)
        => Failed($"The stored configuration is missing '{key}' or holds an invalid value for it.");

    private static ConnectorRuntimeConfigurationBuildResult<BusinessCentralRuntimeConfiguration> Failed(string reason)
        => ConnectorRuntimeConfigurationBuildResult<BusinessCentralRuntimeConfiguration>.Failed(reason);
}
