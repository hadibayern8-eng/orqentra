using OrqentraApi.Connectors.Framework.Execution;

namespace OrqentraApi.Connectors.Odoo;

/// <summary>
/// Odoo's typed runtime-configuration builder for the generic execution path.
///
/// PURE PROJECTION, NO ELIGIBILITY. By the time this runs,
/// <see cref="IConnectorExecutionEligibilityService{TConfiguration}"/> has already enforced the
/// pending-mutation fence, the verification latch, revision equality, schema matching and
/// credential-reference validity — and this type holds no repository, no secret store and no
/// connector id, so it has nothing to bypass any of that WITH. It receives
/// <see cref="ApprovedExecutionFacts"/> projected from ONE ownership row and maps them; that is all
/// it can do.
///
/// NOTHING OUTSIDE THE FRAMEWORK RESOLVES THIS TYPE. It is composed into
/// <c>ConnectorExecutionEligibilityService&lt;OdooRuntimeConfiguration&gt;</c> by DI and reached only
/// through that gate. An Odoo execution service must inject the eligibility service, never this
/// builder — a structural test enforces it.
///
/// It deliberately does NOT call <c>IOdooExecutionConfigurationResolver</c>: that resolver performs
/// its own ownership-row read, and routing through it would reintroduce the two-row-version hazard
/// this design exists to eliminate. Shared source semantics come from the pure
/// <see cref="OdooRuntimeConfigurationProjection"/> instead, which the live resolver also uses — so
/// there is one projection, not two that agree today.
///
/// NOT LIVE. Nothing in production resolves this builder yet; the Odoo services still execute
/// through <c>IOdooExecutionConfigurationResolver</c>. It is registered so composition and lifetime
/// are proven, and exercised by equivalence tests.
/// </summary>
public sealed class OdooRuntimeConfigurationBuilder
    : IConnectorRuntimeConfigurationBuilder<OdooRuntimeConfiguration>
{
    /// <summary>
    /// Must stay exactly <see cref="OdooConnectorAdapter.OdooSourceSystem"/> — the same canonical
    /// identity every other Odoo-keyed registry uses. The eligibility service compares it ordinally
    /// against the connector's persisted source system and refuses to run a mismatched builder.
    /// </summary>
    public string SourceSystem => OdooConnectorAdapter.OdooSourceSystem;

    public ConnectorRuntimeConfigurationBuildResult<OdooRuntimeConfiguration> Build(
        ApprovedExecutionFacts facts)
    {
        ArgumentNullException.ThrowIfNull(facts);

        // A source-managed fallback owns execution when one is present and the generic layer
        // determined it is permitted — which for Odoo is the frozen legacy snapshot. Only this
        // builder interprets those contents; the generic layer never reads a key from them, so no
        // future connector inherits Odoo's migration vocabulary.
        if (facts.SourceManagedFallback is { } fallback)
        {
            var legacy = OdooRuntimeConfigurationProjection.FromLegacy(
                fallback.Snapshot, fallback.RuntimeHint, facts.CredentialReference);

            return legacy is null
                ? ConnectorRuntimeConfigurationBuildResult<OdooRuntimeConfiguration>.Failed(
                    "The legacy configuration is missing a required connection field.")
                : ConnectorRuntimeConfigurationBuildResult<OdooRuntimeConfiguration>.Built(legacy);
        }

        var generic = OdooRuntimeConfigurationProjection.FromGeneric(
            facts.Configuration,
            facts.GenericRuntimeHint,
            facts.CredentialReference,
            facts.ConfigurationRevision,
            facts.ConfigurationSchemaVersion);

        return generic is null
            ? ConnectorRuntimeConfigurationBuildResult<OdooRuntimeConfiguration>.Failed(
                "The stored configuration is missing a required connection field.")
            : ConnectorRuntimeConfigurationBuildResult<OdooRuntimeConfiguration>.Built(generic);
    }
}
