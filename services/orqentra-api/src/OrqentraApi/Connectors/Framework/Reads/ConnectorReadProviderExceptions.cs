namespace OrqentraApi.Connectors.Framework.Reads;

/// <summary>
/// No read provider (history or discovery) is registered for a source system — either the adapter
/// genuinely offers no generic read surface, or nothing is registered for that identity at all.
/// Never falls back to another adapter's data.
/// </summary>
public sealed class ConnectorReadProviderNotFoundException : Exception
{
    public string SourceSystem { get; }

    public ConnectorReadProviderNotFoundException(
        string providerKind, string sourceSystem, IEnumerable<string> known)
        : base($"No {providerKind} provider is registered for source system '{sourceSystem}'. " +
               $"Registered: {Describe(known)}. Identity is matched exactly (ordinal, case-sensitive) " +
               "against connectors.source_system.")
        => SourceSystem = sourceSystem;

    private static string Describe(IEnumerable<string> known)
    {
        var list = known.OrderBy(k => k, StringComparer.Ordinal).ToList();
        return list.Count == 0 ? "(none)" : string.Join(", ", list);
    }
}

/// <summary>
/// The registered read-provider set is itself invalid — an empty declared identity, or two
/// providers of the same kind claiming one source system. Dispatch would otherwise depend on DI
/// ordering, so this fails deterministically at construction instead.
/// </summary>
public sealed class ConnectorReadProviderRegistrationException : Exception
{
    public ConnectorReadProviderRegistrationException(string message) : base(message) { }
}
