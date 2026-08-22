using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using OrqentraApi.Secrets;
using OrqentraTools.ConnectorSecretMigration.Legacy;

namespace OrqentraTools.ConnectorSecretMigration;

/// <summary>
/// Operator entry point for the one-time Phase B migration utility. NOT part of the API host and
/// never registered in the API DI graph. Prints structural metadata only — no secret value,
/// ciphertext, fingerprint, token, key, or connection string is ever written to output.
///
/// Modes:
///   preflight (default) — READ ONLY. Classifies migratability. Needs only the DB connection and
///                         the environment segment. Never decrypts, never contacts Vault, never
///                         writes credential_ref.
///   migrate --yes       — Performs the migration. Requires DB, Vault (migration identity), and
///                         the AES key. Refuses to run without the explicit --yes guard.
///   retire              — DRY RUN. Verifies that every legacy connector_secrets row is redundant
///                         (canonical ref + Vault secret present + byte-identical value). Deletes
///                         nothing.
///   retire --yes        — DESTRUCTIVE. Same verification, then deletes ONLY fully verified rows.
///                         All-or-nothing: one refusal aborts the whole run. Refuses without --yes.
///
/// Environment variables (values never echoed):
///   ORQENTRA_MIGRATION_DB_CONNSTRING   operator/migrator PostgreSQL connection (read connector_secrets, update credential_ref)
///   ORQENTRA_MIGRATION_ENVIRONMENT     canonical environment segment: development | staging | production
///   ORQENTRA_MIGRATION_VAULT_ADDR      Vault address (migrate mode)
///   ORQENTRA_MIGRATION_VAULT_TOKEN     restricted migration-identity token (migrate mode)
///   ORQENTRA_SECRET_ENCRYPTION_KEY     legacy AES-256-GCM key, base64 (migrate mode)
/// </summary>
internal static class Program
{
    private static async Task<int> Main(string[] args)
    {
        using var loggerFactory = LoggerFactory.Create(b => b.AddSimpleConsole(o => o.SingleLine = true));
        var logger = loggerFactory.CreateLogger("ConnectorSecretMigration");

        var mode = args.Length > 0 ? args[0].Trim().ToLowerInvariant() : "preflight";
        var confirmed = args.Any(a => a.Equals("--yes", StringComparison.OrdinalIgnoreCase));

        var db = Environment.GetEnvironmentVariable("ORQENTRA_MIGRATION_DB_CONNSTRING");
        var environment = Environment.GetEnvironmentVariable("ORQENTRA_MIGRATION_ENVIRONMENT");

        if (string.IsNullOrWhiteSpace(db))
        {
            logger.LogError("ORQENTRA_MIGRATION_DB_CONNSTRING is not set.");
            return 2;
        }
        if (!CredentialReference.IsValidEnvironment(environment))
        {
            logger.LogError("ORQENTRA_MIGRATION_ENVIRONMENT must be one of: {Envs}.",
                string.Join(", ", CredentialReference.ValidEnvironments));
            return 2;
        }

        var legacyRepo = new PostgresLegacySecretRepository(db);

        try
        {
            switch (mode)
            {
                case "preflight":
                    return await RunPreflightAsync(legacyRepo, environment!, logger);

                case "retire":
                    return await RunRetireAsync(legacyRepo, db, environment!, dryRun: !confirmed, logger);

                case "migrate":
                    if (!confirmed)
                    {
                        logger.LogError("Refusing to migrate without the explicit --yes guard. " +
                                        "Run 'preflight' first, then 'migrate --yes'.");
                        return 2;
                    }
                    return await RunMigrateAsync(legacyRepo, db, environment!, logger);

                default:
                    logger.LogError("Unknown mode '{Mode}'. Use 'preflight', 'migrate --yes', " +
                                    "'retire' (dry run) or 'retire --yes'.", mode);
                    return 2;
            }
        }
        catch (Exception ex)
        {
            // Log the type only — never the message payload, which could carry a DSN or Vault detail.
            logger.LogError("Migration utility failed: {ExceptionType}.", ex.GetType().Name);
            return 1;
        }
    }

    private static async Task<int> RunPreflightAsync(
        ILegacySecretRepository legacyRepo, string environment, ILogger logger)
    {
        // Preflight needs no Vault, no AES key, no reference updater — it is strictly read-only.
        var migrator = new ConnectorSecretMigrator(
            legacyRepo, new UnavailableDecryptor(), new UnavailableSecretStore(),
            new UnavailableReferenceUpdater(), environment, logger);

        var report = await migrator.PreflightAsync();

        Console.WriteLine("── connector_secrets migration PREFLIGHT (read-only) ──");
        Console.WriteLine($"total_legacy_rows           : {report.TotalLegacyRows}");
        Console.WriteLine($"affected_organizations      : {report.AffectedOrganizationIds.Count}");
        Console.WriteLine($"affected_connectors         : {report.AffectedConnectorIds.Count}");
        Console.WriteLine($"structurally_migratable_rows: {report.StructurallyMigratableCount}");
        foreach (var r in report.Rows)
            Console.WriteLine(
                $"  org={r.OrganizationId} connector={r.ConnectorId} secret={r.SecretName} " +
                $"connector_exists={r.MatchingConnectorExists} ref_class={r.CredentialRefClass} " +
                $"migratable={r.StructurallyMigratable}");
        return 0;
    }

    private static async Task<int> RunMigrateAsync(
        ILegacySecretRepository legacyRepo, string db, string environment, ILogger logger)
    {
        var vaultAddr = Environment.GetEnvironmentVariable("ORQENTRA_MIGRATION_VAULT_ADDR");
        if (string.IsNullOrWhiteSpace(vaultAddr))
        {
            logger.LogError("ORQENTRA_MIGRATION_VAULT_ADDR is not set.");
            return 2;
        }

        var encryptionKey = Environment.GetEnvironmentVariable("ORQENTRA_SECRET_ENCRYPTION_KEY");
        var decryptor = new AesGcmSecretEncryptor(
            Options.Create(new SecretEncryptionOptions { EncryptionKey = encryptionKey }),
            new MigrationHostEnvironment(),
            LoggerFactory.Create(_ => { }).CreateLogger<AesGcmSecretEncryptor>());

        var vaultOptions = Options.Create(new VaultClientOptions
        {
            Address                  = vaultAddr,
            AuthMode                 = VaultAuthMode.EnvironmentToken,
            EnvironmentTokenVariable = "ORQENTRA_MIGRATION_VAULT_TOKEN",
            KvMountPoint             = "secret",
        });
        var vaultClient = new VaultSharpClient(
            vaultOptions,
            new EnvironmentVariableVaultTokenProvider("ORQENTRA_MIGRATION_VAULT_TOKEN"),
            new SimpleHttpClientFactory());
        var vaultStore = new VaultSecretStore(vaultClient);

        var migrator = new ConnectorSecretMigrator(
            legacyRepo, decryptor, vaultStore,
            new PostgresConnectorReferenceUpdater(db), environment, logger);

        var report = await migrator.MigrateAsync();

        Console.WriteLine("── connector_secrets migration RESULT ──");
        Console.WriteLine($"total_legacy_rows      : {report.TotalLegacyRows}");
        Console.WriteLine($"affected_connectors    : {report.AffectedConnectorCount}");
        foreach (var (status, count) in report.StatusCounts().OrderBy(kv => kv.Key.ToString()))
            Console.WriteLine($"  {status,-24}: {count}");

        // Non-zero exit if any row ended in a failure/conflict state, so an operator/CI notices.
        var hadFailures = report.Outcomes.Any(o => o.Status is
            MigrationStatus.FailedDecryption or MigrationStatus.FailedVaultRead or
            MigrationStatus.FailedVaultWrite or MigrationStatus.FailedVerification or
            MigrationStatus.FailedReferenceUpdate or MigrationStatus.VaultConflict or
            MigrationStatus.InvalidReference);
        return hadFailures ? 1 : 0;
    }

    /// <summary>
    /// Phase D Step 3 retirement. Requires the same inputs as migrate (DB, Vault migration
    /// identity, legacy AES key) because it must decrypt the legacy value and read Vault to prove
    /// the two match before deleting anything.
    /// </summary>
    private static async Task<int> RunRetireAsync(
        ILegacySecretRepository legacyRepo, string db, string environment, bool dryRun, ILogger logger)
    {
        var vaultAddr = Environment.GetEnvironmentVariable("ORQENTRA_MIGRATION_VAULT_ADDR");
        if (string.IsNullOrWhiteSpace(vaultAddr))
        {
            logger.LogError("ORQENTRA_MIGRATION_VAULT_ADDR is not set.");
            return 2;
        }

        var encryptionKey = Environment.GetEnvironmentVariable("ORQENTRA_SECRET_ENCRYPTION_KEY");
        var decryptor = new AesGcmSecretEncryptor(
            Options.Create(new SecretEncryptionOptions { EncryptionKey = encryptionKey }),
            new MigrationHostEnvironment(),
            LoggerFactory.Create(_ => { }).CreateLogger<AesGcmSecretEncryptor>());

        var vaultOptions = Options.Create(new VaultClientOptions
        {
            Address                  = vaultAddr,
            AuthMode                 = VaultAuthMode.EnvironmentToken,
            EnvironmentTokenVariable = "ORQENTRA_MIGRATION_VAULT_TOKEN",
            KvMountPoint             = "secret",
        });
        var vaultClient = new VaultSharpClient(
            vaultOptions,
            new EnvironmentVariableVaultTokenProvider("ORQENTRA_MIGRATION_VAULT_TOKEN"),
            new SimpleHttpClientFactory());
        var vaultStore = new VaultSecretStore(vaultClient);

        var retirer = new LegacySecretRetirer(
            legacyRepo, decryptor, vaultStore, new PostgresLegacySecretDeleter(db), environment, logger);

        var report = await retirer.RunAsync(dryRun);

        Console.WriteLine(dryRun
            ? "-- legacy connector_secrets RETIREMENT (DRY RUN - nothing deleted) --"
            : "-- legacy connector_secrets RETIREMENT (DESTRUCTIVE) --");
        Console.WriteLine($"total_legacy_rows : {report.TotalLegacyRows}");
        Console.WriteLine($"verified_eligible : {report.EligibleCount}");
        Console.WriteLine($"retired           : {report.RetiredCount}");
        Console.WriteLine($"refused           : {report.RefusedCount}");
        foreach (var o in report.Outcomes)
            Console.WriteLine($"  org={o.OrganizationId} connector={o.ConnectorId} secret={o.SecretName} status={o.Status}");

        if (dryRun)
        {
            Console.WriteLine(report.AllVerified
                ? "All rows verified. Re-run with 'retire --yes' to delete them."
                : "One or more rows were REFUSED. Resolve them before retiring.");
        }

        // Non-zero when anything was refused, so an operator or CI notices.
        return report.RefusedCount > 0 ? 1 : 0;
    }

    // Minimal IHttpClientFactory: a fresh HttpClient per call (VaultSharp configures it on first
    // use). Mirrors the runtime factory behaviour without pulling in a DI container.
    private sealed class SimpleHttpClientFactory : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new();
    }

    private sealed class MigrationHostEnvironment : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = "Migration";
        public string ApplicationName { get; set; } = "orqentra-connector-secret-migration";
        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;
        public Microsoft.Extensions.FileProviders.IFileProvider ContentRootFileProvider { get; set; } =
            new Microsoft.Extensions.FileProviders.NullFileProvider();
    }

    // Preflight-only guards: prove at runtime that the read-only path never decrypts, contacts
    // Vault, or updates a reference. Any accidental use throws instead of doing real work.
    private sealed class UnavailableDecryptor : ISecretEncryptor
    {
        public string Encrypt(string plainText) => throw new InvalidOperationException("preflight is read-only");
        public string Decrypt(string cipherText) => throw new InvalidOperationException("preflight is read-only");
    }

    private sealed class UnavailableSecretStore : ISecretStore
    {
        public Task StoreSecretAsync(CredentialReference r, string n, string v, CancellationToken ct = default)
            => throw new InvalidOperationException("preflight is read-only");
        public Task<string?> GetSecretAsync(CredentialReference r, string n, CancellationToken ct = default)
            => throw new InvalidOperationException("preflight is read-only");
        public Task<bool> HasSecretAsync(CredentialReference r, string n, CancellationToken ct = default)
            => throw new InvalidOperationException("preflight is read-only");
        public Task ApplySecretChangesAsync(
            CredentialReference r, IReadOnlyList<SecretFieldChange> changes, CancellationToken ct = default)
            => throw new InvalidOperationException("preflight is read-only");
        public Task<IReadOnlySet<string>> GetConfiguredSecretKeysAsync(
            CredentialReference r, CancellationToken ct = default)
            => throw new InvalidOperationException("preflight is read-only");
    }

    private sealed class UnavailableReferenceUpdater : IConnectorReferenceUpdater
    {
        public Task<bool> TryUpdateAsync(Guid o, Guid c, string e, string canon, CancellationToken ct)
            => throw new InvalidOperationException("preflight is read-only");
    }
}
