using OrqentraApi.Connectors.Framework;

namespace OrqentraApi.Connectors.Framework.Reads;

/// <summary>Finds the history-read provider for a source system, or reports that there is none.</summary>
public interface IConnectorHistoryProviderResolver
{
    /// <summary>
    /// The provider for this EXACT source system, or throws
    /// <see cref="ConnectorReadProviderNotFoundException"/>. Never falls back to another adapter.
    /// </summary>
    IConnectorHistoryProvider Resolve(string sourceSystem);

    /// <summary>
    /// Non-throwing form. False is a legitimate answer: an adapter may simply have no history
    /// surface, which is not an error.
    /// </summary>
    bool TryResolve(string sourceSystem, out IConnectorHistoryProvider? provider);

    /// <summary>Whether a provider is registered for this exact identity.</summary>
    bool Supports(string sourceSystem);

    /// <summary>Registered identities, ordinal-sorted. Application metadata; never tenant data.</summary>
    IReadOnlyCollection<string> RegisteredIdentities { get; }
}

/// <summary>
/// Registry over the DI-registered <see cref="IConnectorHistoryProvider"/> set.
///
/// SCOPED, NOT SINGLETON — like <see cref="IConnectorAdapterResolver"/> and UNLIKE
/// <see cref="Configuration.IConnectorConfigurationProviderResolver"/>. An earlier draft of this
/// design wrongly modeled history/discovery-read provider lifetime on the configuration-provider
/// resolver, which is correctly a singleton because a configuration DEFINITION is immutable global
/// metadata with no per-request state. A history-read provider is the opposite: it performs a
/// per-request, tenant-scoped database read, exactly like an <see cref="IConnectorAdapter"/>. A
/// singleton resolver here would capture a scoped provider's scoped dependencies (a per-request
/// database connection) and leak one request's connection into another's — the exact
/// captive-dependency defect <c>ProductionCompositionTests.EveryRegisteredService_ResolvesFromARequestScope</c>
/// already exists to catch. Only the OPTIONALITY reasoning carries over from the configuration
/// precedent; its lifetime does not.
///
/// Keyed on the SAME canonical identity as <see cref="IConnectorAdapterResolver"/> and
/// <see cref="Configuration.IConnectorConfigurationProviderResolver"/> — <c>source_system</c>,
/// matched exactly and ordinally — so execution, configuration and history reads can never disagree
/// about which adapter a connector belongs to.
///
/// Works correctly with ZERO registered providers: at this phase (C+1-B) no concrete provider
/// exists yet. Every method below degrades safely — <see cref="Resolve"/> throws,
/// <see cref="TryResolve"/>/<see cref="Supports"/> return false, <see cref="RegisteredIdentities"/>
/// is empty.
///
/// Duplicate identities throw at construction, matching <see cref="ConnectorAdapterResolver"/> and
/// <see cref="Configuration.ConnectorConfigurationProviderResolver"/>.
/// </summary>
public sealed class ConnectorHistoryProviderResolver : IConnectorHistoryProviderResolver
{
    private const string ProviderKind = "history";

    private readonly Dictionary<string, IConnectorHistoryProvider> _providers;

    public ConnectorHistoryProviderResolver(IEnumerable<IConnectorHistoryProvider> providers)
    {
        ArgumentNullException.ThrowIfNull(providers);
        _providers = new Dictionary<string, IConnectorHistoryProvider>(StringComparer.Ordinal);

        foreach (var provider in providers)
        {
            if (string.IsNullOrWhiteSpace(provider.SourceSystem))
            {
                throw new ConnectorReadProviderRegistrationException(
                    $"History provider {provider.GetType().FullName} declares an empty source " +
                    "system. Identity must match connectors.source_system exactly.");
            }

            if (_providers.TryGetValue(provider.SourceSystem, out var existing))
            {
                throw new ConnectorReadProviderRegistrationException(
                    $"Two history providers claim source system '{provider.SourceSystem}': " +
                    $"{existing.GetType().FullName} and {provider.GetType().FullName}. " +
                    "Identity must be unique — dispatch must not depend on DI ordering.");
            }

            _providers.Add(provider.SourceSystem, provider);
        }
    }

    public IReadOnlyCollection<string> RegisteredIdentities
        => _providers.Keys.OrderBy(k => k, StringComparer.Ordinal).ToList();

    /// <summary>Exact ordinal membership. No trimming, case folding or aliasing.</summary>
    public bool Supports(string sourceSystem)
        => !string.IsNullOrEmpty(sourceSystem) && _providers.ContainsKey(sourceSystem);

    public IConnectorHistoryProvider Resolve(string sourceSystem)
        => TryResolve(sourceSystem, out var provider) && provider is not null
            ? provider
            : throw new ConnectorReadProviderNotFoundException(ProviderKind, sourceSystem ?? "", _providers.Keys);

    public bool TryResolve(string sourceSystem, out IConnectorHistoryProvider? provider)
    {
        if (string.IsNullOrWhiteSpace(sourceSystem))
        {
            provider = null;
            return false;
        }
        return _providers.TryGetValue(sourceSystem, out provider);
    }
}
