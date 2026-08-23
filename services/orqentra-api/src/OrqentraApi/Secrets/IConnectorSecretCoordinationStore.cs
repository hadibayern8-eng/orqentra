namespace OrqentraApi.Secrets;

/// <summary>
/// The DEDICATED internal abstraction for secret-mutation coordination and recovery.
///
/// Deliberately separate from <see cref="ISecretStore"/>. These operations are not connector secret
/// access at all — they read a concurrency baseline, bind a mutation to a Vault version, and write
/// Orqentra's own coordination metadata. Keeping them off the ordinary secret contract means the
/// reserved namespace is unreachable from any caller that only knows about connector secrets, and
/// means the many ISecretStore test doubles do not have to model fencing they never exercise.
///
/// Implemented by <see cref="VaultSecretStore"/>; nothing here exposes a secret value, a Vault path
/// or a credential reference.
/// </summary>
public interface IConnectorSecretCoordinationStore
{
    /// <summary>
    /// The concurrency baseline a mutation must be CAS-bound to, read from Vault METADATA.
    ///
    /// Metadata rather than data, because they disagree in a way that matters: a soft-deleted latest
    /// version reads 404 on data while metadata still reports its version, and only that version is
    /// an accepted CAS value.
    /// </summary>
    Task<ConnectorSecretMutationBaseline> ReadMutationBaselineAsync(
        CredentialReference reference, CancellationToken ct = default);

    /// <summary>
    /// Applies every change AND the coordination token in ONE CAS-bound Vault operation, using the
    /// baseline the PostgreSQL marker was bound to — not a freshly re-read one, which would defeat
    /// the fence.
    /// </summary>
    Task ApplyConditionalSecretChangesAsync(
        CredentialReference reference,
        ConnectorSecretMutationBaseline baseline,
        IReadOnlyList<SecretFieldChange> changes,
        string coordinationToken,
        CancellationToken ct = default);

    /// <summary>
    /// Advances Vault away from <paramref name="baseline"/> by writing ONLY coordination metadata,
    /// which permanently invalidates any stale request still bound to that version. No connector
    /// secret is touched.
    /// </summary>
    Task FenceAsync(
        CredentialReference reference,
        ConnectorSecretMutationBaseline baseline,
        string fenceToken,
        CancellationToken ct = default);

    /// <summary>The coordination token, for recovery classification. Never a secret value.</summary>
    Task<string?> ReadCoordinationTokenAsync(
        CredentialReference reference, CancellationToken ct = default);
}
