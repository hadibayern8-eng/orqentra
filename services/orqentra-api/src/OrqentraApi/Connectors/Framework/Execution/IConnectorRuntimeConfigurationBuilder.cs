namespace OrqentraApi.Connectors.Framework.Execution;

/// <summary>
/// Turns already-approved facts into ONE source system's typed runtime configuration.
///
/// THIS INTERFACE OWNS NO ELIGIBILITY. It is invoked only after
/// <see cref="IConnectorExecutionEligibilityService{TConfiguration}"/> has satisfied the generic
/// invariant, and it is handed <see cref="ApprovedExecutionFacts"/> rather than a connector id
/// precisely so it cannot re-open that decision. An implementation that wanted to bypass the
/// pending-mutation fence, the verification latch, revision equality or schema matching has nothing
/// to bypass them WITH: no repository, no ownership row, no connector id to look up.
///
/// NOT A CONSUMER-FACING TYPE. A source execution service must inject
/// <c>IConnectorExecutionEligibilityService&lt;TConfiguration&gt;</c> and nothing else on this path.
/// It must NOT inject a builder: holding one is precisely what would let it call <c>Build</c>
/// directly and skip the gate. The eligibility service composes its builder itself, and a permanent
/// structural test asserts no live execution consumer references this interface,
/// <see cref="ApprovedExecutionFacts"/>, or a concrete builder.
///
/// GENERIC IN THE CONFIGURATION TYPE, DELIBERATELY. Each source registers a closed generic pair —
/// this builder and the matching eligibility service — so a consumer receives its exact
/// configuration type back with no marker interface, no registry, no downcast, and no
/// <c>object</c>, <c>dynamic</c>, <c>Dictionary&lt;string, object&gt;</c> or <c>JsonElement</c>
/// anywhere on the path. A second connector registers its own pair and gets the same guarantee.
///
/// NO REGISTRY EXISTS FOR THIS, ON PURPOSE. A by-source-system registry would only be needed by a
/// generic consumer wanting heterogeneous runtime configuration, and there is none: the generic
/// layer never reads runtime configuration, and each source's own service knows its own type.
/// Building that infrastructure before a consumer needs it would be speculation.
///
/// PURE AND IN-MEMORY. Implementations must not touch the database, Vault, or HTTP — asserted
/// structurally, not merely documented.
/// </summary>
public interface IConnectorRuntimeConfigurationBuilder<TConfiguration>
    where TConfiguration : class
{
    /// <summary>
    /// The adapter identity this builder serves. Compared ORDINALLY against the connector's
    /// persisted <c>source_system</c> before the builder is ever invoked, so a builder can never run
    /// against another source's row.
    /// </summary>
    string SourceSystem { get; }

    /// <summary>
    /// Projects approved facts onto this source's runtime configuration.
    ///
    /// Synchronous because it is pure mapping: an async signature would invite an implementation to
    /// await something, and there is nothing here it is allowed to await.
    /// </summary>
    ConnectorRuntimeConfigurationBuildResult<TConfiguration> Build(ApprovedExecutionFacts facts);
}

/// <summary>
/// The outcome of a pure projection: a configuration, or a safe reason it could not be built.
///
/// A failure here is NOT an eligibility decision. It means the approved document did not contain
/// what this source needs — the case the live Odoo resolver already reports as
/// "missing a required connection field", and which maps to the existing
/// <see cref="ConnectorExecutionBlockedReason.CredentialInvalid"/> meaning rather than inventing a
/// new category.
/// </summary>
public sealed record ConnectorRuntimeConfigurationBuildResult<TConfiguration>
    where TConfiguration : class
{
    private ConnectorRuntimeConfigurationBuildResult() { }

    public TConfiguration? Configuration { get; private init; }

    /// <summary>Safe, non-secret diagnostic. Never a configuration value.</summary>
    public string? Reason { get; private init; }

    public bool Succeeded => Configuration is not null;

    public static ConnectorRuntimeConfigurationBuildResult<TConfiguration> Built(TConfiguration configuration)
        => new() { Configuration = configuration };

    public static ConnectorRuntimeConfigurationBuildResult<TConfiguration> Failed(string reason)
        => new() { Reason = reason };
}
