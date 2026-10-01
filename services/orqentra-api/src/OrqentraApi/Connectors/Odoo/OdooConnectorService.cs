using System.Collections.Concurrent;
using OrqentraApi.Connectors.Framework;
using OrqentraApi.Connectors.Framework.Execution;
using OrqentraApi.Connectors.Models;
using OrqentraApi.Secrets;

namespace OrqentraApi.Connectors.Odoo;

/// <summary>
/// The shared Odoo connector service: the ONE Sync funnel every entry point reaches, plus the legacy
/// test-connection path and the sole-instance helpers the id-less routes need.
///
/// SYNC IS LIVE ON THE GENERIC OPERATIONAL ORCHESTRATOR. <see cref="SyncNowAsync"/> no longer
/// resolves its own eligibility, holds no overlap lock, reads no credential, performs no source
/// authentication, runs no model loop, writes no runtime hint and persists no health. It hands a
/// trusted <see cref="ConnectorExecutionContext"/> and a CLOSED
/// <see cref="ConnectorSyncRequest"/> to
/// <see cref="IConnectorOperationOrchestrator{TConfiguration, TRequest, TResult}"/>, which performs
/// the one ownership read, applies the generic operational invariant, proves the executor's source
/// identity against the PERSISTED one, and only then reaches <see cref="OdooSyncExecutor"/> with an
/// already-approved configuration.
///
/// IT NO LONGER READS THE CONNECTOR ROW TO SYNC. That read had exactly two reasons and both are
/// gone: it supplied a <c>ConnectorRecord</c> for the old whole-row health write, which
/// <see cref="IConnectorHealthWriter"/> replaced at 289e56f, and it re-asserted the source system
/// from a SECOND row version, which the generic gate now establishes from ONE. Removing it takes the
/// complete generic HTTP sync path from three connector reads to two.
///
/// IT STILL HOLDS <see cref="IOdooExecutionConfigurationResolver"/>, AND THAT IS CORRECT. Legacy
/// test-connection calls <c>ResolveDesiredAsync</c>, which is a DIFFERENT question from operational
/// eligibility: a connector whose configuration changed after activation is operationally blocked,
/// and a test is precisely the way out of that state. Only the OPERATIONAL call is gone from here —
/// <c>ResolveOperationalAsync</c> has no caller in this file, which a structural guard asserts by
/// call token rather than by the presence of the resolver type.
/// </summary>
public sealed class OdooConnectorService(
    IConnectorRepository          repository,
    IOdooSyncHistoryRepository    historyRepository,
    IOdooExecutionConfigurationResolver resolver,
    OdooConnectionTester                connectionTester,
    IConnectorHealthWriter              health,
    IConnectorOperationOrchestrator<
        OdooRuntimeConfiguration, OdooSyncExecution, OdooSyncResult> sync,
    ILogger<OdooConnectorService> logger) : IOdooConnectorService
{
    // Surfaced when a CONFIGURED connector's required secret is absent from the secret store.
    // Deliberately describes the operator action without naming the backing store implementation
    // (PostgreSQL/Vault) to the caller.
    private const string MissingCredentialMessage = OdooConnectionTester.MissingCredentialMessage;

    // THE OVERLAP LOCK MOVED TO OdooSyncExecutor AND MUST NOT BE DUPLICATED HERE. Two static
    // dictionaries keyed on the same connector id would be two independent guards: a sync entering
    // through one and a sync entering through the other would each believe it held exclusivity. There
    // is exactly one, and it lives with the code that performs the work.

    // ── Public ────────────────────────────────────────────────────────────────

    public Task<ConnectorRecord> GetConnectorAsync(
        string organizationId, Guid connectorId, CancellationToken ct = default)
        => OdooConnectorInstance.RequireAsync(repository, organizationId, connectorId, ct);

    // ── Legacy compatibility: sole-instance resolution ────────────────────────
    // Exists ONLY for the four id-less /v1/connectors/odoo/* execution POSTs. Deliberately named so
    // a caller cannot fall into sole-instance behaviour by omitting an argument. The tolerant
    // "null when none" variant retired with the source-wide reads that needed it (C+1).

    public async Task<Guid> RequireSoleConnectorIdAsync(
        string organizationId, CancellationToken ct = default)
    {
        var candidates = await OdooConnectorInstance.FindAllAsync(repository, organizationId, ct);
        return candidates.Count switch
        {
            0 => throw new KeyNotFoundException(
                $"No Odoo connector registered for organization {organizationId}"),
            1 => candidates[0].ConnectorId,
            _ => throw new AmbiguousConnectorInstanceException(
                organizationId, candidates.Select(c => c.ConnectorId).ToList()),
        };
    }

    // ConfigureAsync is RETIRED — see IOdooConnectorService for why it is deleted rather than
    // left unused. Its three writes (the legacy snapshot, credential_ref, and the Vault api_key)
    // are now respectively: the generic configuration document, a server-owned reference minted at
    // registration, and an audited CAS-fenced secret mutation.

    public async Task<OdooTestResult> TestConnectionAsync(
        string organizationId, Guid connectorId, CancellationToken ct = default)
    {
        var connector = await GetConnectorAsync(organizationId, connectorId, ct);

        // ORDINARY test-connection uses the DESIRED resolver, which is not the same as the
        // operational one: a connector whose configuration changed after activation is
        // operationally blocked, and this test is precisely the way out of that state. The mirror
        // case matters just as much — a frozen adoption candidate is RUNNING on legacy, so this
        // tests legacy and comes back with CanVerify=false, which is what stops an Operate-role
        // caller from surrendering legacy ownership by pressing Test.
        var resolution = await resolver.ResolveDesiredAsync(organizationId, connectorId, ct);
        return await RunTestAsync(connector, organizationId, resolution, ct);
    }

    /// <summary>
    /// ONE external-test implementation, shared by ordinary test-connection and by first
    /// activation. Activation must prove the same thing in the same way — forking it would let the
    /// two drift, and the ownership transition is the worst place for a divergence to hide.
    /// </summary>
    public async Task<OdooTestResult> RunTestAsync(
        ConnectorRecord connector, string organizationId,
        OdooExecutionResolution resolution, CancellationToken ct)
    {
        switch (resolution.Status)
        {
            case OdooExecutionResolutionStatus.NotFound:
                throw new KeyNotFoundException(
                    $"Connector {connector.ConnectorId} not found for organization {organizationId}");

            case OdooExecutionResolutionStatus.BlockedRecovery:
            case OdooExecutionResolutionStatus.SchemaUnsupported:
            case OdooExecutionResolutionStatus.Invalid:
            case OdooExecutionResolutionStatus.NotCandidate:
                // Blocked by STATE, not by a failure. Health is deliberately untouched: a connector
                // waiting for an operator is not an unhealthy connector, and marking it so would
                // burn consecutive_failures and trip whatever later alerts on it.
                return new OdooTestResult(
                    Success:   false,
                    Message:   resolution.Reason ?? "This connector cannot be tested in its current state.",
                    CheckedAt: DateTimeOffset.UtcNow,
                    MockMode:  false);

            case OdooExecutionResolutionStatus.Unconfigured:
                return new OdooTestResult(
                    Success:  true,
                    Message:  "[LOCAL DEV MOCK] No API key configured. " +
                              "Configure the connector with real credentials to test real connectivity.",
                    CheckedAt: DateTimeOffset.UtcNow,
                    MockMode:  true);
        }

        // EVERYTHING BELOW THE STATE SWITCH NOW LIVES IN ONE PLACE. OdooConnectionTester holds the
        // secret check, the Vault read, auto-detect/explicit mode, the runtime-hint patch, health
        // and every message — unchanged. Ordinary test-connection and first legacy activation both
        // arrive here, so they still prove the same thing in the same way.
        //
        // The blocked and UNCONFIGURED branches stay ABOVE this call on purpose: the local-dev mock
        // success is an Odoo compatibility affordance and must never look like evidence that a real
        // instance answered.
        return await connectionTester.RunAsync(
            connector.ConnectorId, organizationId, resolution.Configuration!, ct);
    }

    /// <summary>
    /// THE ONE SYNC FUNNEL. The generic connector-id route, the legacy sole-instance route and the
    /// background scheduler all arrive here, which is why the gate sits here rather than in any one
    /// of them.
    ///
    /// THE CONTEXT IS PASSED THROUGH, NOT REBUILT. On the generic route it is the exact instance the
    /// controller minted from the validated JWT, the route id, the subject claim and the request's
    /// own provenance; the legacy route builds an equally complete one from the same shared helper;
    /// the scheduler builds a truthful System one. Reconstructing a thinner context here would
    /// discard attribution the platform already established. Provenance stays DESCRIPTIVE and is
    /// never an eligibility input.
    ///
    /// THE TRIGGER IS A CLOSED ENUM, NOT A STRING. It arrives on the request and is converted to its
    /// persisted history label inside the executor, at the persistence boundary. No HTTP route
    /// accepts trigger text, so no caller can claim to be the scheduler.
    /// </summary>
    public async Task<OdooSyncResult> SyncNowAsync(
        ConnectorExecutionContext context,
        ConnectorSyncRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(request);

        // Named for the caller's benefit only — the gate reads the connector id off the context
        // itself and refuses a context without one rather than inferring a sole instance.
        var connectorId = context.ConnectorId
            ?? throw new ArgumentException(
                "An Odoo sync requires an explicit ConnectorId on the execution context. An "
                + "organization may own several Odoo connector instances, so the instance cannot be "
                + "inferred from the organization alone.",
                nameof(context));

        // H1b: the executor freezes the plan into this request at admission; the caller supplies none.
        var run = await sync.RunAsync(context, new OdooSyncExecution { Request = request }, ct);

        // ── NOT FOUND: missing, or another tenant's. Deliberately the same answer ──
        // The generic layer already established this from its own ownership read, so recovering the
        // 404 costs no second read. Mapping it onto an ordinary blocked result would turn a deletion
        // race — and every cross-tenant id — into HTTP 200 with a failure body, silently replacing a
        // security-relevant 404. The message matches what the removed connector read produced,
        // because a caller must not be able to tell the two implementations apart.
        if (run.Eligibility == ConnectorExecutionEligibility.NotFound)
            throw new KeyNotFoundException($"Connector {connectorId} not found");

        // ── REFUSED BY STATE: the existing skipped result, unchanged ──────────────
        // Blocked by STATE, and deliberately recorded NOWHERE but the log.
        //
        // No sync run is started: the scheduler ticks on a fixed interval, and a history row per tick
        // would bury real sync history under identical entries for one connector awaiting an
        // operator. Not a failure either: health is not verification, so an unverified connector must
        // not accumulate consecutive_failures or a LastError while it waits. The executor is never
        // reached, so Vault, the network, history, health and ingest are all untouched.
        if (!run.Ran)
        {
            logger.LogInformation(
                "Sync skipped — {Reason} connector_id={ConnectorId} org={OrgId}",
                run.BlockedReason, connectorId, context.OrganizationId);

            return new OdooSyncResult(
                SyncRunId:        Guid.NewGuid(),
                EventsDispatched: 0,
                SyncMode:         "blocked",
                Status:           "skipped",
                CompletedAt:      DateTimeOffset.UtcNow,
                Error:            run.Reason ?? "Configuration is not eligible for execution.",
                BlockedReason:    OdooBlockedReason.From(run.BlockedReason));
        }

        return run.Result!;
    }

    // GetSyncHistoryAsync is RETIRED (C+1) — see IOdooConnectorService.

    // GetConfigAsync is RETIRED — see IOdooConnectorService.

    // Sync's client resolution and its runtime-hint write moved to OdooSyncExecutor, together with
    // the source authentication they performed. Nothing here reaches Odoo any more.

    // ── Config helpers ────────────────────────────────────────────────────────



    // RequireOdooConnectorAsync was removed in Phase C1. It took a NULLABLE connector id and fell
    // back to sole-instance resolution, which is exactly the path a future caller could slip into
    // by omitting an argument. Core execution now calls GetConnectorAsync(org, Guid) directly, and
    // sole-instance resolution is reachable only through the explicitly named legacy helpers.

    // GetOdooConfig was REMOVED in D5-B. It had no callers left, but an unused direct reader of
    // the frozen legacy snapshot is exactly the thing a future edit reaches for when the resolver
    // seems like a detour — and reading it here would bypass the eligibility gate entirely.
    // Legacy interpretation belongs to IOdooExecutionConfigurationResolver and nowhere else.

    // ── Message helpers ───────────────────────────────────────────────────────

}
