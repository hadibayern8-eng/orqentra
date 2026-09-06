using OrqentraApi.Connectors.Framework.Configuration;

namespace OrqentraApi.Connectors.Odoo;

/// <summary>
/// Turns the frozen <c>_odoo_config</c> snapshot into a D1 configuration document.
///
/// THE MAPPING IS NOT AN IDENTITY, and the three places it is not are the whole reason this type
/// exists rather than a dictionary copy:
///
///   connector_timezone → timezone   a REAL rename. The legacy key was read at four sites; missing
///                                   it here would degrade datetime interpretation without failing
///                                   anything, which is the worst failure shape available.
///
///   url                             NORMALIZED. Legacy repaired trailing slashes and known UI
///                                   paths at write time, so the snapshot may hold a value that
///                                   execution never actually dialled. Normalizing records what was
///                                   in effect. (A NEW generic PUT is rejected instead — there,
///                                   silently storing something else would break the full-
///                                   replacement contract.)
///
///   detected_*                      DROPPED. Detection is system output, not operator
///                                   configuration, so it has no home in the D1 schema. It is read
///                                   from the frozen snapshot until the first successful detection
///                                   relocates it to _odoo_runtime_legacy.
///
/// AN UNKNOWN KEY IS A FAILURE, NOT A DROP. If the snapshot holds something this mapping does not
/// model, adoption must stop rather than silently discard a setting the connector may depend on.
/// </summary>
public static class OdooLegacyConfigurationProjection
{
    /// <summary>Keys that are deliberately not carried into the generic document.</summary>
    private static readonly IReadOnlySet<string> RuntimeOnlyKeys =
        new HashSet<string>(StringComparer.Ordinal)
        {
            OdooExecutionConfigurationResolver.LegacyKeys.DetectedApiMode,
            OdooExecutionConfigurationResolver.LegacyKeys.DetectedOdooVersion,
        };

    public sealed record Result
    {
        public ConnectorConfigurationDocument? Document { get; init; }
        public IReadOnlyList<ConnectorConfigurationError> Errors { get; init; } = [];
        public bool Succeeded => Document is not null && Errors.Count == 0;
    }

    public static Result Project(IReadOnlyDictionary<string, string>? snapshot)
    {
        if (snapshot is null)
            return Failed(new ConnectorConfigurationError(
                "_legacy", "This connector has no legacy configuration to adopt."));

        var errors = new List<ConnectorConfigurationError>();
        var document = new Dictionary<string, ConnectorConfigurationValue>(StringComparer.Ordinal);

        foreach (var (key, value) in snapshot)
        {
            if (RuntimeOnlyKeys.Contains(key))
                continue;   // system-produced detection, not configuration

            switch (key)
            {
                case OdooExecutionConfigurationResolver.LegacyKeys.Url:
                    // What execution was ACTUALLY dialling, which is what the candidate must prove.
                    document[OdooConfigurationProvider.Keys.Url] =
                        ConnectorConfigurationValue.FromString(OdooUrlNormalizer.Normalize(value));
                    break;

                case OdooExecutionConfigurationResolver.LegacyKeys.Database:
                    document[OdooConfigurationProvider.Keys.Database] =
                        ConnectorConfigurationValue.FromString(value);
                    break;

                case OdooExecutionConfigurationResolver.LegacyKeys.Username:
                    document[OdooConfigurationProvider.Keys.Username] =
                        ConnectorConfigurationValue.FromString(value);
                    break;

                case OdooExecutionConfigurationResolver.LegacyKeys.ApiMode:
                    document[OdooConfigurationProvider.Keys.ApiMode] =
                        ConnectorConfigurationValue.FromString(value);
                    break;

                case OdooExecutionConfigurationResolver.LegacyKeys.Timezone:
                    // THE RENAME.
                    document[OdooConfigurationProvider.Keys.Timezone] =
                        ConnectorConfigurationValue.FromString(value.Trim());
                    break;

                case OdooExecutionConfigurationResolver.LegacyKeys.DateFormat:
                    document[OdooConfigurationProvider.Keys.DateFormat] =
                        ConnectorConfigurationValue.FromString(value.Trim().ToUpperInvariant());
                    break;

                default:
                    // Named, so an operator can see exactly which key blocked adoption. The KEY is
                    // safe to report; the VALUE is configuration and never appears.
                    errors.Add(new ConnectorConfigurationError(key,
                        "The legacy configuration contains a setting that has no equivalent in the "
                        + "generic configuration schema, so it cannot be adopted automatically."));
                    break;
            }
        }

        if (errors.Count > 0)
            return new Result { Errors = errors };

        // Server-owned default, matching what the retired configure route applied. The validator
        // would supply it anyway; doing it here means the PERSISTED document is complete rather
        // than complete-once-read.
        if (!document.ContainsKey(OdooConfigurationProvider.Keys.ApiMode))
            document[OdooConfigurationProvider.Keys.ApiMode] =
                ConnectorConfigurationValue.FromString(OdooApiMode.Auto);

        return new Result { Document = ConnectorConfigurationDocument.Create(document) };
    }

    private static Result Failed(ConnectorConfigurationError error) => new() { Errors = [error] };
}
