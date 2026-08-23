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
}

/// <summary>The result of a recovery attempt. Carries no secret, no Vault path, no credential reference.</summary>
public sealed record ConnectorSecretRecoveryResult
{
    public required ConnectorSecretRecoveryStatus Status { get; init; }
    public Guid? OperationId { get; init; }
    public long? ConfigurationEpoch { get; init; }
    public long? StoredBaseVersion { get; init; }
    public long? ObservedVaultVersion { get; init; }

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
/// INTERNAL ONLY. No HTTP route reaches this. It never marks anything verified and never advances
/// the configuration epoch — it settles the epoch the mutation already created.
/// </summary>
public sealed class ConnectorSecretRecoveryService(
    IConnectorRepository connectors,
    IConnectorConfigurationRepository configuration,
    IConnectorSecretCoordinationStore secrets,
    IConfiguration appConfiguration,
    ILogger<ConnectorSecretRecoveryService> logger)
{
    public async Task<ConnectorSecretRecoveryResult> RecoverPendingSecretMutationAsync(
        string organizationId,
        Guid connectorId,
        CancellationToken ct = default)
    {
        // Everything below is read from server-owned state. The caller supplies no source_system,
        // no credential reference, no operation id and no Vault version — a caller-supplied
        // operation id would let someone fence a mutation they do not own.
        var connector = await connectors.FindAsync(connectorId, organizationId, ct);
        if (connector is null)
            return new ConnectorSecretRecoveryResult { Status = ConnectorSecretRecoveryStatus.NotFound };

        var pending = await configuration.GetSecretMutationStateAsync(organizationId, connectorId, ct);
        if (pending is null)
            return new ConnectorSecretRecoveryResult { Status = ConnectorSecretRecoveryStatus.NotFound };

        if (!pending.HasPendingMutation)
            return new ConnectorSecretRecoveryResult
            {
                Status = ConnectorSecretRecoveryStatus.NothingPending,
                ConfigurationEpoch = pending.Revision,
            };

        // A marker with no recorded baseline is a mutation opened BEFORE V037 existed. It is
        // genuinely pending and genuinely unfenceable: nothing recorded which Vault version it was
        // bound to, so no compare-and-set can exclude it. Inventing a baseline would produce a fence
        // that proves nothing.
        if (pending.PendingVaultBaseVersion is null)
        {
            logger.LogWarning(
                "Pending mutation has no recorded Vault baseline connector_id={ConnectorId} " +
                "org={OrgId} operation={OperationId} — opened before V037 and not fenceable",
                connectorId, organizationId, pending.PendingOperationId);

            return new ConnectorSecretRecoveryResult
            {
                Status = ConnectorSecretRecoveryStatus.VaultStateUninterpretable,
                OperationId = pending.PendingOperationId,
                ConfigurationEpoch = pending.Revision,
                StillPending = true,
            };
        }

        var operationId = pending.PendingOperationId!.Value;
        var storedBase = pending.PendingVaultBaseVersion.Value;
        var epoch = pending.Revision;

        var reference = CredentialReferenceResolver.TryResolve(connector, appConfiguration, organizationId);
        if (reference is null)
        {
            // Without a resolvable reference there is no document to fence. Leave the marker.
            return Stuck(ConnectorSecretRecoveryStatus.VaultStateUninterpretable,
                operationId, epoch, storedBase, null);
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
            return Stuck(ConnectorSecretRecoveryStatus.VaultOutcomeUnknown,
                operationId, epoch, storedBase, null);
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
            return Stuck(ConnectorSecretRecoveryStatus.VaultStateUninterpretable,
                operationId, epoch, storedBase, null);
        }

        // A version BELOW the one we were bound to is not a state Vault should produce. Refuse
        // rather than reason about it.
        if (current.Version < storedBase)
        {
            logger.LogError(
                "Vault version went backwards connector_id={ConnectorId} org={OrgId} " +
                "stored_base={StoredBase} observed={Observed}",
                connectorId, organizationId, storedBase, current.Version);
            return Stuck(ConnectorSecretRecoveryStatus.VaultStateUninterpretable,
                operationId, epoch, storedBase, current.Version);
        }

        // ── ALREADY FENCED: Vault has moved on ───────────────────────────────
        if (current.Version > storedBase)
            return await ReleaseAsync(
                organizationId, connectorId, epoch, operationId, storedBase, current.Version,
                await ClassifyAsync(reference, operationId, ct), ct);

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
                return Stuck(ConnectorSecretRecoveryStatus.VaultOutcomeUnknown,
                    operationId, epoch, storedBase, after?.Version);

            return await ReleaseAsync(
                organizationId, connectorId, epoch, operationId, storedBase, after.Version,
                await ClassifyAsync(reference, operationId, ct), ct);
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
            return Stuck(ConnectorSecretRecoveryStatus.VaultOutcomeUnknown,
                operationId, epoch, storedBase, current.Version);
        }

        // Fence applied: Vault is now past V, so the mutation is permanently excluded.
        var fenced = await SafeBaselineAsync(reference, ct);
        return await ReleaseAsync(
            organizationId, connectorId, epoch, operationId, storedBase, fenced?.Version,
            ConnectorSecretRecoveryStatus.MutationFenced, ct);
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
    /// Clears the marker through the ordinary owner-and-epoch completion CAS. Recovery gets no
    /// privileged path: if the epoch moved or another operation owns the marker, it does not clear.
    /// </summary>
    private async Task<ConnectorSecretRecoveryResult> ReleaseAsync(
        string organizationId, Guid connectorId, long epoch, Guid operationId,
        long storedBase, long? observed, ConnectorSecretRecoveryStatus status, CancellationToken ct)
    {
        var completion = await configuration.TryCompleteSecretMutationAsync(
            organizationId, connectorId, epoch, operationId, ct);

        logger.LogInformation(
            "Secret mutation recovery connector_id={ConnectorId} org={OrgId} epoch={Epoch} " +
            "operation={OperationId} stored_base={StoredBase} observed={Observed} outcome={Outcome} " +
            "marker_cleared={Cleared}",
            connectorId, organizationId, epoch, operationId, storedBase, observed, status,
            completion.IsSuccess);

        return new ConnectorSecretRecoveryResult
        {
            Status = status,
            OperationId = operationId,
            ConfigurationEpoch = epoch,
            StoredBaseVersion = storedBase,
            ObservedVaultVersion = observed,
            StillPending = !completion.IsSuccess,
        };
    }

    private static ConnectorSecretRecoveryResult Stuck(
        ConnectorSecretRecoveryStatus status, Guid operationId, long epoch,
        long storedBase, long? observed)
        => new()
        {
            Status = status,
            OperationId = operationId,
            ConfigurationEpoch = epoch,
            StoredBaseVersion = storedBase,
            ObservedVaultVersion = observed,
            StillPending = true,
        };
}
