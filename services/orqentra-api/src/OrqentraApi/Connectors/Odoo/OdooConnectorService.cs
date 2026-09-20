using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using OrqentraApi.Connectors.Framework;
using OrqentraApi.Connectors.Framework.Execution;
using OrqentraApi.Connectors.Models;
using OrqentraApi.Connectors.Odoo.Outbound;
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
    IHttpClientFactory            httpClientFactory,
    IConfiguration                configuration,
    IOdooSyncHistoryRepository    historyRepository,
    IOdooExecutionConfigurationResolver resolver,
    OdooConnectionTester                connectionTester,
    IConnectorHealthWriter              health,
    IConnectorOperationOrchestrator<
        OdooRuntimeConfiguration, ConnectorSyncRequest, OdooSyncResult> sync,
    ILogger<OdooConnectorService> logger) : IOdooConnectorService
{
    private static readonly JsonSerializerOptions JsonOpts = new(JsonSerializerDefaults.Web);

    // Stable base date for mock events — keeps idempotency keys identical across runs.
    private static readonly DateTimeOffset MockEventBase =
        new(2026, 1, 15, 8, 0, 0, TimeSpan.Zero);
    private static readonly string MockWriteDate = "2026-01-15 10:00:00";

    // Surfaced when a CONFIGURED connector's required secret is absent from the secret store.
    // Deliberately describes the operator action without naming the backing store implementation
    // (PostgreSQL/Vault) to the caller.
    private const string MissingCredentialMessage = OdooConnectionTester.MissingCredentialMessage;

    private static readonly (string Name, string Partner, double Amount, int Id)[] MockOrderData =
    {
        ("SO/2026/01042", "Acme Industries Ltd",      45600.0, 1042),
        ("SO/2026/01043", "Pacific Rim Technologies", 12800.0, 1043),
        ("SO/2026/01044", "Northern Supply Chain Co",  7500.0, 1044),
    };

    private readonly record struct MappedRecord(
        object Event,
        string RecordId,
        string WriteDate,
        DateTimeNormalizationResult? NormInfo = null);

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

        var run = await sync.RunAsync(context, request, ct);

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

    // ── Core sync logic ───────────────────────────────────────────────────────


    private async Task<OdooSyncResult> RunMockSyncAsync(
        ConnectorRecord connector, Guid connectorId, string organizationId,
        string syncMode, Guid syncRunId, CancellationToken ct)
    {
        var rawRecords = BuildMockRecords(connectorId.ToString(), organizationId);
        var ingestUrl  = IngestBaseUrl();
        var httpClient = httpClientFactory.CreateClient(OdooIngestClient.Name);

        var dispatched        = 0;
        var duplicatesSkipped = 0;
        var failedDispatch    = 0;

        foreach (var rec in rawRecords)
        {
            var key = ComputeIdempotencyKey(
                organizationId, connectorId.ToString(), "sale.order",
                rec.RecordId, "order_created", rec.WriteDate);

            // Unreachable dead code (see the note below), kept compiling against the O1a ownership contract
            // so no unfenced claim mutation survives anywhere. Its retirement is O4's.
            var claim = await historyRepository.AcquireSyncedRecordClaimAsync(
                organizationId, connectorId, "sale.order", rec.RecordId, key,
                Guid.NewGuid(), OdooClaimLease.Duration, ct);

            if (!claim.IsAcquired) { duplicatesSkipped++; continue; }
            var claimToken = claim.ClaimToken!.Value;

            try
            {
                var json = JsonSerializer.Serialize(rec.Event, JsonOpts);
                using var content = new StringContent(json, Encoding.UTF8, "application/json");
                using var request = new HttpRequestMessage(HttpMethod.Post, $"{ingestUrl}/v1/events")
                {
                    Content = content,
                };

                // BOUNDED LIKE EVERY OTHER ODOO DISPATCH (Item 11, O2b). This path is unreachable, but the
                // client it resolves has no timeout of its own, so it does not get to be the one exception.
                var response = await OdooTransport.SendIngestAsync(
                    httpClient, request, OdooHttpDeadlines.Default.Ingest,
                    OdooTransportMessages.IngestTimedOut, ct);

                // The same acknowledgement invariant as every other Odoo dispatch: only 202 may mark a
                // record dispatched. This path is unreachable, but it must not be the one place a generic
                // 2xx still closes a claim.
                if (response.Status == System.Net.HttpStatusCode.Accepted)
                {
                    await historyRepository.MarkDispatchedAsync(organizationId, connectorId, key, claimToken, ct);
                    dispatched++;
                }
                else
                {
                    await historyRepository.MarkDispatchFailedAsync(organizationId, connectorId, key, claimToken, ct);
                    failedDispatch++;
                }
            }
            catch (Exception) when (!ct.IsCancellationRequested)
            {
                await historyRepository.MarkDispatchFailedAsync(organizationId, connectorId, key, claimToken, ct);
                failedDispatch++;
                // O2c: no exception text, and no idempotency key — the key is derived from the record's
                // own content, so it is record-shaped data in an ordinary log line.
                logger.LogError(
                    "Mock dispatch failed connector_id={ConnectorId} kind={Kind}",
                    connectorId, OdooFailureKind.IngestNotAcknowledged);
            }
        }

        if (dispatched > 0)
        {
            // A mock dispatch is NOT evidence that a source answered, so this records only the
            // completed cycle — never reachability, and never a cleared failure streak. (This path is
            // currently unreachable: syncMode is the literal "real". It is cut over anyway so no
            // whole-row health write survives anywhere in connector execution.)
            await health.RecordSuccessfulSyncAsync(organizationId, connectorId, ct);
            // EventsIngestedToday is NOT incremented here — computed from ClickHouse in List().
        }

        // The whole-row UpdateAsync that stood here existed ONLY to persist the health fields set
        // just above. With health written by (organization, connector) it would now rewrite twenty-two
        // columns to move updated_at, which is exactly the lost-update mechanism this slice removes.
        var status = failedDispatch == 0 ? "success"
                   : dispatched > 0     ? "partial_success"
                   : "failed";

        await historyRepository.FinishRunAsync(
            syncRunId, organizationId, status,
            rawRecords.Count, dispatched, duplicatesSkipped, failedDispatch, null, ct);

        return new OdooSyncResult(
            SyncRunId:         syncRunId, EventsDispatched: dispatched,
            SyncMode:          syncMode,  Status: status,
            CompletedAt:       DateTimeOffset.UtcNow,
            RecordsFetched:    rawRecords.Count,
            DuplicatesSkipped: duplicatesSkipped,
            FailedRecords:     failedDispatch);
    }

    // Sync's client resolution and its runtime-hint write moved to OdooSyncExecutor, together with
    // the source authentication they performed. Nothing here reaches Odoo any more.

    // ── Mapping ───────────────────────────────────────────────────────────────

    private static MappedRecord MapOrderToRecord(
        OdooSaleOrder order, string connectorId, string organizationId,
        string? connectorTimezone = null, string? dateFormat = null)
    {
        var writeDateNorm = OdooDateTimeNormalizer.Normalize(
            order.WriteDate, fallbackIso: DateTimeOffset.UtcNow.ToString("O"),
            connectorTimezone: connectorTimezone, dateFormat: dateFormat);

        var eventTimeNorm = OdooDateTimeNormalizer.Normalize(
            order.DateOrder, fallbackIso: DateTimeOffset.UtcNow.ToString("O"),
            connectorTimezone: connectorTimezone, dateFormat: dateFormat);

        var evt = (object)new
        {
            organization_id = organizationId,
            connector_id    = connectorId,
            event_time      = eventTimeNorm.NormalizedValue,
            source_category = "erp",
            source_system   = "odoo",
            source_raw      = order.Name,
            department      = order.TeamName.Length > 0 ? order.TeamName : (string?)null,
            location        = order.Warehouse.Length > 0 ? order.Warehouse : (string?)null,
            payload = new
            {
                _source_event_type    = "order_created",
                _source_record_id     = order.Id.ToString(),
                _source_record_model  = "sale.order",
                _category             = "financial",
                _subcategory          = "order_created",
                _preliminary_severity = "info",
                _entities             = new[]
                {
                    new
                    {
                        type         = "customer",
                        canonical_id = $"odoo:partner:{order.PartnerId}",
                        name         = order.PartnerName,
                        role         = "causal",
                    },
                },
                order_name    = order.Name,
                state         = order.State,
                amount_total  = order.AmountTotal,
                currency      = order.Currency,
                customer_id   = order.PartnerId,
                customer_name = order.PartnerName,
                warehouse     = order.Warehouse,
                line_count    = order.LineCount,
                salesperson   = order.Salesperson.Length > 0 ? order.Salesperson : (string?)null,
                write_date    = writeDateNorm.NormalizedValue,
                // Diagnostics — never includes API key or credentials
                _raw_event_time              = eventTimeNorm.OriginalValue,
                _event_time_normalization = new
                {
                    original_value   = eventTimeNorm.OriginalValue,
                    normalized_value = eventTimeNorm.NormalizedValue,
                    assumed_timezone = eventTimeNorm.AssumedTimezone,
                    parser_used      = eventTimeNorm.ParserUsed,
                    fallback_used    = eventTimeNorm.FallbackUsed,
                },
            },
        };

        return new MappedRecord(evt, order.Id.ToString(), writeDateNorm.NormalizedValue, eventTimeNorm);
    }

    private static List<MappedRecord> BuildMockRecords(
        string connectorId, string organizationId)
    {
        return MockOrderData.Select((o, i) =>
        {
            var eventTime = MockEventBase.AddHours(-i).ToString("O");
            var evt = (object)new
            {
                organization_id = organizationId,
                connector_id    = connectorId,
                event_time      = eventTime,
                source_category = "erp",
                source_system   = "odoo",
                source_raw      = o.Name,
                department      = "Enterprise Sales",
                location        = "Main Warehouse",
                payload = new
                {
                    _source_event_type    = "order_created",
                    _source_record_id     = o.Id.ToString(),
                    _source_record_model  = "sale.order",
                    _category             = "financial",
                    _subcategory          = "order_created",
                    _preliminary_severity = "info",
                    _entities             = new[]
                    {
                        new { type = "customer", canonical_id = $"odoo:partner:{o.Id}",
                              name = o.Partner, role = "causal" },
                    },
                    order_name    = o.Name,
                    state         = "sale",
                    amount_total  = o.Amount,
                    currency      = "USD",
                    customer_name = o.Partner,
                    warehouse     = "Main Warehouse",
                    line_count    = 2,
                    write_date    = MockWriteDate,
                },
            };
            return new MappedRecord(evt, o.Id.ToString(), MockWriteDate);
        }).ToList();
    }

    // ── Config helpers ────────────────────────────────────────────────────────



    // RequireOdooConnectorAsync was removed in Phase C1. It took a NULLABLE connector id and fell
    // back to sole-instance resolution, which is exactly the path a future caller could slip into
    // by omitting an argument. Core execution now calls GetConnectorAsync(org, Guid) directly, and
    // sole-instance resolution is reachable only through the explicitly named legacy helpers.

    // GetOdooConfig was REMOVED in D5-B. It had no callers left, but an unused direct reader of
    // the frozen legacy snapshot is exactly the thing a future edit reaches for when the resolver
    // seems like a detour — and reading it here would bypass the eligibility gate entirely.
    // Legacy interpretation belongs to IOdooExecutionConfigurationResolver and nowhere else.

    private string IngestBaseUrl() =>
        configuration["Odoo:IngestUrl"] ?? "http://localhost:3001";

    // ── Idempotency ───────────────────────────────────────────────────────────

    private static string ComputeIdempotencyKey(
        string organizationId, string connectorId,
        string modelName, string recordId, string eventType, string writeDate)
    {
        var input = $"{organizationId}:{connectorId}:odoo:{modelName}:{recordId}:{eventType}:{writeDate}";
        var hash  = SHA256.HashData(Encoding.UTF8.GetBytes(input));
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    // ── Message helpers ───────────────────────────────────────────────────────

}
