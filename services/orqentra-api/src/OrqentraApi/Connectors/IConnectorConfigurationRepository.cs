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
    /// Reads the configuration state AND the pending-marker state in ONE statement.
    ///
    /// The two exist separately for the D3 callers that need only one of them. This read exists
    /// because the D4 configuration GET needs BOTH, and reading them as two statements is not
    /// merely inefficient — it is wrong. The read contract says a connector with a pending mutation
    /// must be answered from PostgreSQL with ZERO Vault calls; if the marker were read first and a
    /// mutation opened immediately afterwards, the caller would go on to contact Vault for a
    /// connector that is mid-mutation. One statement, one row version, no such interleaving.
    ///
    /// Null when the connector does not exist OR belongs to another organization.
    /// </summary>
    Task<ConnectorConfigurationSnapshot?> GetConfigurationSnapshotAsync(
        string organizationId,
        Guid connectorId,
        CancellationToken ct = default);

    /// <summary>
    /// ONE LOGICAL CONFIGURATION WRITE = ONE EPOCH. Replaces the non-secret document AND, when the
    /// request also changes secret material, claims the pending marker — in a single statement.
    ///
    /// WHY THIS EXISTS RATHER THAN CALLING THE TWO PRIMITIVES IN SEQUENCE
    ///
    /// A mixed write (new document + new credential) expressed as
    /// <see cref="TryReplaceConfigurationAsync"/> followed by
    /// <see cref="TryBeginSecretMutationAsync"/> consumes TWO epochs for one request: N -> N+1 -> N+2.
    /// That is not cosmetic. The intermediate epoch N+1 is publicly observable, it is a state the
    /// caller never asked for, its ETag is handed to nobody, and a failure between the two leaves a
    /// connector at an epoch whose document is new and whose credential is old with no record that
    /// the two halves were ever one request. One request must produce one epoch, one ETag and one
    /// audit pair.
    ///
    /// IT ALSO MAKES FIRST-CREATE-WITH-SECRET POSSIBLE AT ALL. TryBeginSecretMutationAsync requires
    /// <c>configuration_revision &gt; 0</c>, so an unadopted connector could never claim a marker:
    /// adoption and the first credential could not happen in one request. Here the row's NEW image
    /// carries revision 1 and the marker together, which satisfies V036's
    /// <c>pending_secret_mutation_id IS NULL OR configuration_revision &gt; 0</c> — the constraint is
    /// checked against the row as written, and both columns are written at once.
    ///
    /// <paramref name="secretMutationOperationId"/> null means "no secret material changes": no
    /// marker is claimed and no Vault contact may follow. Non-null REQUIRES
    /// <paramref name="vaultBaseVersion"/>, because a marker with no baseline is a mutation no fence
    /// can ever exclude.
    ///
    /// <c>verified_configuration_revision</c> is deliberately absent from the SET list, so any prior
    /// verification goes stale by itself.
    ///
    /// There is NO stored-schema-version predicate, and that is not an omission: the schema version
    /// can only change through a configuration write, and every configuration write advances the
    /// epoch — so the epoch compare-and-set already subsumes it. Adding one would also make the
    /// revision-0 create impossible, since an unadopted row's schema version is NULL and NULL
    /// compares equal to nothing.
    /// </summary>
    Task<ConnectorConfigurationWriteOutcome> TryReplaceConfigurationAndBeginSecretMutationAsync(
        string organizationId,
        Guid connectorId,
        long expectedRevision,
        int schemaVersion,
        ConnectorConfigurationDocument document,
        Guid? secretMutationOperationId,
        long? vaultBaseVersion,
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

    // ── D5: ownership ─────────────────────────────────────────────────────────

    /// <summary>
    /// Reads everything ownership derivation needs, from ONE row version.
    ///
    /// This exists instead of composing <see cref="GetConfigurationSnapshotAsync"/> with
    /// <c>IConnectorRepository.FindAsync</c>, and the reason is correctness rather than round
    /// trips: ownership turns on four values plus the presence of a key inside
    /// <c>ues_mapping</c>, and reading those across two statements yields two row versions. A
    /// marker that appears between them, or a snapshot deleted between them, produces a derived
    /// state the database was never actually in — and that state would then decide whether a
    /// connector executes on legacy or generic configuration.
    ///
    /// Returns null when the connector does not exist OR belongs to another organization.
    /// Deliberately the same answer: a caller must not be able to tell which.
    /// </summary>
    Task<ConnectorOwnershipRow?> GetOwnershipRowAsync(
        string organizationId,
        Guid connectorId,
        CancellationToken ct = default);

    /// <summary>
    /// Patches ONLY <c>ues_mapping.__odoo_runtime_generic</c>, compare-and-set bound to the exact
    /// configuration revision the detection was observed for.
    ///
    /// WHY A CAS AND NOT A PLAIN WRITE. A test against revision 5 can still be in flight when an
    /// admin saves revision 6. An unconditional write would install revision 5's observed dialect
    /// as revision 6's hint — a hint produced against one endpoint steering traffic to another.
    /// Refusing at the WRITE is what makes that impossible; a consumer-side revision check is
    /// defence in depth, not the mechanism.
    ///
    /// Returns false when the revision moved or a marker appeared. That is a NORMAL outcome, not an
    /// error: the caller discards the hint and must not fail the operation that produced it.
    /// </summary>
    Task<bool> TryPatchGenericRuntimeHintAsync(
        string organizationId,
        Guid connectorId,
        long testedRevision,
        IReadOnlyDictionary<string, string> hint,
        CancellationToken ct = default);

    /// <summary>
    /// Patches ONLY <c>ues_mapping.__odoo_runtime_legacy</c>, permitted solely while legacy may
    /// still own execution.
    ///
    /// The predicates encode exactly that: the latch must be unset (generic ownership has never
    /// activated), the legacy snapshot must be present, and no secret mutation may hold the marker.
    /// The marker clause is not redundant — recovery has precedence over every ownership state, and
    /// without it a stale caller could write a legacy hint onto a connector that is blocked.
    ///
    /// Returns false when any of those no longer hold. Also a normal outcome.
    /// </summary>
    Task<bool> TryPatchLegacyRuntimeHintAsync(
        string organizationId,
        Guid connectorId,
        IReadOnlyDictionary<string, string> hint,
        CancellationToken ct = default);
}
