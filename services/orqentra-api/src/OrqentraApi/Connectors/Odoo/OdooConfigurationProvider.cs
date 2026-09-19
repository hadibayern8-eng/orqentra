using OrqentraApi.Connectors.Framework.Configuration;

namespace OrqentraApi.Connectors.Odoo;

/// <summary>
/// The Odoo configuration schema — the first real consumer of the generic configuration framework.
///
/// SINCE D5-B THIS IS THE ONLY WAY ODOO IS CONFIGURED. The legacy
/// <c>POST /v1/connectors/odoo/configure</c> route is a 410 tombstone that writes nothing, and
/// runtime configuration is resolved through <c>IOdooExecutionConfigurationResolver</c>, which reads
/// the frozen <c>ues_mapping["_odoo_config"]</c> snapshot only while legacy still owns execution.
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
                    Description = "Odoo API key or password for the user above. Stored securely; the existing value is never displayed.",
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

        // THE URL MUST BE AN INSTANCE ROOT — rejected, not repaired.
        //
        // A path-bearing base URL silently produces malformed endpoints once the client appends
        // /xmlrpc/2/common. The legacy configure route repaired that at write time; this one
        // refuses it, because the generic PUT is a FULL REPLACEMENT whose contract is "what was
        // accepted is what was stored". A server that quietly stores something else breaks the
        // ETag premise: the client's next GET returns a document it did not write, and it cannot
        // tell whether that was normalization or another writer.
        //
        // TWO INDEPENDENT CONDITIONS, AND BOTH ARE LOAD-BEARING.
        //
        //   A. Normalize(submitted) != submitted    catches a trailing slash and the four known
        //                                           Odoo UI suffixes.
        //   B. any non-root path segment            catches EVERYTHING ELSE.
        //
        // Condition B is not redundant. OdooUrlNormalizer only strips a trailing "/" and four
        // specific suffixes, so "https://odoo.example.com/some/path" survives it UNCHANGED and
        // condition A alone accepts it — which is precisely the malformed-endpoint case this check
        // exists to prevent. An earlier D5-B draft had only condition A and was strictly weaker
        // than the rule it replaced.
        //
        // Query and fragment are refused for the same reason: neither can appear in a base URL the
        // client appends an RPC path to.
        //
        // Adoption of an EXISTING legacy connector is deliberately asymmetrical — it NORMALIZES
        // rather than refusing, because there it is recording what execution was already dialling
        // rather than altering what an operator just submitted.
        //
        // The message names the field and the shape. It NEVER echoes the submitted value: a
        // configuration value must not reach an error body, a log or an audit row.
        if (document.TryGetValue(Keys.Url, out var url) && url?.StringValue is { } raw)
        {
            var notCanonical =
                !string.Equals(OdooUrlNormalizer.Normalize(raw), raw, StringComparison.Ordinal);

            var parsedOk = Uri.TryCreate(raw, UriKind.Absolute, out var parsed);

            var carriesMoreThanAHost = parsedOk
                && (parsed!.AbsolutePath.Trim('/').Length > 0
                    || !string.IsNullOrEmpty(parsed.Query)
                    || !string.IsNullOrEmpty(parsed.Fragment));

            // ITEM 11, O2a — USERINFO IS REFUSED, NEVER STRIPPED. "https://user:secret@host" is a credential
            // written into a NON-SECRET field: it would be stored in the clear, returned by the configuration
            // read, and sent on every request line. Quietly repairing it would hide that the operator pasted a
            // secret into the wrong place, so the save is refused instead. Runtime refuses it again — a row
            // written before this rule existed must not execute just because it is already stored.
            if (parsedOk && !string.IsNullOrEmpty(parsed!.UserInfo))
            {
                errors.Add(new ConnectorConfigurationError(Keys.Url,
                    "Provide the Odoo instance base URL without embedded credentials. A username or password "
                    + "in the URL is not a credential store; configure the API key field instead."));
            }

            if (notCanonical || carriesMoreThanAHost)
            {
                errors.Add(new ConnectorConfigurationError(Keys.Url,
                    "Provide the Odoo instance base URL only — no path, query or fragment, and no "
                    + "trailing slash. Paths such as /web, /web/login or /web/database/selector "
                    + "belong to the Odoo UI, not to the API base URL."));
            }
        }

        return errors;
    }
}
