namespace OrqentraApi.Connectors.Framework;

/// <summary>
/// Thrown when an operation is invoked on an adapter that does not support it.
///
/// This is deliberately an exception rather than a "NotSupported" success status. A status value
/// would have to be checked by every caller, and the one that forgets silently treats "this
/// connector cannot do that" as "that completed with zero records" — the precise confusion the
/// capability model exists to prevent.
/// </summary>
public sealed class ConnectorOperationNotSupportedException : Exception
{
    public string SourceSystem { get; }
    public ConnectorOperation Operation { get; }

    public ConnectorOperationNotSupportedException(
        string sourceSystem, ConnectorOperation operation, string? detail = null)
        : base(detail
            ?? $"Connector adapter '{sourceSystem}' does not support the {operation} operation.")
    {
        SourceSystem = sourceSystem;
        Operation = operation;
    }
}

/// <summary>
/// Thrown when no adapter is registered for a connector's source system.
///
/// Never falls back to a default adapter. Executing one source system's logic against another's
/// connector record would use the wrong credentials, the wrong API shape, and the wrong persistence.
/// </summary>
public sealed class ConnectorAdapterNotFoundException : Exception
{
    public string SourceSystem { get; }

    public ConnectorAdapterNotFoundException(string sourceSystem, IEnumerable<string> known)
        : base($"No connector adapter is registered for source system '{sourceSystem}'. " +
               $"Registered adapters: {FormatKnown(known)}. Adapter identity is matched exactly " +
               "(ordinal, case-sensitive) against connectors.source_system.")
    {
        SourceSystem = sourceSystem;
    }

    private static string FormatKnown(IEnumerable<string> known)
    {
        var list = known.OrderBy(k => k, StringComparer.Ordinal).ToList();
        return list.Count == 0 ? "(none)" : string.Join(", ", list);
    }
}

/// <summary>
/// Thrown when the registered adapter set is itself invalid — currently, two adapters claiming the
/// same source system. Dispatch would be ambiguous and whichever won would depend on DI ordering,
/// so this fails deterministically instead.
/// </summary>
public sealed class ConnectorAdapterRegistrationException : Exception
{
    public ConnectorAdapterRegistrationException(string message) : base(message) { }
}
