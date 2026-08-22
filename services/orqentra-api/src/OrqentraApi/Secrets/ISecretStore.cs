namespace OrqentraApi.Secrets;

/// <summary>
/// Generic persistent secret store. The only implementation in the API is Vault-backed; tests use
/// an in-memory double.
///
/// Every operation takes a <see cref="CredentialReference"/> — never raw organization/connector
/// strings. The reference must already be validated by the caller (see
/// <see cref="CredentialReferenceResolver"/>) before being passed here; implementations must not
/// attempt to reconstruct or re-derive a path from anything other than the given reference.
///
/// THERE IS NO DELETE OPERATION, AND THAT IS DELIBERATE.
///
/// A field-scoped delete used to exist and was wrong twice over: it ignored the field name and
/// soft-deleted the entire latest version at the path, and the runtime Vault policy grants no
/// delete capability anyway, so it could only ever have failed. Removing one field is a MERGE-PATCH
/// with a null value — see <see cref="ApplySecretChangesAsync"/> — which touches nothing else at
/// the path and needs no additional Vault privilege.
/// </summary>
public interface ISecretStore
{
    /// <summary>
    /// Stores (or replaces) a single secret field at the given reference.
    ///
    /// Retained for the existing Odoo configure path. New source-agnostic code should use
    /// <see cref="ApplySecretChangesAsync"/>, so that one configuration request becomes one atomic
    /// Vault mutation rather than a field-at-a-time sequence with partial-failure states.
    /// </summary>
    Task StoreSecretAsync(
        CredentialReference reference, string secretName, string secretValue,
        CancellationToken ct = default);

    /// <summary>Returns the secret value, or null if not found.</summary>
    Task<string?> GetSecretAsync(
        CredentialReference reference, string secretName,
        CancellationToken ct = default);

    /// <summary>Returns true if a secret field with the given name exists at this reference.</summary>
    Task<bool> HasSecretAsync(
        CredentialReference reference, string secretName,
        CancellationToken ct = default);

    /// <summary>
    /// Applies every change in ONE atomic Vault operation: one connector configuration request
    /// becomes one epoch, one pending marker, and one merge-patch.
    ///
    /// Field-at-a-time writes are what this exists to avoid. Three sequential patches can fail after
    /// the first, leaving a credential set that matches no configuration epoch and no clean way to
    /// describe what happened.
    ///
    /// <see cref="SecretFieldChangeKind.Set"/> writes the value;
    /// <see cref="SecretFieldChangeKind.Clear"/> removes the key via merge-patch null, leaving every
    /// other field at the path untouched. A retained field is simply absent from
    /// <paramref name="changes"/> and no work is done for it.
    ///
    /// Throws <see cref="SecretMutationException"/> carrying a
    /// <see cref="SecretMutationFailureKind"/>, so a caller can tell "Vault provably applied
    /// nothing" from "we never found out" — the distinction that decides whether a pending-mutation
    /// marker may be cleared.
    /// </summary>
    Task ApplySecretChangesAsync(
        CredentialReference reference,
        IReadOnlyList<SecretFieldChange> changes,
        CancellationToken ct = default);

    /// <summary>
    /// Returns the KEY NAMES of the secret fields currently stored at this reference — never their
    /// values.
    ///
    /// This is how "is a credential configured?" is answered without a caller having to fetch
    /// plaintext just to convert it into a boolean. KV v2 metadata does not enumerate field names,
    /// so the implementation still reads the document internally; the boundary being enforced is
    /// that plaintext does not LEAVE the store to answer a configured-state question.
    /// </summary>
    Task<IReadOnlySet<string>> GetConfiguredSecretKeysAsync(
        CredentialReference reference,
        CancellationToken ct = default);
}
