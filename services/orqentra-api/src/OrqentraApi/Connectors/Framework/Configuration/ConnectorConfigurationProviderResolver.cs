namespace OrqentraApi.Connectors.Framework.Configuration;

/// <summary>Finds the configuration provider for a source system, or reports that there is none.</summary>
public interface IConnectorConfigurationProviderResolver
{
    /// <summary>
    /// The provider for this EXACT source system, or throws
    /// <see cref="UnsupportedConnectorConfigurationException"/>. Never falls back to another adapter.
    /// </summary>
    IConnectorConfigurationProvider Resolve(string sourceSystem);

    /// <summary>
    /// Non-throwing form. False is a legitimate answer: an adapter may simply have no configurable
    /// fields, which is not an error.
    /// </summary>
    bool TryResolve(string sourceSystem, out IConnectorConfigurationProvider? provider);

    /// <summary>Whether a provider exists for this exact identity.</summary>
    bool Supports(string sourceSystem);

    /// <summary>Registered identities, ordinal-sorted. Application metadata; never tenant data.</summary>
    IReadOnlyCollection<string> RegisteredIdentities { get; }
}

/// <summary>
/// Registry over the DI-registered configuration providers.
///
/// A SEPARATE RESOLVER FROM IConnectorAdapterResolver, DELIBERATELY — but keyed on the SAME
/// canonical identity.
///
/// Two reasons not to hang configuration off the adapter resolver. First, lifetimes differ:
/// adapters are SCOPED because they delegate to per-request services, whereas providers are
/// immutable global metadata and are registered as SINGLETONS; forcing them together would drag one
/// lifetime onto the other. Second, a provider is optional, so the adapter registry would have had
/// to model "registered but has no configuration", which is exactly the nullable-flag ambiguity
/// this framework keeps avoiding.
///
/// What is deliberately NOT duplicated is the IDENTITY RULE. Both resolvers key on
/// <c>source_system</c> matched exactly and ordinally — the Phase B canonical identity — so
/// configuration and execution can never disagree about which adapter a connector belongs to. This
/// is one identity model with two lookups, not two competing registries.
///
/// Duplicate identities throw at construction, so ambiguity fails deterministically rather than
/// resolving to whichever provider DI happened to order first.
/// </summary>
public sealed class ConnectorConfigurationProviderResolver : IConnectorConfigurationProviderResolver
{
    private readonly Dictionary<string, IConnectorConfigurationProvider> _providers;

    public ConnectorConfigurationProviderResolver(IEnumerable<IConnectorConfigurationProvider> providers)
    {
        ArgumentNullException.ThrowIfNull(providers);
        _providers = new Dictionary<string, IConnectorConfigurationProvider>(StringComparer.Ordinal);

        foreach (var provider in providers)
        {
            if (string.IsNullOrWhiteSpace(provider.SourceSystem))
            {
                throw new ConnectorConfigurationDefinitionException(
                    $"Configuration provider {provider.GetType().FullName} declares an empty source " +
                    "system. Identity must match connectors.source_system exactly.");
            }

            // A provider whose declared identity disagrees with its own definition would resolve
            // under one name and describe another.
            if (!string.Equals(provider.SourceSystem, provider.Definition.SourceSystem, StringComparison.Ordinal))
            {
                throw new ConnectorConfigurationDefinitionException(
                    $"Configuration provider {provider.GetType().FullName} declares source system " +
                    $"'{provider.SourceSystem}' but its definition describes " +
                    $"'{provider.Definition.SourceSystem}'.");
            }

            if (_providers.TryGetValue(provider.SourceSystem, out var existing))
            {
                throw new ConnectorConfigurationDefinitionException(
                    $"Two configuration providers claim source system '{provider.SourceSystem}': " +
                    $"{existing.GetType().FullName} and {provider.GetType().FullName}. " +
                    "Identity must be unique — otherwise the schema in force would depend on DI ordering.");
            }

            _providers.Add(provider.SourceSystem, provider);
        }
    }

    public IReadOnlyCollection<string> RegisteredIdentities
        => _providers.Keys.OrderBy(k => k, StringComparer.Ordinal).ToList();

    /// <summary>Exact ordinal membership. No trimming, case folding or aliasing — as in Phase B.</summary>
    public bool Supports(string sourceSystem)
        => !string.IsNullOrEmpty(sourceSystem) && _providers.ContainsKey(sourceSystem);

    public IConnectorConfigurationProvider Resolve(string sourceSystem)
        => TryResolve(sourceSystem, out var provider) && provider is not null
            ? provider
            : throw new UnsupportedConnectorConfigurationException(sourceSystem ?? "", _providers.Keys);

    public bool TryResolve(string sourceSystem, out IConnectorConfigurationProvider? provider)
    {
        if (string.IsNullOrWhiteSpace(sourceSystem))
        {
            provider = null;
            return false;
        }
        return _providers.TryGetValue(sourceSystem, out provider);
    }
}
