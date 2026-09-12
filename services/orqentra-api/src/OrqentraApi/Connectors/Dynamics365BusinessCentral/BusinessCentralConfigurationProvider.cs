using OrqentraApi.Connectors.Framework.Configuration;

namespace OrqentraApi.Connectors.Dynamics365BusinessCentral;

/// <summary>
/// The Business Central configuration schema, version 1.
///
/// EXACTLY EIGHT FIELDS, AND DELIBERATELY NO URL. Every Microsoft host this connector will ever call
/// is a code constant that arrives with the network slice, never an operator-supplied value: there is
/// no base_url, environment_url, tenant_url, token_url or webhook_url, and no field of type Uri at
/// all. What an operator supplies is IDENTIFIERS — tenant, application, environment, company — each
/// validated so it can only ever be a path segment, never a redirect target.
///
/// SECRET IS A CHARACTERISTIC. <c>client_secret</c> is an ordinary required string field flagged
/// secret: supplied on CREATE, retained on UPDATE when omitted, never defaulted, never returned. The
/// generic configuration service routes it to Vault; nothing in this namespace ever holds its value.
///
/// IMMUTABLE FIELDS ARE THE ONES THAT DEFINE WHICH DATA THIS IS. The Entra tenant, the Business
/// Central environment and the company decide what records a sync reads. Changing any of them would
/// silently re-point every future checkpoint at a different data set, so each is immutable once the
/// connector is configured — a different value means a different connector. <c>client_id</c> is NOT:
/// rotating to a new app registration is ordinary credential hygiene, and every configuration change
/// already bumps the revision and blocks execution until a verified test of that exact revision, so
/// a half-updated client id and secret pair can never run.
///
/// Singleton: immutable metadata, identical for every tenant and every connector instance.
/// </summary>
public sealed class BusinessCentralConfigurationProvider : IConnectorConfigurationProvider
{
    /// <summary>
    /// Version of this DEFINITION FORMAT — not a Business Central product version, not a connector's
    /// configuration revision, not a verification revision.
    /// </summary>
    public const int CurrentSchemaVersion = 1;

    /// <summary>Server-owned defaults, applied identically for every caller.</summary>
    public const bool DefaultSyncSalesOrders = true;
    public const bool DefaultSyncInventoryLedgerEntries = true;
    public const long DefaultInitialLookbackDays = 30;

    /// <summary>Field keys, so tests and the builder never re-type the literals.</summary>
    public static class Keys
    {
        public const string EntraTenantId = "entra_tenant_id";
        public const string ClientId = "client_id";
        public const string EnvironmentName = "environment_name";
        public const string CompanyId = "company_id";
        public const string SyncSalesOrders = "sync_sales_orders";
        public const string SyncInventoryLedgerEntries = "sync_inventory_ledger_entries";
        public const string InitialLookbackDays = "initial_lookback_days";
        public const string ClientSecret = "client_secret";
    }

    public string SourceSystem => BusinessCentralSourceIdentity.SourceSystem;

    public ConnectorConfigurationDefinition Definition { get; } =
        ConnectorConfigurationDefinition.Create(
            BusinessCentralSourceIdentity.SourceSystem,
            CurrentSchemaVersion,
            [
                new ConnectorConfigurationField
                {
                    Key = Keys.EntraTenantId,
                    Label = "Microsoft Entra Tenant ID",
                    Description = "The directory (tenant) ID of the Microsoft Entra tenant that owns "
                                  + "the Business Central environment. A lowercase GUID.",
                    Type = ConnectorConfigurationFieldType.String,
                    Required = true,
                    Immutable = true,
                    Constraints = GuidConstraints(),
                    Group = "Microsoft Entra ID",
                    Order = 10,
                },
                new ConnectorConfigurationField
                {
                    Key = Keys.ClientId,
                    Label = "Application (Client) ID",
                    Description = "The application ID of the Microsoft Entra app registration Orqentra "
                                  + "authenticates as. A lowercase GUID.",
                    Type = ConnectorConfigurationFieldType.String,
                    Required = true,
                    Constraints = GuidConstraints(),
                    Group = "Microsoft Entra ID",
                    Order = 20,
                },
                new ConnectorConfigurationField
                {
                    Key = Keys.EnvironmentName,
                    Label = "Environment Name",
                    Description = "The Business Central environment to read from, for example "
                                  + "production or a sandbox name.",
                    Type = ConnectorConfigurationFieldType.String,
                    Required = true,
                    Immutable = true,
                    Constraints = new ConnectorConfigurationConstraints
                    {
                        MinLength = 1,
                        MaxLength = BusinessCentralConfigurationRules.EnvironmentNameMaxLength,
                    },
                    Group = "Business Central",
                    Order = 30,
                },
                new ConnectorConfigurationField
                {
                    Key = Keys.CompanyId,
                    Label = "Company ID",
                    Description = "The ID of the Business Central company within the environment. "
                                  + "A lowercase GUID.",
                    Type = ConnectorConfigurationFieldType.String,
                    Required = true,
                    Immutable = true,
                    Constraints = GuidConstraints(),
                    Group = "Business Central",
                    Order = 40,
                },
                new ConnectorConfigurationField
                {
                    Key = Keys.SyncSalesOrders,
                    Label = "Sync Sales Orders",
                    Description = "Whether sync reads sales orders.",
                    Type = ConnectorConfigurationFieldType.Boolean,
                    Required = false,
                    Default = ConnectorConfigurationValue.FromBoolean(DefaultSyncSalesOrders),
                    Group = "Sync",
                    Order = 50,
                },
                new ConnectorConfigurationField
                {
                    Key = Keys.SyncInventoryLedgerEntries,
                    Label = "Sync Inventory Ledger Entries",
                    Description = "Whether sync reads item ledger entries.",
                    Type = ConnectorConfigurationFieldType.Boolean,
                    Required = false,
                    Default = ConnectorConfigurationValue.FromBoolean(DefaultSyncInventoryLedgerEntries),
                    Group = "Sync",
                    Order = 60,
                },
                new ConnectorConfigurationField
                {
                    Key = Keys.InitialLookbackDays,
                    Label = "Initial Lookback (days)",
                    Description = "How far back the first sync of a stream reads. Has no effect on a "
                                  + "stream that has already synced.",
                    Type = ConnectorConfigurationFieldType.Integer,
                    Required = false,
                    Default = ConnectorConfigurationValue.FromInteger(DefaultInitialLookbackDays),
                    Constraints = new ConnectorConfigurationConstraints
                    {
                        Minimum = BusinessCentralConfigurationRules.LookbackMinimumDays,
                        Maximum = BusinessCentralConfigurationRules.LookbackMaximumDays,
                    },
                    Group = "Sync",
                    Order = 70,
                    Advanced = true,
                },
                new ConnectorConfigurationField
                {
                    Key = Keys.ClientSecret,
                    Label = "Client Secret",
                    Description = "A client secret of the app registration above. Stored securely; "
                                  + "the existing value is never displayed.",
                    Type = ConnectorConfigurationFieldType.String,
                    Required = true,
                    Secret = true,
                    Constraints = new ConnectorConfigurationConstraints
                    {
                        MinLength = 1,
                        MaxLength = BusinessCentralConfigurationRules.ClientSecretMaxLength,
                    },
                    Group = "Microsoft Entra ID",
                    Order = 80,
                },
            ]);

    /// <summary>
    /// Layer 3 — Business Central rules the field schema cannot express. PURE: no network, no Vault,
    /// no database, no Microsoft call. Proving the identifiers actually authenticate is test-connection.
    ///
    /// Every message names the FIELD and the RULE, never the submitted value: a configuration value —
    /// and above all a secret — must not reach an error body, a log or an audit row.
    /// </summary>
    public IReadOnlyList<ConnectorConfigurationError> ValidateSemantics(
        ConnectorConfigurationDocument document,
        IReadOnlyList<ConnectorSecretFieldInput> secrets,
        ConnectorConfigurationValidationMode mode)
    {
        var errors = new List<ConnectorConfigurationError>();

        foreach (var key in new[] { Keys.EntraTenantId, Keys.ClientId, Keys.CompanyId })
        {
            if (BusinessCentralConfigurationRules.StringOf(document, key) is { } raw
                && !BusinessCentralConfigurationRules.IsCanonicalGuid(raw))
            {
                errors.Add(new ConnectorConfigurationError(key,
                    $"'{key}' must be a canonical GUID: lowercase hexadecimal, hyphenated as "
                    + "8-4-4-4-12, and not all zeros. It is rejected rather than reformatted."));
            }
        }

        if (BusinessCentralConfigurationRules.StringOf(document, Keys.EnvironmentName) is { } environment
            && !BusinessCentralConfigurationRules.IsValidEnvironmentName(environment))
        {
            errors.Add(new ConnectorConfigurationError(Keys.EnvironmentName,
                $"'{Keys.EnvironmentName}' must start with a letter and contain only letters, digits, "
                + "underscore or dash, up to 29 characters."));
        }

        // The toggles are read as they will be STORED: an omitted toggle takes its server-owned
        // default. Layer 3 sees the submitted document, so the default is applied here explicitly.
        var salesOrders = BusinessCentralConfigurationRules.BooleanOf(document, Keys.SyncSalesOrders)
                          ?? DefaultSyncSalesOrders;
        var ledgerEntries = BusinessCentralConfigurationRules.BooleanOf(document, Keys.SyncInventoryLedgerEntries)
                            ?? DefaultSyncInventoryLedgerEntries;

        if (!salesOrders && !ledgerEntries)
        {
            const string atLeastOne =
                $"At least one of '{Keys.SyncSalesOrders}' and '{Keys.SyncInventoryLedgerEntries}' "
                + "must be enabled: a connector that syncs nothing cannot do anything.";
            errors.Add(new ConnectorConfigurationError(Keys.SyncSalesOrders, atLeastOne));
            errors.Add(new ConnectorConfigurationError(Keys.SyncInventoryLedgerEntries, atLeastOne));
        }

        // The generic validator does not apply length constraints to secret VALUES (recorded framework
        // debt), so the declared bound is enforced here. Only the length is inspected; the value is
        // never echoed, logged or retained.
        foreach (var secret in secrets)
        {
            if (string.Equals(secret.Key, Keys.ClientSecret, StringComparison.Ordinal)
                && secret.Action == ConnectorSecretAction.Set
                && secret.Value is { Length: > BusinessCentralConfigurationRules.ClientSecretMaxLength })
            {
                errors.Add(new ConnectorConfigurationError(Keys.ClientSecret,
                    $"'{Keys.ClientSecret}' must be at most "
                    + $"{BusinessCentralConfigurationRules.ClientSecretMaxLength} characters."));
            }
        }

        return errors;
    }

    private static ConnectorConfigurationConstraints GuidConstraints() => new()
    {
        MinLength = BusinessCentralConfigurationRules.GuidLength,
        MaxLength = BusinessCentralConfigurationRules.GuidLength,
    };
}
