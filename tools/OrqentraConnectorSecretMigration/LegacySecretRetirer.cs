using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Logging;
using OrqentraApi.Secrets;
using OrqentraTools.ConnectorSecretMigration.Legacy;

namespace OrqentraTools.ConnectorSecretMigration;

/// <summary>Per-row retirement outcome. Identifiers and reason codes only - never a value.</summary>
public enum RetirementStatus
{
    Eligible,              // all checks passed (dry-run stops here)
    Retired,               // verified AND deleted
    RefusedConnectorMissing,
    RefusedReferenceMissing,
    RefusedReferenceNotCanonical,
    RefusedReferenceInvalid,
    RefusedOwnershipMismatch,
    RefusedDecryptionFailed,
    RefusedVaultUnavailable,
    RefusedVaultSecretMissing,
    RefusedValueMismatch,
    RefusedDeleteAffectedRowCount,
}

public sealed record RetirementOutcome(
    Guid OrganizationId,
    Guid ConnectorId,
    string SecretName,
    RetirementStatus Status);

public sealed class RetirementReport
{
    public int TotalLegacyRows { get; init; }
    public IReadOnlyList<RetirementOutcome> Outcomes { get; init; } = [];
    public bool DryRun { get; init; }

    public int EligibleCount => Outcomes.Count(o => o.Status is RetirementStatus.Eligible or RetirementStatus.Retired);
    public int RetiredCount  => Outcomes.Count(o => o.Status == RetirementStatus.Retired);
    public int RefusedCount  => Outcomes.Count(o => o.Status.ToString().StartsWith("Refused", StringComparison.Ordinal));
    public bool AllVerified  => Outcomes.Count > 0 && RefusedCount == 0;
}

/// <summary>Deletes one verified legacy row by exact identity, inside a transaction.</summary>
public interface ILegacySecretDeleter
{
    /// <summary>
    /// Deletes exactly the row identified by (organization, connector, secret name).
    /// MUST run in a transaction and MUST roll back unless exactly one row was affected.
    /// Returns the number of rows actually deleted.
    /// </summary>
    Task<int> DeleteExactAsync(Guid organizationId, Guid connectorId, string secretName, CancellationToken ct);
}

/// <summary>
/// Phase D Step 3 operator retirement. Verifies that every legacy connector_secrets row is
/// genuinely redundant - the canonical Vault credential exists and is byte-identical - and only
/// then deletes it.
///
/// Design rules, all deliberate:
///   * ALL rows are validated BEFORE any deletion. One refusal aborts the whole run, so a set is
///     never partially retired.
///   * Comparison is fixed-time over raw bytes and happens purely in memory. No plaintext,
///     ciphertext, fingerprint, key or token is printed, returned or persisted.
///   * Every failure mode - missing connector, missing/invalid/non-canonical reference, ownership
///     mismatch, decryption failure, Vault unavailable, missing Vault secret, value mismatch -
///     fails CLOSED, leaving the legacy row untouched.
///   * Deletion targets an exact (org, connector, secret_name) identity and demands an affected
///     row count of exactly 1.
/// </summary>
public sealed class LegacySecretRetirer(
    ILegacySecretRepository legacyRepo,
    ISecretEncryptor decryptor,
    ISecretStore vaultStore,
    ILegacySecretDeleter deleter,
    string environment,
    ILogger logger)
{
    public async Task<RetirementReport> RunAsync(bool dryRun, CancellationToken ct = default)
    {
        var rows = await legacyRepo.ListLegacySecretsAsync(ct);
        var outcomes = new List<RetirementOutcome>();

        // ── Pass 1: validate every row. No deletion happens in this pass. ──
        var verified = new List<LegacySecretRow>();
        foreach (var row in rows)
        {
            var status = await VerifyAsync(row, ct);
            outcomes.Add(new RetirementOutcome(row.OrganizationId, row.ConnectorId, row.SecretName, status));
            if (status == RetirementStatus.Eligible) verified.Add(row);

            logger.LogInformation(
                "retire: org={Org} connector={Connector} secret={Secret} status={Status}",
                row.OrganizationId, row.ConnectorId, row.SecretName, status);
        }

        var anyRefused = outcomes.Any(o => o.Status != RetirementStatus.Eligible);

        // All-or-nothing: refuse to delete anything if any row failed verification.
        if (dryRun || anyRefused)
        {
            if (anyRefused && !dryRun)
            {
                logger.LogError(
                    "retire: {Refused} row(s) failed verification - NOTHING was deleted. " +
                    "Resolve the refusals before retrying.", outcomes.Count(o => o.Status != RetirementStatus.Eligible));
            }
            return new RetirementReport { TotalLegacyRows = rows.Count, Outcomes = outcomes, DryRun = dryRun };
        }

        // ── Pass 2: delete only fully verified rows, one exact identity at a time. ──
        var final = new List<RetirementOutcome>();
        foreach (var row in verified)
        {
            int affected;
            try
            {
                affected = await deleter.DeleteExactAsync(row.OrganizationId, row.ConnectorId, row.SecretName, ct);
            }
            catch (Exception ex)
            {
                logger.LogError("retire: delete failed for org={Org} connector={Connector} secret={Secret}: {Type}",
                    row.OrganizationId, row.ConnectorId, row.SecretName, ex.GetType().Name);
                final.Add(new RetirementOutcome(row.OrganizationId, row.ConnectorId, row.SecretName,
                    RetirementStatus.RefusedDeleteAffectedRowCount));
                continue;
            }

            var status = affected == 1
                ? RetirementStatus.Retired
                : RetirementStatus.RefusedDeleteAffectedRowCount;

            if (status != RetirementStatus.Retired)
            {
                logger.LogError("retire: unexpected affected row count {Affected} for org={Org} connector={Connector}" +
                                " secret={Secret} - transaction rolled back.",
                    affected, row.OrganizationId, row.ConnectorId, row.SecretName);
            }

            final.Add(new RetirementOutcome(row.OrganizationId, row.ConnectorId, row.SecretName, status));
            logger.LogInformation("retire: org={Org} connector={Connector} secret={Secret} status={Status}",
                row.OrganizationId, row.ConnectorId, row.SecretName, status);
        }

        return new RetirementReport { TotalLegacyRows = rows.Count, Outcomes = final, DryRun = false };
    }

    /// <summary>All safety checks for one row. Returns Eligible only when every one passes.</summary>
    private async Task<RetirementStatus> VerifyAsync(LegacySecretRow row, CancellationToken ct)
    {
        // 1-3. Owning connector must exist, under the same organization.
        ConnectorRefInfo? info;
        try { info = await legacyRepo.GetConnectorRefAsync(row.OrganizationId, row.ConnectorId, ct); }
        catch { return RetirementStatus.RefusedOwnershipMismatch; }

        if (info is null || !info.Exists) return RetirementStatus.RefusedConnectorMissing;
        if (string.IsNullOrWhiteSpace(info.CredentialRef)) return RetirementStatus.RefusedReferenceMissing;

        // 4. Must be the canonical shape - a legacy-shaped ref is NOT acceptable for retirement.
        if (CredentialReference.IsLegacyOdooReference(info.CredentialRef))
            return RetirementStatus.RefusedReferenceNotCanonical;

        // 5. Canonical reference must validate against environment + org + connector.
        CredentialReference reference;
        try
        {
            reference = CredentialReference.Parse(info.CredentialRef, environment, row.OrganizationId, row.ConnectorId);
        }
        catch (CredentialReferenceException) { return RetirementStatus.RefusedReferenceInvalid; }

        // 6. Decrypt the legacy value using the isolated migration AES implementation.
        string legacyPlain;
        try { legacyPlain = decryptor.Decrypt(row.EncryptedValue); }
        catch { return RetirementStatus.RefusedDecryptionFailed; }

        // 7-8. Read the same field from Vault with the migration identity.
        string? vaultPlain;
        try { vaultPlain = await vaultStore.GetSecretAsync(reference, row.SecretName, ct); }
        catch { return RetirementStatus.RefusedVaultUnavailable; }

        if (vaultPlain is null) return RetirementStatus.RefusedVaultSecretMissing;

        // 9. Fixed-time byte comparison, entirely in memory. Neither value is printed, returned
        //    or persisted; the temporary buffers are cleared immediately afterwards.
        var legacyBytes = Encoding.UTF8.GetBytes(legacyPlain);
        var vaultBytes  = Encoding.UTF8.GetBytes(vaultPlain);
        bool equal;
        try
        {
            equal = legacyBytes.Length == vaultBytes.Length &&
                    CryptographicOperations.FixedTimeEquals(legacyBytes, vaultBytes);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(legacyBytes);
            CryptographicOperations.ZeroMemory(vaultBytes);
        }

        return equal ? RetirementStatus.Eligible : RetirementStatus.RefusedValueMismatch;
    }
}
