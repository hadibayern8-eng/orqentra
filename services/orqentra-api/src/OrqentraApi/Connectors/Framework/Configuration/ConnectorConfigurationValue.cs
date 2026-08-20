namespace OrqentraApi.Connectors.Framework.Configuration;

/// <summary>Which typed slot on <see cref="ConnectorConfigurationValue"/> carries the value.</summary>
public enum ConnectorConfigurationValueKind
{
    String,
    Integer,
    Boolean,
}

/// <summary>
/// One configuration value, in a BOUNDED typed representation.
///
/// WHY NOT object / dynamic / JsonElement
/// The obvious shortcut is <c>Dictionary&lt;string, object&gt;</c>, and it fails in ways that only
/// surface in production: validation has to guess types at runtime, serialization round-trips
/// differently depending on which JSON library saw the value first, equality is reference-based, and
/// every adapter re-implements its own casting. Three explicit kinds cover everything the field-type
/// model can express, make serialization and equality deterministic, and let validation compare a
/// declared type against an actual one instead of probing.
///
/// Three kinds, not six: Uri and Enum are carried as <see cref="String"/>, and Duration as
/// <see cref="Integer"/> seconds. The FIELD TYPE says how a value is validated and presented; the
/// value kind says only how it is stored. Collapsing the two would have meant a new storage slot for
/// every future semantic distinction.
///
/// Deliberately NOT a discriminated union of separate types: C# has no native DU, and hand-rolling
/// one here would add a type hierarchy for three scalars without improving safety over the
/// factory-plus-kind approach, which already makes an invalid combination unconstructable.
/// </summary>
public sealed record ConnectorConfigurationValue
{
    private ConnectorConfigurationValue(
        ConnectorConfigurationValueKind kind, string? s, long? i, bool? b)
    {
        Kind = kind;
        StringValue = s;
        IntegerValue = i;
        BooleanValue = b;
    }

    public ConnectorConfigurationValueKind Kind { get; }

    /// <summary>Set only when <see cref="Kind"/> is String.</summary>
    public string? StringValue { get; }

    /// <summary>Set only when <see cref="Kind"/> is Integer.</summary>
    public long? IntegerValue { get; }

    /// <summary>Set only when <see cref="Kind"/> is Boolean.</summary>
    public bool? BooleanValue { get; }

    public static ConnectorConfigurationValue FromString(string value)
        => new(ConnectorConfigurationValueKind.String,
               value ?? throw new ArgumentNullException(nameof(value)), null, null);

    public static ConnectorConfigurationValue FromInteger(long value)
        => new(ConnectorConfigurationValueKind.Integer, null, value, null);

    public static ConnectorConfigurationValue FromBoolean(bool value)
        => new(ConnectorConfigurationValueKind.Boolean, null, null, value);

    /// <summary>Diagnostic rendering. NEVER call this on a value belonging to a secret field.</summary>
    public override string ToString() => Kind switch
    {
        ConnectorConfigurationValueKind.String => StringValue ?? "",
        ConnectorConfigurationValueKind.Integer => IntegerValue?.ToString() ?? "",
        ConnectorConfigurationValueKind.Boolean => BooleanValue?.ToString() ?? "",
        _ => "",
    };
}

/// <summary>
/// The NON-SECRET configuration values of one connector instance.
///
/// Carries values and nothing else. There is deliberately no OrganizationId, ConnectorId or
/// SourceSystem on this type: those identities are resolved server-side from the route and the
/// validated JWT (exactly as Phase C2 established for execution), and a client-supplied copy could
/// only ever be a second, untrusted opinion about who the request is for.
///
/// Secret values never appear here — they travel separately in
/// <see cref="ConnectorSecretFieldInput"/> and are never returned at all.
/// </summary>
public sealed record ConnectorConfigurationDocument
{
    private ConnectorConfigurationDocument(IReadOnlyDictionary<string, ConnectorConfigurationValue> values)
        => Values = values;

    public IReadOnlyDictionary<string, ConnectorConfigurationValue> Values { get; }

    public static readonly ConnectorConfigurationDocument Empty =
        new(new Dictionary<string, ConnectorConfigurationValue>(StringComparer.Ordinal));

    public bool TryGetValue(string key, out ConnectorConfigurationValue? value)
        => Values.TryGetValue(key, out value);

    /// <summary>
    /// Builds a document. Keys are compared ordinally — the same rule as field keys, so a document
    /// key either matches a declared field exactly or is treated as unknown.
    /// </summary>
    public static ConnectorConfigurationDocument Create(
        IEnumerable<KeyValuePair<string, ConnectorConfigurationValue>> values)
    {
        var map = new Dictionary<string, ConnectorConfigurationValue>(StringComparer.Ordinal);
        foreach (var (key, value) in values ?? [])
        {
            if (string.IsNullOrWhiteSpace(key))
                throw new ConnectorConfigurationValidationException(
                    "A configuration value has an empty key.");
            if (value is null)
                throw new ConnectorConfigurationValidationException(
                    $"Configuration value '{key}' is null. Omit the key instead of sending a null value.");
            if (!map.TryAdd(key, value))
                throw new ConnectorConfigurationValidationException(
                    $"Configuration key '{key}' appears more than once.");
        }
        return new ConnectorConfigurationDocument(map);
    }
}
