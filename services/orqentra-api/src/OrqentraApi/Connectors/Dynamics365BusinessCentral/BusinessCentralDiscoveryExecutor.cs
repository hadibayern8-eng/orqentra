using OrqentraApi.Connectors.Framework;
using OrqentraApi.Connectors.Framework.EventTypeCoverage;
using OrqentraApi.Connectors.Framework.Execution;
using OrqentraApi.Connectors.Framework.Persistence;
using OrqentraApi.Secrets;
using OrqentraApi.Connectors.Framework.EventTypeFence;

namespace OrqentraApi.Connectors.Dynamics365BusinessCentral;

/// <summary>
/// Business Central's real discovery: which of the two approved entities the configured application can
/// read, learned with the least data the source can give, and persisted only when the answer is complete.
///
/// IT DECIDES NOTHING ABOUT ELIGIBILITY. It is reached only through the generic operational
/// orchestrator, after the operational gate approved this exact configuration epoch and the orchestrator
/// proved this executor's source identity. It holds no connector or configuration repository, no gate,
/// no builder and no verification path, so it has nothing to run an unadmitted connector WITH.
///
/// EXACTLY FIVE EXTERNAL ACTS, IN THIS ORDER, EACH AT MOST ONCE:
///   1. one Vault read for the client secret
///   2. one Microsoft Entra client-credentials token request
///   3. the S2 company probe — the SAME token, in the SAME operation, reading the configured company
///   4. one salesOrders collection probe
///   5. one itemLedgerEntries collection probe
/// The first GLOBAL failure ends the operation: no later probe is sent and nothing is persisted. An
/// entity-level 401, 403 or 404 is not a global failure, so the second entity is still probed.
///
/// WHY THE COMPANY PROBE. It establishes the baseline — token, environment and company all work right now
/// — before an entity-level refusal is read as a fact about that entity. It does not establish WHY an
/// entity was refused, and nothing here claims it does.
///
/// DISCOVERY WRITES NO HEALTH. Test Connection and Sync are the operations that record source
/// reachability; discovery reports what it learned to its caller and in its snapshot, which is the
/// behaviour the framework already has for discovery.
///
/// NO RETRY, NO CACHE. The token is a local of this one call. Two discoveries read the secret twice and
/// request two tokens.
/// </summary>
public sealed class BusinessCentralDiscoveryExecutor(
    ISecretStore secrets,
    BusinessCentralTokenClient tokenClient,
    BusinessCentralApiClient apiClient,
    IConnectorDiscoverySnapshotRepository snapshots,
    ILogger<BusinessCentralDiscoveryExecutor> logger)
    : IConnectorOperationExecutor<BusinessCentralRuntimeConfiguration, BusinessCentralDiscoveryRequest, ConnectorDiscoveryOutcome>,
      IConnectorNextRunPlanReporter<BusinessCentralRuntimeConfiguration, ConnectorDiscoveryOutcome>
{
    /// <summary>
    /// The field count of an ACCESSIBLE entity: the probe's <c>$select=id</c> was evaluated successfully,
    /// which confirms the endpoint recognizes exactly that one property. It is NOT a count of the entity's
    /// fields and it never depends on whether the collection happened to contain a row — no metadata is
    /// read and no business record is inspected to produce it.
    /// </summary>
    private const int ConfirmedSelectedFieldCount = 1;

    private const string SalesGroup = "sales";
    private const string InventoryGroup = "inventory";

    public string SourceSystem => BusinessCentralSourceIdentity.SourceSystem;

    /// <summary>
    /// RUNTIME EVENT-TYPE H1b — discovery dispatches no connector event, so it is NON-EMITTING.
    /// </summary>
    public Task<ConnectorRunPlan<BusinessCentralDiscoveryRequest>> FreezePlanAsync(
        ConnectorExecutionContext context,
        BusinessCentralRuntimeConfiguration configuration,
        BusinessCentralDiscoveryRequest request,
        CancellationToken ct = default)
        => Task.FromResult(ConnectorRunPlan<BusinessCentralDiscoveryRequest>.NonEmitting(request));

    /// <summary>
    /// RUNTIME EVENT-TYPE H1c — Business Central discovery does NOT redefine the run plan: the next normal sync runs the
    /// streams the approved configuration enables, so that is what is reported (H1a semantics). A failed discovery
    /// reports nothing.
    /// </summary>
    public ProducibleEventTypes? NextNormalRunPlan(
        BusinessCentralRuntimeConfiguration configuration, ConnectorDiscoveryOutcome result)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(result);
        return result.Status == ConnectorOperationStatus.Failed
            ? null
            : BusinessCentralProducibleEventTypes.ForConfiguration(configuration);
    }

    public async Task<ConnectorDiscoveryOutcome> ExecuteAsync(
        ConnectorExecutionContext context,
        BusinessCentralRuntimeConfiguration configuration,
        BusinessCentralDiscoveryRequest request,
        ConnectorEventTypeFence fence,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(configuration);

        if (context.ConnectorId is not { } connectorId)
        {
            throw new ArgumentException(
                "Business Central discovery requires an explicit connector id; it never infers a tenant's " +
                "sole instance for a source system.",
                nameof(context));
        }

        var organizationId = context.OrganizationId;
        var startedAt = DateTimeOffset.UtcNow;

        // ── 1. ONE AUTHORITATIVE SECRET READ ──────────────────────────────────
        // A VaultSecretStoreException propagates untouched: a credential-store outage says nothing about
        // this connector. Caller cancellation propagates for the same reason.
        var clientSecret = await secrets.GetSecretAsync(
            configuration.CredentialReference, BusinessCentralConfigurationProvider.Keys.ClientSecret, ct);

        if (clientSecret is null)
        {
            logger.LogError(
                "Business Central discovery aborted - client secret missing connector_id={ConnectorId}",
                connectorId);
            return Failed(startedAt, BusinessCentralSourceMessages.MissingClientSecret);
        }

        // ── 2. ONE TOKEN REQUEST ──────────────────────────────────────────────
        var token = await tokenClient.AcquireAsync(
            configuration.EntraTenantId, configuration.ClientId, clientSecret, ct);

        if (!token.Succeeded)
            return GlobalFailure(startedAt, connectorId, "token", token.Message);

        // ── 3. THE COMPANY BASELINE ───────────────────────────────────────────
        // Any failure here — a refusal, an unresolved company, a throttle, a timeout, a malformed or
        // oversized answer, a redirect — is global. It is never recorded as two inaccessible entities.
        var company = await apiClient.ProbeCompanyAsync(
            configuration.EnvironmentName, configuration.CompanyId, token.Token, ct);

        if (!company.Succeeded)
            return GlobalFailure(startedAt, connectorId, "company", company.Message);

        // ── 4 and 5. THE TWO APPROVED ENTITIES, IN A FIXED ORDER ──────────────
        var salesOrders = await apiClient.ProbeEntityCollectionAsync(
            configuration.EnvironmentName, configuration.CompanyId,
            BusinessCentralDiscoveryEntity.SalesOrders, token.Token, ct);

        if (salesOrders.Access == BusinessCentralEntityAccess.Failed)
            return GlobalFailure(startedAt, connectorId, "salesOrders", salesOrders.Message);

        var itemLedgerEntries = await apiClient.ProbeEntityCollectionAsync(
            configuration.EnvironmentName, configuration.CompanyId,
            BusinessCentralDiscoveryEntity.ItemLedgerEntries, token.Token, ct);

        if (itemLedgerEntries.Access == BusinessCentralEntityAccess.Failed)
            return GlobalFailure(startedAt, connectorId, "itemLedgerEntries", itemLedgerEntries.Message);

        // ── 6. BOTH ENTITIES PRODUCED A DURABLE FACT: the discovery is complete ──
        IReadOnlyList<ConnectorDiscoveredEntity> entities =
        [
            Entity(BusinessCentralDiscoveryEntity.SalesOrders, salesOrders.Access),
            Entity(BusinessCentralDiscoveryEntity.ItemLedgerEntries, itemLedgerEntries.Access),
        ];

        // ── 7. A cancelled caller persists nothing ────────────────────────────
        ct.ThrowIfCancellationRequested();

        // ── 8. APPEND THE SNAPSHOT, AT THE CAPTURED EPOCH ─────────────────────
        // The revision is the one the gate admitted, carried on the approved configuration — never
        // whatever is current now. A database failure propagates: it is not a source failure and not an
        // entity fact, and reporting success without the durable snapshot would be untrue.
        await snapshots.AppendSuccessAsync(
            organizationId, connectorId, entities, sourceVersion: null, configuration.ConfigurationRevision, ct);

        // ── 9. SUCCEEDED, whatever the entities' accessibility ────────────────
        return new ConnectorDiscoveryOutcome
        {
            Operation = ConnectorOperation.Discovery,
            Status = ConnectorOperationStatus.Succeeded,
            StartedAt = startedAt,
            CompletedAt = DateTimeOffset.UtcNow,
            Message = BusinessCentralSourceMessages.DiscoveryCompleted,
            // The POST entity wire shape carries no access_error, so each inaccessible entity is also
            // named here — canonical entity key plus fixed connector-authored text, nothing else.
            Warnings = entities
                .Where(e => !e.Accessible)
                .Select(e => $"{e.Name}: {e.AccessError}")
                .ToList(),
            Entities = entities,
            EntitiesDiscovered = entities.Count,
            EntitiesRecommendedForSync = entities.Count(e => e.RecommendedForSync),
            // Standard API "v2.0" is an API version, not the Business Central product version, and no
            // additional vendor call is made to manufacture one.
            SourceVersion = null,
        };
    }

    /// <summary>
    /// The generic entity for one durable fact. <c>recommended_for_sync</c> equals accessibility for the two
    /// approved v1 entities, and the configuration's sync toggles do not alter any of it.
    /// </summary>
    private static ConnectorDiscoveredEntity Entity(
        BusinessCentralDiscoveryEntity entity, BusinessCentralEntityAccess access)
    {
        var name = BusinessCentralEndpointPolicy.EntitySourceKey(entity);
        var group = entity switch
        {
            BusinessCentralDiscoveryEntity.SalesOrders => SalesGroup,
            BusinessCentralDiscoveryEntity.ItemLedgerEntries => InventoryGroup,
            _ => throw new InvalidOperationException("The Business Central discovery entity has no group."),
        };

        return access switch
        {
            // "available" means operationally: NOT reported absent by the endpoint.
            BusinessCentralEntityAccess.Accessible => new ConnectorDiscoveredEntity
            {
                Name = name,
                Group = group,
                Available = true,
                Accessible = true,
                RecommendedForSync = true,
                FieldCount = ConfirmedSelectedFieldCount,
                AccessError = null,
            },
            BusinessCentralEntityAccess.AccessDenied => new ConnectorDiscoveredEntity
            {
                Name = name,
                Group = group,
                Available = true,
                Accessible = false,
                RecommendedForSync = false,
                FieldCount = 0,
                AccessError = BusinessCentralSourceMessages.EntityAccessDenied,
            },
            BusinessCentralEntityAccess.NotAvailable => new ConnectorDiscoveredEntity
            {
                Name = name,
                Group = group,
                Available = false,
                Accessible = false,
                RecommendedForSync = false,
                FieldCount = 0,
                AccessError = BusinessCentralSourceMessages.EntityNotAvailable,
            },
            _ => throw new InvalidOperationException("A failed entity probe is not an entity fact."),
        };
    }

    private ConnectorDiscoveryOutcome GlobalFailure(
        DateTimeOffset startedAt, Guid connectorId, string step, string message)
    {
        // The step and the connector only. The message is a fixed constant the caller receives anyway.
        logger.LogWarning(
            "Business Central discovery failed at the {Step} step connector_id={ConnectorId}",
            step, connectorId);
        return Failed(startedAt, message);
    }

    private static ConnectorDiscoveryOutcome Failed(DateTimeOffset startedAt, string message) => new()
    {
        Operation = ConnectorOperation.Discovery,
        Status = ConnectorOperationStatus.Failed,
        StartedAt = startedAt,
        CompletedAt = DateTimeOffset.UtcNow,
        Message = message,
    };
}
