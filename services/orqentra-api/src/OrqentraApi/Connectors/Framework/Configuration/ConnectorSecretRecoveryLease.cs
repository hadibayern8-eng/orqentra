namespace OrqentraApi.Connectors.Framework.Configuration;

/// <summary>
/// What the locked read of a connector's recovery state established. Determined ENTIRELY from
/// PostgreSQL, under the row lock, before any Vault contact.
/// </summary>
public enum ConnectorRecoveryLeaseStatus
{
    /// <summary>Missing, or owned by another organization — indistinguishable by design.</summary>
    NotFound,

    /// <summary>
    /// The connector is visible to this tenant but its epoch is no longer the one the operator
    /// observed. The state they looked at is gone; recovering the current one would be recovering
    /// something they never saw.
    /// </summary>
    PreconditionStale,

    /// <summary>Epoch matches and no mutation is pending. Nothing to recover.</summary>
    NothingPending,

    /// <summary>
    /// A marker exists but carries no Vault base version — a mutation opened BEFORE V037. It is
    /// genuinely pending and genuinely unfenceable, because nothing recorded which Vault version it
    /// was bound to. No base version may be invented for it, ever.
    /// </summary>
    RecoveryUnavailable,

    /// <summary>Epoch matches, a marker exists, and it carries a Vault base version.</summary>
    Fenceable,
}

/// <summary>
/// A connector's recovery state, read and HELD under a PostgreSQL row lock for the lifetime of one
/// operator recovery action.
///
/// WHY A LOCK EXISTS HERE AT ALL, AND WHY IT IS NOT THE D3A DESIGN THAT WAS REJECTED
///
/// The durable safety mechanism is unchanged and is still entirely in persisted state:
/// <c>pending_secret_mutation_id</c> + <c>pending_secret_mutation_vault_base_version</c> +
/// Vault compare-and-set fencing. This lock is TRANSIENT SERIALISATION for one operator action, not
/// a durable guarantee, and nothing about crash safety depends on it:
///
///   API crashes mid-recovery -> transaction rolls back -> lock releases -> THE MARKER REMAINS ->
///   recovery is retried later and re-derives everything from persisted state.
///
/// D3A's rejected proposal was to let a lock (and elapsed time) decide that a mutation was safe to
/// forget. Nothing here decides that. The lock decides only that two writers cannot interleave
/// while one operator action is in flight.
///
/// WHAT IT CLOSES
///
/// Without it: recovery validates epoch N, mutation M resolves, a new mutation M' opens at N+1 with
/// the same Vault base version, and the in-flight fence — still bound to that base version — kills
/// M'. No wrong secret is ever applied, but a legitimate mutation dies for no reason. Holding the
/// row lock across the whole action makes the M -> M' transition impossible while recovery owns the
/// row, so the sequence cannot occur rather than being merely unlikely.
///
/// COST: one pooled connection is held across a Vault network call. Accepted deliberately —
/// recovery is rare and operator-triggered, never on a request-serving hot path.
///
/// The lease exposes only what recovery needs and offers no arbitrary SQL execution.
/// <see cref="CredentialRef"/> is server-owned state the recovery service must resolve to find the
/// document to fence; it never leaves the service and never appears in a response, a log or an
/// audit row.
/// </summary>
public interface IConnectorSecretRecoveryLease : IAsyncDisposable
{
    ConnectorRecoveryLeaseStatus Status { get; }

    /// <summary>The connector the lock is held on. Set for every status except NotFound.</summary>
    Guid ConnectorId { get; }

    string SourceSystem { get; }

    /// <summary>The epoch observed under the lock. Zero when the connector was not found.</summary>
    long ConfigurationRevision { get; }

    bool IsConfigurationVerified { get; }

    DateTimeOffset? PendingSince { get; }

    /// <summary>Server-owned. Never accepted from a caller, never returned to one.</summary>
    Guid? PendingOperationId { get; }

    /// <summary>Server-owned Vault KV version the pending mutation is CAS-bound to.</summary>
    long? PendingVaultBaseVersion { get; }

    /// <summary>Server-owned credential reference. Internal to recovery; never disclosed.</summary>
    string? CredentialRef { get; }

    /// <summary>
    /// Releases the exact pending mutation this lease locked, through the ordinary owner-and-epoch
    /// compare-and-set — on THIS transaction, because a second connection would block on the lock
    /// this lease itself holds. There is no force variant.
    /// </summary>
    Task<ConnectorSecretMutationCompletionOutcome> TryCompletePendingMutationAsync(
        CancellationToken ct = default);

    /// <summary>Commits the recovery transaction. Not committing rolls it back.</summary>
    Task CommitAsync(CancellationToken ct = default);
}

/// <summary>Safe, PostgreSQL-only recovery status for one connector. Never contacts Vault.</summary>
public sealed record ConnectorRecoveryStatusSnapshot
{
    public required Guid ConnectorId { get; init; }
    public required string SourceSystem { get; init; }
    public required long ConfigurationRevision { get; init; }
    public required bool IsConfigurationVerified { get; init; }
    public required DateTimeOffset? PendingSince { get; init; }
    public required bool HasPendingMutation { get; init; }

    /// <summary>
    /// True when a marker exists with no recorded Vault base version — a pre-V037 mutation that
    /// cannot be fenced. Reported as a sanitised classification, never as Vault detail.
    /// </summary>
    public required bool IsLegacyUnfenceable { get; init; }
}

/// <summary>
/// Opens recovery leases and answers the read-only discovery questions.
///
/// Separate from <see cref="IConnectorConfigurationRepository"/> because a lease owns a connection
/// and a transaction for its whole lifetime, which does not fit that interface's open-per-method
/// shape — and because keeping it separate means no ordinary configuration write can accidentally
/// acquire a long-held lock.
/// </summary>
public interface IConnectorSecretRecoveryStore
{
    /// <summary>
    /// Locks the connector row (SELECT ... FOR UPDATE) and classifies its recovery state against
    /// <paramref name="expectedRevision"/>. The caller MUST dispose the returned lease.
    ///
    /// Vault is never contacted here, and the caller must not contact it for any status other than
    /// <see cref="ConnectorRecoveryLeaseStatus.Fenceable"/>.
    /// </summary>
    Task<IConnectorSecretRecoveryLease> AcquireAsync(
        string organizationId, Guid connectorId, long expectedRevision,
        CancellationToken ct = default);

    /// <summary>Tenant-scoped list of connectors holding a pending marker. PostgreSQL only.</summary>
    Task<IReadOnlyList<ConnectorRecoveryStatusSnapshot>> ListPendingAsync(
        string organizationId, int limit, CancellationToken ct = default);

    /// <summary>
    /// One connector's recovery status, or null when missing or cross-tenant. PostgreSQL only —
    /// a credential reference is not resolved merely to report that nothing is pending.
    /// </summary>
    Task<ConnectorRecoveryStatusSnapshot?> GetStatusAsync(
        string organizationId, Guid connectorId, CancellationToken ct = default);
}
