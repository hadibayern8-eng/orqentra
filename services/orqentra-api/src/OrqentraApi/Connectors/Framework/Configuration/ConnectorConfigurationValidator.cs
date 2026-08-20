namespace OrqentraApi.Connectors.Framework.Configuration;

/// <summary>The validated result: the document with server-owned defaults applied.</summary>
public sealed record ConnectorConfigurationValidationResult(ConnectorConfigurationDocument Document);

/// <summary>
/// Runs the configuration validation layers in order and collects every failure.
///
/// THE LAYERS, AND WHY THEY STAY SEPARATE
///   1 document structure — keys are known, no duplicates, no nulls
///   2 field definition   — declared type matches, constraints hold, required values present
///   3 adapter semantics  — cross-field rules only the adapter knows (delegated to the provider)
///   4 test-connection    — NOT HERE. Proving credentials authenticate is a separate operation.
///
/// Collapsing these is the tempting shortcut and the wrong one: if the only validation is "try it
/// against the live system", then a typo in a URL is indistinguishable from a server outage, every
/// validation costs a network round trip, and nothing can be checked before a connector has
/// credentials at all.
///
/// Errors are ACCUMULATED rather than thrown on the first problem, so a caller fixing a form sees
/// everything at once. No message ever contains a field value — only keys — so validation output is
/// safe to log and return even when a secret was involved.
/// </summary>
public static class ConnectorConfigurationValidator
{
    public static ConnectorConfigurationValidationResult Validate(
        IConnectorConfigurationProvider provider,
        ConnectorConfigurationDocument document,
        IReadOnlyList<ConnectorSecretFieldInput> secrets,
        ConnectorConfigurationValidationMode mode)
    {
        ArgumentNullException.ThrowIfNull(provider);
        ArgumentNullException.ThrowIfNull(document);
        secrets ??= [];

        var definition = provider.Definition;
        var errors = new List<ConnectorConfigurationError>();

        // ── Layer 1: document structure ───────────────────────────────────────
        // Unknown keys are REJECTED, never ignored. Silently dropping "databse" would leave the
        // caller believing a value was stored, and would let a renamed field vanish without notice
        // at the exact moment schema versioning most needs to be visible.
        foreach (var key in document.Values.Keys)
        {
            if (!definition.FieldsByKey.TryGetValue(key, out var field))
            {
                errors.Add(new ConnectorConfigurationError(key,
                    $"Unknown configuration field '{key}' for source system " +
                    $"'{definition.SourceSystem}'."));
                continue;
            }

            // A secret must never arrive through the non-secret document — that is the path whose
            // values get persisted to PostgreSQL and returned on read.
            if (field.Secret)
            {
                errors.Add(new ConnectorConfigurationError(key,
                    $"Configuration field '{key}' is a secret and must be supplied as secret input, " +
                    "not as a configuration value."));
            }
        }

        foreach (var secret in secrets)
        {
            if (!definition.FieldsByKey.TryGetValue(secret.Key, out var field))
            {
                errors.Add(new ConnectorConfigurationError(secret.Key,
                    $"Unknown secret field '{secret.Key}' for source system " +
                    $"'{definition.SourceSystem}'."));
                continue;
            }

            if (!field.Secret)
            {
                errors.Add(new ConnectorConfigurationError(secret.Key,
                    $"Configuration field '{secret.Key}' is not a secret and must be supplied as a " +
                    "configuration value."));
            }
        }

        // Indexed by key rather than searched per field. Ordinal, and first-wins on a duplicate —
        // which is reported as an error immediately below, so a duplicate never silently decides
        // which input applies. (Deliberately not a positional scan: connector-framework code avoids
        // "take whichever came first" selection entirely, and a key lookup states the intent.)
        var secretsByKey = new Dictionary<string, ConnectorSecretFieldInput>(StringComparer.Ordinal);
        foreach (var secret in secrets)
        {
            if (!secretsByKey.TryAdd(secret.Key, secret))
            {
                errors.Add(new ConnectorConfigurationError(secret.Key,
                    $"Secret field '{secret.Key}' was supplied more than once."));
            }
        }

        // ── Layer 2: field definitions ────────────────────────────────────────
        var effective = new Dictionary<string, ConnectorConfigurationValue>(StringComparer.Ordinal);

        foreach (var field in definition.Fields)
        {
            if (field.Secret)
            {
                ValidateSecretField(field, secretsByKey, mode, errors);
                continue;
            }

            if (document.TryGetValue(field.Key, out var supplied) && supplied is not null)
            {
                ValidateValue(field, supplied, errors);
                effective[field.Key] = supplied;
                continue;
            }

            // Defaults are SERVER-OWNED and authoritative: applied here so every caller — dashboard,
            // script, internal — gets identical behaviour, rather than only callers that happen to
            // render a form.
            if (field.Default is not null)
            {
                effective[field.Key] = field.Default;
                continue;
            }

            if (field.Required)
            {
                errors.Add(new ConnectorConfigurationError(field.Key,
                    $"Configuration field '{field.Key}' is required."));
            }
        }

        // ── Layer 3: adapter semantics ────────────────────────────────────────
        // Only when the shape is already sound; a provider should never have to defend against
        // malformed input the framework was supposed to reject.
        if (errors.Count == 0)
        {
            errors.AddRange(provider.ValidateSemantics(document, secrets, mode) ?? []);
        }

        if (errors.Count > 0) throw new ConnectorConfigurationValidationException(errors);

        return new ConnectorConfigurationValidationResult(
            ConnectorConfigurationDocument.Create(effective));
    }

    /// <summary>
    /// Required-secret handling, which differs by mode. On CREATE a required secret must be set —
    /// nothing is stored to fall back on. On UPDATE, omission means "retain", so a caller changing
    /// an unrelated field is not forced to re-send a credential.
    /// </summary>
    private static void ValidateSecretField(
        ConnectorConfigurationField field,
        IReadOnlyDictionary<string, ConnectorSecretFieldInput> secretsByKey,
        ConnectorConfigurationValidationMode mode,
        List<ConnectorConfigurationError> errors)
    {
        // Absent means Retain: on update, omitting a secret keeps the stored one.
        var action = secretsByKey.TryGetValue(field.Key, out var input)
            ? input.Action
            : ConnectorSecretAction.Retain;

        if (action == ConnectorSecretAction.Clear && field.Required)
        {
            errors.Add(new ConnectorConfigurationError(field.Key,
                $"Secret field '{field.Key}' is required and cannot be cleared. Supply a replacement " +
                "value instead."));
            return;
        }

        if (mode == ConnectorConfigurationValidationMode.Create
            && field.Required
            && action != ConnectorSecretAction.Set)
        {
            errors.Add(new ConnectorConfigurationError(field.Key,
                $"Secret field '{field.Key}' is required when first configuring this connector."));
        }
    }

    private static void ValidateValue(
        ConnectorConfigurationField field,
        ConnectorConfigurationValue value,
        List<ConnectorConfigurationError> errors)
    {
        var expected = ConnectorConfigurationDefinition.ExpectedKindFor(field.Type);
        if (value.Kind != expected)
        {
            errors.Add(new ConnectorConfigurationError(field.Key,
                $"Configuration field '{field.Key}' expects a {field.Type} value but received a " +
                $"{value.Kind} value."));
            return;
        }

        var c = field.Constraints;

        switch (field.Type)
        {
            case ConnectorConfigurationFieldType.Enum:
                if (!field.AllowedValues.Contains(value.StringValue ?? "", StringComparer.Ordinal))
                {
                    // Names the permitted values, not the rejected one — the supplied value is
                    // caller data and does not need echoing.
                    errors.Add(new ConnectorConfigurationError(field.Key,
                        $"Configuration field '{field.Key}' must be one of: " +
                        string.Join(", ", field.AllowedValues) + "."));
                }
                break;

            case ConnectorConfigurationFieldType.Uri:
                var raw = value.StringValue ?? "";
                if (!Uri.TryCreate(raw, UriKind.Absolute, out var uri))
                {
                    errors.Add(new ConnectorConfigurationError(field.Key,
                        $"Configuration field '{field.Key}' must be an absolute URI."));
                }
                else if (c?.AllowedUriSchemes.Count > 0
                         && !c.AllowedUriSchemes.Contains(uri.Scheme, StringComparer.OrdinalIgnoreCase))
                {
                    errors.Add(new ConnectorConfigurationError(field.Key,
                        $"Configuration field '{field.Key}' must use one of these schemes: " +
                        string.Join(", ", c.AllowedUriSchemes) + "."));
                }
                break;

            case ConnectorConfigurationFieldType.String:
                var s = value.StringValue ?? "";
                if (c?.MinLength is { } min && s.Length < min)
                    errors.Add(new ConnectorConfigurationError(field.Key,
                        $"Configuration field '{field.Key}' must be at least {min} characters."));
                if (c?.MaxLength is { } max && s.Length > max)
                    errors.Add(new ConnectorConfigurationError(field.Key,
                        $"Configuration field '{field.Key}' must be at most {max} characters."));
                break;

            case ConnectorConfigurationFieldType.Integer:
            case ConnectorConfigurationFieldType.Duration:
                var n = value.IntegerValue ?? 0;
                if (c?.Minimum is { } lo && n < lo)
                    errors.Add(new ConnectorConfigurationError(field.Key,
                        $"Configuration field '{field.Key}' must be at least {lo}."));
                if (c?.Maximum is { } hi && n > hi)
                    errors.Add(new ConnectorConfigurationError(field.Key,
                        $"Configuration field '{field.Key}' must be at most {hi}."));
                break;
        }
    }
}
