using Microsoft.Extensions.Configuration;
using OrqentraApi.Connectors.Framework.Configuration;
using OrqentraApi.Connectors.Models;
using OrqentraApi.Connectors.Odoo.Outbound;
using OrqentraApi.Secrets;

namespace OrqentraApi.Connectors.Odoo;

/// <summary>
/// The two operations that move a connector out of legacy ownership.
///
/// They are deliberately separate, and neither is an ordinary write:
///
///   ADOPT      projects the frozen legacy configuration into the generic model. Nothing changes
///              operationally — the connector keeps running on legacy — and the credential is not
///              touched at all.
///
///   ACTIVATE   proves that projection against the live Odoo instance and, only if it succeeds,
///              sets the one-way latch. This is the cutover moment and it cannot be undone by any
///              application path.
///
/// BOTH ARE ConnectorManage. The line is not "writes are admin-only" — it is that these are the
/// operations which SURRENDER A WORKING LEGACY FALLBACK. A never-legacy connector has no fallback
/// to give up, so its first verification stays ordinary ConnectorOperate.
/// </summary>
public interface IOdooLegacyAdoptionService
{
    Task<OdooAdoptionResult> AdoptAsync(
        string organizationId, Guid connectorId, string? ifMatchHeader,
        ConnectorConfigurationActor actor, CancellationToken ct = default);

    Task<OdooActivationResult> ActivateAsync(
        string organizationId, Guid connectorId, string? ifMatchHeader,
        ConnectorConfigurationActor actor, CancellationToken ct = default);
}

public enum OdooAdoptionStatus
{
    Success,
    NotFound,
    NotCandidate,
    PreconditionRequired,
    PreconditionMalformed,
    PreconditionFailed,
    LegacyConfigurationInvalid,
    CredentialReferenceMissing,
    CredentialReferenceInvalid,
    CredentialMissing,
    SecretStoreUnavailable,
    AuditUnavailable,
    Conflict,
}

public enum OdooActivationStatus
{
    /// <summary>Tested and verified. The latch is now set; legacy ownership is over.</summary>
    Activated,
    NotFound,
    NotCandidate,
    PreconditionRequired,
    PreconditionMalformed,
    PreconditionFailed,

    /// <summary>The external test failed. Nothing changed; the candidate is still a candidate.</summary>
    ConnectionFailed,

    /// <summary>The configuration moved while the network test was in flight. Nothing verified.</summary>
    ConfigurationChangedDuringVerification,

    /// <summary>A secret mutation appeared mid-test. Nothing verified.</summary>
    SecretMutationStarted,

    AuditUnavailable,
    Blocked,
}

public sealed record OdooAdoptionResult
{
    public required OdooAdoptionStatus Status { get; init; }
    public long? ConfigurationRevision { get; init; }
    public IReadOnlyList<ConnectorConfigurationError> Errors { get; init; } = [];
}

public sealed record OdooActivationResult
{
    public required OdooActivationStatus Status { get; init; }

    /// <summary>Whether the external Odoo authentication itself succeeded.</summary>
    public bool ConnectionSucceeded { get; init; }

    /// <summary>Whether verification was actually recorded. NOT implied by the line above.</summary>
    public bool VerificationApplied { get; init; }

    public long? TestedConfigurationRevision { get; init; }
    public long? CurrentConfigurationRevision { get; init; }
    public string? Message { get; init; }
}

public sealed class OdooLegacyAdoptionService(
    IConnectorConfigurationRepository configuration,
    IConnectorConfigurationProviderResolver providers,
    IOdooExecutionConfigurationResolver resolver,
    IOdooConnectorService odooService,
    ISecretStore secrets,
    IConnectorConfigurationAudit audit,
    IConfiguration appConfiguration,
    ILogger<OdooLegacyAdoptionService> logger) : IOdooLegacyAdoptionService
{
    private const string ApiKeyField = "api_key";

    // ── Adoption ──────────────────────────────────────────────────────────────

    /// <summary>
    /// ORDER IS THE CONTRACT HERE, not an implementation detail.
    ///
    /// Everything that can be decided locally is decided first; then the fail-closed audit record
    /// is written; and only then is Vault contacted. A connector whose adoption could not be
    /// recorded has not been adopted, and nothing external has been touched to find that out.
    /// </summary>
    public async Task<OdooAdoptionResult> AdoptAsync(
        string organizationId, Guid connectorId, string? ifMatchHeader,
        ConnectorConfigurationActor actor, CancellationToken ct = default)
    {
        // 1. Tenant-scoped lookup. Missing and cross-tenant are the same answer.
        var row = await configuration.GetOwnershipRowAsync(organizationId, connectorId, ct);
        if (row is null) return Adopt(OdooAdoptionStatus.NotFound);

        // 2. Only a LEGACY_MANAGED connector can be adopted. A candidate is already adopted; a
        //    generic connector never was legacy.
        if (row.Ownership != ConnectorOwnershipState.LegacyManaged)
            return Adopt(OdooAdoptionStatus.NotCandidate);

        // 3. Precondition. "cfg-1:0" is the only tag a legacy-managed connector can carry, so this
        //    is a cheap but real assertion that the caller looked before acting.
        var precondition = ConnectorConfigurationETag.Parse(ifMatchHeader);
        switch (precondition.Parse)
        {
            case RevisionPreconditionParse.Missing:
                return Adopt(OdooAdoptionStatus.PreconditionRequired);
            case RevisionPreconditionParse.Malformed:
                return Adopt(OdooAdoptionStatus.PreconditionMalformed);
        }
        if (precondition.ExpectedRevision != row.ConfigurationRevision)
            return Adopt(OdooAdoptionStatus.PreconditionFailed);

        if (!providers.TryResolve(row.SourceSystem, out var provider) || provider is null)
            return Adopt(OdooAdoptionStatus.NotCandidate);

        // 4. Project and validate BEFORE anything else. If the frozen snapshot will not become a
        //    valid generic document, adoption must fail with nothing written and nothing contacted.
        var projection = OdooLegacyConfigurationProjection.Project(row.LegacySnapshot);
        if (!projection.Succeeded)
            return new OdooAdoptionResult
            {
                Status = OdooAdoptionStatus.LegacyConfigurationInvalid,
                Errors = projection.Errors,
            };

        // UPDATE mode, and the reason is subtle enough to be worth stating.
        //
        // Create mode demands that every REQUIRED field be supplied — including required SECRET
        // fields. Odoo's api_key is exactly that, and adoption supplies no secrets at all: the
        // credential already exists in Vault and is being RETAINED, untouched, which is the whole
        // point of the operation. Validating in Create mode therefore refused every real Odoo
        // adoption for a credential that was present and working.
        //
        // Update mode validates the DOCUMENT — every non-secret required field must be there, and
        // the projection is rejected if the snapshot cannot supply one. The required SECRET is
        // proven separately and more strongly a few lines below: HasSecretAsync asks the store
        // whether the credential is genuinely present, rather than whether a value was typed into
        // this request.
        ConnectorConfigurationDocument validated;
        try
        {
            validated = ConnectorConfigurationValidator.Validate(
                provider, projection.Document!, [], ConnectorConfigurationValidationMode.Update).Document;
        }
        catch (ConnectorConfigurationValidationException ex)
        {
            // The frozen snapshot will not become a valid generic document. Nothing is written and
            // nothing external is contacted — the operator has a broken legacy connector, and
            // adoption must say so rather than produce a candidate that can never verify.
            logger.LogWarning(
                "Adoption refused — legacy configuration does not validate connector_id={ConnectorId} org={OrgId}",
                connectorId, organizationId);
            return new OdooAdoptionResult
            {
                Status = OdooAdoptionStatus.LegacyConfigurationInvalid,
                Errors = [new ConnectorConfigurationError("_legacy", ex.Message)],
            };
        }

        // 5. Credential INTEGRITY, locally decidable: present, and canonical for this connector.
        if (string.IsNullOrWhiteSpace(row.CredentialRef))
            return Adopt(OdooAdoptionStatus.CredentialReferenceMissing);

        CredentialReference reference;
        try
        {
            reference = CredentialReference.Parse(
                row.CredentialRef, VaultEnvironmentSegment.Resolve(appConfiguration),
                Guid.Parse(organizationId), connectorId);
        }
        // ITEM 11, O2c — NO EXCEPTION OBJECT HERE EITHER, AND THE REASON IS WORTH KEEPING.
        //
        // This was the one site O2c first proposed to keep: the catch is narrowly typed, and every CURRENT
        // throw of CredentialReferenceException is fixed text or the environment segment from the approved
        // ValidEnvironments set. The pre-commit review rejected that proof as not airtight, and it was right —
        // the TYPE exposes `CredentialReferenceException(string)` and `CredentialReferenceException(string,
        // Exception)`, so arbitrary caller text and an arbitrary inner exception are structurally possible, and
        // `ToString()` prints inner exceptions. "Every throw site today is safe" is a convention a future
        // constructor call can break silently; a classification cannot be broken that way.
        //
        // The Odoo connector now logs ZERO exception objects.
        catch (CredentialReferenceException ex)
        {
            logger.LogWarning(
                "Adoption refused — credential reference unusable connector_id={ConnectorId} org={OrgId} kind={Kind}",
                connectorId, organizationId, OdooFailure.FromException(ex).Kind);
            return Adopt(OdooAdoptionStatus.CredentialReferenceInvalid);
        }

        // 6. PRE-ACTION AUDIT — FAIL CLOSED, and before the first Vault contact below.
        try
        {
            await audit.WriteRequestedAsync(
                organizationId, connectorId, actor, row.SourceSystem,
                expectedRevision: row.ConfigurationRevision,
                schemaVersion: provider.Definition.SchemaVersion,
                // FIELD KEYS ONLY. The url, database and username are configuration VALUES and
                // never reach an audit row.
                changedValueKeys: [.. validated.Values.Keys.OrderBy(k => k, StringComparer.Ordinal)],
                // Adoption performs ZERO Vault mutation, so there is no secret operation to record.
                secretOperations: [],
                ct);
        }
        // O2c: NO EXCEPTION OBJECT. This catches Exception, so what arrives is whatever the audit
        // repository's stack throws — a PostgresException's ToString() carries the server message and, through
        // its own properties, statement detail. An unbounded catch cannot be proven safe, and "it is an
        // internal path" is an assertion, not a proof.
        catch (Exception ex)
        {
            logger.LogError(
                "Adoption refused — audit unavailable connector_id={ConnectorId} org={OrgId} kind={Kind}",
                connectorId, organizationId, OdooFailure.FromException(ex).Kind);
            return Adopt(OdooAdoptionStatus.AuditUnavailable);
        }

        // 7. FIRST VAULT CONTACT, and it is an EXISTENCE check, not a read of the value.
        //
        //    Adopting a connector whose credential is already gone would produce a candidate that
        //    can never verify, displayed the whole time as successfully adopted. Refusing here
        //    points the operator at the actual fault.
        //
        //    "Unavailable" and "absent" are deliberately different answers: one is retryable, the
        //    other needs a human.
        bool hasSecret;
        try
        {
            hasSecret = await secrets.HasSecretAsync(reference, ApiKeyField, ct);
        }
        // O2c: NO EXCEPTION OBJECT — and this is the sharpest of the six. The call reaches Vault, and
        // VaultSharpClient wraps a VaultApiException as "Vault read failed (HTTP nnn): {ex.Message}" with the
        // vendor exception as its INNER. ex.ToString() prints inner exceptions, so the Vault API's own error
        // text — which can name the path — would land in the log through the exception object even though the
        // template here is clean.
        catch (Exception ex)
        {
            logger.LogError(
                "Adoption refused — secret store unavailable connector_id={ConnectorId} org={OrgId} kind={Kind}",
                connectorId, organizationId, OdooFailure.FromException(ex).Kind);
            await CompleteAsync(organizationId, connectorId, actor,
                OdooAdoptionAuditActions.AdoptionCompleted, "secret_store_unavailable", null, ct);
            return Adopt(OdooAdoptionStatus.SecretStoreUnavailable);
        }

        if (!hasSecret)
        {
            await CompleteAsync(organizationId, connectorId, actor,
                OdooAdoptionAuditActions.AdoptionCompleted, "credential_missing", null, ct);
            return Adopt(OdooAdoptionStatus.CredentialMissing);
        }

        // 8. The CAS. No operation id and no Vault baseline, so no marker is claimed: this is the
        //    existing combined primitive in its NO-SECRET form. Adoption performs zero Vault
        //    mutation, and the argument guards refuse a baseline without a marker anyway.
        var outcome = await configuration.TryReplaceConfigurationAndBeginSecretMutationAsync(
            organizationId, connectorId,
            expectedRevision: row.ConfigurationRevision,
            schemaVersion: provider.Definition.SchemaVersion,
            document: validated,
            secretMutationOperationId: null,
            vaultBaseVersion: null,
            ct);

        if (outcome.Status != ConnectorConfigurationWriteStatus.Success)
        {
            await CompleteAsync(organizationId, connectorId, actor,
                OdooAdoptionAuditActions.AdoptionCompleted, "conflict", null, ct);
            return Adopt(OdooAdoptionStatus.Conflict);
        }

        await CompleteAsync(organizationId, connectorId, actor,
            OdooAdoptionAuditActions.AdoptionCompleted, "adopted", outcome.NewRevision, ct);

        logger.LogInformation(
            "Odoo connector adopted into generic configuration connector_id={ConnectorId} org={OrgId} revision={Revision}",
            connectorId, organizationId, outcome.NewRevision);

        return new OdooAdoptionResult
        {
            Status = OdooAdoptionStatus.Success,
            ConfigurationRevision = outcome.NewRevision,
        };
    }

    // ── Activation ────────────────────────────────────────────────────────────

    /// <summary>
    /// The cutover. Tests the exact candidate revision against the live instance and, only on
    /// success, records verification through the EXISTING CAS — which can assign nothing but the
    /// epoch that was actually tested.
    /// </summary>
    public async Task<OdooActivationResult> ActivateAsync(
        string organizationId, Guid connectorId, string? ifMatchHeader,
        ConnectorConfigurationActor actor, CancellationToken ct = default)
    {
        var resolution = await resolver.ResolveCandidateForActivationAsync(organizationId, connectorId, ct);

        if (resolution.Status == OdooExecutionResolutionStatus.NotFound)
            return Activation(OdooActivationStatus.NotFound);

        if (resolution.Status == OdooExecutionResolutionStatus.NotCandidate)
            return Activation(OdooActivationStatus.NotCandidate);

        var row = resolution.Ownership!;

        var precondition = ConnectorConfigurationETag.Parse(ifMatchHeader);
        switch (precondition.Parse)
        {
            case RevisionPreconditionParse.Missing:
                return Activation(OdooActivationStatus.PreconditionRequired);
            case RevisionPreconditionParse.Malformed:
                return Activation(OdooActivationStatus.PreconditionMalformed);
        }
        if (precondition.ExpectedRevision != row.ConfigurationRevision)
            return Activation(OdooActivationStatus.PreconditionFailed);

        if (!resolution.IsRunnable)
            return new OdooActivationResult
            {
                Status = OdooActivationStatus.Blocked,
                CurrentConfigurationRevision = row.ConfigurationRevision,
                Message = resolution.Reason,
            };

        var testedRevision = row.ConfigurationRevision;
        var schemaVersion = row.ConfigurationSchemaVersion!.Value;

        // PRE-ACTION AUDIT — FAIL CLOSED, BEFORE ANY EXTERNAL ODOO CONTACT.
        //
        // A one-way ownership transition must leave a durable record even if the process dies
        // during the network call. "Ordinary test-connection has never audited" is not a precedent:
        // ordinary test-connection has never transferred ownership.
        try
        {
            await audit.WriteRequestedAsync(
                organizationId, connectorId, actor, row.SourceSystem,
                expectedRevision: testedRevision,
                schemaVersion: schemaVersion,
                changedValueKeys: [],
                secretOperations: [],
                ct);
        }
        // O2c: NO EXCEPTION OBJECT. Same unbounded audit-repository catch as adoption's.
        catch (Exception ex)
        {
            logger.LogError(
                "Activation refused — audit unavailable connector_id={ConnectorId} org={OrgId} kind={Kind}",
                connectorId, organizationId, OdooFailure.FromException(ex).Kind);
            return Activation(OdooActivationStatus.AuditUnavailable);
        }

        var connector = await odooService.GetConnectorAsync(organizationId, connectorId, ct);
        var test = await odooService.RunTestAsync(connector, organizationId, resolution, ct);

        if (!test.Success)
        {
            await CompleteAsync(organizationId, connectorId, actor,
                OdooAdoptionAuditActions.ActivationCompleted, "connection_failed", null, ct);
            return new OdooActivationResult
            {
                Status = OdooActivationStatus.ConnectionFailed,
                ConnectionSucceeded = false,
                VerificationApplied = false,
                TestedConfigurationRevision = testedRevision,
                CurrentConfigurationRevision = testedRevision,
                Message = test.Message,
            };
        }

        // THE CUTOVER STATEMENT. The existing primitive, unchanged: it can assign only the epoch
        // that was tested, only while that epoch is still stored, its schema still matches, and no
        // marker exists. No new verification SQL was written for D5.
        var verification = await configuration.TryMarkConfigurationVerifiedAsync(
            organizationId, connectorId, testedRevision, schemaVersion, ct);

        var current = await configuration.GetOwnershipRowAsync(organizationId, connectorId, ct);

        var status = verification.Status switch
        {
            ConnectorVerificationWriteStatus.Success => OdooActivationStatus.Activated,
            ConnectorVerificationWriteStatus.VerificationStale =>
                OdooActivationStatus.ConfigurationChangedDuringVerification,
            ConnectorVerificationWriteStatus.SecretMutationInProgress =>
                OdooActivationStatus.SecretMutationStarted,
            _ => OdooActivationStatus.NotFound,
        };

        await CompleteAsync(organizationId, connectorId, actor,
            OdooAdoptionAuditActions.ActivationCompleted,
            status.ToString().ToLowerInvariant(),
            status == OdooActivationStatus.Activated ? testedRevision : null, ct);

        if (status == OdooActivationStatus.Activated)
        {
            logger.LogInformation(
                "Odoo connector ACTIVATED on generic configuration connector_id={ConnectorId} org={OrgId} revision={Revision}",
                connectorId, organizationId, testedRevision);
        }

        return new OdooActivationResult
        {
            Status = status,
            // Both are reported, because after T1 they became different statements. A client that
            // saw only "success" would leave a connector that never executes.
            ConnectionSucceeded = true,
            VerificationApplied = status == OdooActivationStatus.Activated,
            TestedConfigurationRevision = testedRevision,
            CurrentConfigurationRevision = current?.ConfigurationRevision ?? testedRevision,
            Message = test.Message,
        };
    }

    // ── Audit helper ──────────────────────────────────────────────────────────

    /// <summary>
    /// Completion audit is BEST EFFORT and structurally unable to propagate. By the time it runs
    /// the transition has already happened, and reporting an applied activation as a failure
    /// because a log row could not be written would be strictly worse than losing the row.
    /// </summary>
    private async Task CompleteAsync(
        string organizationId, Guid connectorId, ConnectorConfigurationActor actor,
        string action, string outcome, long? revision, CancellationToken ct,
        long expectedRevision = 0)
    {
        try
        {
            await audit.WriteCompletedBestEffortAsync(
                organizationId, connectorId, actor,
                expectedRevision: expectedRevision,
                resultingRevision: revision,
                outcome: outcome,
                configurationApplied: revision is not null,
                secretApplicationStatus: ConnectorSecretApplicationStatus.NotAttempted,
                markerCleared: null,
                ct);
        }
        // O2c: NO EXCEPTION OBJECT. Same unbounded audit-repository catch.
        catch (Exception ex)
        {
            logger.LogError(
                "Adoption/activation completion audit failed connector_id={ConnectorId} action={Action} kind={Kind}",
                connectorId, action, OdooFailure.FromException(ex).Kind);
        }
    }

    private static OdooAdoptionResult Adopt(OdooAdoptionStatus status) => new() { Status = status };

    private static OdooActivationResult Activation(OdooActivationStatus status) =>
        new() { Status = status };
}

/// <summary>Audit action names. Stable strings; changing one breaks historical queries.</summary>
public static class OdooAdoptionAuditActions
{
    public const string AdoptionRequested = "odoo_generic_adoption_requested";
    public const string AdoptionCompleted = "odoo_generic_adoption_completed";
    public const string ActivationRequested = "odoo_generic_activation_requested";
    public const string ActivationCompleted = "odoo_generic_activation_completed";
}
