using System.Text.Json.Serialization;
using OrqentraApi.Connectors.Framework.Configuration;

namespace OrqentraApi.Connectors.Dto;

/// <summary>
/// One configurable field, as PUBLIC METADATA.
///
/// Everything here describes a connector TYPE: no tenant, no connector instance, no stored value and
/// no credential. <see cref="Default"/> is ALWAYS null for a secret field — enforced twice over,
/// because a definition is refused at construction if a secret declares one, and because this
/// projection hard-nulls it anyway. Two mechanisms for one rule is proportionate when the failure
/// mode is a plaintext credential in metadata that is safe to publish.
/// </summary>
public sealed class ConnectorConfigurationFieldResponse
{
    [JsonPropertyName("key")]
    public string Key { get; init; } = string.Empty;

    [JsonPropertyName("label")]
    public string Label { get; init; } = string.Empty;

    [JsonPropertyName("description")]
    public string? Description { get; init; }

    /// <summary>string | integer | boolean | uri | enum | duration.</summary>
    [JsonPropertyName("type")]
    public string Type { get; init; } = string.Empty;

    [JsonPropertyName("required")]
    public bool Required { get; init; }

    [JsonPropertyName("secret")]
    public bool Secret { get; init; }

    [JsonPropertyName("immutable")]
    public bool Immutable { get; init; }

    /// <summary>Server-owned default, or null. NEVER populated for a secret field.</summary>
    [JsonPropertyName("default")]
    public object? Default { get; init; }

    [JsonPropertyName("constraints")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ConnectorConfigurationConstraintsResponse? Constraints { get; init; }

    /// <summary>Permitted values for an enum field; empty for every other type.</summary>
    [JsonPropertyName("allowed_values")]
    public IReadOnlyList<string> AllowedValues { get; init; } = [];

    [JsonPropertyName("group")]
    public string? Group { get; init; }

    [JsonPropertyName("order")]
    public int Order { get; init; }

    [JsonPropertyName("advanced")]
    public bool Advanced { get; init; }

    public static ConnectorConfigurationFieldResponse From(ConnectorConfigurationField field)
        => new()
        {
            Key = field.Key,
            Label = field.Label,
            Description = field.Description,
            Type = field.Type.ToString().ToLowerInvariant(),
            Required = field.Required,
            Secret = field.Secret,
            Immutable = field.Immutable,
            // A secret default is unconstructable AND unrenderable. See the type comment.
            Default = field.Secret ? null : Scalar(field.Default),
            Constraints = ConnectorConfigurationConstraintsResponse.From(field.Constraints),
            AllowedValues = field.AllowedValues,
            Group = field.Group,
            Order = field.Order,
            Advanced = field.Advanced,
        };

    /// <summary>
    /// Projects the bounded value model onto a JSON scalar. The framework's own shape (Kind /
    /// StringValue / IntegerValue) is deliberately not exposed: what a client needs is the value,
    /// not the object that carries it.
    /// </summary>
    internal static object? Scalar(ConnectorConfigurationValue? value)
        => value?.Kind switch
        {
            ConnectorConfigurationValueKind.String => value.StringValue,
            ConnectorConfigurationValueKind.Integer => value.IntegerValue,
            ConnectorConfigurationValueKind.Boolean => value.BooleanValue,
            _ => null,
        };
}

/// <summary>Bounds a form may enforce client-side and the server never trusts it did.</summary>
public sealed class ConnectorConfigurationConstraintsResponse
{
    [JsonPropertyName("min_length")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? MinLength { get; init; }

    [JsonPropertyName("max_length")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? MaxLength { get; init; }

    [JsonPropertyName("minimum")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public long? Minimum { get; init; }

    [JsonPropertyName("maximum")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public long? Maximum { get; init; }

    [JsonPropertyName("allowed_uri_schemes")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<string>? AllowedUriSchemes { get; init; }

    public static ConnectorConfigurationConstraintsResponse? From(ConnectorConfigurationConstraints? c)
        => c is null
            ? null
            : new ConnectorConfigurationConstraintsResponse
            {
                MinLength = c.MinLength,
                MaxLength = c.MaxLength,
                Minimum = c.Minimum,
                Maximum = c.Maximum,
                AllowedUriSchemes = c.AllowedUriSchemes.Count > 0 ? c.AllowedUriSchemes : null,
            };
}

/// <summary>
/// The configuration CONTRACT for one connector instance.
///
/// Instance-addressed even though the schema is type-level metadata: the caller asked about a
/// connector, and answering with the connector's own id plus its PERSISTED source system is what
/// makes the reply unambiguous for an organization running several instances of the same adapter.
/// </summary>
public sealed class ConnectorConfigurationSchemaResponse
{
    [JsonPropertyName("connector_id")]
    public string ConnectorId { get; init; } = string.Empty;

    [JsonPropertyName("source_system")]
    public string SourceSystem { get; init; } = string.Empty;

    /// <summary>The CURRENT definition version this deployment serves.</summary>
    [JsonPropertyName("schema_version")]
    public int SchemaVersion { get; init; }

    /// <summary>
    /// The version the STORED document conforms to, or null when nothing has been adopted. Exposed
    /// alongside the current one so a client can see an upgrade is pending rather than discovering
    /// it when a write is refused.
    /// </summary>
    [JsonPropertyName("configuration_schema_version")]
    public int? ConfigurationSchemaVersion { get; init; }

    [JsonPropertyName("adoption_state")]
    public string AdoptionState { get; init; } = ConnectorAdoptionState.Unconfigured;

    [JsonPropertyName("fields")]
    public IReadOnlyList<ConnectorConfigurationFieldResponse> Fields { get; init; } = [];

    public static ConnectorConfigurationSchemaResponse From(
        Guid connectorId, ConnectorConfigurationReadResult read)
        => new()
        {
            ConnectorId = connectorId.ToString(),
            SourceSystem = read.SourceSystem,
            SchemaVersion = read.Provider!.Definition.SchemaVersion,
            ConfigurationSchemaVersion = read.Snapshot!.State.SchemaVersion,
            AdoptionState = read.AdoptionState,
            Fields = read.Provider.Definition.Fields
                .Select(ConnectorConfigurationFieldResponse.From)
                .ToList(),
        };
}

/// <summary>
/// What a READ may say about one secret field: that it is configured, and nothing else.
///
/// STRUCTURALLY INCAPABLE OF CARRYING A SECRET — there is no value property here and there must
/// never be one. A reflection guard asserts it stays that way, so adding one is a test failure
/// rather than a quiet regression.
/// </summary>
public sealed class ConnectorSecretStateResponse
{
    [JsonPropertyName("key")]
    public string Key { get; init; } = string.Empty;

    [JsonPropertyName("configured")]
    public bool Configured { get; init; }

    public static ConnectorSecretStateResponse From(ConnectorSecretFieldState state)
        => new() { Key = state.Key, Configured = state.Configured };
}

/// <summary>
/// A connector's DESIRED configuration.
///
/// "Desired" is the operative word and not a hedge. <see cref="ConfigurationVerified"/> is the only
/// signal that this configuration has been proven to work end to end; a write advances the epoch and
/// leaves the verified one alone, so verification goes stale by itself. A caller must never treat
/// stored configuration as known-good merely because it stored successfully.
///
/// WHAT CAN NEVER APPEAR HERE: a secret value, a hash, a length, a prefix, the credential reference,
/// the Vault path, the Vault version, the pending operation id, the mutation baseline, or any other
/// coordination material. Not "is not populated" — there is no property for one to occupy.
/// </summary>
public sealed class ConnectorConfigurationResponse
{
    [JsonPropertyName("connector_id")]
    public string ConnectorId { get; init; } = string.Empty;

    [JsonPropertyName("source_system")]
    public string SourceSystem { get; init; } = string.Empty;

    /// <summary>The CURRENT definition version this deployment serves.</summary>
    [JsonPropertyName("provider_schema_version")]
    public int ProviderSchemaVersion { get; init; }

    /// <summary>The version the stored document conforms to; null when unadopted.</summary>
    [JsonPropertyName("configuration_schema_version")]
    public int? ConfigurationSchemaVersion { get; init; }

    /// <summary>The monotonic configuration EPOCH. Gaps are expected and are not corruption.</summary>
    [JsonPropertyName("configuration_revision")]
    public long ConfigurationRevision { get; init; }

    /// <summary>The exact epoch that last passed verification, or null if none ever did.</summary>
    [JsonPropertyName("verified_configuration_revision")]
    public long? VerifiedConfigurationRevision { get; init; }

    /// <summary>Whether the configuration AS IT STANDS RIGHT NOW has been verified.</summary>
    [JsonPropertyName("configuration_verified")]
    public bool ConfigurationVerified { get; init; }

    /// <summary>
    /// WHO OWNS this connector's configuration:
    /// legacy_managed | legacy_adoption_candidate | generic_initial_unverified |
    /// generic_unverified_update | generic_active | unconfigured.
    ///
    /// <c>recovery_required</c> below OVERLAYS this rather than replacing it — a connector can be
    /// generic_active AND blocked by a pending mutation, and an operator needs to see both.
    /// </summary>
    [JsonPropertyName("adoption_state")]
    public string AdoptionState { get; init; } = ConnectorAdoptionState.Unconfigured;

    /// <summary>True when a pending secret mutation blocks this connector.</summary>
    [JsonPropertyName("recovery_required")]
    public bool RecoveryRequired { get; init; }

    /// <summary>NON-SECRET persisted values only.</summary>
    [JsonPropertyName("values")]
    public IReadOnlyDictionary<string, object?> Values { get; init; } =
        new Dictionary<string, object?>(StringComparer.Ordinal);

    /// <summary>available | not_configured | unavailable | credential_reference_invalid | recovery_required.</summary>
    [JsonPropertyName("secrets_status")]
    public string SecretsStatus { get; init; } = ConnectorSecretsStatus.NotConfigured;

    /// <summary>
    /// Per-declared-secret-field booleans, or NULL when the state could not be determined safely.
    /// Null is meaningful and is never rendered as an empty list: "we do not know" and "there are
    /// none" are different answers and a client acts differently on each.
    /// </summary>
    [JsonPropertyName("secrets")]
    public IReadOnlyList<ConnectorSecretStateResponse>? Secrets { get; init; }

    public static ConnectorConfigurationResponse From(Guid connectorId, ConnectorConfigurationReadResult read)
    {
        var state = read.Snapshot!.State;
        var definition = read.Provider!.Definition;

        // Defensive projection: only keys the provider declares AND does not mark secret are
        // rendered. The validator already refuses a secret arriving through the document, so this
        // filter should never remove anything — which is exactly why it costs nothing to have.
        var values = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var (key, value) in state.Configuration.Values)
        {
            if (definition.FieldsByKey.TryGetValue(key, out var field) && field.Secret) continue;
            values[key] = ConnectorConfigurationFieldResponse.Scalar(value);
        }

        return new ConnectorConfigurationResponse
        {
            ConnectorId = connectorId.ToString(),
            SourceSystem = read.SourceSystem,
            ProviderSchemaVersion = definition.SchemaVersion,
            ConfigurationSchemaVersion = state.SchemaVersion,
            ConfigurationRevision = state.Revision,
            VerifiedConfigurationRevision = state.VerifiedRevision,
            ConfigurationVerified = state.IsCurrentRevisionVerified,
            AdoptionState = read.AdoptionState,
            RecoveryRequired = read.Snapshot.HasPendingSecretMutation,
            Values = values,
            SecretsStatus = read.SecretsStatus,
            Secrets = read.Secrets?.Select(ConnectorSecretStateResponse.From).ToList(),
        };
    }
}

/// <summary>
/// The result of a configuration write — returned on SUCCESS AND ON FAILURE, in the same shape.
///
/// THE TWO HALVES ARE REPORTED SEPARATELY BECAUSE THEY CAN DISAGREE
///
/// A secret-bearing write can fail AFTER PostgreSQL has persisted the new document and advanced the
/// epoch. An HTTP failure therefore does NOT imply "no state changed", and a single boolean would
/// have to lie about one half. <see cref="ConfigurationApplied"/> answers for PostgreSQL;
/// <see cref="SecretApplicationStatus"/> answers for the credential store, and only ever says
/// "applied" when that is known.
///
/// <see cref="SecretApplicationStatus"/> is a STRING FROM A CLOSED SET, never a boolean and never a
/// field whose JSON type varies by outcome — a client parsing this must not have to handle
/// <c>true</c> in one response and <c>"unknown"</c> in another.
///
/// NO ETAG ACCOMPANIES A FAILURE. The new epoch appears HERE, as data, precisely so it cannot be
/// mistaken for a validator: an ETag on a failed response is the strongest possible signal that the
/// request succeeded, and a client caching it would send a matching If-Match and believe it was in
/// sync. Re-read the configuration to obtain an authoritative one.
/// </summary>
public sealed class ConnectorConfigurationWriteResponse
{
    /// <summary>The epoch now stored, where known.</summary>
    [JsonPropertyName("configuration_revision")]
    public long? ConfigurationRevision { get; init; }

    /// <summary>Whether the non-secret document and the epoch were persisted.</summary>
    [JsonPropertyName("configuration_applied")]
    public bool ConfigurationApplied { get; init; }

    /// <summary>not_attempted | not_applied | applied | unknown.</summary>
    [JsonPropertyName("secret_application_status")]
    public string SecretApplicationStatus { get; init; } =
        ConnectorSecretApplicationStatus.NotAttempted;

    /// <summary>True when a pending marker remains and only the recovery surface can settle it.</summary>
    [JsonPropertyName("recovery_required")]
    public bool RecoveryRequired { get; init; }

    public static ConnectorConfigurationWriteResponse From(ConnectorConfigurationWriteResult result)
        => new()
        {
            ConfigurationRevision = result.ConfigurationRevision,
            ConfigurationApplied = result.ConfigurationApplied,
            SecretApplicationStatus = result.SecretApplicationStatus,
            RecoveryRequired = result.RecoveryRequired,
        };
}
