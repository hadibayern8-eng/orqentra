using System.Text.Json;

namespace OrqentraApi.Connectors.Framework.Configuration;

/// <summary>
/// The DURABLE representation of a <see cref="ConnectorConfigurationDocument"/>: a flat JSON object
/// mapping declared field keys to JSON scalars.
///
/// WHY A DEDICATED SERIALIZER RATHER THAN JsonSerializer.Serialize(document)
///
/// Reflection-based serialization of the document type would leak the framework's own shape into
/// storage — <c>{"url":{"Kind":"String","StringValue":"…","IntegerValue":null}}</c> — which is
/// unreadable in psql, impossible to query with a jsonb operator, and permanently coupled to C#
/// property names. What is stored here is the CONFIGURATION, not the object that carries it:
///
///     {"api_mode":"auto","database":"main","url":"https://odoo.example.com"}
///
/// The value KIND is recovered on read from the JSON scalar type and re-validated against the
/// adapter definition. Storing a type tag as well would create a second source of truth for
/// something the JSON already says, and the two would eventually disagree.
///
/// WHAT NEVER APPEARS HERE
///
/// No secret value (validator layer 1 rejects a secret arriving through the document, and the
/// secret path has no persistence to PostgreSQL at all); no organization_id, connector_id,
/// source_system or credential_ref (all are columns on the same row, and a second copy could only
/// ever disagree with the authoritative one); no CLR type names and no <c>$type</c>.
///
/// NULL IS NOT A VALUE. An optional field with no value and no default is ABSENT. D1 already
/// enforces this inward — <see cref="ConnectorConfigurationDocument.Create"/> rejects a null with
/// "omit the key instead" — so a stored null would be a state the contracts cannot produce, and
/// reading one back would have to invent a meaning for it.
/// </summary>
public static class ConnectorConfigurationJson
{
    /// <summary>The durable representation of an empty document. Matches the column default.</summary>
    public const string EmptyDocument = "{}";

    /// <summary>
    /// Renders a document as canonical JSON. Keys are ordered ORDINALLY so the same document always
    /// produces the same bytes — which makes digests, diffs and test assertions meaningful.
    /// (PostgreSQL's jsonb normalises key order on storage anyway; determinism here is for
    /// everything that looks at the text before it gets there.)
    /// </summary>
    public static string Serialize(ConnectorConfigurationDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);

        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();

            foreach (var key in document.Values.Keys.OrderBy(k => k, StringComparer.Ordinal))
            {
                var value = document.Values[key];
                switch (value.Kind)
                {
                    case ConnectorConfigurationValueKind.String:
                        // A String-kind value with a null slot is unconstructable through the
                        // factories; treating it as "" here would silently invent a value, so it is
                        // refused instead.
                        writer.WriteString(key, value.StringValue
                            ?? throw new ConnectorConfigurationValidationException(
                                $"Configuration value '{key}' is a string with no value."));
                        break;

                    case ConnectorConfigurationValueKind.Integer:
                        writer.WriteNumber(key, value.IntegerValue
                            ?? throw new ConnectorConfigurationValidationException(
                                $"Configuration value '{key}' is an integer with no value."));
                        break;

                    case ConnectorConfigurationValueKind.Boolean:
                        writer.WriteBoolean(key, value.BooleanValue
                            ?? throw new ConnectorConfigurationValidationException(
                                $"Configuration value '{key}' is a boolean with no value."));
                        break;

                    default:
                        throw new ConnectorConfigurationValidationException(
                            $"Configuration value '{key}' has an unsupported kind.");
                }
            }

            writer.WriteEndObject();
        }

        return System.Text.Encoding.UTF8.GetString(buffer.ToArray());
    }

    /// <summary>
    /// Parses stored JSON back into a document.
    ///
    /// STRICT BY DESIGN. Every rejection below is a shape the serializer cannot produce and the
    /// database CHECK constraints forbid, so encountering one means the row was written by
    /// something other than this code path — which is exactly when quietly coercing it would be
    /// worst. No message contains a value, only a key, so the failure is safe to log.
    /// </summary>
    public static ConnectorConfigurationDocument Deserialize(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return ConnectorConfigurationDocument.Empty;

        JsonDocument parsed;
        try
        {
            parsed = JsonDocument.Parse(json);
        }
        catch (JsonException)
        {
            throw new ConnectorConfigurationValidationException(
                "Stored connector configuration is not valid JSON.");
        }

        using (parsed)
        {
            var root = parsed.RootElement;

            // Mirrors connectors_configuration_is_object. The constraint makes this unreachable for
            // rows written through this application; it is here for the case where it is not.
            if (root.ValueKind != JsonValueKind.Object)
                throw new ConnectorConfigurationValidationException(
                    "Stored connector configuration must be a JSON object, not " +
                    $"{DescribeRoot(root.ValueKind)}.");

            var values = new Dictionary<string, ConnectorConfigurationValue>(StringComparer.Ordinal);

            foreach (var property in root.EnumerateObject())
            {
                var key = property.Name;

                if (string.IsNullOrWhiteSpace(key))
                    throw new ConnectorConfigurationValidationException(
                        "Stored connector configuration contains an empty key.");

                values[key] = property.Value.ValueKind switch
                {
                    JsonValueKind.String =>
                        ConnectorConfigurationValue.FromString(property.Value.GetString()!),

                    JsonValueKind.True  => ConnectorConfigurationValue.FromBoolean(true),
                    JsonValueKind.False => ConnectorConfigurationValue.FromBoolean(false),

                    JsonValueKind.Number => ReadInteger(key, property.Value),

                    // Absent, never null — see the type comment.
                    JsonValueKind.Null => throw new ConnectorConfigurationValidationException(
                        $"Stored configuration key '{key}' is null. Optional values are stored by " +
                        "omitting the key, never as null."),

                    // The bounded value model has three scalar kinds and no container kind. A
                    // nested object or array here means the row did not come from this serializer.
                    JsonValueKind.Object or JsonValueKind.Array =>
                        throw new ConnectorConfigurationValidationException(
                            $"Stored configuration key '{key}' holds a nested " +
                            $"{property.Value.ValueKind.ToString().ToLowerInvariant()}; only " +
                            "string, integer and boolean values are supported."),

                    _ => throw new ConnectorConfigurationValidationException(
                        $"Stored configuration key '{key}' has an unsupported JSON value."),
                };
            }

            return ConnectorConfigurationDocument.Create(values);
        }
    }

    /// <summary>
    /// Integer and Duration both persist as JSON numbers, and both are <c>long</c> in the value
    /// model. A fractional or out-of-range number is REFUSED rather than truncated: silently
    /// turning 30.7 into 30 would change a configured value without telling anyone.
    /// </summary>
    private static ConnectorConfigurationValue ReadInteger(string key, JsonElement element)
    {
        if (!element.TryGetInt64(out var number))
            throw new ConnectorConfigurationValidationException(
                $"Stored configuration key '{key}' holds a number that is not a 64-bit integer. " +
                "Integer and duration values are stored as whole numbers.");

        return ConnectorConfigurationValue.FromInteger(number);
    }

    private static string DescribeRoot(JsonValueKind kind) => kind switch
    {
        JsonValueKind.Array => "an array",
        JsonValueKind.String or JsonValueKind.Number => "a scalar",
        JsonValueKind.True or JsonValueKind.False => "a scalar",
        JsonValueKind.Null => "null",
        _ => "an unsupported JSON value",
    };
}
