using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Logging;
using OrqentraApi.Secrets;
using OrqentraTools.ConnectorSecretMigration.Legacy;

namespace OrqentraTools.ConnectorSecretMigration;

/// <summary>
/// One-time, idempotent, fail-closed migrator: connector_secrets (PostgreSQL, AES-GCM) → Vault
/// KV v2, then converts connectors.credential_ref to canonical. Never deletes or modifies
/// connector_secrets. Never logs, returns, or embeds any secret value, fingerprint, token, key, or
/// connection string — only structural identifiers and statuses.
///
/// Strict per-row ordering (Vault and PostgreSQL are NOT one transaction):
///   PostgreSQL legacy read → decrypt in memory → Vault existence/read check →
///   Vault write when needed → Vault read-back → in-memory fingerprint verification →
///   PostgreSQL credential_ref transaction.
/// </summary>
public sealed class ConnectorSecretMigrator
{
    private readonly ILegacySecretRepository _legacy;
    private readonly ISecretEncryptor _legacyDecryptor;
    private readonly ISecretStore _vaultStore;          // canonical-only VaultSecretStore (migration identity)
    private readonly IConnectorReferenceUpdater _refUpdater;
    private readonly string _environment;
    private readonly ILogger _logger;

    // Ephemeral per-run HMAC key: fingerprints are non-reversible AND unstable across runs, so a
    // fingerprint can never act as a stable oracle for a secret. Kept in memory, never logged.
    private readonly byte[] _fingerprintKey = RandomNumberGenerator.GetBytes(32);

    public ConnectorSecretMigrator(
        ILegacySecretRepository legacy,
        ISecretEncryptor legacyDecryptor,
        ISecretStore vaultStore,
        IConnectorReferenceUpdater refUpdater,
        string environment,
        ILogger logger)
    {
        if (!CredentialReference.IsValidEnvironment(environment))
            throw new ArgumentException(
                $"environment '{environment}' is not approved; must be one of " +
                string.Join(", ", CredentialReference.ValidEnvironments) + ".", nameof(environment));

        _legacy          = legacy;
        _legacyDecryptor = legacyDecryptor;
        _vaultStore      = vaultStore;
        _refUpdater      = refUpdater;
        _environment     = environment;
        _logger          = logger;
    }

    public async Task<MigrationReport> MigrateAsync(CancellationToken ct = default)
    {
        var rows = await _legacy.ListLegacySecretsAsync(ct);
        var outcomes = new List<MigrationOutcome>(rows.Count);
        foreach (var row in rows)
            outcomes.Add(await MigrateRowAsync(row, ct));

        var affectedConnectors = outcomes
            .Where(o => o.Status is MigrationStatus.Migrated or MigrationStatus.AlreadyVerified)
            .Select(o => o.ConnectorId)
            .Distinct()
            .Count();

        var report = new MigrationReport
        {
            TotalLegacyRows        = rows.Count,
            AffectedConnectorCount = affectedConnectors,
            Outcomes               = outcomes,
        };

        _logger.LogInformation(
            "Migration complete: total_rows={Total} affected_connectors={Affected} " +
            "migrated={Migrated} already_verified={Already} skipped_missing_connector={Skipped} " +
            "invalid_reference={Invalid} vault_conflict={Conflict} failed_decryption={FDec} " +
            "failed_vault_read={FRead} failed_vault_write={FWrite} failed_verification={FVer} " +
            "failed_reference_update={FRef}",
            report.TotalLegacyRows, report.AffectedConnectorCount,
            report.CountOf(MigrationStatus.Migrated), report.CountOf(MigrationStatus.AlreadyVerified),
            report.CountOf(MigrationStatus.SkippedMissingConnector), report.CountOf(MigrationStatus.InvalidReference),
            report.CountOf(MigrationStatus.VaultConflict), report.CountOf(MigrationStatus.FailedDecryption),
            report.CountOf(MigrationStatus.FailedVaultRead), report.CountOf(MigrationStatus.FailedVaultWrite),
            report.CountOf(MigrationStatus.FailedVerification), report.CountOf(MigrationStatus.FailedReferenceUpdate));

        return report;
    }

    /// <summary>
    /// Read-only classification of migratability against the real database. NEVER reads
    /// encrypted_value, never decrypts, never contacts Vault, never writes credential_ref.
    /// </summary>
    public async Task<PreflightReport> PreflightAsync(CancellationToken ct = default)
    {
        var raw = await _legacy.ListPreflightRowsAsync(ct);
        var rows = new List<PreflightRow>(raw.Count);
        foreach (var r in raw)
        {
            var cls = r.MatchingConnectorExists
                ? ReferenceClassifier.Classify(r.CredentialRef, _environment, r.OrganizationId, r.ConnectorId)
                : ReferenceClassification.Empty;
            var migratable = r.MatchingConnectorExists && cls != ReferenceClassification.Invalid;
            rows.Add(new PreflightRow(
                r.OrganizationId, r.ConnectorId, r.SecretName, r.MatchingConnectorExists, cls, migratable));
        }

        return new PreflightReport
        {
            TotalLegacyRows         = rows.Count,
            Rows                    = rows,
            AffectedOrganizationIds = rows.Select(r => r.OrganizationId).ToHashSet(),
            AffectedConnectorIds    = rows.Select(r => r.ConnectorId).ToHashSet(),
        };
    }

    private async Task<MigrationOutcome> MigrateRowAsync(LegacySecretRow row, CancellationToken ct)
    {
        var org  = row.OrganizationId;
        var conn = row.ConnectorId;
        var name = row.SecretName;

        MigrationOutcome Emit(ReferenceClassification prev, ReferenceClassification result, MigrationStatus status)
        {
            // Structural metadata only — no secret, ciphertext, fingerprint, token, key, or DSN.
            _logger.LogInformation(
                "row org={Org} connector={Connector} secret={Secret} prev_ref={Prev} result_ref={Result} status={Status}",
                org, conn, name, prev, result, status);
            return new MigrationOutcome(org, conn, name, prev, result, status);
        }

        // 1. Load connector metadata.
        var info = await _legacy.GetConnectorRefAsync(org, conn, ct);
        if (info is null)
            return Emit(ReferenceClassification.Empty, ReferenceClassification.Empty, MigrationStatus.SkippedMissingConnector);

        var prevClass = ReferenceClassifier.Classify(info.CredentialRef, _environment, org, conn);
        if (prevClass == ReferenceClassification.Invalid)
            return Emit(prevClass, prevClass, MigrationStatus.InvalidReference); // fail closed

        CredentialReference canonical;
        try
        {
            canonical = CredentialReference.Create(_environment, org, conn);
        }
        catch (CredentialReferenceException)
        {
            return Emit(prevClass, ReferenceClassification.Invalid, MigrationStatus.InvalidReference);
        }

        // 2. Decrypt the legacy value in memory.
        string plaintext;
        try
        {
            plaintext = _legacyDecryptor.Decrypt(row.EncryptedValue);
        }
        catch
        {
            return Emit(prevClass, prevClass, MigrationStatus.FailedDecryption);
        }
        var sourceFingerprint = Fingerprint(plaintext);

        // 3-4. Vault existence / read check.
        string? existing;
        try
        {
            existing = await _vaultStore.GetSecretAsync(canonical, name, ct);
        }
        catch (VaultSecretStoreException)
        {
            return Emit(prevClass, prevClass, MigrationStatus.FailedVaultRead);
        }

        if (existing is not null)
        {
            // 5-6. Vault already holds a value at the canonical path.
            if (!ConstantTimeEquals(Fingerprint(existing), sourceFingerprint))
                return Emit(prevClass, prevClass, MigrationStatus.VaultConflict); // different → fail closed, no overwrite

            // Identical: classify as already_verified; do not overwrite. Ensure credential_ref is
            // canonical (this is the retry-safe completion of a prior failed_reference_update).
            if (prevClass != ReferenceClassification.Canonical
                && !await TryConvertRefAsync(org, conn, info.CredentialRef, canonical, ct))
                return Emit(prevClass, prevClass, MigrationStatus.FailedReferenceUpdate);

            return Emit(prevClass, ReferenceClassification.Canonical, MigrationStatus.AlreadyVerified);
        }

        // 7. Vault has no value → write through the approved store.
        try
        {
            await _vaultStore.StoreSecretAsync(canonical, name, plaintext, ct);
        }
        catch (VaultSecretStoreException)
        {
            return Emit(prevClass, prevClass, MigrationStatus.FailedVaultWrite);
        }

        // Read it back and verify source vs destination in memory.
        string? readBack;
        try
        {
            readBack = await _vaultStore.GetSecretAsync(canonical, name, ct);
        }
        catch (VaultSecretStoreException)
        {
            return Emit(prevClass, prevClass, MigrationStatus.FailedVaultRead);
        }
        if (readBack is null || !ConstantTimeEquals(Fingerprint(readBack), sourceFingerprint))
            return Emit(prevClass, prevClass, MigrationStatus.FailedVerification);

        // 8. Only after successful verification: convert credential_ref in a narrow transaction.
        if (prevClass != ReferenceClassification.Canonical
            && !await TryConvertRefAsync(org, conn, info.CredentialRef, canonical, ct))
            return Emit(prevClass, prevClass, MigrationStatus.FailedReferenceUpdate);

        // 9. connector_secrets is left entirely untouched (Phase D concern).
        return Emit(prevClass, ReferenceClassification.Canonical, MigrationStatus.Migrated);
    }

    private async Task<bool> TryConvertRefAsync(
        Guid org, Guid conn, string expectedCurrentRef, CredentialReference canonical, CancellationToken ct)
    {
        try
        {
            return await _refUpdater.TryUpdateAsync(org, conn, expectedCurrentRef, canonical.ToString(), ct);
        }
        catch
        {
            return false; // any DB error → treated by caller as failed_reference_update (retry-safe)
        }
    }

    private byte[] Fingerprint(string value) =>
        HMACSHA256.HashData(_fingerprintKey, Encoding.UTF8.GetBytes(value));

    private static bool ConstantTimeEquals(byte[] a, byte[] b) =>
        CryptographicOperations.FixedTimeEquals(a, b);
}
