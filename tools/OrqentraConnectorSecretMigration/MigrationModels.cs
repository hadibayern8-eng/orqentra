namespace OrqentraTools.ConnectorSecretMigration;

/// <summary>
/// Structural outcome of attempting to migrate one connector_secrets row. These are the ONLY
/// statuses the utility may report. None of them carries secret-bearing data.
/// </summary>
public enum MigrationStatus
{
    /// <summary>Written to Vault, read back, verified in memory, and credential_ref converted.</summary>
    Migrated,

    /// <summary>Vault already held the identical credential; verified in memory; not overwritten.</summary>
    AlreadyVerified,

    /// <summary>No matching connector row exists for this secret; nothing done.</summary>
    SkippedMissingConnector,

    /// <summary>The legacy ciphertext could not be decrypted (bad key/format/tamper).</summary>
    FailedDecryption,

    /// <summary>A Vault read (existence check or read-back) failed with an error.</summary>
    FailedVaultRead,

    /// <summary>The Vault write failed.</summary>
    FailedVaultWrite,

    /// <summary>Vault write succeeded but the read-back did not match the source in memory.</summary>
    FailedVerification,

    /// <summary>Vault verified, but the credential_ref transaction failed. Vault + connector_secrets untouched-by-this-step; safe to retry.</summary>
    FailedReferenceUpdate,

    /// <summary>The connector's credential_ref is malformed or mismatched (org/connector/env). Fail closed.</summary>
    InvalidReference,

    /// <summary>Vault already held a DIFFERENT credential at the canonical path. Fail closed; no overwrite; no ref change.</summary>
    VaultConflict,
}

/// <summary>
/// Classification of a connector's stored <c>credential_ref</c> relative to the trusted
/// (environment, organization, connector) triple. Carries no secret data.
/// </summary>
public enum ReferenceClassification
{
    Empty,
    Legacy,
    Canonical,
    Invalid,
}

/// <summary>
/// Per-row structural result. Contains only identifiers and classifications — never a plaintext
/// value, ciphertext, fingerprint, token, key, or connection string.
/// </summary>
public sealed record MigrationOutcome(
    Guid OrganizationId,
    Guid ConnectorId,
    string SecretName,
    ReferenceClassification PreviousReferenceClass,
    ReferenceClassification ResultingReferenceClass,
    MigrationStatus Status);

/// <summary>
/// Aggregate structural report for a migration run. Only counts and per-row identifiers/statuses.
/// </summary>
public sealed class MigrationReport
{
    public int TotalLegacyRows { get; init; }
    public int AffectedConnectorCount { get; init; }
    public IReadOnlyList<MigrationOutcome> Outcomes { get; init; } = [];

    public int CountOf(MigrationStatus status) => Outcomes.Count(o => o.Status == status);

    public IReadOnlyDictionary<MigrationStatus, int> StatusCounts() =>
        Outcomes.GroupBy(o => o.Status).ToDictionary(g => g.Key, g => g.Count());
}

/// <summary>
/// Read-only preflight classification for one connector_secrets row. NEVER carries encrypted_value.
/// </summary>
public sealed record PreflightRow(
    Guid OrganizationId,
    Guid ConnectorId,
    string SecretName,
    bool MatchingConnectorExists,
    ReferenceClassification CredentialRefClass,
    bool StructurallyMigratable);

/// <summary>Aggregate read-only preflight report. No secret-bearing data.</summary>
public sealed class PreflightReport
{
    public int TotalLegacyRows { get; init; }
    public IReadOnlyList<PreflightRow> Rows { get; init; } = [];
    public IReadOnlySet<Guid> AffectedOrganizationIds { get; init; } = new HashSet<Guid>();
    public IReadOnlySet<Guid> AffectedConnectorIds { get; init; } = new HashSet<Guid>();
    public int StructurallyMigratableCount => Rows.Count(r => r.StructurallyMigratable);
}
