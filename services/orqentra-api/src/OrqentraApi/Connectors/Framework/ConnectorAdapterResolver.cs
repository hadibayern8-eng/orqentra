using OrqentraApi.Connectors.Models;

namespace OrqentraApi.Connectors.Framework;

/// <summary>
/// Selects the adapter that owns a given connector. Deterministic, explicit, and fail-closed.
/// </summary>
public interface IConnectorAdapterResolver
{
    /// <summary>
    /// Returns the adapter for <paramref name="sourceSystem"/>, or throws
    /// <see cref="ConnectorAdapterNotFoundException"/>. Never falls back to a default.
    /// </summary>
    IConnectorAdapter Resolve(string sourceSystem);

    /// <summary>Non-throwing form for callers that legitimately handle "no adapter".</summary>
    bool TryResolve(string sourceSystem, out IConnectorAdapter? adapter);

    /// <summary>
    /// Whether an adapter is registered for this EXACT identity. The query form of the same
    /// authority <see cref="Resolve"/> uses — deliberately not a second catalog abstraction that
    /// could drift from the registry it describes.
    ///
    /// Exists so registration-time validation is a plain question rather than a caught exception:
    /// an unsupported source system is an ordinary invalid input, not an exceptional condition.
    /// </summary>
    bool Supports(string sourceSystem);

    /// <summary>
    /// Every registered identity, ordinal-sorted. For validation error messages and diagnostics.
    /// Returns application capability metadata only — never tenant data.
    /// </summary>
    IReadOnlyCollection<string> RegisteredIdentities { get; }

    /// <summary>Convenience overload resolving from a persisted connector record.</summary>
    IConnectorAdapter ResolveFor(ConnectorRecord connector);

    /// <summary>Descriptors of everything registered, for diagnostics and capability reporting.</summary>
    IReadOnlyCollection<ConnectorAdapterDescriptor> RegisteredAdapters { get; }
}

/// <summary>
/// Registry over the DI-registered <see cref="IConnectorAdapter"/> set.
///
/// SCOPED, NOT SINGLETON — ON PURPOSE. Adapters delegate to scoped services (the Odoo services are
/// scoped because they hold a per-request database connection), so a singleton registry would
/// capture scoped dependencies and leak one request's connection into another's. Scoping the
/// resolver keeps adapter lifetime aligned with what it delegates to.
///
/// NO TENANT DATA IS HELD HERE. The registry maps source system -> adapter and nothing else; the
/// organization always arrives per-call in a <see cref="ConnectorExecutionContext"/>. That is what
/// makes it safe for the registry to be shared across every tenant that hits this process.
///
/// Duplicate identities throw from the constructor, so the failure happens the first time the
/// registry is resolved rather than silently picking whichever adapter DI happened to order first.
/// </summary>
public sealed class ConnectorAdapterResolver : IConnectorAdapterResolver
{
    private readonly Dictionary<string, IConnectorAdapter> _adapters;

    public ConnectorAdapterResolver(IEnumerable<IConnectorAdapter> adapters)
    {
        ArgumentNullException.ThrowIfNull(adapters);

        // Ordinal, case-sensitive: the same comparison the existing Odoo call sites already use
        // against connectors.source_system. See ConnectorAdapterDescriptor for why this is not
        // loosened.
        _adapters = new Dictionary<string, IConnectorAdapter>(StringComparer.Ordinal);

        foreach (var adapter in adapters)
        {
            var descriptor = adapter.Descriptor
                ?? throw new ConnectorAdapterRegistrationException(
                    $"Connector adapter {adapter.GetType().FullName} returned a null Descriptor.");

            if (string.IsNullOrWhiteSpace(descriptor.SourceSystem))
            {
                throw new ConnectorAdapterRegistrationException(
                    $"Connector adapter {adapter.GetType().FullName} declares an empty SourceSystem. " +
                    "Adapter identity must match connectors.source_system exactly.");
            }

            if (_adapters.TryGetValue(descriptor.SourceSystem, out var existing))
            {
                throw new ConnectorAdapterRegistrationException(
                    $"Two connector adapters claim source system '{descriptor.SourceSystem}': " +
                    $"{existing.GetType().FullName} and {adapter.GetType().FullName}. " +
                    "Adapter identity must be unique — dispatch would otherwise depend on DI ordering.");
            }

            _adapters.Add(descriptor.SourceSystem, adapter);
        }
    }

    public IReadOnlyCollection<ConnectorAdapterDescriptor> RegisteredAdapters
        => _adapters.Values.Select(a => a.Descriptor).ToList();

    public IReadOnlyCollection<string> RegisteredIdentities
        => _adapters.Keys.OrderBy(k => k, StringComparer.Ordinal).ToList();

    /// <summary>
    /// Exact ordinal membership test. Performs NO normalization — no trim, no case folding, no
    /// aliasing. "Odoo", "ODOO", "odoo " and " odoo" are all unsupported, and are reported as such
    /// rather than being quietly repaired into "odoo".
    /// </summary>
    public bool Supports(string sourceSystem)
        => !string.IsNullOrEmpty(sourceSystem) && _adapters.ContainsKey(sourceSystem);

    public IConnectorAdapter Resolve(string sourceSystem)
    {
        if (string.IsNullOrWhiteSpace(sourceSystem))
        {
            throw new ConnectorAdapterNotFoundException(sourceSystem ?? "", _adapters.Keys);
        }

        return _adapters.TryGetValue(sourceSystem, out var adapter)
            ? adapter
            : throw new ConnectorAdapterNotFoundException(sourceSystem, _adapters.Keys);
    }

    public bool TryResolve(string sourceSystem, out IConnectorAdapter? adapter)
    {
        if (string.IsNullOrWhiteSpace(sourceSystem))
        {
            adapter = null;
            return false;
        }

        return _adapters.TryGetValue(sourceSystem, out adapter);
    }

    public IConnectorAdapter ResolveFor(ConnectorRecord connector)
    {
        ArgumentNullException.ThrowIfNull(connector);
        return Resolve(connector.SourceSystem);
    }
}
