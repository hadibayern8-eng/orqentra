using OrqentraApi.Connectors.Framework.Configuration;

namespace OrqentraApi.Connectors;

/// <summary>
/// Persistence for a connector instance's GENERIC configuration state.
///
/// SEPARATE FROM <see cref="IConnectorRepository"/> ON PURPOSE — though the same
/// <c>PostgresConnectorRepository</c> implements both, so the connection and RLS-context code is
/// written once. Two reasons for the split: connector CRUD and configuration compare-and-set are
/// different operations with different semantics (records versus structured outcomes), and every
/// existing IConnectorRepository test double would otherwise be forced to implement configuration
/// persistence it has no interest in.
///
/// EVERY WRITE IS COMPARE-AND-SET, AND EVERY CAS PREDICATE LIVES IN SQL
///
/// There is deliberately no method that stores a caller-chosen epoch. PostgreSQL computes
/// <c>configuration_revision + 1</c> inside the same UPDATE that checks the expected epoch, so the
/// read-then-write race — SELECT the revision, then UPDATE without re-checking it — has no way to
/// be written using this interface.
///
/// TENANCY IS NOT OPTIONAL. Every method takes <c>organizationId</c> as a required parameter, every
/// statement filters on it, and there is no connectorId-only overload. Cross-tenant access is
/// reported as <c>NotFound</c>, never distinguished from a genuinely missing connector.
/// </summary>
public interface IConnectorConfigurationRepository
{
    /// <summary>
    /// Reads the configuration state, or <c>null</c> when the connector does not exist OR belongs
    /// to another organization — indistinguishable by design, matching
    /// <see cref="IConnectorRepository.FindAsync"/>.
    /// </summary>
    Task<ConnectorConfigurationState?> GetConfigurationStateAsync(
        string organizationId,
        Guid connectorId,
        CancellationToken ct = default);

    /// <summary>
    /// Replaces the non-secret configuration document, IF the stored epoch is still
    /// <paramref name="expectedRevision"/>.
    ///
    /// Advances the epoch and leaves <c>verified_configuration_revision</c> untouched, so any prior
    /// verification becomes stale automatically rather than by anyone remembering to invalidate it.
    /// </summary>
    Task<ConnectorConfigurationWriteOutcome> TryReplaceConfigurationAsync(
        string organizationId,
        Guid connectorId,
        long expectedRevision,
        int schemaVersion,
        ConnectorConfigurationDocument document,
        CancellationToken ct = default);

    /// <summary>
    /// Opens a secret mutation: advances the epoch AND claims the pending marker, atomically.
    ///
    /// THIS REPLACES THE D2 "ADVANCE THE EPOCH" PRIMITIVE, WHICH WAS UNSAFE ON ITS OWN.
    ///
    /// Advancing the epoch alone correctly invalidates the PREVIOUS verification, but it publishes a
    /// NEW epoch whose secret material has not been written yet — and that epoch is immediately
    /// verifiable by a concurrent test-connection, which would certify it against the OLD secret:
    ///
    ///     writer   : epoch 10 -> 11
    ///     verifier : reads epoch 11, tests the still-unchanged secret, succeeds, marks 11 verified
    ///     writer   : Vault PATCH — the secret changes AFTER 11 was certified
    ///
    /// Setting the marker in the SAME statement closes it: a verifier that can see epoch 11
    /// necessarily sees the marker, because they are one row version. There is no interleaving in
    /// which the new epoch appears without its mutation state. That atomicity is the entire
    /// mechanism, which is why this is one operation and not two.
    ///
    /// No Vault call may happen before this commits.
    ///
    /// Requires the connector to have ADOPTED generic configuration (epoch &gt; 0). The live Odoo
    /// connector sits at epoch 0 and is therefore structurally excluded — the SQL refuses it, rather
    /// than the calling code promising not to ask.
    /// </summary>
    Task<ConnectorConfigurationWriteOutcome> TryBeginSecretMutationAsync(
        string organizationId,
        Guid connectorId,
        long expectedRevision,
        int expectedSchemaVersion,
        Guid operationId,
        long vaultBaseVersion,
        CancellationToken ct = default);

    /// <summary>
    /// Clears the pending marker, IF this operation still owns it at this epoch.
    ///
    /// Both predicates matter. Operation-id alone would let a retry of a superseded attempt unblock
    /// a connector whose epoch has since moved; epoch alone would let any operation clear any
    /// other's marker. There is deliberately no force-clear overload and no
    /// "ClearAnyPendingMutation" — clearing a marker you do not own is exactly how a connector gets
    /// unblocked while its secret material is still in an unknown state.
    ///
    /// Call this ONLY with positive evidence of the Vault outcome: a definite success, or a definite
    /// rejection that proves nothing was applied. After an UNKNOWN outcome the marker must stay set.
    /// </summary>
    Task<ConnectorSecretMutationCompletionOutcome> TryCompleteSecretMutationAsync(
        string organizationId,
        Guid connectorId,
        long mutationRevision,
        Guid operationId,
        CancellationToken ct = default);

    /// <summary>
    /// Reads the pending-mutation state, or null when the connector does not exist OR belongs to
    /// another organization. Diagnostics and tests only — no HTTP surface in this phase.
    /// </summary>
    Task<ConnectorSecretMutationState?> GetSecretMutationStateAsync(
        string organizationId,
        Guid connectorId,
        CancellationToken ct = default);

    /// <summary>
    /// Records that <paramref name="expectedRevision"/> passed verification — IF that epoch is
    /// still the stored one and its schema version still matches.
    ///
    /// The ONLY value this can assign is the epoch that was actually tested. It can never record
    /// "whatever the current revision happens to be", which is exactly the race that makes a slow
    /// test-connection certify a configuration nobody tested.
    /// </summary>
    Task<ConnectorVerificationWriteOutcome> TryMarkConfigurationVerifiedAsync(
        string organizationId,
        Guid connectorId,
        long expectedRevision,
        int expectedSchemaVersion,
        CancellationToken ct = default);
}
