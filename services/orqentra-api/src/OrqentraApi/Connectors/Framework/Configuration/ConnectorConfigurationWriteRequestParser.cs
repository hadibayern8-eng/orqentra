using System.Text.Json;

namespace OrqentraApi.Connectors.Framework.Configuration;

/// <summary>A syntactically valid configuration write request, ready for schema validation.</summary>
public sealed record ParsedConfigurationWrite(
    int SchemaVersion,
    ConnectorConfigurationDocument Document,
    IReadOnlyList<ConnectorSecretFieldInput> Secrets);

/// <summary>
/// Parses the configuration PUT body from raw JSON.
///
/// WHY RAW JsonElement AND NOT A BOUND MODEL
///
/// Three of this contract's rules turn on whether a JSON PROPERTY IS PRESENT, which a bound C#
/// model cannot express:
///
///   an OMITTED secret means Retain, and must stay distinguishable from one sent explicitly
///   Retain and Clear must REJECT a "value" property, INCLUDING "value": null
///   an unknown property must be REJECTED, not silently dropped
///
/// Bound to a model, <c>"value": null</c> and no <c>value</c> at all both arrive as a null string —
/// which is exactly the null/empty/missing overloading that
/// <see cref="ConnectorSecretAction"/> was introduced to abolish. Reading the JSON directly is what
/// keeps "the caller sent no credential" and "the caller wants to remove the credential" different
/// requests.
///
/// EVERY REJECTION NAMES A KEY AND NEVER A VALUE, so the error list is safe to return and log even
/// when a secret was in the body.
/// </summary>
public static class ConnectorConfigurationWriteRequestParser
{
    private const string SchemaVersionProperty = "schema_version";
    private const string ValuesProperty = "values";
    private const string SecretsProperty = "secrets";

    private const string ActionSet = "set";
    private const string ActionRetain = "retain";
    private const string ActionClear = "clear";

    public static bool TryParse(
        JsonElement body,
        out ParsedConfigurationWrite? parsed,
        out IReadOnlyList<ConnectorConfigurationError> errors)
    {
        parsed = null;
        var problems = new List<ConnectorConfigurationError>();

        if (body.ValueKind != JsonValueKind.Object)
        {
            errors = [new ConnectorConfigurationError(null, "The request body must be a JSON object.")];
            return false;
        }

        // Unknown TOP-LEVEL properties are rejected for the same reason unknown field keys are: a
        // silently ignored property leaves the caller believing something was applied.
        foreach (var property in body.EnumerateObject())
        {
            if (property.NameEquals(SchemaVersionProperty)
                || property.NameEquals(ValuesProperty)
                || property.NameEquals(SecretsProperty))
                continue;

            problems.Add(new ConnectorConfigurationError(property.Name,
                $"Unknown request property '{property.Name}'."));
        }

        var schemaVersion = ReadSchemaVersion(body, problems);
        var document = ReadValues(body, problems);
        var secrets = ReadSecrets(body, problems);

        if (problems.Count > 0)
        {
            errors = problems;
            return false;
        }

        errors = [];
        parsed = new ParsedConfigurationWrite(schemaVersion!.Value, document!, secrets!);
        return true;
    }

    /// <summary>
    /// MANDATORY. A write with no declared schema version is a write whose author did not say which
    /// contract they were writing against, and accepting one would make the stale-client check —
    /// the entire reason the version exists — unenforceable.
    /// </summary>
    private static int? ReadSchemaVersion(JsonElement body, List<ConnectorConfigurationError> problems)
    {
        if (!body.TryGetProperty(SchemaVersionProperty, out var element))
        {
            problems.Add(new ConnectorConfigurationError(SchemaVersionProperty,
                "schema_version is required. It declares which version of the connector's " +
                "configuration contract this request was written against."));
            return null;
        }

        if (element.ValueKind != JsonValueKind.Number || !element.TryGetInt32(out var version))
        {
            problems.Add(new ConnectorConfigurationError(SchemaVersionProperty,
                "schema_version must be an integer."));
            return null;
        }

        return version;
    }

    /// <summary>
    /// The COMPLETE non-secret document. An omitted key is an instruction to remove that value (or
    /// to fall back to the server-owned default), not an instruction to leave it alone — this is a
    /// replacement, not a patch, and there is no PATCH route precisely so the two can never be
    /// confused.
    /// </summary>
    private static ConnectorConfigurationDocument? ReadValues(
        JsonElement body, List<ConnectorConfigurationError> problems)
    {
        if (!body.TryGetProperty(ValuesProperty, out var element))
        {
            problems.Add(new ConnectorConfigurationError(ValuesProperty,
                "values is required. Send an empty object to store no non-secret values."));
            return null;
        }

        if (element.ValueKind != JsonValueKind.Object)
        {
            problems.Add(new ConnectorConfigurationError(ValuesProperty,
                "values must be a JSON object mapping field keys to scalar values."));
            return null;
        }

        var values = new Dictionary<string, ConnectorConfigurationValue>(StringComparer.Ordinal);

        foreach (var property in element.EnumerateObject())
        {
            var key = property.Name;

            if (string.IsNullOrWhiteSpace(key))
            {
                problems.Add(new ConnectorConfigurationError(null, "A configuration value has an empty key."));
                continue;
            }

            if (values.ContainsKey(key))
            {
                problems.Add(new ConnectorConfigurationError(key,
                    $"Configuration key '{key}' appears more than once."));
                continue;
            }

            switch (property.Value.ValueKind)
            {
                case JsonValueKind.String:
                    values[key] = ConnectorConfigurationValue.FromString(property.Value.GetString()!);
                    break;

                case JsonValueKind.True:
                    values[key] = ConnectorConfigurationValue.FromBoolean(true);
                    break;

                case JsonValueKind.False:
                    values[key] = ConnectorConfigurationValue.FromBoolean(false);
                    break;

                case JsonValueKind.Number:
                    if (property.Value.TryGetInt64(out var number))
                        values[key] = ConnectorConfigurationValue.FromInteger(number);
                    else
                        problems.Add(new ConnectorConfigurationError(key,
                            $"Configuration field '{key}' must be a whole number; fractional and " +
                            "out-of-range values are refused rather than truncated."));
                    break;

                // NULL IS NOT A VALUE. Omitting the key is how a value is left unset; accepting null
                // would create a stored state the contracts cannot produce and the reader cannot
                // interpret.
                case JsonValueKind.Null:
                    problems.Add(new ConnectorConfigurationError(key,
                        $"Configuration field '{key}' is null. Omit the key instead of sending null."));
                    break;

                // The bounded value model has three scalar kinds and no container kind.
                case JsonValueKind.Object:
                case JsonValueKind.Array:
                    problems.Add(new ConnectorConfigurationError(key,
                        $"Configuration field '{key}' holds a nested " +
                        $"{property.Value.ValueKind.ToString().ToLowerInvariant()}; only string, " +
                        "integer and boolean values are supported."));
                    break;

                default:
                    problems.Add(new ConnectorConfigurationError(key,
                        $"Configuration field '{key}' has an unsupported JSON value."));
                    break;
            }
        }

        return ConnectorConfigurationDocument.Create(values);
    }

    private static List<ConnectorSecretFieldInput>? ReadSecrets(
        JsonElement body, List<ConnectorConfigurationError> problems)
    {
        var secrets = new List<ConnectorSecretFieldInput>();

        if (!body.TryGetProperty(SecretsProperty, out var element))
            return secrets;   // absent means every secret is Retained

        if (element.ValueKind != JsonValueKind.Array)
        {
            problems.Add(new ConnectorConfigurationError(SecretsProperty,
                "secrets must be an array of { key, action, value? } objects."));
            return null;
        }

        var index = 0;
        foreach (var entry in element.EnumerateArray())
        {
            var position = $"{SecretsProperty}[{index++}]";

            if (entry.ValueKind != JsonValueKind.Object)
            {
                problems.Add(new ConnectorConfigurationError(position,
                    "Each secrets entry must be an object."));
                continue;
            }

            var parsedEntry = ReadSecretEntry(entry, position, problems);
            if (parsedEntry is not null) secrets.Add(parsedEntry);
        }

        return secrets;
    }

    private static ConnectorSecretFieldInput? ReadSecretEntry(
        JsonElement entry, string position, List<ConnectorConfigurationError> problems)
    {
        string? key = null;
        string? action = null;
        var hasValueProperty = false;
        JsonElement value = default;

        foreach (var property in entry.EnumerateObject())
        {
            switch (property.Name)
            {
                case "key":
                    if (property.Value.ValueKind != JsonValueKind.String)
                        problems.Add(new ConnectorConfigurationError(position, "key must be a string."));
                    else
                        key = property.Value.GetString();
                    break;

                case "action":
                    if (property.Value.ValueKind != JsonValueKind.String)
                        problems.Add(new ConnectorConfigurationError(position, "action must be a string."));
                    else
                        action = property.Value.GetString();
                    break;

                case "value":
                    // PRESENCE is recorded separately from content, because Retain and Clear must
                    // reject the property even when it carries null.
                    hasValueProperty = true;
                    value = property.Value;
                    break;

                default:
                    problems.Add(new ConnectorConfigurationError(position,
                        $"Unknown property '{property.Name}' in a secrets entry."));
                    break;
            }
        }

        if (string.IsNullOrWhiteSpace(key))
        {
            problems.Add(new ConnectorConfigurationError(position, "key is required."));
            return null;
        }

        if (string.IsNullOrWhiteSpace(action))
        {
            problems.Add(new ConnectorConfigurationError(key,
                $"action is required for secret field '{key}'; it must be set, retain or clear."));
            return null;
        }

        switch (action)
        {
            case ActionSet:
                if (!hasValueProperty)
                {
                    problems.Add(new ConnectorConfigurationError(key,
                        $"Secret field '{key}' has action 'set' but no value."));
                    return null;
                }

                if (value.ValueKind != JsonValueKind.String)
                {
                    problems.Add(new ConnectorConfigurationError(key,
                        $"Secret field '{key}' must be set to a string value."));
                    return null;
                }

                var raw = value.GetString();
                if (string.IsNullOrWhiteSpace(raw))
                {
                    // AN EMPTY STRING IS NEVER A CLEAR. A blanked form field must not be able to
                    // delete a working credential; removing one has to be asked for explicitly.
                    problems.Add(new ConnectorConfigurationError(key,
                        $"Secret field '{key}' was given an empty value. To remove a stored secret, " +
                        "request action 'clear'; an empty value is never interpreted as one."));
                    return null;
                }

                return ConnectorSecretFieldInput.Set(key, raw);

            case ActionRetain:
            case ActionClear:
                if (hasValueProperty)
                {
                    // Refused even when null: a request that carries a value alongside "keep what
                    // you have" or "remove what you have" is self-contradictory, and guessing which
                    // half the caller meant is how a credential gets written by accident.
                    problems.Add(new ConnectorConfigurationError(key,
                        $"Secret field '{key}' has action '{action}' and must not carry a value " +
                        "property, not even a null one."));
                    return null;
                }

                return action == ActionRetain
                    ? ConnectorSecretFieldInput.Retain(key)
                    : ConnectorSecretFieldInput.Clear(key);

            default:
                problems.Add(new ConnectorConfigurationError(key,
                    $"Secret field '{key}' has an unknown action. Use set, retain or clear."));
                return null;
        }
    }
}
