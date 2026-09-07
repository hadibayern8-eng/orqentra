using OrqentraApi.Connectors.Framework;

namespace OrqentraApi.Connectors.Framework.Reads;

/// <summary>Finds the discovery-read provider for a source system, or reports that there is none.</summary>
public interface IConnectorDiscoveryReadProviderResolver
{
    /// <summary>
    /// The provider for this EXACT source system, or throws
    /// <see cref="ConnectorReadProviderNotFoundException"/>. Never falls back to another adapter.
    /// </summary>
    IConnectorDiscoveryReadProvider Resolve(string sourceSystem);

    /// <summary>
    /// Non-throwing form. False is a legitimate answer: an adapter may simply have no discovery-read
    /// surface, which is not an error.
    /// </summary>
    bool TryResolve(string sourceSystem, out IConnectorDiscoveryReadProvider? provider);

    /// <summary>Whether a provider is registered for this exact identity.</summary>
    bool Supports(string sourceSystem);

    /// <summary>Registered identities, ordinal-sorted. Application metadata; never tenant data.</summary>
    IReadOnlyCollection<string> RegisteredIdentities { get; }
}

/// <summary>
/// Registry over the DI-registered <see cref="IConnectorDiscoveryReadProvider"/> set.
///
/// SCOPED, NOT SINGLETON — for exactly the reasons documented on
/// <see cref="ConnectorHistoryProviderResolver"/>: a discovery-read provider performs a
/// per-request, tenant-scoped database read, so both it and this resolver must share
/// <see cref="IConnectorAdapterResolver"/>'s lifetime, never
/// <see cref="Configuration.IConnectorConfigurationProviderResolver"/>'s.
///
/// A SEPARATE RESOLVER FROM <see cref="ConnectorHistoryProviderResolver"/>, deliberately — history
/// and discovery reads are different optional surfaces an adapter may or may not offer
/// independently, keyed on the same canonical <c>source_system</c> identity but tracked as two
/// distinct registrations so one being present never implies the other.
///
/// Works correctly with ZERO registered providers (no concrete provider exists yet at C+1-B).
/// Duplicate identities throw at construction.
/// </summary>
public sealed class ConnectorDiscoveryReadProviderResolver : IConnectorDiscoveryReadProviderResolver
{
    private const string ProviderKind = "discovery-read";

    private readonly Dictionary<string, IConnectorDiscoveryReadProvider> _providers;

    public ConnectorDiscoveryReadProviderResolver(IEnumerable<IConnectorDiscoveryReadProvider> providers)
    {
        ArgumentNullException.ThrowIfNull(providers);
        _providers = new Dictionary<string, IConnectorDiscoveryReadProvider>(StringComparer.Ordinal);

        foreach (var provider in providers)
        {
            if (string.IsNullOrWhiteSpace(provider.SourceSystem))
            {
                throw new ConnectorReadProviderRegistrationException(
                    $"Discovery-read provider {provider.GetType().FullName} declares an empty " +
                    "source system. Identity must match connectors.source_system exactly.");
            }

            if (_providers.TryGetValue(provider.SourceSystem, out var existing))
            {
                throw new ConnectorReadProviderRegistrationException(
                    $"Two discovery-read providers claim source system '{provider.SourceSystem}': " +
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

    public IConnectorDiscoveryReadProvider Resolve(string sourceSystem)
        => TryResolve(sourceSystem, out var provider) && provider is not null
            ? provider
            : throw new ConnectorReadProviderNotFoundException(ProviderKind, sourceSystem ?? "", _providers.Keys);

    public bool TryResolve(string sourceSystem, out IConnectorDiscoveryReadProvider? provider)
    {
        if (string.IsNullOrWhiteSpace(sourceSystem))
        {
            provider = null;
            return false;
        }
        return _providers.TryGetValue(sourceSystem, out provider);
    }
}
