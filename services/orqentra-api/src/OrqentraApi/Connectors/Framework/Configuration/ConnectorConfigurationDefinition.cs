using System.Collections.ObjectModel;

namespace OrqentraApi.Connectors.Framework.Configuration;

/// <summary>
/// What KIND of value a configuration field holds.
///
/// Deliberately small. Each member exists because Odoo needs it today or because a field could not
/// be validated without it — nothing here is speculative. Certificates, file uploads, OAuth grants
/// and nested object trees are NOT represented: pretending a scalar enum covers them would make the
/// model look capable of something it cannot do. See the secure-artifact note in
/// docs/06_CONNECTOR_FRAMEWORK.md.
/// </summary>
public enum ConnectorConfigurationFieldType
{
    /// <summary>Free text. The default when nothing more specific applies.</summary>
    String,

    /// <summary>Whole number.</summary>
    Integer,

    /// <summary>True/false.</summary>
    Boolean,

    /// <summary>An absolute URI. Validated as such, not merely as a string.</summary>
    Uri,

    /// <summary>One of <see cref="ConnectorConfigurationField.AllowedValues"/>.</summary>
    Enum,

    /// <summary>A time span, expressed in whole seconds.</summary>
    Duration,
}

/// <summary>
/// One field an adapter needs configured.
///
/// SECRECY IS A CHARACTERISTIC, NOT A TYPE. <see cref="Secret"/> sits alongside
/// <see cref="ConnectorConfigurationFieldType.String"/> rather than being a separate
/// "Secret" field type. The underlying value of every secret Orqentra handles today is a scalar
/// string; a distinct type would have duplicated every constraint and validation rule for no gain,
/// and would have implied secrets are a different KIND of data rather than ordinary data with
/// different handling rules. Routing, redaction and read-masking key off this flag.
///
/// This describes a connector TYPE. It carries no tenant, connector-instance or credential state —
/// enforced by ConnectorConfigurationContractTests.
/// </summary>
public sealed record ConnectorConfigurationField
{
    /// <summary>
    /// Stable storage/contract identity — NOT a display string. Exact and case-sensitive; see
    /// <see cref="ConnectorConfigurationDefinition"/> for why it is never normalized.
    /// </summary>
    public required string Key { get; init; }

    /// <summary>Human-readable name for a form. Presentation only; never an identity.</summary>
    public required string Label { get; init; }

    /// <summary>Help text explaining the field to an operator. Optional.</summary>
    public string? Description { get; init; }

    public required ConnectorConfigurationFieldType Type { get; init; }

    /// <summary>
    /// Whether a value must be present. Interpreted differently on create versus update for secret
    /// fields — see <see cref="ConnectorConfigurationValidationMode"/>.
    /// </summary>
    public bool Required { get; init; }

    /// <summary>
    /// Whether the value is credential material. A secret field's VALUE never appears in a read
    /// response, a log, an audit payload, or a default. Only its metadata is public.
    /// </summary>
    public bool Secret { get; init; }

    /// <summary>
    /// Whether the value may change after the connector is first configured.
    ///
    /// ENFORCED by <c>ConnectorConfigurationService</c> on every UPDATE-mode write (revision above
    /// 0): a write whose effective value for an immutable, non-secret field differs from the stored
    /// one — including adding or removing it — is refused as a validation failure before any epoch
    /// is spent. The first configuration (CREATE mode) sets it freely. Secret fields are never
    /// compared, because their values are not in the document.
    /// </summary>
    public bool Immutable { get; init; }

    /// <summary>
    /// Value applied when the caller supplies none.
    ///
    /// SERVER-OWNED AND AUTHORITATIVE, not a UI hint: the same default must apply whether a request
    /// arrives from the dashboard, a script, or an internal caller, and a UI-only default would
    /// silently differ between them. A default on a secret field is rejected at construction.
    /// </summary>
    public ConnectorConfigurationValue? Default { get; init; }

    /// <summary>Bounds checked during field validation. Null means unconstrained.</summary>
    public ConnectorConfigurationConstraints? Constraints { get; init; }

    /// <summary>
    /// Permitted values for <see cref="ConnectorConfigurationFieldType.Enum"/>. Required for that
    /// type and rejected for every other, so an enum can never be silently unbounded.
    /// </summary>
    public IReadOnlyList<string> AllowedValues { get; init; } = [];

    // ── presentation metadata (bounded on purpose) ────────────────────────────
    // Enough for a future generic form; NOT a component tree. The backend says what a field MEANS;
    // the frontend decides how a type renders. Adding component names here would put frontend
    // technology choices into a backend contract.

    /// <summary>Section heading a form should group this field under. Null means ungrouped.</summary>
    public string? Group { get; init; }

    /// <summary>Relative display order within its group. Lower sorts first.</summary>
    public int Order { get; init; }

    /// <summary>Hint that a form may collapse this field behind an "advanced" affordance.</summary>
    public bool Advanced { get; init; }
}

/// <summary>
/// The complete configuration contract for one adapter type.
///
/// GLOBAL APPLICATION METADATA. One definition describes every connector instance of its source
/// system: "Odoo Lebanon" and "Odoo UAE" share this object and keep entirely separate values. It
/// therefore holds no organization id, no connector id, no credential reference and no current
/// values — a definition is not a tenant resource, and tests assert it never becomes one.
///
/// FIELD KEYS ARE CONTRACT IDENTITIES. Matching is exact and case-sensitive, consistent with
/// source_system in Phase B: "api_key" and "API_Key" are different keys, and neither is normalized
/// into the other. Silently repairing a malformed key would store a field the caller never sent.
/// </summary>
public sealed record ConnectorConfigurationDefinition
{
    private ConnectorConfigurationDefinition(
        string sourceSystem, int schemaVersion, IReadOnlyList<ConnectorConfigurationField> fields)
    {
        SourceSystem = sourceSystem;
        SchemaVersion = schemaVersion;
        Fields = fields;
        FieldsByKey = new ReadOnlyDictionary<string, ConnectorConfigurationField>(
            fields.ToDictionary(f => f.Key, StringComparer.Ordinal));
    }

    /// <summary>
    /// The adapter this describes. Same canonical identity as <c>connectors.source_system</c> and
    /// <see cref="ConnectorAdapterDescriptor.SourceSystem"/> — exact, ordinal, never normalized.
    /// </summary>
    public string SourceSystem { get; }

    /// <summary>
    /// Version of this DEFINITION FORMAT — i.e. the shape of the fields below.
    ///
    /// It is NOT any of: the source product's version (Odoo 17.0, which is what
    /// <c>connectors.version</c> holds), a connector instance's configuration revision, or the
    /// revision that last passed verification. Those are three further, distinct concepts and none
    /// of them is persisted in D1.
    /// </summary>
    public int SchemaVersion { get; }

    /// <summary>Every field, in declaration order. Immutable.</summary>
    public IReadOnlyList<ConnectorConfigurationField> Fields { get; }

    /// <summary>Ordinal lookup by key. Immutable.</summary>
    public IReadOnlyDictionary<string, ConnectorConfigurationField> FieldsByKey { get; }

    public bool TryGetField(string key, out ConnectorConfigurationField? field)
        => FieldsByKey.TryGetValue(key, out field);

    /// <summary>
    /// Validates the definition itself and returns an immutable instance. An adapter's schema is
    /// checked once, at construction, so a malformed definition fails when the application starts
    /// rather than when a tenant first tries to configure something.
    /// </summary>
    public static ConnectorConfigurationDefinition Create(
        string sourceSystem, int schemaVersion, IEnumerable<ConnectorConfigurationField> fields)
    {
        if (string.IsNullOrWhiteSpace(sourceSystem))
            throw new ConnectorConfigurationDefinitionException(
                "A configuration definition must name the source system it describes.");

        if (schemaVersion < 1)
            throw new ConnectorConfigurationDefinitionException(
                $"Configuration schema version must be 1 or greater (got {schemaVersion}).");

        var list = fields?.ToList()
            ?? throw new ConnectorConfigurationDefinitionException("Fields must not be null.");

        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var field in list)
        {
            if (string.IsNullOrWhiteSpace(field.Key))
                throw new ConnectorConfigurationDefinitionException(
                    $"A configuration field in '{sourceSystem}' has an empty key. Keys are contract " +
                    "identities and must be explicit.");

            if (!seen.Add(field.Key))
                throw new ConnectorConfigurationDefinitionException(
                    $"Duplicate configuration field key '{field.Key}' in '{sourceSystem}'. Keys must " +
                    "be unique within a definition — a duplicate makes storage and validation ambiguous.");

            // The __orqentra_ namespace inside a connector's Vault document holds Orqentra's own
            // secret-mutation coordination state. A provider that could declare a field there could
            // overwrite the token recovery relies on to decide whether a mutation landed, so the
            // namespace is refused at DEFINITION time — the earliest possible point, and one a
            // future adapter author cannot miss.
            if (OrqentraApi.Secrets.ReservedSecretKeys.IsReserved(field.Key))
                throw new ConnectorConfigurationDefinitionException(
                    $"Configuration field key '{field.Key}' in '{sourceSystem}' uses the reserved " +
                    $"'{OrqentraApi.Secrets.ReservedSecretKeys.Prefix}' namespace, which belongs to " +
                    "Orqentra's secret-mutation coordination metadata. Choose another key.");

            // A plaintext credential must never sit in metadata that is safe to publish.
            if (field.Secret && field.Default is not null)
                throw new ConnectorConfigurationDefinitionException(
                    $"Configuration field '{field.Key}' in '{sourceSystem}' is secret and must not " +
                    "declare a default value. Definitions are public metadata; a secret default " +
                    "would be a plaintext credential in it.");

            var isEnum = field.Type == ConnectorConfigurationFieldType.Enum;
            if (isEnum && field.AllowedValues.Count == 0)
                throw new ConnectorConfigurationDefinitionException(
                    $"Enum configuration field '{field.Key}' in '{sourceSystem}' declares no allowed " +
                    "values, so nothing could ever satisfy it.");

            if (!isEnum && field.AllowedValues.Count > 0)
                throw new ConnectorConfigurationDefinitionException(
                    $"Configuration field '{field.Key}' in '{sourceSystem}' declares allowed values " +
                    $"but is typed {field.Type}. Allowed values apply to Enum fields only.");

            if (field.Default is not null && field.Default.Kind != ExpectedKindFor(field.Type))
                throw new ConnectorConfigurationDefinitionException(
                    $"Configuration field '{field.Key}' in '{sourceSystem}' is typed {field.Type} but " +
                    $"its default is a {field.Default.Kind} value.");
        }

        return new ConnectorConfigurationDefinition(sourceSystem, schemaVersion, list.AsReadOnly());
    }

    internal static ConnectorConfigurationValueKind ExpectedKindFor(ConnectorConfigurationFieldType type)
        => type switch
        {
            ConnectorConfigurationFieldType.Integer => ConnectorConfigurationValueKind.Integer,
            ConnectorConfigurationFieldType.Boolean => ConnectorConfigurationValueKind.Boolean,
            ConnectorConfigurationFieldType.Duration => ConnectorConfigurationValueKind.Integer,
            // String, Uri and Enum are all carried as strings; the distinction is in validation.
            _ => ConnectorConfigurationValueKind.String,
        };
}
