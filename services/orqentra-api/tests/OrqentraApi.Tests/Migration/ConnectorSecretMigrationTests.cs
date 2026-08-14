using System.Security.Cryptography;
using FluentAssertions;
using Microsoft.Extensions.Options;
using OrqentraApi.Secrets;
using OrqentraTools.ConnectorSecretMigration.Legacy;
using OrqentraTools.ConnectorSecretMigration;

namespace OrqentraApi.Tests.Migration;

/// <summary>
/// Phase B migration tests. Core paths (migrate/idempotent/conflict/legacy/empty/invalid/identity/
/// no-plaintext) run against a real disposable PostgreSQL + real disposable Vault. Fault-injection
/// paths (decrypt/vault-read/vault-write/verification/ref-update failures) use the real disposable
/// PostgreSQL with an injected fake Vault so each failure is deterministic.
///
/// PostgresSecretStore remains the runtime store throughout — see
/// <c>RuntimeSecretStoreRegistrationTests</c>.
/// </summary>
public sealed class ConnectorSecretMigrationTests
{
    private const string Env = "development";
    private const string ApiKey = "api_key";

    private static string NewKey() => Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));

    private static VaultSecretStore BuildRealVaultStore()
    {
        // Defense in depth: refuse if pointed at the durable local-development Vault.
        OrqentraApi.Tests.Secrets.PersistentVaultGuard.EnsureNotPersistent(MigrationHarnessEnvironment.VaultAddress);
        var opts = Options.Create(new VaultClientOptions
        {
            Address                  = MigrationHarnessEnvironment.VaultAddress!,
            AuthMode                 = VaultAuthMode.EnvironmentToken,
            EnvironmentTokenVariable = "ORQENTRA_MIGRATION_VAULT_TOKEN",
            KvMountPoint             = "secret",
        });
        var client = new VaultSharpClient(
            opts, new EnvironmentVariableVaultTokenProvider("ORQENTRA_MIGRATION_VAULT_TOKEN"),
            new FreshHttpClientFactory());
        return new VaultSecretStore(client);
    }

    private static ConnectorSecretMigrator BuildMigrator(
        string adminCs, ISecretStore vaultStore, ISecretEncryptor decryptor,
        IConnectorReferenceUpdater? updater = null, RecordingLogger<ConnectorSecretMigrator>? logger = null) =>
        new(new PostgresLegacySecretRepository(adminCs),
            decryptor, vaultStore,
            updater ?? new PostgresConnectorReferenceUpdater(adminCs),
            Env, logger ?? new RecordingLogger<ConnectorSecretMigrator>());

    private static string LegacyRef(Guid org) => $"vault:secret/orqentra/{org}/connectors/odoo";
    private static string CanonicalRef(Guid org, Guid conn) =>
        CredentialReference.Create(Env, org, conn).ToString();

    // ── Real Postgres + real Vault ────────────────────────────────────────────

    [RequiresMigrationVaultFact]
    public async Task Migrate_LegacyRow_MigratesAndConvertsReference()
    {
        var adminCs = MigrationHarnessEnvironment.AdminConnectionString!;
        var org = MigrationDb.SeedOrg;
        var connectorId = Guid.NewGuid();
        var key = NewKey();
        var enc = MigrationDb.BuildEncryptor(key);
        const string plaintext = "odoo-api-key-legacy-001";

        await MigrationDb.EnsureOrgAsync(adminCs, org);
        await MigrationDb.SeedConnectorAsync(adminCs, org, connectorId, LegacyRef(org));
        await MigrationDb.SeedConnectorSecretAsync(adminCs, org, connectorId, ApiKey, enc.Encrypt(plaintext));

        try
        {
            var vault = BuildRealVaultStore();
            var report = await BuildMigrator(adminCs, vault, enc).MigrateAsync();

            var outcome = report.Outcomes.Single(o => o.ConnectorId == connectorId);
            outcome.Status.Should().Be(MigrationStatus.Migrated);
            outcome.PreviousReferenceClass.Should().Be(ReferenceClassification.Legacy);
            outcome.ResultingReferenceClass.Should().Be(ReferenceClassification.Canonical);

            // credential_ref converted only after Vault verification: ref canonical AND Vault holds value.
            (await MigrationDb.GetCredentialRefAsync(adminCs, org, connectorId))
                .Should().Be(CanonicalRef(org, connectorId));
            (await vault.GetSecretAsync(CredentialReference.Create(Env, org, connectorId), ApiKey))
                .Should().Be(plaintext);
        }
        finally { await MigrationDb.CleanupAsync(adminCs, org, connectorId); }
    }

    [RequiresMigrationVaultFact]
    public async Task Migrate_LeavesConnectorSecretsRowUnchanged()
    {
        var adminCs = MigrationHarnessEnvironment.AdminConnectionString!;
        var org = MigrationDb.SeedOrg;
        var connectorId = Guid.NewGuid();
        var enc = MigrationDb.BuildEncryptor(NewKey());
        var cipher = enc.Encrypt("odoo-api-key-unchanged-002");

        await MigrationDb.EnsureOrgAsync(adminCs, org);
        await MigrationDb.SeedConnectorAsync(adminCs, org, connectorId, LegacyRef(org));
        await MigrationDb.SeedConnectorSecretAsync(adminCs, org, connectorId, ApiKey, cipher);

        try
        {
            await BuildMigrator(adminCs, BuildRealVaultStore(), enc).MigrateAsync();

            // connector_secrets row must be byte-for-byte unchanged (Phase B never touches it).
            (await MigrationDb.GetCipherAsync(adminCs, org, connectorId, ApiKey)).Should().Be(cipher);
        }
        finally { await MigrationDb.CleanupAsync(adminCs, org, connectorId); }
    }

    [RequiresMigrationVaultFact]
    public async Task Migrate_SecondRun_IsIdempotent_AlreadyVerified()
    {
        var adminCs = MigrationHarnessEnvironment.AdminConnectionString!;
        var org = MigrationDb.SeedOrg;
        var connectorId = Guid.NewGuid();
        var enc = MigrationDb.BuildEncryptor(NewKey());
        var cipher = enc.Encrypt("odoo-api-key-idem-003");

        await MigrationDb.EnsureOrgAsync(adminCs, org);
        await MigrationDb.SeedConnectorAsync(adminCs, org, connectorId, LegacyRef(org));
        await MigrationDb.SeedConnectorSecretAsync(adminCs, org, connectorId, ApiKey, cipher);

        try
        {
            var vault = BuildRealVaultStore();
            (await BuildMigrator(adminCs, vault, enc).MigrateAsync())
                .Outcomes.Single(o => o.ConnectorId == connectorId).Status
                .Should().Be(MigrationStatus.Migrated);

            var second = await BuildMigrator(adminCs, vault, enc).MigrateAsync();
            second.Outcomes.Single(o => o.ConnectorId == connectorId).Status
                .Should().Be(MigrationStatus.AlreadyVerified);

            (await MigrationDb.GetCredentialRefAsync(adminCs, org, connectorId))
                .Should().Be(CanonicalRef(org, connectorId));
            (await MigrationDb.GetCipherAsync(adminCs, org, connectorId, ApiKey)).Should().Be(cipher);
        }
        finally { await MigrationDb.CleanupAsync(adminCs, org, connectorId); }
    }

    [RequiresMigrationVaultFact]
    public async Task Migrate_IdenticalExistingVaultValue_AlreadyVerified_NoOverwrite()
    {
        var adminCs = MigrationHarnessEnvironment.AdminConnectionString!;
        var org = MigrationDb.SeedOrg;
        var connectorId = Guid.NewGuid();
        var enc = MigrationDb.BuildEncryptor(NewKey());
        const string plaintext = "odoo-api-key-identical-004";

        await MigrationDb.EnsureOrgAsync(adminCs, org);
        await MigrationDb.SeedConnectorAsync(adminCs, org, connectorId, LegacyRef(org));
        await MigrationDb.SeedConnectorSecretAsync(adminCs, org, connectorId, ApiKey, enc.Encrypt(plaintext));

        try
        {
            var vault = BuildRealVaultStore();
            // Pre-place the identical credential in Vault at the canonical path.
            await vault.StoreSecretAsync(CredentialReference.Create(Env, org, connectorId), ApiKey, plaintext);

            var outcome = (await BuildMigrator(adminCs, vault, enc).MigrateAsync())
                .Outcomes.Single(o => o.ConnectorId == connectorId);

            outcome.Status.Should().Be(MigrationStatus.AlreadyVerified);
            (await MigrationDb.GetCredentialRefAsync(adminCs, org, connectorId))
                .Should().Be(CanonicalRef(org, connectorId));
        }
        finally { await MigrationDb.CleanupAsync(adminCs, org, connectorId); }
    }

    [RequiresMigrationVaultFact]
    public async Task Migrate_DifferentExistingVaultValue_VaultConflict_NoOverwrite_NoRefChange()
    {
        var adminCs = MigrationHarnessEnvironment.AdminConnectionString!;
        var org = MigrationDb.SeedOrg;
        var connectorId = Guid.NewGuid();
        var enc = MigrationDb.BuildEncryptor(NewKey());
        const string legacyPlain = "odoo-api-key-source-005";
        const string vaultPlain  = "a-different-credential-005";

        await MigrationDb.EnsureOrgAsync(adminCs, org);
        await MigrationDb.SeedConnectorAsync(adminCs, org, connectorId, LegacyRef(org));
        await MigrationDb.SeedConnectorSecretAsync(adminCs, org, connectorId, ApiKey, enc.Encrypt(legacyPlain));

        try
        {
            var vault = BuildRealVaultStore();
            var canonical = CredentialReference.Create(Env, org, connectorId);
            await vault.StoreSecretAsync(canonical, ApiKey, vaultPlain); // different value already present

            var outcome = (await BuildMigrator(adminCs, vault, enc).MigrateAsync())
                .Outcomes.Single(o => o.ConnectorId == connectorId);

            outcome.Status.Should().Be(MigrationStatus.VaultConflict);
            // Fail closed: credential_ref unchanged and the Vault value not overwritten.
            (await MigrationDb.GetCredentialRefAsync(adminCs, org, connectorId)).Should().Be(LegacyRef(org));
            (await vault.GetSecretAsync(canonical, ApiKey)).Should().Be(vaultPlain);
        }
        finally { await MigrationDb.CleanupAsync(adminCs, org, connectorId); }
    }

    [RequiresMigrationVaultFact]
    public async Task Migrate_EmptyReference_Migrates()
    {
        var adminCs = MigrationHarnessEnvironment.AdminConnectionString!;
        var org = MigrationDb.SeedOrg;
        var connectorId = Guid.NewGuid();
        var enc = MigrationDb.BuildEncryptor(NewKey());

        await MigrationDb.EnsureOrgAsync(adminCs, org);
        await MigrationDb.SeedConnectorAsync(adminCs, org, connectorId, ""); // empty credential_ref
        await MigrationDb.SeedConnectorSecretAsync(adminCs, org, connectorId, ApiKey, enc.Encrypt("odoo-key-empty-006"));

        try
        {
            var outcome = (await BuildMigrator(adminCs, BuildRealVaultStore(), enc).MigrateAsync())
                .Outcomes.Single(o => o.ConnectorId == connectorId);

            outcome.PreviousReferenceClass.Should().Be(ReferenceClassification.Empty);
            outcome.Status.Should().Be(MigrationStatus.Migrated);
            (await MigrationDb.GetCredentialRefAsync(adminCs, org, connectorId))
                .Should().Be(CanonicalRef(org, connectorId));
        }
        finally { await MigrationDb.CleanupAsync(adminCs, org, connectorId); }
    }

    [RequiresMigrationVaultFact]
    public async Task Migrate_InvalidReference_Rejected_NoChanges()
    {
        var adminCs = MigrationHarnessEnvironment.AdminConnectionString!;
        var org = MigrationDb.SeedOrg;
        var connectorId = Guid.NewGuid();
        var enc = MigrationDb.BuildEncryptor(NewKey());
        // Canonical-shaped ref pointing at a DIFFERENT connector id → mismatch → invalid.
        var mismatchedRef = CredentialReference.Create(Env, org, Guid.NewGuid()).ToString();

        await MigrationDb.EnsureOrgAsync(adminCs, org);
        await MigrationDb.SeedConnectorAsync(adminCs, org, connectorId, mismatchedRef);
        await MigrationDb.SeedConnectorSecretAsync(adminCs, org, connectorId, ApiKey, enc.Encrypt("odoo-key-invalid-007"));

        try
        {
            var outcome = (await BuildMigrator(adminCs, BuildRealVaultStore(), enc).MigrateAsync())
                .Outcomes.Single(o => o.ConnectorId == connectorId);

            outcome.Status.Should().Be(MigrationStatus.InvalidReference);
            (await MigrationDb.GetCredentialRefAsync(adminCs, org, connectorId)).Should().Be(mismatchedRef);
        }
        finally { await MigrationDb.CleanupAsync(adminCs, org, connectorId); }
    }

    [RequiresMigrationVaultFact]
    public async Task MigrationIdentity_CannotWriteProhibitedEnvironmentPath()
    {
        // The migration token policy is scoped to the 'development' segment only. A canonical
        // reference in another environment resolves to a Vault path the token cannot write.
        var vault = BuildRealVaultStore();
        var prohibited = CredentialReference.Create("staging", Guid.NewGuid(), Guid.NewGuid());

        Func<Task> act = () => vault.StoreSecretAsync(prohibited, ApiKey, "should-be-denied");

        await act.Should().ThrowAsync<VaultSecretStoreException>(
            "the migration identity must be denied on any path outside its scoped environment");
    }

    [RequiresMigrationVaultFact]
    public async Task Migrate_LogsAndReport_ContainNoSeededPlaintext()
    {
        var adminCs = MigrationHarnessEnvironment.AdminConnectionString!;
        var org = MigrationDb.SeedOrg;
        var connectorId = Guid.NewGuid();
        var enc = MigrationDb.BuildEncryptor(NewKey());
        const string plaintext = "PLAINTEXT-CANARY-8f3ac91b-008";

        await MigrationDb.EnsureOrgAsync(adminCs, org);
        await MigrationDb.SeedConnectorAsync(adminCs, org, connectorId, LegacyRef(org));
        await MigrationDb.SeedConnectorSecretAsync(adminCs, org, connectorId, ApiKey, enc.Encrypt(plaintext));

        try
        {
            var logger = new RecordingLogger<ConnectorSecretMigrator>();
            var report = await BuildMigrator(adminCs, BuildRealVaultStore(), enc, logger: logger).MigrateAsync();

            logger.Messages.Should().NotBeEmpty();
            logger.Messages.Any(m => m.Contains(plaintext)).Should().BeFalse("logs must never contain plaintext");
            report.Outcomes.Any(o => o.ToString().Contains(plaintext)).Should().BeFalse("outcomes must never contain plaintext");
        }
        finally { await MigrationDb.CleanupAsync(adminCs, org, connectorId); }
    }

    // ── Real Postgres + injected fake Vault (deterministic fault injection) ────

    [RequiresDisposableDbFact]
    public async Task Migrate_DecryptionFailure_NoVaultCall_NoRefChange()
    {
        var adminCs = MigrationHarnessEnvironment.AdminConnectionString!;
        var org = MigrationDb.SeedOrg;
        var connectorId = Guid.NewGuid();
        var enc = MigrationDb.BuildEncryptor(NewKey());
        var vault = new ConfigurableVaultStore();

        await MigrationDb.EnsureOrgAsync(adminCs, org);
        await MigrationDb.SeedConnectorAsync(adminCs, org, connectorId, LegacyRef(org));
        // Corrupt ciphertext → AES decryption throws.
        await MigrationDb.SeedConnectorSecretAsync(adminCs, org, connectorId, ApiKey, "v1:not-valid-base64!!!");

        try
        {
            var outcome = (await BuildMigrator(adminCs, vault, enc).MigrateAsync())
                .Outcomes.Single(o => o.ConnectorId == connectorId);

            outcome.Status.Should().Be(MigrationStatus.FailedDecryption);
            vault.GetCount.Should().Be(0, "decryption failure must occur before any Vault access");
            vault.StoreCount.Should().Be(0);
            (await MigrationDb.GetCredentialRefAsync(adminCs, org, connectorId)).Should().Be(LegacyRef(org));
        }
        finally { await MigrationDb.CleanupAsync(adminCs, org, connectorId); }
    }

    [RequiresDisposableDbFact]
    public async Task Migrate_VaultReadFailure_NoRefChange()
    {
        var adminCs = MigrationHarnessEnvironment.AdminConnectionString!;
        var org = MigrationDb.SeedOrg;
        var connectorId = Guid.NewGuid();
        var enc = MigrationDb.BuildEncryptor(NewKey());
        var vault = new ConfigurableVaultStore { ThrowOnGet = true };

        await MigrationDb.EnsureOrgAsync(adminCs, org);
        await MigrationDb.SeedConnectorAsync(adminCs, org, connectorId, LegacyRef(org));
        await MigrationDb.SeedConnectorSecretAsync(adminCs, org, connectorId, ApiKey, enc.Encrypt("k-009"));

        try
        {
            var outcome = (await BuildMigrator(adminCs, vault, enc).MigrateAsync())
                .Outcomes.Single(o => o.ConnectorId == connectorId);

            outcome.Status.Should().Be(MigrationStatus.FailedVaultRead);
            (await MigrationDb.GetCredentialRefAsync(adminCs, org, connectorId)).Should().Be(LegacyRef(org));
        }
        finally { await MigrationDb.CleanupAsync(adminCs, org, connectorId); }
    }

    [RequiresDisposableDbFact]
    public async Task Migrate_VaultWriteFailure_NoRefChange()
    {
        var adminCs = MigrationHarnessEnvironment.AdminConnectionString!;
        var org = MigrationDb.SeedOrg;
        var connectorId = Guid.NewGuid();
        var enc = MigrationDb.BuildEncryptor(NewKey());
        var vault = new ConfigurableVaultStore { ThrowOnStore = true };

        await MigrationDb.EnsureOrgAsync(adminCs, org);
        await MigrationDb.SeedConnectorAsync(adminCs, org, connectorId, LegacyRef(org));
        await MigrationDb.SeedConnectorSecretAsync(adminCs, org, connectorId, ApiKey, enc.Encrypt("k-010"));

        try
        {
            var outcome = (await BuildMigrator(adminCs, vault, enc).MigrateAsync())
                .Outcomes.Single(o => o.ConnectorId == connectorId);

            outcome.Status.Should().Be(MigrationStatus.FailedVaultWrite);
            (await MigrationDb.GetCredentialRefAsync(adminCs, org, connectorId)).Should().Be(LegacyRef(org));
        }
        finally { await MigrationDb.CleanupAsync(adminCs, org, connectorId); }
    }

    [RequiresDisposableDbFact]
    public async Task Migrate_ReadBackVerificationFailure_NoRefChange()
    {
        var adminCs = MigrationHarnessEnvironment.AdminConnectionString!;
        var org = MigrationDb.SeedOrg;
        var connectorId = Guid.NewGuid();
        var enc = MigrationDb.BuildEncryptor(NewKey());
        var vault = new ConfigurableVaultStore { TamperReadBack = true };

        await MigrationDb.EnsureOrgAsync(adminCs, org);
        await MigrationDb.SeedConnectorAsync(adminCs, org, connectorId, LegacyRef(org));
        await MigrationDb.SeedConnectorSecretAsync(adminCs, org, connectorId, ApiKey, enc.Encrypt("k-011"));

        try
        {
            var outcome = (await BuildMigrator(adminCs, vault, enc).MigrateAsync())
                .Outcomes.Single(o => o.ConnectorId == connectorId);

            outcome.Status.Should().Be(MigrationStatus.FailedVerification);
            (await MigrationDb.GetCredentialRefAsync(adminCs, org, connectorId)).Should().Be(LegacyRef(org));
        }
        finally { await MigrationDb.CleanupAsync(adminCs, org, connectorId); }
    }

    [RequiresDisposableDbFact]
    public async Task Migrate_ReferenceUpdateFailure_ThenRetrySucceeds()
    {
        var adminCs = MigrationHarnessEnvironment.AdminConnectionString!;
        var org = MigrationDb.SeedOrg;
        var connectorId = Guid.NewGuid();
        var enc = MigrationDb.BuildEncryptor(NewKey());
        var cipher = enc.Encrypt("odoo-key-retry-012");
        var vault = new ConfigurableVaultStore(); // persistent in-memory across both runs
        var updater = new FailOnceReferenceUpdater(new PostgresConnectorReferenceUpdater(adminCs));

        await MigrationDb.EnsureOrgAsync(adminCs, org);
        await MigrationDb.SeedConnectorAsync(adminCs, org, connectorId, LegacyRef(org));
        await MigrationDb.SeedConnectorSecretAsync(adminCs, org, connectorId, ApiKey, cipher);

        try
        {
            // Run 1: Vault write succeeds, but the credential_ref transaction fails.
            var first = (await BuildMigrator(adminCs, vault, enc, updater).MigrateAsync())
                .Outcomes.Single(o => o.ConnectorId == connectorId);
            first.Status.Should().Be(MigrationStatus.FailedReferenceUpdate);
            (await MigrationDb.GetCredentialRefAsync(adminCs, org, connectorId))
                .Should().Be(LegacyRef(org), "ref must be untouched when the transaction fails");
            (await MigrationDb.GetCipherAsync(adminCs, org, connectorId, ApiKey))
                .Should().Be(cipher, "connector_secrets must be untouched");

            // Run 2 (retry): Vault already holds identical value; updater now succeeds.
            var second = (await BuildMigrator(adminCs, vault, enc, updater).MigrateAsync())
                .Outcomes.Single(o => o.ConnectorId == connectorId);
            second.Status.Should().Be(MigrationStatus.AlreadyVerified);
            (await MigrationDb.GetCredentialRefAsync(adminCs, org, connectorId))
                .Should().Be(CanonicalRef(org, connectorId), "retry completes the conversion");
        }
        finally { await MigrationDb.CleanupAsync(adminCs, org, connectorId); }
    }

    [RequiresDisposableDbFact]
    public async Task Migrate_MissingConnector_Skipped()
    {
        var adminCs = MigrationHarnessEnvironment.AdminConnectionString!;
        var org = MigrationDb.SeedOrg;
        var connectorId = Guid.NewGuid();
        var enc = MigrationDb.BuildEncryptor(NewKey());
        var vault = new ConfigurableVaultStore();

        await MigrationDb.EnsureOrgAsync(adminCs, org);
        // connector_secrets row with NO matching connectors row.
        await MigrationDb.SeedConnectorSecretAsync(adminCs, org, connectorId, ApiKey, enc.Encrypt("orphan-013"));

        try
        {
            var outcome = (await BuildMigrator(adminCs, vault, enc).MigrateAsync())
                .Outcomes.Single(o => o.ConnectorId == connectorId);

            outcome.Status.Should().Be(MigrationStatus.SkippedMissingConnector);
            vault.StoreCount.Should().Be(0);
        }
        finally { await MigrationDb.CleanupAsync(adminCs, org, connectorId); }
    }
}
