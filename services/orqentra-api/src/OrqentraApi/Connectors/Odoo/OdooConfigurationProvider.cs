using OrqentraApi.Connectors.Framework.Configuration;

namespace OrqentraApi.Connectors.Odoo;

/// <summary>
/// The Odoo configuration schema — the first real consumer of the generic configuration framework.
///
/// THIS DESCRIBES AND VALIDATES ONLY. It changes nothing about how Odoo is configured today:
/// runtime still reads and writes <c>ues_mapping["_odoo_config"]</c> plus the Vault <c>api_key</c>,
/// and <c>POST /v1/connectors/odoo/configure</c> is untouched. Migrating Odoo onto this schema is a
/// later phase; describing the shape first is what makes that migration checkable.
///
/// EVERY FIELD AND VALUE BELOW COMES FROM THE AUDITED CURRENT BEHAVIOUR — the api_mode values are
/// <see cref="OdooApiMode"/>'s own constants, and date_format's values are the two the date
/// normalizer actually accepts. Nothing here is invented.
///
/// WHAT IS DELIBERATELY ABSENT: <c>detected_api_mode</c> and <c>detected_odoo_version</c>. Those sit
/// in the same <c>_odoo_config</c> bag today, but they are DISCOVERY OUTPUT written by the system,
/// not configuration supplied by an operator. Mixing them was one of the findings this framework
/// exists to correct, so re-introducing them here would recreate the defect inside the new model.
/// A structural test asserts they never appear.
///
/// Singleton: immutable metadata, identical for every tenant and every connector instance.
/// </summary>
public sealed class OdooConfigurationProvider : IConnectorConfigurationProvider
{
    /// <summary>
    /// Version of this DEFINITION FORMAT — not the Odoo product version (which is what
    /// <c>connectors.version</c> holds, e.g. "17.0"), not a connector's configuration revision, and
    /// not a verification revision. Four different concepts; this is only the first.
    /// </summary>
    public const int CurrentSchemaVersion = 1;

    /// <summary>Field keys, so tests and future binding code never re-type the literals.</summary>
    public static class Keys
    {
        public const string Url = "url";
        public const string Database = "database";
        public const string Username = "username";
        public const string ApiKey = "api_key";
        public const string ApiMode = "api_mode";
        public const string Timezone = "timezone";
        public const string DateFormat = "date_format";
    }

    /// <summary>The two date formats OdooDateTimeNormalizer distinguishes.</summary>
    public static class DateFormats
    {
        public const string DayMonthYear = "DMY";
        public const string MonthDayYear = "MDY";
    }

    public string SourceSystem => OdooConnectorAdapter.OdooSourceSystem;

    public ConnectorConfigurationDefinition Definition { get; } =
        ConnectorConfigurationDefinition.Create(
            OdooConnectorAdapter.OdooSourceSystem,
            CurrentSchemaVersion,
            [
                new ConnectorConfigurationField
                {
                    Key = Keys.Url,
                    Label = "Odoo URL",
                    Description = "Base URL of the Odoo instance, for example https://odoo.example.com.",
                    Type = ConnectorConfigurationFieldType.Uri,
                    Required = true,
                    // Both are accepted today: local development instances are commonly plain HTTP.
                    // Requiring https here would reject a configuration the connector can service.
                    Constraints = new ConnectorConfigurationConstraints
                    {
                        AllowedUriSchemes = ["http", "https"],
                    },
                    Group = "Connection",
                    Order = 10,
                },
                new ConnectorConfigurationField
                {
                    Key = Keys.Database,
                    Label = "Database Name",
                    Description = "Name of the Odoo database to connect to.",
                    Type = ConnectorConfigurationFieldType.String,
                    Required = true,
                    Constraints = new ConnectorConfigurationConstraints { MinLength = 1, MaxLength = 128 },
                    Group = "Connection",
                    Order = 20,
                },
                new ConnectorConfigurationField
                {
                    Key = Keys.Username,
                    Label = "Username",
                    Description = "Odoo user the connector authenticates as.",
                    Type = ConnectorConfigurationFieldType.String,
                    Required = true,
                    Constraints = new ConnectorConfigurationConstraints { MinLength = 1, MaxLength = 256 },
                    Group = "Connection",
                    Order = 30,
                },
                new ConnectorConfigurationField
                {
                    Key = Keys.ApiKey,
                    Label = "API Key",
                    Description = "Odoo API key or password for the user above. Stored in Vault; never returned.",
                    Type = ConnectorConfigurationFieldType.String,
                    Required = true,
                    // Secret is a CHARACTERISTIC of an ordinary string field, not a separate type.
                    // Required + Secret means: must be supplied on CREATE, may be omitted on UPDATE
                    // to retain the stored credential.
                    Secret = true,
                    Group = "Connection",
                    Order = 40,
                },
                new ConnectorConfigurationField
                {
                    Key = Keys.ApiMode,
                    Label = "API Mode",
                    Description = "Which Odoo API dialect to use. Auto-detect suits most instances.",
                    Type = ConnectorConfigurationFieldType.Enum,
                    Required = false,
                    AllowedValues =
                    [
                        OdooApiMode.Auto,
                        OdooApiMode.XmlRpc,
                        OdooApiMode.Json2,
                        OdooApiMode.LegacyJsonRpc,
                    ],
                    // Server-owned default, matching what ConfigureAsync applies today.
                    Default = ConnectorConfigurationValue.FromString(OdooApiMode.Auto),
                    Group = "Connection",
                    Order = 50,
                },
                new ConnectorConfigurationField
                {
                    Key = Keys.Timezone,
                    Label = "Server Timezone",
                    Description = "IANA or Windows timezone used to interpret Odoo datetimes that carry "
                                  + "no offset. UTC is assumed when omitted.",
                    Type = ConnectorConfigurationFieldType.String,
                    Required = false,
                    Constraints = new ConnectorConfigurationConstraints { MinLength = 1, MaxLength = 64 },
                    Group = "Advanced",
                    Order = 60,
                    Advanced = true,
                },
                new ConnectorConfigurationField
                {
                    Key = Keys.DateFormat,
                    Label = "Ambiguous Date Format",
                    Description = "How to read ambiguous slash-separated dates. Rarely needed — Odoo's "
                                  + "own fields use YYYY-MM-DD.",
                    Type = ConnectorConfigurationFieldType.Enum,
                    Required = false,
                    AllowedValues = [DateFormats.DayMonthYear, DateFormats.MonthDayYear],
                    Group = "Advanced",
                    Order = 70,
                    Advanced = true,
                },
            ]);

    /// <summary>
    /// Layer 3 — Odoo-specific rules the schema cannot express.
    ///
    /// Kept deliberately thin. Anything checkable from a field's own declared type and constraints
    /// belongs in layer 2, and anything requiring the live Odoo server belongs to test-connection.
    /// What remains is genuine cross-field semantics.
    /// </summary>
    public IReadOnlyList<ConnectorConfigurationError> ValidateSemantics(
        ConnectorConfigurationDocument document,
        IReadOnlyList<ConnectorSecretFieldInput> secrets,
        ConnectorConfigurationValidationMode mode)
    {
        var errors = new List<ConnectorConfigurationError>();

        // A trailing-slash or path-bearing base URL silently produces malformed endpoints once the
        // client appends /xmlrpc/2/common. OdooUrlNormalizer repairs this at configure time today,
        // so this reports rather than rejects outright — but the operator should know.
        if (document.TryGetValue(Keys.Url, out var url) && url?.StringValue is { } raw
            && Uri.TryCreate(raw, UriKind.Absolute, out var parsed)
            && parsed.AbsolutePath.Trim('/').Length > 0)
        {
            errors.Add(new ConnectorConfigurationError(Keys.Url,
                "Odoo URL should be the instance root, without a path segment."));
        }

        return errors;
    }
}
