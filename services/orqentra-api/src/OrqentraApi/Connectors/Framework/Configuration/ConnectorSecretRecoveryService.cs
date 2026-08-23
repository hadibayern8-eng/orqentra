using OrqentraApi.Connectors.Models;
using OrqentraApi.Secrets;

namespace OrqentraApi.Connectors.Framework.Configuration;

/// <summary>How an attempt to resolve a stuck secret mutation ended.</summary>
public enum ConnectorSecretRecoveryStatus
{
    /// <summary>Connector missing or belonging to another organization — indistinguishable.</summary>
    NotFound,

    /// <summary>Nothing to recover: no mutation is pending.</summary>
    NothingPending,

    /// <summary>
    /// The connector exists in this tenant but its epoch has moved on: the operator is asking to
    /// recover a state that no longer exists. VAULT IS NEVER CONTACTED ON THIS PATH.
    /// </summary>
    PreconditionStale,

    /// <summary>
    /// Vault had already advanced past the mutation's base version and its coordination token names
    /// the mutation itself — so it applied. The marker is released; the connector stays unverified.
    /// </summary>
    MutationObservedLanded,

    /// <summary>
    /// Recovery's own fence advanced Vault past the base version, so the mutation can never apply.
    /// The marker is released; the connector stays unverified.
    /// </summary>
    MutationFenced,

    /// <summary>
    /// Vault has advanced past the base version, but the coordination token does not identify this
    /// mutation or its fence. The mutation is fenced either way — a stale CAS can never apply — but
    /// WHO advanced it is not established.
    ///
    /// Deliberately NOT called "External": version advancement proves fencing, not attribution, and
    /// naming it after a cause we did not observe would be a claim we cannot support.
    /// </summary>
    VaultAdvanceObserved,

    /// <summary>
    /// The fence could not be established and the marker REMAINS. Includes a lost fence response —
    /// the next attempt re-reads and decides again.
    /// </summary>
    VaultOutcomeUnknown,

    /// <summary>
    /// Vault's state cannot be interpreted safely, so no conclusion is possible and the marker
    /// REMAINS. The clearest case: PostgreSQL records a base version above 0 while Vault reports no
    /// metadata at all, which means the version lineage the mutation was bound to has been removed
    /// out of band. Fencing with cas=0 there would start a NEW lineage and prove nothing about the
    /// old one, so recovery refuses and the state needs a Vault operator.
    /// </summary>
    VaultStateUninterpretable,

    /// <summary>
    /// A marker opened before V037 exists, carrying no recorded Vault base version. Genuinely
    /// pending and genuinely unfenceable. VAULT IS NEVER CONTACTED ON THIS PATH, and no base
    /// version is ever invented for it.
    /// </summary>
    RecoveryUnavailableLegacyState,
}

/// <summary>The result of a recovery attempt. Carries no secret, no Vault path, no credential reference.</summary>
public sealed record ConnectorSecretRecoveryResult
{
    public required ConnectorSecretRecoveryStatus Status { get; init; }
    public Guid? OperationId { get; init; }
    public long? ConfigurationEpoch { get; init; }
    public long? StoredBaseVersion { get; init; }
    public long? ObservedVaultVersion { get; init; }
    public string SourceSystem { get; init; } = string.Empty;

    /// <summary>True when the pending marker is still set and the connector remains blocked.</summary>
    public bool StillPending { get; init; }

    public bool MarkerCleared => !StillPending
        && Status is ConnectorSecretRecoveryStatus.MutationObservedLanded
                  or ConnectorSecretRecoveryStatus.MutationFenced
                  or ConnectorSecretRecoveryStatus.VaultAdvanceObserved;
}

/// <summary>
/// Resolves a secret mutation that got stuck — after a crash, a timeout, or any outcome nobody
/// observed.
///
/// THE QUESTION RECOVERY MUST ANSWER
///
/// Not "did the mutation probably finish?" but "can it still take effect?". Releasing the marker
/// while a delayed request could still arrive would undo everything D3B established: the connector
/// would look settled while its credential changed underneath.
///
/// THE ANSWER IS A FENCE, NOT A CLOCK
///
/// Every Vault request belonging to mutation X is compare-and-set bound to version V. Recovery
/// issues its OWN cas=V operation, writing nothing but coordination metadata. Vault admits exactly
/// one cas=V operation — measured, two simultaneous attempts produce one success and one HTTP 400 —
/// so afterwards X is permanently dead whichever one won:
///
///   X wins    -> version advanced, token names X       -> X applied, and cannot apply twice
///   fence wins-> version advanced, token names the fence -> X can never apply
///
/// Elapsed time appears nowhere in that argument. A stuck marker is never cleared because it is old;
/// it is cleared because Vault will no longer accept the request that made it.
///
/// AND THE WHOLE ACTION RUNS UNDER A ROW LOCK
///
/// The fence alone leaves one gap. Suppose mutation M is rejected outright (Vault applied nothing,
/// the marker is released, Vault is still at V) and a new mutation M' opens at the next epoch bound
/// to the same V. An operator request that validated the OLD epoch and is still in flight would then
/// fence M' — no wrong secret could ever apply, but a legitimate mutation would die for no reason.
///
/// So the epoch is validated, and stays valid, under SELECT ... FOR UPDATE on the connector row,
/// held across the Vault call and the marker release. While recovery owns that row, no other writer
/// can complete M or begin M', so the transition that made the stale fence possible cannot happen.
///
/// The lock is transient serialisation, NOT the durable safety mechanism — that remains the
/// persisted marker, its Vault base version, and CAS fencing. If this process dies mid-recovery the
/// transaction rolls back, the lock vanishes, and the marker is still there to be recovered later.
///
/// It never marks anything verified and never advances the configuration epoch — it settles the
/// epoch the mutation already created.
/// </summary>
public sealed class ConnectorSecretRecoveryService(
    IConnectorSecretRecoveryStore leases,
    IConnectorSecretCoordinationStore secrets,
    IConnectorSecretRecoveryAudit audit,
    IConfiguration appConfiguration,
    ILogger<ConnectorSecretRecoveryService> logger)
{
    /// <summary>
    /// Recovers the mutation the caller OBSERVED, identified solely by the epoch it was pending at.
    ///
    /// <paramref name="expectedConfigurationRevision"/> is a PRECONDITION, not authority: it decides
    /// whether to act, never what to act on. The pending operation id, the Vault base version, the
    /// credential reference and the connector identity are all read from server-owned state under
    /// the lock. A caller-supplied operation id would let someone fence a mutation they do not own.
    ///
    /// There is deliberately no overload without the precondition. A default value here would let a
    /// future caller silently recover "whatever is currently pending".
    /// </summary>
    public async Task<ConnectorSecretRecoveryResult> RecoverPendingSecretMutationAsync(
        string organizationId,
        Guid connectorId,
        long expectedConfigurationRevision,
        ConnectorRecoveryActor actor,
        CancellationToken ct = default)
    {
        await using var lease = await leases.AcquireAsync(
            organizationId, connectorId, expectedConfigurationRevision, ct);

        switch (lease.Status)
        {
            case ConnectorRecoveryLeaseStatus.NotFound:
                return new ConnectorSecretRecoveryResult
                { Status = ConnectorSecretRecoveryStatus.NotFound };

            case ConnectorRecoveryLeaseStatus.PreconditionStale:
                // The operator is describing a state that no longer exists. Vault is untouched: this
                // is the case the whole precondition exists to stop.
                logger.LogInformation(
                    "Recovery precondition stale connector_id={ConnectorId} org={OrgId} " +
                    "expected_epoch={Expected} observed_epoch={Observed}",
                    connectorId, organizationId, expectedConfigurationRevision,
                    lease.ConfigurationRevision);
                return new ConnectorSecretRecoveryResult
                {
                    Status = ConnectorSecretRecoveryStatus.PreconditionStale,
                    ConfigurationEpoch = lease.ConfigurationRevision,
                    SourceSystem = lease.SourceSystem,
                };

            case ConnectorRecoveryLeaseStatus.NothingPending:
                return new ConnectorSecretRecoveryResult
                {
                    Status = ConnectorSecretRecoveryStatus.NothingPending,
                    ConfigurationEpoch = lease.ConfigurationRevision,
                    SourceSystem = lease.SourceSystem,
                };

            case ConnectorRecoveryLeaseStatus.RecoveryUnavailable:
                // A marker with no recorded baseline is a mutation opened BEFORE V037 existed. It is
                // genuinely pending and genuinely unfenceable: nothing recorded which Vault version
                // it was bound to, so no compare-and-set can exclude it. Inventing a baseline would
                // produce a fence that proves nothing.
                logger.LogWarning(
                    "Pending mutation has no recorded Vault baseline connector_id={ConnectorId} " +
                    "org={OrgId} operation={OperationId} — opened before V037 and not fenceable",
                    connectorId, organizationId, lease.PendingOperationId);
                return new ConnectorSecretRecoveryResult
                {
                    Status = ConnectorSecretRecoveryStatus.RecoveryUnavailableLegacyState,
                    OperationId = lease.PendingOperationId,
                    ConfigurationEpoch = lease.ConfigurationRevision,
                    SourceSystem = lease.SourceSystem,
                    StillPending = true,
                };
        }

        // ── Fenceable. Everything below runs while the row lock is held. ─────
        var operationId = lease.PendingOperationId!.Value;
        var storedBase = lease.PendingVaultBaseVersion!.Value;
        var epoch = lease.ConfigurationRevision;

        // PRE-ACTION AUDIT, AND ITS PLACEMENT IS THE POINT.
        //
        // Authentication, authorization, tenant resolution and precondition parsing have all passed;
        // the row lock is held; the epoch and the pending state have been validated UNDER it. So
        // this records the state the transaction has actually pinned, not one that merely existed
        // when the request arrived and might already have moved.
        //
        // It FAILS CLOSED. Throwing here is safe precisely because nothing has happened yet: Vault
        // has not been contacted, the marker is untouched, and disposing the lease rolls the
        // transaction back. No recovery can run without a durable record that it was authorised.
        await audit.WriteRequestedAsync(
            organizationId, connectorId, actor.UserId, lease.SourceSystem,
            epoch, lease.PendingSince, actor.RequestId, ct);

        var reference = CredentialReferenceResolver.TryResolve(
            lease.CredentialRef, appConfiguration, organizationId, connectorId);
        if (reference is null)
        {
            // Without a resolvable reference there is no document to fence. Leave the marker.
            return await StuckAsync(lease, ConnectorSecretRecoveryStatus.VaultStateUninterpretable, organizationId, connectorId,
                operationId, epoch, storedBase, null, actor, ct);
        }

        ConnectorSecretMutationBaseline current;
        try
        {
            current = await secrets.ReadMutationBaselineAsync(reference, ct);
        }
        catch (Exception ex)
        {
            logger.LogError(ex,
                "Recovery could not read the Vault baseline connector_id={ConnectorId} org={OrgId} " +
                "operation={OperationId}", connectorId, organizationId, operationId);
            return await StuckAsync(lease, ConnectorSecretRecoveryStatus.VaultOutcomeUnknown, organizationId, connectorId,
                operationId, epoch, storedBase, null, actor, ct);
        }

        // ── LINEAGE LOSS: fail closed ────────────────────────────────────────
        //
        // PostgreSQL says the mutation was bound to a real version, but Vault reports no metadata —
        // the lineage was removed out of band (the runtime and migration tokens hold no
        // metadata-delete capability, so this is administrative action or corruption).
        //
        // Fencing with cas=0 here would create a BRAND NEW lineage and say nothing about the old
        // one, so it is not a fence at all. Refuse.
        if (storedBase > 0 && current.State == ConnectorSecretPathState.NeverExisted)
        {
            logger.LogError(
                "Vault lineage lost connector_id={ConnectorId} org={OrgId} operation={OperationId} " +
                "stored_base={StoredBase} but Vault reports no metadata",
                connectorId, organizationId, operationId, storedBase);
            return await StuckAsync(lease, ConnectorSecretRecoveryStatus.VaultStateUninterpretable, organizationId, connectorId,
                operationId, epoch, storedBase, null, actor, ct);
        }

        // A version BELOW the one we were bound to is not a state Vault should produce. Refuse
        // rather than reason about it.
        if (current.Version < storedBase)
        {
            logger.LogError(
                "Vault version went backwards connector_id={ConnectorId} org={OrgId} " +
                "stored_base={StoredBase} observed={Observed}",
                connectorId, organizationId, storedBase, current.Version);
            return await StuckAsync(lease, ConnectorSecretRecoveryStatus.VaultStateUninterpretable, organizationId, connectorId,
                operationId, epoch, storedBase, current.Version, actor, ct);
        }

        // ── ALREADY FENCED: Vault has moved on ───────────────────────────────
        if (current.Version > storedBase)
            return await ReleaseAsync(
                lease, organizationId, connectorId, epoch, operationId, storedBase, current.Version,
                await ClassifyAsync(reference, operationId, ct), actor, ct);

        // ── STILL AT THE BASE VERSION: build the fence ───────────────────────
        //
        // The mutation may be in flight right now. That is fine: both it and this fence are bound to
        // cas=V, and Vault admits exactly one.
        try
        {
            await secrets.FenceAsync(reference, current, ReservedSecretKeys.FenceToken(operationId), ct);
        }
        catch (SecretMutationException ex) when (ex.IsVersionConflict)
        {
            // The original mutation beat us to it. It applied — and by applying it advanced the
            // version, so it can never apply again. Re-read to report accurately.
            var after = await SafeBaselineAsync(reference, ct);
            if (after is null || after.Version <= storedBase)
                return await StuckAsync(lease, ConnectorSecretRecoveryStatus.VaultOutcomeUnknown, organizationId, connectorId,
                    operationId, epoch, storedBase, after?.Version, actor, ct);

            return await ReleaseAsync(
                lease, organizationId, connectorId, epoch, operationId, storedBase, after.Version,
                await ClassifyAsync(reference, operationId, ct), actor, ct);
        }
        catch (Exception ex)
        {
            // Including a LOST FENCE RESPONSE. The fence may or may not have landed, so nothing is
            // concluded and the marker stays. The next attempt re-reads: if the version moved, the
            // fence is established regardless of which operation moved it.
            logger.LogWarning(ex,
                "Fence outcome unknown connector_id={ConnectorId} org={OrgId} operation={OperationId} " +
                "base={StoredBase} — marker deliberately retained",
                connectorId, organizationId, operationId, storedBase);
            return await StuckAsync(lease, ConnectorSecretRecoveryStatus.VaultOutcomeUnknown, organizationId, connectorId,
                operationId, epoch, storedBase, current.Version, actor, ct);
        }

        // Fence applied: Vault is now past V, so the mutation is permanently excluded.
        var fenced = await SafeBaselineAsync(reference, ct);
        return await ReleaseAsync(
            lease, organizationId, connectorId, epoch, operationId, storedBase, fenced?.Version,
            ConnectorSecretRecoveryStatus.MutationFenced, actor, ct);
    }

    /// <summary>
    /// Reads the coordination token to say WHICH operation advanced Vault. Classification only —
    /// the fencing conclusion never depends on it, because version advancement alone is what makes a
    /// stale compare-and-set impossible.
    /// </summary>
    private async Task<ConnectorSecretRecoveryStatus> ClassifyAsync(
        CredentialReference reference, Guid operationId, CancellationToken ct)
    {
        try
        {
            var token = await secrets.ReadCoordinationTokenAsync(reference, ct);
            if (token is null) return ConnectorSecretRecoveryStatus.VaultAdvanceObserved;
            if (token == ReservedSecretKeys.MutationToken(operationId))
                return ConnectorSecretRecoveryStatus.MutationObservedLanded;
            if (token == ReservedSecretKeys.FenceToken(operationId))
                return ConnectorSecretRecoveryStatus.MutationFenced;
            return ConnectorSecretRecoveryStatus.VaultAdvanceObserved;
        }
        catch
        {
            // Attribution is a nicety; the fence already holds.
            return ConnectorSecretRecoveryStatus.VaultAdvanceObserved;
        }
    }

    private async Task<ConnectorSecretMutationBaseline?> SafeBaselineAsync(
        CredentialReference reference, CancellationToken ct)
    {
        try { return await secrets.ReadMutationBaselineAsync(reference, ct); }
        catch { return null; }
    }

    /// <summary>
    /// Clears the marker through the ordinary owner-and-epoch completion CAS, on the lease's own
    /// transaction, and commits. Recovery gets no privileged path: if the epoch moved or another
    /// operation owns the marker, it does not clear.
    /// </summary>
    private async Task<ConnectorSecretRecoveryResult> ReleaseAsync(
        IConnectorSecretRecoveryLease lease,
        string organizationId, Guid connectorId, long epoch, Guid operationId,
        long storedBase, long? observed, ConnectorSecretRecoveryStatus status,
        ConnectorRecoveryActor actor, CancellationToken ct)
    {
        var completion = await lease.TryCompletePendingMutationAsync(ct);
        if (completion.IsSuccess) await lease.CommitAsync(ct);

        logger.LogInformation(
            "Secret mutation recovery connector_id={ConnectorId} org={OrgId} epoch={Epoch} " +
            "operation={OperationId} stored_base={StoredBase} observed={Observed} outcome={Outcome} " +
            "marker_cleared={Cleared}",
            connectorId, organizationId, epoch, operationId, storedBase, observed, status,
            completion.IsSuccess);

        await audit.WriteCompletedBestEffortAsync(
            organizationId, connectorId, actor.UserId, epoch,
            status.ToString(), completion.IsSuccess, actor.RequestId, ct);

        return new ConnectorSecretRecoveryResult
        {
            Status = status,
            OperationId = operationId,
            ConfigurationEpoch = epoch,
            StoredBaseVersion = storedBase,
            ObservedVaultVersion = observed,
            SourceSystem = lease.SourceSystem,
            StillPending = !completion.IsSuccess,
        };
    }

    /// <summary>
    /// A conclusion could not be reached. The lease is NOT committed, so the marker stays exactly as
    /// it was — there is no path here that clears it. The outcome is still audited: a recovery that
    /// left a connector blocked is exactly the kind of event an operator needs to find later.
    /// </summary>
    private async Task<ConnectorSecretRecoveryResult> StuckAsync(
        IConnectorSecretRecoveryLease lease, ConnectorSecretRecoveryStatus status,
        string organizationId, Guid connectorId,
        Guid operationId, long epoch, long storedBase, long? observed,
        ConnectorRecoveryActor actor, CancellationToken ct)
    {
        await audit.WriteCompletedBestEffortAsync(
            organizationId, connectorId, actor.UserId, epoch,
            status.ToString(), markerCleared: false, actor.RequestId, ct);

        return new ConnectorSecretRecoveryResult
        {
            Status = status,
            OperationId = operationId,
            ConfigurationEpoch = epoch,
            StoredBaseVersion = storedBase,
            ObservedVaultVersion = observed,
            SourceSystem = lease.SourceSystem,
            StillPending = true,
        };
    }
}
