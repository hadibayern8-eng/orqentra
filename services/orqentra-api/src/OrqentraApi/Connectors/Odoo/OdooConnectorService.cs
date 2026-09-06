using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using OrqentraApi.Connectors.Models;
using OrqentraApi.Events;
using OrqentraApi.Secrets;

namespace OrqentraApi.Connectors.Odoo;

public sealed class OdooConnectorService(
    IConnectorRepository          repository,
    ISecretStore                  secretStore,
    IOdooApiClientFactory         apiClientFactory,
    IHttpClientFactory            httpClientFactory,
    IConfiguration                configuration,
    IOdooSyncHistoryRepository    historyRepository,
    OdooModelSyncOrchestrator     orchestrator,
    IEventRepository              eventRepository,
    IOdooExecutionConfigurationResolver resolver,
    IConnectorConfigurationRepository   configurationRepository,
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
    private const string MissingCredentialMessage =
        "Odoo connector credential is missing from the secret store. " +
        "Reconfigure the connector with a valid API key.";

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

    // ── Per-connector in-process sync lock ────────────────────────────────────
    // Prevents concurrent manual / scheduled syncs from the same process instance
    // from dispatching duplicate events. The atomic DB claim (TryClaimSyncedRecordAsync)
    // handles multi-instance correctness; the semaphore is the fast in-process guard.
    private static readonly ConcurrentDictionary<Guid, SemaphoreSlim> _syncLocks = new();

    private static SemaphoreSlim GetOrCreateSyncLock(Guid connectorId) =>
        _syncLocks.GetOrAdd(connectorId, _ => new SemaphoreSlim(1, 1));

    // ── Public ────────────────────────────────────────────────────────────────

    public Task<ConnectorRecord> GetConnectorAsync(
        string organizationId, Guid connectorId, CancellationToken ct = default)
        => OdooConnectorInstance.RequireAsync(repository, organizationId, connectorId, ct);

    // ── Legacy compatibility: sole-instance resolution ────────────────────────
    // These exist ONLY for the id-less /v1/connectors/odoo/* routes. They are deliberately named
    // so a caller cannot fall into sole-instance behaviour by omitting an argument.

    public async Task<Guid?> TryResolveSoleConnectorIdAsync(
        string organizationId, CancellationToken ct = default)
    {
        var candidates = await OdooConnectorInstance.FindAllAsync(repository, organizationId, ct);
        return candidates.Count switch
        {
            0 => null,
            1 => candidates[0].ConnectorId,
            _ => throw new AmbiguousConnectorInstanceException(
                organizationId, candidates.Select(c => c.ConnectorId).ToList()),
        };
    }

    public async Task<Guid> RequireSoleConnectorIdAsync(
        string organizationId, CancellationToken ct = default)
    {
        var sole = await TryResolveSoleConnectorIdAsync(organizationId, ct);
        return sole ?? throw new KeyNotFoundException(
            $"No Odoo connector registered for organization {organizationId}");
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

        var config = resolution.Configuration!;
        var reference = config.CredentialReference;
        var hasKey = await secretStore.HasSecretAsync(reference, "api_key", ct);

        // A configured connector whose required secret is absent is a hard credential failure. It
        // must never be reported as a successful mock connection.
        if (!hasKey)
        {
            logger.LogError(
                "Odoo test connection aborted — credential missing connector_id={ConnectorId} org={OrgId}",
                connector.ConnectorId, organizationId);
            await UpdateHealthAsync(connector, organizationId, "failed", ct, MissingCredentialMessage);
            return new OdooTestResult(
                Success:   false,
                Message:   MissingCredentialMessage,
                CheckedAt: DateTimeOffset.UtcNow,
                MockMode:  false);
        }

        var apiKey = (await secretStore.GetSecretAsync(reference, "api_key", ct))!;

        return config.ApiMode == OdooApiMode.Auto
            ? await TestWithAutoDetectAsync(
                connector, organizationId, config, config.Url, config.Database,
                config.Username, apiKey, ct)
            : await TestWithExplicitModeAsync(
                connector, organizationId, config, config.Url, config.Database,
                config.Username, apiKey, config.ApiMode, ct);
    }

    public async Task<OdooSyncResult> SyncNowAsync(
        string organizationId, Guid requestedConnectorId,
        string trigger = "manual", CancellationToken ct = default)
    {
        // requestedConnectorId = what the caller addressed; connectorId below = what was resolved.
        var connector   = await GetConnectorAsync(organizationId, requestedConnectorId, ct);
        var connectorId = connector.ConnectorId;

        // OPERATIONAL resolver. This is the binding D4 -> D5 eligibility gate, and it sits here
        // rather than in a controller because three different entry points reach this method: the
        // legacy route, the generic execution route through OdooConnectorAdapter, and
        // OdooSchedulerService, which is not a route at all.
        var resolution = await resolver.ResolveOperationalAsync(organizationId, connectorId, ct);

        if (!resolution.IsRunnable)
        {
            // Blocked by STATE, and deliberately recorded NOWHERE but the log.
            //
            // No sync run is started: the scheduler ticks on a fixed interval, and a history row
            // per tick would bury real sync history under identical entries for one connector
            // awaiting an operator.
            //
            // Not a failure either: health is not verification, so an unverified connector must not
            // accumulate consecutive_failures or a LastError while it waits.
            logger.LogInformation(
                "Sync skipped — {Status} connector_id={ConnectorId} org={OrgId}",
                resolution.Status, connectorId, organizationId);
            // HEALTH IS DELIBERATELY UNTOUCHED. A connector waiting for an operator is not an
            // unhealthy connector; marking it so would burn consecutive_failures and trip whatever
            // later alerts on it, every time an admin saves a configuration and tests it tomorrow.
            return new OdooSyncResult(
                SyncRunId:        Guid.NewGuid(),
                EventsDispatched: 0,
                SyncMode:         "blocked",
                Status:           "skipped",
                CompletedAt:      DateTimeOffset.UtcNow,
                Error:            resolution.Reason ?? "Configuration is not eligible for execution.",
                BlockedReason:    OdooBlockedReason.From(resolution.Status));
        }

        var runtime   = resolution.Configuration!;
        var config    = RuntimeAsLegacyMap(runtime);
        var reference = runtime.CredentialReference;
        var hasKey    = await secretStore.HasSecretAsync(reference, "api_key", ct);

        // A configured connector whose secret is missing must FAIL. It must never silently degrade
        // into a mock sync, because that would fabricate events into the real pipeline
        // (Kafka -> ClickHouse). The run is still recorded as "real" so sync history shows a failed
        // real sync rather than a successful mock one.
        var credentialMissing = !hasKey;
        var syncMode = "real";

        // Fast in-process guard: if this connector is already syncing, return immediately.
        // The atomic DB claim (TryClaimSyncedRecordAsync) handles cross-instance safety.
        var syncLock = GetOrCreateSyncLock(connectorId);
        if (!await syncLock.WaitAsync(TimeSpan.Zero, ct))
        {
            logger.LogInformation(
                "Sync skipped — already in progress connector_id={ConnectorId} org={OrgId}",
                connectorId, organizationId);
            return new OdooSyncResult(
                SyncRunId:        Guid.NewGuid(),
                EventsDispatched: 0, SyncMode: syncMode,
                Status:           "skipped", CompletedAt: DateTimeOffset.UtcNow,
                Error:            "Sync already in progress for this connector");
        }

        try
        {
            return await RunSyncAsync(
                connector, runtime, config, connectorId, organizationId, syncMode, trigger,
                reference, credentialMissing, ct);
        }
        finally
        {
            syncLock.Release();
        }
    }

    public async Task<IReadOnlyList<OdooSyncRun>> GetSyncHistoryAsync(
        string organizationId, Guid connectorId, CancellationToken ct = default)
    {
        var connector = await GetConnectorAsync(organizationId, connectorId, ct);
        return await historyRepository.GetRecentRunsAsync(
            organizationId, connector.ConnectorId, 20, ct);
    }

    // GetConfigAsync is RETIRED — see IOdooConnectorService.

    // ── Core sync logic ───────────────────────────────────────────────────────

    private async Task<OdooSyncResult> RunSyncAsync(
        ConnectorRecord connector,
        OdooRuntimeConfiguration runtime,
        Dictionary<string, string>? config,
        Guid connectorId,
        string organizationId,
        string syncMode,
        string trigger,
        CredentialReference? reference,
        bool credentialMissing,
        CancellationToken ct)
    {
        var syncRunId = await historyRepository.StartRunAsync(
            connectorId, organizationId, syncMode, trigger, ct);

        // ── Configured connector whose credential is missing: fail closed ─────
        // No Odoo call, no mock records, nothing dispatched to ingest. The run record is finished
        // as "failed" so sync history reflects the credential failure instead of a mock success.
        if (credentialMissing)
        {
            logger.LogError(
                "Odoo sync aborted — credential missing connector_id={ConnectorId} org={OrgId} run_id={RunId}",
                connectorId, organizationId, syncRunId);
            await UpdateHealthAsync(connector, organizationId, "failed", ct, MissingCredentialMessage);
            await historyRepository.FinishRunAsync(
                syncRunId, organizationId, "failed", 0, 0, 0, 0, MissingCredentialMessage, ct);
            return new OdooSyncResult(
                SyncRunId:        syncRunId,
                EventsDispatched: 0,
                SyncMode:         syncMode,
                Status:           "failed",
                CompletedAt:      DateTimeOffset.UtcNow,
                Error:            MissingCredentialMessage);
        }

        // ── Mock mode: dispatch stable test records, same idempotency design ──
        if (syncMode == "mock")
        {
            return await RunMockSyncAsync(
                connector, connectorId, organizationId, syncMode, syncRunId, ct);
        }

        // ── Real mode: discovery-driven multi-model sync ──────────────────────
        var apiKey   = (await secretStore.GetSecretAsync(reference!, "api_key", ct))!;
        var url      = config!["url"];
        var db       = config["database"];
        var username = config["username"];

        var (client, uid, resolveError) = await ResolveClientAndAuthAsync(
            connector, organizationId, runtime, config, url, db, username, apiKey, ct);

        if (resolveError is not null)
        {
            logger.LogError(
                "Odoo API resolution failed connector_id={ConnectorId}: {Error}",
                connectorId, resolveError);
            await UpdateHealthAsync(connector, organizationId, "failed", ct, resolveError);
            await historyRepository.FinishRunAsync(
                syncRunId, organizationId, "failed", 0, 0, 0, 0, resolveError, ct);
            return new OdooSyncResult(
                SyncRunId: syncRunId, EventsDispatched: 0, SyncMode: syncMode,
                Status: "failed", CompletedAt: DateTimeOffset.UtcNow, Error: resolveError);
        }

        var connTz    = config.GetValueOrDefault("connector_timezone");
        var connDtFmt = config.GetValueOrDefault("date_format");
        var ingestUrl = IngestBaseUrl();

        var outcome = await orchestrator.RunAsync(
            syncRunId, connectorId, organizationId,
            client!, uid, apiKey, db,
            connTz, connDtFmt,
            ingestUrl, ct);

        // Stale dispatch detection: if every record was skipped as a duplicate and nothing
        // was dispatched, check whether ClickHouse actually has any events. If not, the
        // odoo_synced_records table is stale (prior run claimed records but pipeline dropped them).
        var staleWarnings = new List<string>(outcome.Warnings ?? []);
        if (outcome.TotalSkipped > 0 && outcome.TotalDispatched == 0 && outcome.TotalFailed == 0)
        {
            try
            {
                var chCount = await eventRepository.CountByConnectorAsync(
                    organizationId, connectorId.ToString(), ct);
                if (chCount == 0)
                {
                    staleWarnings.Add(
                        $"{outcome.TotalSkipped} record(s) are marked as dispatched in sync history " +
                        "but no events are stored in ClickHouse for this connector. " +
                        "The pipeline may have dropped events from a prior run. " +
                        "Use Rebuild Missing Events to recover.");
                    logger.LogWarning(
                        "Stale dispatch detected: connector={ConnectorId} org={OrgId} skipped={Skipped} ch_count=0",
                        connectorId, organizationId, outcome.TotalSkipped);
                }
            }
            catch (Exception ex)
            {
                logger.LogWarning(
                    "Stale dispatch check failed connector={ConnectorId}: {Error}",
                    connectorId, ex.Message);
            }
        }

        if (outcome.TotalDispatched > 0)
        {
            connector.Health.HealthStatus         = "healthy";
            connector.Health.LastSuccessfulSyncAt = DateTimeOffset.UtcNow;
            connector.Health.ConsecutiveFailures  = 0;
            // EventsIngestedToday is NOT incremented here — it is computed on-the-fly
            // from ClickHouse (actual stored events) in ConnectorsController.List().
        }

        // A real sync that completed without failures resolves any currently recorded error, even
        // when it dispatched nothing: "no upstream records changed" is a healthy outcome, not a
        // reason to keep showing the previous failure. Historical failures stay in odoo_sync_runs.
        if (outcome.TotalFailed == 0)
        {
            connector.Health.HealthStatus = "healthy";
            connector.Health.LastError    = null;
        }

        connector.UpdatedAt = DateTimeOffset.UtcNow;
        await repository.UpdateAsync(connector, ct);

        var multiStatus = outcome.TotalFailed == 0 ? "success"
                        : outcome.TotalDispatched > 0 ? "partial_success"
                        : "failed";

        logger.LogInformation(
            "Odoo multi-model sync completed connector_id={ConnectorId} mode={Mode} " +
            "run_id={RunId} models={Models} fetched={Fetched} dispatched={Dispatched} " +
            "skipped={Skipped} failed={Failed} fallback={Fallback}",
            connectorId, syncMode, syncRunId,
            outcome.Models.Count, outcome.TotalFetched,
            outcome.TotalDispatched, outcome.TotalSkipped, outcome.TotalFailed,
            outcome.FallbackMode);

        await historyRepository.FinishRunAsync(
            syncRunId, organizationId, multiStatus,
            outcome.TotalFetched, outcome.TotalDispatched,
            outcome.TotalSkipped, outcome.TotalFailed, null, ct);

        return new OdooSyncResult(
            SyncRunId:         syncRunId,
            EventsDispatched:  outcome.TotalDispatched,
            SyncMode:          syncMode,
            Status:            multiStatus,
            CompletedAt:       DateTimeOffset.UtcNow,
            RecordsFetched:    outcome.TotalFetched,
            DuplicatesSkipped: outcome.TotalSkipped,
            FailedRecords:     outcome.TotalFailed,
            Models:            outcome.Models.Count > 0 ? outcome.Models : null,
            SkippedModels:     outcome.SkippedModels.Count > 0 ? outcome.SkippedModels : null,
            Warnings:          staleWarnings.Count > 0 ? staleWarnings : null);
    }

    private async Task<OdooSyncResult> RunMockSyncAsync(
        ConnectorRecord connector, Guid connectorId, string organizationId,
        string syncMode, Guid syncRunId, CancellationToken ct)
    {
        var rawRecords = BuildMockRecords(connectorId.ToString(), organizationId);
        var ingestUrl  = IngestBaseUrl();
        var httpClient = httpClientFactory.CreateClient("ingest");

        var dispatched        = 0;
        var duplicatesSkipped = 0;
        var failedDispatch    = 0;

        foreach (var rec in rawRecords)
        {
            var key = ComputeIdempotencyKey(
                organizationId, connectorId.ToString(), "sale.order",
                rec.RecordId, "order_created", rec.WriteDate);

            var claimed = await historyRepository.TryClaimSyncedRecordAsync(
                organizationId, connectorId, "sale.order", rec.RecordId, key, ct);

            if (!claimed) { duplicatesSkipped++; continue; }

            try
            {
                var json = JsonSerializer.Serialize(rec.Event, JsonOpts);
                using var content  = new StringContent(json, Encoding.UTF8, "application/json");
                using var response = await httpClient.PostAsync(
                    $"{ingestUrl}/v1/events", content, ct);

                if (response.IsSuccessStatusCode)
                {
                    await historyRepository.MarkDispatchedAsync(organizationId, key, ct);
                    dispatched++;
                }
                else
                {
                    await historyRepository.MarkDispatchFailedAsync(organizationId, key, ct);
                    failedDispatch++;
                }
            }
            catch (Exception ex)
            {
                await historyRepository.MarkDispatchFailedAsync(organizationId, key, ct);
                failedDispatch++;
                logger.LogError(
                    "Mock dispatch failed connector_id={ConnectorId} key={Key}: {Error}",
                    connectorId, key, ex.Message);
            }
        }

        if (dispatched > 0)
        {
            connector.Health.HealthStatus         = "healthy";
            connector.Health.LastSuccessfulSyncAt = DateTimeOffset.UtcNow;
            connector.Health.ConsecutiveFailures  = 0;
            // EventsIngestedToday is NOT incremented here — computed from ClickHouse in List().
        }
        connector.UpdatedAt = DateTimeOffset.UtcNow;
        await repository.UpdateAsync(connector, ct);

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

    // ── Connection test helpers ───────────────────────────────────────────────

    private async Task<OdooTestResult> TestWithAutoDetectAsync(
        ConnectorRecord connector, string organizationId, OdooRuntimeConfiguration runtime,
        string url, string db, string username, string apiKey,
        CancellationToken ct)
    {
        var xmlClient = apiClientFactory.Create(url, OdooApiMode.XmlRpc);
        var xmlAuth   = await xmlClient.AuthenticateAsync(db, username, apiKey, ct);

        if (xmlAuth.Success)
        {
            await SaveDetectedApiModeAsync(
                connector, organizationId, runtime, OdooApiMode.XmlRpc, xmlAuth.OdooVersion, ct);
            await UpdateHealthAsync(connector, organizationId, "healthy", ct);
            return new OdooTestResult(
                Success:  true,
                Message:  BuildSuccessMessage(OdooApiMode.XmlRpc, xmlAuth.OdooVersion),
                CheckedAt: DateTimeOffset.UtcNow,
                MockMode:  false,
                DetectedApiMode: OdooApiMode.XmlRpc,
                OdooVersion: xmlAuth.OdooVersion);
        }

        var j2Client = apiClientFactory.Create(url, OdooApiMode.Json2);
        var j2Auth   = await j2Client.AuthenticateAsync(db, username, apiKey, ct);

        if (j2Auth.Success)
        {
            await SaveDetectedApiModeAsync(
                connector, organizationId, runtime, OdooApiMode.Json2, j2Auth.OdooVersion, ct);
            await UpdateHealthAsync(connector, organizationId, "healthy", ct);
            return new OdooTestResult(
                Success:  true,
                Message:  BuildSuccessMessage(OdooApiMode.Json2, j2Auth.OdooVersion),
                CheckedAt: DateTimeOffset.UtcNow,
                MockMode:  false,
                DetectedApiMode: OdooApiMode.Json2,
                OdooVersion: j2Auth.OdooVersion);
        }

        var errorMsg = BuildDiagnosticError(url, xmlAuth.Error, j2Auth.Error);
        await UpdateHealthAsync(connector, organizationId, "failed", ct, errorMsg);
        return new OdooTestResult(
            Success: false, Message: errorMsg,
            CheckedAt: DateTimeOffset.UtcNow, MockMode: false);
    }

    private async Task<OdooTestResult> TestWithExplicitModeAsync(
        ConnectorRecord connector, string organizationId, OdooRuntimeConfiguration runtime,
        string url, string db, string username, string apiKey,
        string apiMode, CancellationToken ct)
    {
        var client = apiClientFactory.Create(url, apiMode);
        var auth   = await client.AuthenticateAsync(db, username, apiKey, ct);

        if (auth.Success)
        {
            await SaveDetectedApiModeAsync(
                connector, organizationId, runtime, apiMode, auth.OdooVersion, ct);
            await UpdateHealthAsync(connector, organizationId, "healthy", ct);
            return new OdooTestResult(
                Success:  true,
                Message:  BuildSuccessMessage(apiMode, auth.OdooVersion),
                CheckedAt: DateTimeOffset.UtcNow,
                MockMode:  false,
                DetectedApiMode: apiMode,
                OdooVersion: auth.OdooVersion);
        }

        var err = auth.Error ?? "Connection failed";
        await UpdateHealthAsync(connector, organizationId, "failed", ct, err);
        return new OdooTestResult(
            Success: false, Message: err,
            CheckedAt: DateTimeOffset.UtcNow, MockMode: false);
    }

    // ── Client resolution ─────────────────────────────────────────────────────

    private async Task<(IOdooApiClient? Client, int Uid, string? Error)>
        ResolveClientAndAuthAsync(
            ConnectorRecord connector, string organizationId, OdooRuntimeConfiguration runtime,
            Dictionary<string, string> config,
            string url, string db, string username, string apiKey,
            CancellationToken ct)
    {
        var apiMode      = config.GetValueOrDefault("api_mode")      ?? OdooApiMode.Auto;
        var detectedMode = config.GetValueOrDefault("detected_api_mode");

        var modeToUse = !string.IsNullOrEmpty(detectedMode) ? detectedMode
            : apiMode != OdooApiMode.Auto ? apiMode
            : null;

        if (modeToUse is not null)
        {
            var client = apiClientFactory.Create(url, modeToUse);
            var auth   = await client.AuthenticateAsync(db, username, apiKey, ct);
            if (auth.Success) return (client, auth.Uid, null);
            return (null, 0, auth.Error ?? "Authentication failed");
        }

        var xmlClient = apiClientFactory.Create(url, OdooApiMode.XmlRpc);
        var xmlAuth   = await xmlClient.AuthenticateAsync(db, username, apiKey, ct);
        if (xmlAuth.Success)
        {
            await SaveDetectedApiModeAsync(
                connector, organizationId, runtime, OdooApiMode.XmlRpc, xmlAuth.OdooVersion, ct);
            return (xmlClient, xmlAuth.Uid, null);
        }

        var j2Client = apiClientFactory.Create(url, OdooApiMode.Json2);
        var j2Auth   = await j2Client.AuthenticateAsync(db, username, apiKey, ct);
        if (j2Auth.Success)
        {
            await SaveDetectedApiModeAsync(
                connector, organizationId, runtime, OdooApiMode.Json2, j2Auth.OdooVersion, ct);
            return (j2Client, j2Auth.Uid, null);
        }

        return (null, 0, BuildDiagnosticError(url, xmlAuth.Error, j2Auth.Error));
    }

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

    /// <summary>
    /// Records the dialect that actually authenticated — into a RUNTIME HINT, never into
    /// configuration.
    ///
    /// THIS METHOD USED TO WRITE ues_mapping["_odoo_config"], AND THAT IS THE POINT OF D5-B.
    /// Retiring the configure route alone would not have retired the legacy writer: five execution
    /// call sites reached this method, so an ordinary sync or test wrote the legacy snapshot. That
    /// made "freeze _odoo_config" impossible, and worse, it could CREATE the key on a
    /// never-legacy connector and flip it from UNCONFIGURED_GENERIC to LEGACY_MANAGED just by
    /// being run.
    ///
    /// Detection is not configuration: it is produced by the system during an authenticated round
    /// trip, not supplied by an operator, which is why the D1 schema deliberately excludes it.
    ///
    /// A refused patch is a NORMAL outcome — the revision moved, or a marker appeared — and must
    /// never fail the connection that produced the hint. The hint is simply dropped and the next
    /// run re-detects.
    /// </summary>
    private async Task SaveDetectedApiModeAsync(
        ConnectorRecord connector, string organizationId, OdooRuntimeConfiguration runtime,
        string apiMode, string? odooVersion, CancellationToken ct)
    {
        var hint = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [OdooRuntimeHintKeys.DetectedApiMode] = apiMode,
        };
        if (odooVersion is not null)
            hint[OdooRuntimeHintKeys.DetectedOdooVersion] = odooVersion;

        var stored = runtime.Scope == OdooConfigurationScope.Generic
            // CAS-bound to the revision this detection was observed FOR. A test against revision 5
            // that finishes after an admin saved revision 6 must not install revision 5's dialect
            // as revision 6's hint: revision 5 may have pointed at an entirely different endpoint.
            ? await configurationRepository.TryPatchGenericRuntimeHintAsync(
                  organizationId, connector.ConnectorId, runtime.ConfigurationRevision, hint, ct)
            // Permitted only while legacy may still own execution — the latch unset, the snapshot
            // present, and no marker held.
            : await configurationRepository.TryPatchLegacyRuntimeHintAsync(
                  organizationId, connector.ConnectorId, hint, ct);

        if (!stored)
        {
            logger.LogDebug(
                "Odoo runtime hint discarded as stale connector_id={ConnectorId} scope={Scope} revision={Revision}",
                connector.ConnectorId, runtime.Scope, runtime.ConfigurationRevision);
        }
    }

    /// <summary>
    /// A resolved runtime configuration in the flat shape the sync/discovery helpers still take.
    ///
    /// A TRANSLATION, not a store. It exists so the orchestrator and the client-resolution helpers
    /// keep their current signatures while their INPUT stops being "whatever was in
    /// ues_mapping". The legacy key names are used because those helpers read them; the rename
    /// from connector_timezone to timezone happens once, in the resolver and in adoption.
    /// </summary>
    private static Dictionary<string, string> RuntimeAsLegacyMap(OdooRuntimeConfiguration runtime)
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [OdooExecutionConfigurationResolver.LegacyKeys.Url] = runtime.Url,
            [OdooExecutionConfigurationResolver.LegacyKeys.Database] = runtime.Database,
            [OdooExecutionConfigurationResolver.LegacyKeys.Username] = runtime.Username,
            [OdooExecutionConfigurationResolver.LegacyKeys.ApiMode] = runtime.ApiMode,
        };
        if (runtime.Timezone is { } tz)
            map[OdooExecutionConfigurationResolver.LegacyKeys.Timezone] = tz;
        if (runtime.DateFormat is { } df)
            map[OdooExecutionConfigurationResolver.LegacyKeys.DateFormat] = df;
        if (runtime.DetectedApiMode is { } dm)
            map[OdooExecutionConfigurationResolver.LegacyKeys.DetectedApiMode] = dm;
        if (runtime.DetectedOdooVersion is { } dv)
            map[OdooExecutionConfigurationResolver.LegacyKeys.DetectedOdooVersion] = dv;
        return map;
    }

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

    private async Task UpdateHealthAsync(
        ConnectorRecord connector, string orgId, string status,
        CancellationToken ct, string? errorMessage = null)
    {
        connector.Health.HealthStatus = status;
        if (errorMessage is not null)
        {
            connector.Health.LastError = new ConnectorLastError(errorMessage, DateTimeOffset.UtcNow);
        }
        else if (status == "healthy")
        {
            // LastError represents the CURRENT unresolved problem, not a history log. A successful
            // operation resolves it, so it must be cleared — otherwise a healthy connector keeps
            // showing a stale error badge forever. Historical failures are preserved separately in
            // odoo_sync_runs.error_message and the audit log.
            connector.Health.LastError = null;
        }
        connector.UpdatedAt = DateTimeOffset.UtcNow;
        await repository.UpdateAsync(connector, ct);
    }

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

    private static string BuildSuccessMessage(string apiMode, string? version)
    {
        var modeLabel = apiMode switch
        {
            OdooApiMode.XmlRpc        => "XML-RPC",
            OdooApiMode.Json2         => "JSON-2 (REST)",
            OdooApiMode.LegacyJsonRpc => "Legacy JSON-RPC",
            _                         => apiMode,
        };
        var versionPart = version is not null ? $" · Odoo {version}" : "";
        return $"Connected using {modeLabel}{versionPart}";
    }

    private static string BuildDiagnosticError(
        string url, string? xmlRpcError, string? json2Error)
    {
        var parts = new List<string> { $"Cannot connect to Odoo at {url}." };
        if (!string.IsNullOrEmpty(xmlRpcError))
            parts.Add($"XML-RPC: {xmlRpcError}");
        if (!string.IsNullOrEmpty(json2Error))
            parts.Add($"JSON-2: {json2Error}");
        return string.Join(" ", parts);
    }
}
