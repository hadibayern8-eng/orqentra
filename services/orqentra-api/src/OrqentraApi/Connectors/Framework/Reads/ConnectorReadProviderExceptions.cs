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

/// <summary>
/// A persisted row a read provider is translating violates an invariant that provider relies on —
/// for example a stored status outside the vocabulary the writing service can actually produce.
/// Phase C+1-C2.
///
/// This is a SERVER-SIDE DATA-INTEGRITY FAULT, deliberately distinct from every client-facing
/// condition the connector framework already models: the caller is correctly authenticated,
/// correctly scoped, asking for a connector it owns, and can do nothing to correct the row. It is
/// therefore neither a 404 (the data exists), nor a 409 CONFLICT (nothing about the request
/// conflicts with anything), nor a 422 unsupported operation (the operation IS supported).
///
/// DERIVES DIRECTLY FROM <see cref="Exception"/> AND IS INTENTIONALLY LEFT UNMAPPED by
/// <c>GlobalExceptionFilter</c>, so it reaches that filter's default arm: HTTP 500 with the existing
/// <c>INTERNAL_ERROR</c> code and its FIXED generic message. That is the whole point — the message
/// constructed here names the offending persisted value and row id for the server-side log, and must
/// never be echoed to the caller. Do not add a filter arm for it, and do not derive it from
/// <see cref="InvalidOperationException"/>: either change would turn a silent, correct 500 into a
/// mis-stated status that also leaks persisted data.
/// </summary>
public sealed class ConnectorPersistedReadInvariantException : Exception
{
    public ConnectorPersistedReadInvariantException(string message) : base(message) { }
}
