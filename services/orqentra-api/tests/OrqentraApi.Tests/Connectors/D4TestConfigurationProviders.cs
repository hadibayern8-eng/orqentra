using OrqentraApi.Connectors.Framework.Configuration;

namespace OrqentraApi.Tests.Connectors;

/// <summary>
/// Test-only configuration providers for the D4 generic surface.
///
/// WHY THESE EXIST RATHER THAN TESTING THROUGH ODOO
///
/// Odoo is the only real provider, and it is deliberately FENCED: every generic write against it
/// returns 409 CONFIGURATION_LEGACY_MANAGED until the D5 cutover. Testing the generic write path
/// through Odoo is therefore impossible by design, and un-fencing it for tests would remove the one
/// guarantee that keeps a real production credential out of an unproven code path.
///
/// So the generic surface is exercised through providers that exist only in the test host. That is
/// the honest arrangement: a SOURCE-AGNOSTIC API should be provable without its one current adapter,
/// and if it were not, the API would not actually be source-agnostic.
///
/// The field shapes are chosen to cover every branch the validator and the secret router can take —
/// each of the six field types, a required and an optional secret, constrained strings, an enum with
/// a server-owned default — rather than to imitate any particular product.
/// </summary>
public sealed class D4TestConfigurationProvider : IConnectorConfigurationProvider
{
    public const string TestSourceSystem = "d4test";

    /// <summary>
    /// Deliberately 2, not 1. A schema version above the minimum is what makes the "stored is OLDER
    /// than the provider" case reachable at all: stored 1 against provider 2 is an upgrade, and
    /// stored 3 against provider 2 is unreadable. With a version-1 provider only one of those two
    /// directions could ever be tested.
    /// </summary>
    public const int CurrentSchemaVersion = 2;

    public static class Keys
    {
        public const string Endpoint = "endpoint";
        public const string Database = "database";
        public const string Region = "region";
        public const string TimeoutSeconds = "timeout_seconds";
        public const string Verbose = "verbose";
        public const string ApiKey = "api_key";
        public const string OptionalToken = "optional_token";
    }

    public string SourceSystem => TestSourceSystem;

    public ConnectorConfigurationDefinition Definition { get; } =
        ConnectorConfigurationDefinition.Create(TestSourceSystem, CurrentSchemaVersion,
        [
            new ConnectorConfigurationField
            {
                Key = Keys.Endpoint,
                Label = "Endpoint",
                Type = ConnectorConfigurationFieldType.Uri,
                Required = true,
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
                Label = "Database",
                Type = ConnectorConfigurationFieldType.String,
                Required = true,
                Constraints = new ConnectorConfigurationConstraints { MinLength = 1, MaxLength = 64 },
                Group = "Connection",
                Order = 20,
            },
            new ConnectorConfigurationField
            {
                Key = Keys.Region,
                Label = "Region",
                Type = ConnectorConfigurationFieldType.Enum,
                Required = false,
                AllowedValues = ["eu", "us"],
                // Server-owned and authoritative: applied whether the caller renders a form or not.
                Default = ConnectorConfigurationValue.FromString("eu"),
                Group = "Connection",
                Order = 30,
            },
            new ConnectorConfigurationField
            {
                Key = Keys.TimeoutSeconds,
                Label = "Timeout",
                Type = ConnectorConfigurationFieldType.Duration,
                Required = false,
                Constraints = new ConnectorConfigurationConstraints { Minimum = 1, Maximum = 600 },
                Group = "Advanced",
                Order = 40,
                Advanced = true,
            },
            new ConnectorConfigurationField
            {
                Key = Keys.Verbose,
                Label = "Verbose logging",
                Type = ConnectorConfigurationFieldType.Boolean,
                Required = false,
                Group = "Advanced",
                Order = 50,
                Advanced = true,
            },
            new ConnectorConfigurationField
            {
                // Required + Secret: must be supplied on CREATE, may be omitted on UPDATE to retain.
                // Clearing it is refused, and that refusal must happen before any Vault contact.
                Key = Keys.ApiKey,
                Label = "API key",
                Type = ConnectorConfigurationFieldType.String,
                Required = true,
                Secret = true,
                Group = "Connection",
                Order = 60,
            },
            new ConnectorConfigurationField
            {
                // Optional + Secret: the only shape for which Clear is legitimate.
                Key = Keys.OptionalToken,
                Label = "Optional token",
                Type = ConnectorConfigurationFieldType.String,
                Required = false,
                Secret = true,
                Group = "Advanced",
                Order = 70,
                Advanced = true,
            },
        ]);

    public IReadOnlyList<ConnectorConfigurationError> ValidateSemantics(
        ConnectorConfigurationDocument document,
        IReadOnlyList<ConnectorSecretFieldInput> secrets,
        ConnectorConfigurationValidationMode mode) => [];
}

/// <summary>
/// A provider with NO secret fields at all.
///
/// Exists for one case the provider above cannot reach: a first configuration that stores no
/// credential. With a required secret, every create carries one — so without this the
/// "adopt without touching the credential store" path would be untested, and that path is precisely
/// the one where a stray Vault call would be invisible.
/// </summary>
public sealed class D4NoSecretConfigurationProvider : IConnectorConfigurationProvider
{
    public const string TestSourceSystem = "d4nosecret";
    public const int CurrentSchemaVersion = 1;

    public string SourceSystem => TestSourceSystem;

    public ConnectorConfigurationDefinition Definition { get; } =
        ConnectorConfigurationDefinition.Create(TestSourceSystem, CurrentSchemaVersion,
        [
            new ConnectorConfigurationField
            {
                Key = "endpoint",
                Label = "Endpoint",
                Type = ConnectorConfigurationFieldType.Uri,
                Required = true,
                Constraints = new ConnectorConfigurationConstraints
                {
                    AllowedUriSchemes = ["http", "https"],
                },
            },
        ]);

    public IReadOnlyList<ConnectorConfigurationError> ValidateSemantics(
        ConnectorConfigurationDocument document,
        IReadOnlyList<ConnectorSecretFieldInput> secrets,
        ConnectorConfigurationValidationMode mode) => [];
}
