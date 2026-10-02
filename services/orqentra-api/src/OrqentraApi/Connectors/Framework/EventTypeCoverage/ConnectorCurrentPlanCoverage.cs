using OrqentraApi.Connectors.Framework.Configuration;

namespace OrqentraApi.Connectors.Framework.EventTypeCoverage;

/// <summary>
/// The persisted facts a current-plan source may use, all taken from the ONE ownership-row read the declaration
/// replacement makes (<see cref="IConnectorConfigurationRepository.GetOwnershipRowAsync"/>). No credential, no Vault
/// path and no declaration: a plan source decides WHAT the next normal run would execute, never whether it is allowed.
/// </summary>
public sealed record ConnectorCurrentPlanFacts
{
    public required string OrganizationId { get; init; }
    public required Guid ConnectorId { get; init; }

    /// <summary>The persisted source system — the key the resolver selected this source with.</summary>
    public required string SourceSystem { get; init; }

    /// <summary>The connector's stored desired configuration document (empty when never configured).</summary>
    public required ConnectorConfigurationDocument Configuration { get; init; }
}

/// <summary>
/// What a current-plan source observed: the producible set of the connector's CURRENT NORMAL executable plan, plus an
/// INTERNAL observation label (for example which discovery snapshot was read) for logs and tests. The label is never
/// returned to an API caller and never carries a model name, configuration value or credential.
/// </summary>
public sealed record ConnectorCurrentPlanObservation(ProducibleEventTypes Producible, string ObservationBasis);

/// <summary>
/// RUNTIME EVENT-TYPE H1c — the event types a connector's CURRENT NORMAL executable plan can emit, computed by the
/// source that owns the plan, with exactly the semantics its H1b run admission freezes (Odoo: the latest discovery
/// snapshot's recommended ∧ accessible models, else the <c>sale.order</c> fallback; Business Central: the enabled
/// streams of the stored configuration). A declaration replacement must cover this set.
///
/// <para>
/// READ-ONLY AND SOURCE-LOCAL: no Vault, no vendor call, no discovery, no run row, no health write. A read failure
/// THROWS — an infrastructure fault is never a coverage answer. Explicit future backfill entities are NOT part of the
/// current plan (D-H1-4): they are coverage-checked when that backfill is admitted.
/// </para>
///
/// <para>
/// The generic control plane never names a source system: it resolves the source by the persisted identity through
/// <see cref="IConnectorCurrentPlanCoverageSourceResolver"/>.
/// </para>
/// </summary>
public interface IConnectorCurrentPlanCoverageSource
{
    /// <summary>The exact registered adapter identity this source computes plans for.</summary>
    string SourceSystem { get; }

    Task<ConnectorCurrentPlanObservation> ObserveCurrentNormalPlanAsync(
        ConnectorCurrentPlanFacts facts, CancellationToken ct = default);
}

/// <summary>Selects the current-plan source for a persisted source system — exact, ordinal, never aliased.</summary>
public interface IConnectorCurrentPlanCoverageSourceResolver
{
    bool TryResolve(string sourceSystem, out IConnectorCurrentPlanCoverageSource? source);
}

/// <summary>The production resolver: every registered <see cref="IConnectorCurrentPlanCoverageSource"/>, keyed ordinally.</summary>
public sealed class ConnectorCurrentPlanCoverageSourceResolver : IConnectorCurrentPlanCoverageSourceResolver
{
    private readonly Dictionary<string, IConnectorCurrentPlanCoverageSource> _sources;

    public ConnectorCurrentPlanCoverageSourceResolver(IEnumerable<IConnectorCurrentPlanCoverageSource> sources)
    {
        _sources = new Dictionary<string, IConnectorCurrentPlanCoverageSource>(StringComparer.Ordinal);
        foreach (var source in sources)
        {
            if (!_sources.TryAdd(source.SourceSystem, source))
                throw new InvalidOperationException(
                    $"Two current-plan coverage sources are registered for source system '{source.SourceSystem}'.");
        }
    }

    public IReadOnlyCollection<string> RegisteredIdentities => _sources.Keys;

    public bool TryResolve(string sourceSystem, out IConnectorCurrentPlanCoverageSource? source)
        => _sources.TryGetValue(sourceSystem, out source);
}
