namespace OrqentraApi.Secrets;

/// <summary>
/// Whether a failed secret mutation is KNOWN not to have been applied, or whether its outcome is
/// simply unknown.
///
/// WHY THIS DISTINCTION IS THE WHOLE POINT
///
/// A pending-mutation marker may be cleared only on positive evidence of what happened at Vault.
/// Before this type existed both cases arrived as one exception, so the orchestration had no way to
/// tell "Vault refused, nothing changed" from "we never heard back" — and treating the second like
/// the first would clear a marker while the secret might well have been written.
///
/// THE DEFAULT IS <see cref="OutcomeUnknown"/>. A failure is only ever promoted to
/// <see cref="DefinitelyRejected"/> when Vault's own semantics guarantee the request was refused
/// before any state changed. Anything else — a timeout, a reset connection, a 5xx, a truncated
/// response — stays unknown, because none of those tell us whether the server had already applied
/// the write when the answer went missing.
/// </summary>
public enum SecretMutationFailureKind
{
    /// <summary>
    /// The outcome is NOT known. The mutation may or may not have been applied.
    ///
    /// The pending marker MUST remain set. This is the conservative default and every unrecognised
    /// failure lands here.
    /// </summary>
    OutcomeUnknown = 0,

    /// <summary>
    /// Vault refused the request and provably applied nothing.
    ///
    /// Only for responses where refusal happens before any write: authentication/permission denial,
    /// a compare-and-set precondition failure, or request validation. Never inferred merely from
    /// "an HTTP status was present" — a 500 carries a status and tells us nothing about whether the
    /// write landed.
    /// </summary>
    DefinitelyRejected = 1,
}

/// <summary>
/// A secret mutation that failed, carrying the one fact the caller needs: whether Vault is known to
/// have applied nothing.
///
/// Deliberately NOT derived from <see cref="VaultSecretStoreException"/> for reads. Only mutations
/// have an ambiguous-outcome problem; a failed read simply returns nothing.
/// </summary>
public sealed class SecretMutationException : Exception
{
    public SecretMutationException(SecretMutationFailureKind kind, string message, Exception? inner = null)
        : base(message, inner)
        => Kind = kind;

    public SecretMutationFailureKind Kind { get; }

    public bool IsDefinitelyRejected => Kind == SecretMutationFailureKind.DefinitelyRejected;

    /// <summary>
    /// Classifies a Vault failure CONSERVATIVELY.
    ///
    /// The status codes promoted to <see cref="SecretMutationFailureKind.DefinitelyRejected"/> are
    /// only those where Vault rejects before touching storage:
    ///
    ///   400 invalid request        — rejected during parsing/validation
    ///   403 permission denied      — rejected by policy before the write
    ///   404 mount/path missing     — nothing to write to (KV v2 also uses 404 for soft-deleted
    ///                                versions, which is equally "no write happened")
    ///   405 unsupported operation  — refused outright
    ///   412 CAS precondition failed— the defining "your write did not apply" response
    ///
    /// Everything else — 429, every 5xx, and every transport-level failure — is
    /// <see cref="SecretMutationFailureKind.OutcomeUnknown"/>. A 503 in particular is NOT proof of
    /// rejection: Vault may have committed to storage and failed while responding.
    /// </summary>
    public static SecretMutationFailureKind ClassifyHttpStatus(int? httpStatusCode)
        => httpStatusCode switch
        {
            400 or 403 or 404 or 405 or 412 => SecretMutationFailureKind.DefinitelyRejected,
            _ => SecretMutationFailureKind.OutcomeUnknown,
        };
}
