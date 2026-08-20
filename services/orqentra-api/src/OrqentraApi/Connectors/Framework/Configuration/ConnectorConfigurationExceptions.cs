namespace OrqentraApi.Connectors.Framework.Configuration;

/// <summary>
/// A configuration DEFINITION is malformed — a duplicate field key, a secret with a default, an
/// enum with no allowed values. This is an application/adapter defect, not tenant input, so it
/// surfaces at construction (effectively at startup) rather than on a tenant's request.
///
/// Kept distinct from <see cref="ConnectorConfigurationValidationException"/> precisely because the
/// two have different audiences: this one is for whoever wrote the adapter, that one is for whoever
/// sent the request.
/// </summary>
public sealed class ConnectorConfigurationDefinitionException : Exception
{
    public ConnectorConfigurationDefinitionException(string message) : base(message) { }
}

/// <summary>
/// A supplied configuration DOCUMENT is invalid — unknown field, wrong type, failed constraint,
/// missing required value. Caller-facing.
///
/// Carries every failure rather than only the first, so a caller fixing a form is not forced
/// through one round trip per mistake. Messages name field KEYS and never values, so a validation
/// error can be logged and returned without becoming a way to echo a credential back.
/// </summary>
public sealed class ConnectorConfigurationValidationException : Exception
{
    public IReadOnlyList<ConnectorConfigurationError> Errors { get; }

    public ConnectorConfigurationValidationException(string message)
        : base(message)
        => Errors = [new ConnectorConfigurationError(null, message)];

    public ConnectorConfigurationValidationException(IReadOnlyList<ConnectorConfigurationError> errors)
        : base(Summarize(errors))
        => Errors = errors;

    private static string Summarize(IReadOnlyList<ConnectorConfigurationError> errors)
        => errors.Count == 1
            ? errors[0].Message
            : $"Configuration is invalid ({errors.Count} problems): " +
              string.Join(" ", errors.Select(e => e.Message));
}

/// <summary>
/// One validation failure. <see cref="FieldKey"/> is null for document-level problems.
/// The message never contains a field VALUE — see the exception note above.
/// </summary>
public sealed record ConnectorConfigurationError(string? FieldKey, string Message);

/// <summary>
/// No configuration provider is registered for a source system — either the adapter genuinely has
/// no configurable fields, or nothing is registered for that identity at all. Never falls back to
/// another adapter's schema.
/// </summary>
public sealed class UnsupportedConnectorConfigurationException : Exception
{
    public string SourceSystem { get; }

    public UnsupportedConnectorConfigurationException(string sourceSystem, IEnumerable<string> known)
        : base($"No connector configuration provider is registered for source system " +
               $"'{sourceSystem}'. Registered: {Describe(known)}. An adapter without a provider " +
               "exposes no standard configurable fields.")
        => SourceSystem = sourceSystem;

    private static string Describe(IEnumerable<string> known)
    {
        var list = known.OrderBy(k => k, StringComparer.Ordinal).ToList();
        return list.Count == 0 ? "(none)" : string.Join(", ", list);
    }
}
