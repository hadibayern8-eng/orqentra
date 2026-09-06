using OrqentraApi.Connectors.Models;
using OrqentraApi.Secrets;

namespace OrqentraApi.Connectors.Framework.Configuration;

/// <summary>Why a secret-routing request did not complete.</summary>
public enum ConnectorSecretRoutingStatus
{
    /// <summary>Vault was patched and the pending marker was cleared.</summary>
    Success,

    /// <summary>Connector missing or belonging to another organization — indistinguishable.</summary>
    NotFound,

    /// <summary>The connector has no configuration provider, or the request named unknown/non-secret fields.</summary>
    ValidationFailed,

    /// <summary>The connector has not adopted generic configuration (epoch 0).</summary>
    ConfigurationNotAdopted,

    /// <summary>The caller's epoch is stale, or the stored schema version is not the provider's current one.</summary>
    RevisionConflict,

    /// <summary>Another secret mutation owns the pending marker.</summary>
    SecretMutationInProgress,

    /// <summary>
    /// The connector is a FROZEN legacy adoption candidate: adopted, never verified, and still
    /// executing on its legacy configuration.
    ///
    /// THIS IS THE SECOND ENFORCEMENT POINT, and it is not a duplicate of the configuration
    /// service's fence. A secret write never passes through the configuration write path, and the
    /// gate immediately below this one keys on <c>revision &gt; 0</c> — which is TRUE for a
    /// candidate. Without this arm, a Set would swap the api_key that frozen legacy execution is
    /// still resolving, through the same credential_ref, with nothing inconsistent for PostgreSQL
    /// to notice.
    /// </summary>
    AdoptionVerificationRequired,

    /// <summary>Vault provably applied nothing. The marker was released; the epoch stays consumed.</summary>
    VaultRejected,

    /// <summary>
    /// Vault's outcome is UNKNOWN and the pending marker REMAINS SET. The connector is now blocked
    /// for configuration writes, further secret mutations and verification until the mutation is
    /// resolved. This is the intended safe-stuck state, not a bug.
    /// </summary>
    VaultOutcomeUnknown,
}

/// <summary>
/// The outcome of a secret-routing request. Carries no secret value, no Vault path and no
/// credential reference.
/// </summary>
public sealed record ConnectorSecretRoutingResult
{
    public required ConnectorSecretRoutingStatus Status { get; init; }
    public long? PreviousRevision { get; init; }
    public long? NewRevision { get; init; }
    public Guid? OperationId { get; init; }

    /// <summary>True when a pending marker was left behind and the connector is now blocked.</summary>
    public bool LeftPendingMarker { get; init; }

    /// <summary>Field KEYS the request would change. Never values.</summary>
    public IReadOnlyList<string> ChangedKeys { get; init; } = [];

    public IReadOnlyList<ConnectorConfigurationError> Errors { get; init; } = [];

    public bool IsSuccess => Status == ConnectorSecretRoutingStatus.Success;
}

/// <summary>
/// Source-agnostic orchestration for changing a connector's secret material.
///
/// INTERNAL ONLY IN THIS PHASE — no HTTP route reaches it. It exists so the coordination semantics
/// can be built and proven before anything can call them from outside.
///
/// THE ORDER OF OPERATIONS IS THE DESIGN
///
///   1. resolve the connector from TRUSTED values only (organization from the caller's validated
///      context, connector by id within it) — never from the payload
///   2. resolve the provider from the PERSISTED source_system — never from the payload
///   3. validate every requested field against the provider's declared secret fields
///   4. require generic adoption and a current schema version
///   5. begin the mutation: advance the epoch AND claim the marker, atomically
///   6. only now patch Vault, once, with every change
///   7. complete: release the marker
///
/// Validation happens entirely before step 5, so a malformed request consumes no epoch and leaves
/// no marker. Vault is never touched before step 5 commits.
///
/// WHAT HAPPENS WHEN VAULT DOES NOT ANSWER
///
/// The marker is released only on positive evidence: a definite success, or a definite rejection
/// that proves nothing was applied. An UNKNOWN outcome leaves it set, which blocks configuration
/// writes, further mutations and verification for that connector. That is deliberate — a connector
/// that is stuck is safe, whereas one that is unblocked with unknown secret material can be
/// certified as verified while its credential is something nobody has tested. Nothing here clears a
/// marker on a timer, on restart, or because Vault became reachable again.
/// </summary>
public sealed class ConnectorSecretRoutingService(
    IConnectorRepository connectors,
    IConnectorConfigurationRepository configuration,
    IConnectorConfigurationProviderResolver providers,
    IConnectorSecretCoordinationStore secrets,
    IConfiguration appConfiguration,
    ILogger<ConnectorSecretRoutingService> logger)
{
    public async Task<ConnectorSecretRoutingResult> ApplySecretChangesAsync(
        string organizationId,
        Guid connectorId,
        IReadOnlyList<ConnectorSecretFieldInput> requested,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(requested);

        // ── 1. Tenant-scoped lookup FIRST. A cross-tenant id must be indistinguishable from a
        //       missing one, and Vault must not be reached at all on this path.
        var connector = await connectors.FindAsync(connectorId, organizationId, ct);
        if (connector is null)
            return new ConnectorSecretRoutingResult { Status = ConnectorSecretRoutingStatus.NotFound };

        // ── 2. The adapter comes from the PERSISTED source_system, never from the request.
        var provider = providers.Resolve(connector.SourceSystem);
        if (provider is null)
        {
            return Invalid(new ConnectorConfigurationError(
                "source_system",
                $"Source system '{connector.SourceSystem}' declares no configuration provider, so " +
                "it has no secret fields to route."));
        }

        // ── 3. Validate every requested field against the DECLARED secret fields.
        var errors = ValidateSecretActions(provider, requested);
        if (errors.Count > 0)
            return Invalid([.. errors]);

        var changes = ToVaultChanges(requested);
        var changedKeys = changes.Select(c => c.Key).OrderBy(k => k, StringComparer.Ordinal).ToList();

        // Nothing but Retain: no epoch, no marker, no Vault call. "Change nothing" must cost nothing.
        if (changes.Count == 0)
            return new ConnectorSecretRoutingResult
            {
                Status = ConnectorSecretRoutingStatus.Success,
                ChangedKeys = changedKeys,
            };

        // ── 4. Generic adoption gate. The live Odoo connector sits at epoch 0 and is refused here
        //       AND again by the SQL predicate in the begin CAS — belt and braces, because this is
        //       the boundary that keeps a production credential out of an unproven code path.
        var state = await configuration.GetConfigurationStateAsync(organizationId, connectorId, ct);
        if (state is null)
            return new ConnectorSecretRoutingResult { Status = ConnectorSecretRoutingStatus.NotFound };

        if (!state.HasGenericConfiguration)
            return new ConnectorSecretRoutingResult
            {
                Status = ConnectorSecretRoutingStatus.ConfigurationNotAdopted,
                PreviousRevision = state.Revision,
                ChangedKeys = changedKeys,
            };

        // ── 4b. CANDIDATE IMMUTABILITY. The gate above is satisfied by any epoch above zero, and a
        //        legacy adoption candidate has one — so it would sail through and mutate the very
        //        credential its frozen legacy execution is still using. Ownership, not epoch, is
        //        the question that matters here.
        var ownership = await configuration.GetOwnershipRowAsync(organizationId, connectorId, ct);
        if (ownership is null)
            return new ConnectorSecretRoutingResult { Status = ConnectorSecretRoutingStatus.NotFound };

        if (ownership.Ownership == ConnectorOwnershipState.LegacyAdoptionCandidate)
            return new ConnectorSecretRoutingResult
            {
                Status = ConnectorSecretRoutingStatus.AdoptionVerificationRequired,
                PreviousRevision = state.Revision,
                ChangedKeys = changedKeys,
            };

        if (state.SchemaVersion != provider.Definition.SchemaVersion)
            return new ConnectorSecretRoutingResult
            {
                Status = ConnectorSecretRoutingStatus.RevisionConflict,
                PreviousRevision = state.Revision,
                ChangedKeys = changedKeys,
            };

        // The reference is re-validated against the connector row it belongs to; a tampered or
        // cross-environment value fails closed here rather than reaching Vault.
        var reference = CredentialReferenceResolver.TryResolve(connector, appConfiguration, organizationId);
        if (reference is null)
        {
            return Invalid(new ConnectorConfigurationError(
                "credential_ref",
                "This connector has no usable credential reference, so secret material cannot be routed."));
        }

        // ── 5. Read the Vault CONCURRENCY BASELINE, from metadata.
        //
        // This is what the mutation will be compare-and-set bound to, and what recovery will later
        // fence against. It must come from metadata, not data: a soft-deleted latest version reads
        // 404 on data while its metadata still reports the current version, and binding to cas=0 on
        // that basis would make every mutation fail.
        ConnectorSecretMutationBaseline baseline;
        try
        {
            baseline = await secrets.ReadMutationBaselineAsync(reference, ct);
        }
        catch (Exception ex)
        {
            // No baseline means no fenceable mutation. Refuse BEFORE consuming an epoch.
            logger.LogError(ex,
                "Could not read the Vault baseline connector_id={ConnectorId} org={OrgId}",
                connectorId, organizationId);
            return Invalid(new ConnectorConfigurationError(
                "vault", "The Vault concurrency baseline could not be read, so a fenceable secret " +
                         "mutation cannot be prepared."));
        }

        // ── 6. Begin: epoch advance + marker claim + baseline, in ONE statement.
        var operationId = Guid.NewGuid();
        var begin = await configuration.TryBeginSecretMutationAsync(
            organizationId, connectorId, state.Revision, provider.Definition.SchemaVersion,
            operationId, baseline.Version, ct);

        if (!begin.IsSuccess)
            return FromBeginFailure(begin, changedKeys);

        var mutationRevision = begin.NewRevision!.Value;

        logger.LogInformation(
            "Secret mutation opened connector_id={ConnectorId} org={OrgId} source={SourceSystem} " +
            "epoch={PreviousRevision}->{NewRevision} operation={OperationId} " +
            "vault_base={VaultBase} vault_state={VaultState} fields={FieldKeys}",
            connectorId, organizationId, connector.SourceSystem,
            begin.PreviousRevision, mutationRevision, operationId,
            baseline.Version, baseline.State, string.Join(",", changedKeys));

        // ── 7. ONE Vault operation, CAS-bound to the baseline recorded above, carrying every
        //       change AND the coordination token that identifies this mutation.
        try
        {
            await secrets.ApplyConditionalSecretChangesAsync(
                reference, baseline, changes,
                ReservedSecretKeys.MutationToken(operationId), ct);
        }
        catch (SecretMutationException ex) when (ex.IsDefinitelyRejected)
        {
            // Vault provably applied nothing, so THIS live attempt may release its own marker. The
            // epoch stays consumed and verification stays stale — both harmless and honest.
            var released = await configuration.TryCompleteSecretMutationAsync(
                organizationId, connectorId, mutationRevision, operationId, ct);

            logger.LogWarning(
                "Secret mutation rejected by Vault connector_id={ConnectorId} org={OrgId} " +
                "epoch={Revision} operation={OperationId} marker_released={Released}",
                connectorId, organizationId, mutationRevision, operationId, released.IsSuccess);

            return new ConnectorSecretRoutingResult
            {
                Status = ConnectorSecretRoutingStatus.VaultRejected,
                PreviousRevision = begin.PreviousRevision,
                NewRevision = mutationRevision,
                OperationId = operationId,
                LeftPendingMarker = !released.IsSuccess,
                ChangedKeys = changedKeys,
            };
        }
        catch (Exception ex)
        {
            // UNKNOWN OUTCOME. The marker STAYS SET, on purpose. A client-side timeout is not
            // evidence that the server did not apply the write, and clearing on that basis is
            // exactly how a connector gets unblocked with secret material nobody can account for.
            logger.LogError(ex,
                "Secret mutation outcome UNKNOWN — pending marker deliberately retained. " +
                "connector_id={ConnectorId} org={OrgId} epoch={Revision} operation={OperationId}",
                connectorId, organizationId, mutationRevision, operationId);

            return new ConnectorSecretRoutingResult
            {
                Status = ConnectorSecretRoutingStatus.VaultOutcomeUnknown,
                PreviousRevision = begin.PreviousRevision,
                NewRevision = mutationRevision,
                OperationId = operationId,
                LeftPendingMarker = true,
                ChangedKeys = changedKeys,
            };
        }

        // ── 8. Complete: release the marker.
        var completion = await configuration.TryCompleteSecretMutationAsync(
            organizationId, connectorId, mutationRevision, operationId, ct);

        if (!completion.IsSuccess)
        {
            // Vault holds the new material but the marker could not be released. Leave it: forcing
            // it clear is the one thing that could unblock a connector whose state we no longer
            // understand.
            logger.LogError(
                "Secret mutation applied at Vault but the marker could not be released " +
                "connector_id={ConnectorId} org={OrgId} epoch={Revision} operation={OperationId} " +
                "completion={Status}",
                connectorId, organizationId, mutationRevision, operationId, completion.Status);

            return new ConnectorSecretRoutingResult
            {
                Status = ConnectorSecretRoutingStatus.VaultOutcomeUnknown,
                PreviousRevision = begin.PreviousRevision,
                NewRevision = mutationRevision,
                OperationId = operationId,
                LeftPendingMarker = true,
                ChangedKeys = changedKeys,
            };
        }

        logger.LogInformation(
            "Secret mutation completed connector_id={ConnectorId} org={OrgId} epoch={Revision} " +
            "operation={OperationId} fields={FieldKeys}",
            connectorId, organizationId, mutationRevision, operationId, string.Join(",", changedKeys));

        return new ConnectorSecretRoutingResult
        {
            Status = ConnectorSecretRoutingStatus.Success,
            PreviousRevision = begin.PreviousRevision,
            NewRevision = mutationRevision,
            OperationId = operationId,
            ChangedKeys = changedKeys,
        };
    }

    /// <summary>
    /// Field authority: only DECLARED secret fields may be routed, and only in ways the provider
    /// permits. Runs entirely before any epoch is consumed.
    /// </summary>
    private static List<ConnectorConfigurationError> ValidateSecretActions(
        IConnectorConfigurationProvider provider,
        IReadOnlyList<ConnectorSecretFieldInput> requested)
    {
        var errors = new List<ConnectorConfigurationError>();
        var seen = new HashSet<string>(StringComparer.Ordinal);

        foreach (var input in requested)
        {
            if (!seen.Add(input.Key))
                errors.Add(new ConnectorConfigurationError(input.Key,
                    $"Secret field '{input.Key}' was supplied more than once."));

            if (!provider.Definition.FieldsByKey.TryGetValue(input.Key, out var field))
            {
                errors.Add(new ConnectorConfigurationError(input.Key,
                    $"Unknown secret field '{input.Key}' for source system " +
                    $"'{provider.SourceSystem}'."));
                continue;
            }

            if (!field.Secret)
            {
                errors.Add(new ConnectorConfigurationError(input.Key,
                    $"Configuration field '{input.Key}' is not a secret and must not be routed " +
                    "through the secret path."));
                continue;
            }

            if (input.Action == ConnectorSecretAction.Clear && field.Required)
                errors.Add(new ConnectorConfigurationError(input.Key,
                    $"Secret field '{input.Key}' is required and cannot be cleared. Supply a " +
                    "replacement value instead."));
        }

        return errors;
    }

    /// <summary>
    /// Maps caller INTENT to Vault WORK. Retain is dropped here rather than carried down, so a
    /// retained field structurally cannot reach Vault.
    /// </summary>
    private static List<SecretFieldChange> ToVaultChanges(IReadOnlyList<ConnectorSecretFieldInput> requested)
    {
        var changes = new List<SecretFieldChange>();
        foreach (var input in requested)
        {
            switch (input.Action)
            {
                case ConnectorSecretAction.Set:
                    changes.Add(SecretFieldChange.Set(input.Key, input.Value!));
                    break;
                case ConnectorSecretAction.Clear:
                    changes.Add(SecretFieldChange.Clear(input.Key));
                    break;
                case ConnectorSecretAction.Retain:
                default:
                    break;   // no work
            }
        }
        return changes;
    }

    private static ConnectorSecretRoutingResult FromBeginFailure(
        ConnectorConfigurationWriteOutcome begin, IReadOnlyList<string> changedKeys)
        => new()
        {
            Status = begin.Status switch
            {
                ConnectorConfigurationWriteStatus.NotFound =>
                    ConnectorSecretRoutingStatus.NotFound,
                ConnectorConfigurationWriteStatus.SecretMutationInProgress =>
                    ConnectorSecretRoutingStatus.SecretMutationInProgress,
                ConnectorConfigurationWriteStatus.ConfigurationNotAdopted =>
                    ConnectorSecretRoutingStatus.ConfigurationNotAdopted,
                _ => ConnectorSecretRoutingStatus.RevisionConflict,
            },
            PreviousRevision = begin.ObservedRevision,
            ChangedKeys = changedKeys,
        };

    private static ConnectorSecretRoutingResult Invalid(params ConnectorConfigurationError[] errors)
        => new()
        {
            Status = ConnectorSecretRoutingStatus.ValidationFailed,
            Errors = errors,
        };
}
