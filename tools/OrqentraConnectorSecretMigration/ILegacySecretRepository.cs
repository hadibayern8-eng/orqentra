namespace OrqentraTools.ConnectorSecretMigration;

/// <summary>One legacy connector_secrets row, including ciphertext. Used only by the migration path.</summary>
public sealed record LegacySecretRow(
    Guid OrganizationId,
    Guid ConnectorId,
    string SecretName,
    string EncryptedValue,
    string EncryptionVersion);

/// <summary>The credential_ref currently stored on a connector, plus whether the connector exists.</summary>
public sealed record ConnectorRefInfo(bool Exists, string CredentialRef);

/// <summary>One read-only preflight row — connector_secrets identity + connector ref, NO ciphertext.</summary>
public sealed record PreflightRawRow(
    Guid OrganizationId,
    Guid ConnectorId,
    string SecretName,
    bool MatchingConnectorExists,
    string CredentialRef);

/// <summary>
/// Read/verify access to the legacy connector_secrets store and the connectors table. The
/// migration utility owns all writes to <c>connectors.credential_ref</c> through
/// <see cref="IConnectorReferenceUpdater"/>; this repository never mutates
/// <c>connector_secrets</c> and never returns ciphertext from the preflight path.
/// </summary>
public interface ILegacySecretRepository
{
    /// <summary>Every connector_secrets row, including ciphertext. Migration path only.</summary>
    Task<IReadOnlyList<LegacySecretRow>> ListLegacySecretsAsync(CancellationToken ct);

    /// <summary>The connector's stored credential_ref and existence — read only.</summary>
    Task<ConnectorRefInfo?> GetConnectorRefAsync(Guid organizationId, Guid connectorId, CancellationToken ct);

    /// <summary>
    /// Read-only preflight rows. NEVER selects <c>encrypted_value</c>. Used against the real local
    /// database to classify migratability without decrypting or touching any secret.
    /// </summary>
    Task<IReadOnlyList<PreflightRawRow>> ListPreflightRowsAsync(CancellationToken ct);
}
