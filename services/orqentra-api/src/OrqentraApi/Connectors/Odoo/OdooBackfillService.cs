using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Npgsql;
using NpgsqlTypes;
using OrqentraApi.Connectors.Models;
using OrqentraApi.Connectors.Odoo.Adapters;
using OrqentraApi.Events;
using OrqentraApi.Secrets;

namespace OrqentraApi.Connectors.Odoo;

/// <summary>
/// SaaS-safe event recovery for the Odoo connector.
/// Tenant-isolated: every query is scoped to organization_id and connector_id.
/// Never exposes api_key, credential_ref, or sensitive payloads in logs or responses.
/// </summary>
public sealed class OdooBackfillService(
    IConnectorRepository        connectorRepository,
    ISecretStore                secretStore,
    IOdooApiClientFactory       apiClientFactory,
    IOdooDiscoveryRepository    discoveryRepository,
    IOdooSyncHistoryRepository  syncHistoryRepository,
    IEventRepository            eventRepository,
    IHttpClientFactory          httpClientFactory,
    IConfiguration              configuration,
    IOdooExecutionConfigurationResolver resolver,
    ILogger<OdooBackfillService> logger) : IOdooBackfillService
{
    private static readonly JsonSerializerOptions JsonOpts = new(JsonSerializerDefaults.Web);

    public async Task<OdooBackfillResult> RunBackfillAsync(
        string organizationId,
        Guid requestedConnectorId,
        OdooBackfillRequest request,
        string? actorUserId = null,
        CancellationToken ct = default)
    {
        var startedAt = DateTimeOffset.UtcNow;

        ValidateMode(request.Mode);

        // force_republish requires explicit opt-in to prevent accidental mass-republish.
        if (request.Mode == "force_republish" && !request.ConfirmForceRepublish)
            throw new ArgumentException(
                "force_republish requires confirm_force_republish = true. " +
                "Set this field explicitly to confirm you intend to re-dispatch all records " +
                "regardless of what is already stored in ClickHouse.");

        // Resolve connector record (tenant-safe — scoped to organizationId).
        var connector = await GetOdooConnectorAsync(organizationId, requestedConnectorId, ct);
        if (connector is null)
            throw new KeyNotFoundException(
                $"No Odoo connector registered for organization {organizationId}");

        var connectorId = connector.ConnectorId;

        // Determine target models — always from THIS tenant's discovery snapshot.
        var (targetModels, resolveWarnings) = await ResolveTargetModelsAsync(
            organizationId, connectorId, request, ct);

        // Date range sanity warning (> 90 days is allowed but expensive).
        var warnings = new List<string>(resolveWarnings);
        var fromDate = TryParseDate(request.From);
        var toDate   = TryParseDate(request.To);
        if (fromDate.HasValue && toDate.HasValue && (toDate.Value - fromDate.Value).TotalDays > 90)
            warnings.Add(
                $"Date range spans {(int)(toDate.Value - fromDate.Value).TotalDays} days. " +
                "Only the most recent records per model are fetched (limit 500). " +
                "Consider narrowing the range for complete coverage.");

        await WriteAuditLogAsync(
            organizationId, connectorId, actorUserId,
            request.Mode, targetModels, request.DryRun,
            request.From, request.To, ct);

        if (request.Mode == "reset_sync_state")
        {
            return await ResetSyncStateAsync(
                organizationId, connectorId, targetModels, request, warnings, startedAt, ct);
        }

        return await RebuildEventsAsync(
            organizationId, connectorId, connector, targetModels, request, warnings, startedAt, ct);
    }

    // ── reset_sync_state ──────────────────────────────────────────────────────

    private async Task<OdooBackfillResult> ResetSyncStateAsync(
        string organizationId, Guid connectorId,
        IReadOnlyList<string> targetModels,
        OdooBackfillRequest request,
        List<string> warnings,
        DateTimeOffset startedAt, CancellationToken ct)
    {
        var cleared = request.DryRun
            ? 0
            : await syncHistoryRepository.ClearSyncStateForModelsAsync(
                organizationId, connectorId, targetModels, ct);

        logger.LogInformation(
            "Odoo backfill reset_sync_state org={OrgId} connector={ConnectorId} " +
            "models={Models} cleared={Cleared} dry_run={DryRun}",
            organizationId, connectorId, string.Join(",", targetModels), cleared, request.DryRun);

        var modelResults = targetModels.Select(m => new OdooBackfillModelResult
        {
            Model             = m,
            RecordsScanned    = 0,
            EventsMissing     = 0,
            EventsRepublished = request.DryRun ? 0 : cleared,
            EventsAlreadyPresent = 0,
            FailedRecords     = 0,
            Status            = request.DryRun ? "dry_run" : "cleared",
        }).ToList();

        return new OdooBackfillResult
        {
            Mode                      = request.Mode,
            DryRun                    = request.DryRun,
            Models                    = modelResults,
            TotalRecordsScanned       = 0,
            TotalEventsMissing        = 0,
            TotalEventsRepublished    = request.DryRun ? 0 : cleared,
            TotalEventsAlreadyPresent = 0,
            TotalFailedRecords        = 0,
            Status                    = request.DryRun ? "dry_run" : "success",
            StartedAt                 = startedAt,
            CompletedAt               = DateTimeOffset.UtcNow,
            Warnings                  = warnings,
        };
    }

    // ── rebuild_missing_events / force_republish ──────────────────────────────

    private async Task<OdooBackfillResult> RebuildEventsAsync(
        string organizationId, Guid connectorId,
        ConnectorRecord connector,
        IReadOnlyList<string> targetModels,
        OdooBackfillRequest request,
        List<string> warnings,
        DateTimeOffset startedAt, CancellationToken ct)
    {
        // OPERATIONAL resolver. Backfill republishes historical records into the real pipeline,
        // so it is the LAST place an unverified configuration should be allowed to run.
        var resolution = await resolver.ResolveOperationalAsync(organizationId, connectorId, ct);
        if (!resolution.IsRunnable)
        {
            logger.LogWarning(
                "Odoo backfill blocked by state org={OrgId} connector={ConnectorId} status={Status}",
                organizationId, connectorId, resolution.Status);
            throw new InvalidOperationException(
                resolution.Reason ?? "Configuration is not eligible for execution.");
        }

        var runtime   = resolution.Configuration!;
        var reference = runtime.CredentialReference;
        var hasKey    = await secretStore.HasSecretAsync(reference, "api_key", ct);

        if (!hasKey)
        {
            logger.LogWarning(
                "Odoo backfill attempted without credentials org={OrgId} connector={ConnectorId}",
                organizationId, connectorId);
            throw new InvalidOperationException(
                "Odoo connector is not configured with credentials. " +
                "Configure the connector with a real API key before running backfill.");
        }

        var apiKey   = (await secretStore.GetSecretAsync(reference, "api_key", ct))!;
        var config   = RuntimeAsLegacyMap(runtime);
        var url      = runtime.Url;
        var db       = runtime.Database;
        var username = runtime.Username;
        var connTz   = runtime.Timezone;
        var connFmt  = runtime.DateFormat;

        var (client, uid, resolveError) = await ResolveClientAndAuthAsync(
            config, url, db, username, apiKey, ct);

        if (resolveError is not null)
        {
            throw new InvalidOperationException(
                $"Could not authenticate with Odoo: {resolveError}");
        }

        // requestedFrom/toDate were already parsed in RunBackfillAsync for the warning check.
        var requestedFrom = TryParseDate(request.From);
        var toDate        = TryParseDate(request.To);

        var snapshot = await discoveryRepository.GetLatestSnapshotAsync(
            organizationId, connectorId, ct);

        var httpClient   = httpClientFactory.CreateClient("ingest");
        var ingestUrl    = IngestBaseUrl();
        var modelResults = new List<OdooBackfillModelResult>();

        var totalScanned     = 0;
        var totalMissing     = 0;
        var totalRepublished = 0;
        var totalPresent     = 0;
        var totalFailed      = 0;

        foreach (var modelName in targetModels)
        {
            if (!OdooAdapterRegistry.TryGet(modelName, out var adapter))
            {
                modelResults.Add(new OdooBackfillModelResult
                {
                    Model  = modelName,
                    Status = "skipped",
                    Error  = "No adapter registered for this model",
                });
                continue;
            }

            // Auto-detect the recovery window start from ClickHouse when no explicit override is given.
            // force_republish intentionally skips this so all records are re-fetched unconditionally.
            DateTimeOffset? fromDate       = requestedFrom;
            DateTimeOffset? detectedFrom   = null;
            if (fromDate is null && request.Mode != "force_republish")
            {
                detectedFrom = await eventRepository.GetLastEventTimeForModelAsync(
                    organizationId, connectorId.ToString(), modelName, ct);
                fromDate = detectedFrom;

                logger.LogDebug(
                    "Backfill auto-detected from={From} model={Model} org={OrgId}",
                    detectedFrom?.ToString("O") ?? "null", modelName, organizationId);
            }

            var modelResult = await RunModelBackfillAsync(
                organizationId, connectorId, adapter, snapshot,
                client!, uid, apiKey, db,
                connTz, connFmt,
                fromDate, toDate,
                request.Mode, request.DryRun,
                detectedFrom,
                ingestUrl, httpClient, ct);

            modelResults.Add(modelResult);
            totalScanned     += modelResult.RecordsScanned;
            totalMissing     += modelResult.EventsMissing;
            totalRepublished += modelResult.EventsRepublished;
            totalPresent     += modelResult.EventsAlreadyPresent;
            totalFailed      += modelResult.FailedRecords;
        }

        var overallStatus = totalFailed == 0 ? "success"
            : totalRepublished > 0 ? "partial_success"
            : "failed";

        logger.LogInformation(
            "Odoo backfill completed org={OrgId} connector={ConnectorId} mode={Mode} " +
            "scanned={Scanned} missing={Missing} republished={Republished} " +
            "present={Present} failed={Failed} dry_run={DryRun}",
            organizationId, connectorId, request.Mode,
            totalScanned, totalMissing, totalRepublished, totalPresent, totalFailed,
            request.DryRun);

        return new OdooBackfillResult
        {
            Mode                      = request.Mode,
            DryRun                    = request.DryRun,
            Models                    = modelResults,
            TotalRecordsScanned       = totalScanned,
            TotalEventsMissing        = totalMissing,
            TotalEventsRepublished    = totalRepublished,
            TotalEventsAlreadyPresent = totalPresent,
            TotalFailedRecords        = totalFailed,
            Status                    = request.DryRun ? "dry_run" : overallStatus,
            StartedAt                 = startedAt,
            CompletedAt               = DateTimeOffset.UtcNow,
            Warnings                  = warnings,
        };
    }

    private async Task<OdooBackfillModelResult> RunModelBackfillAsync(
        string organizationId, Guid connectorId,
        IOdooModelSyncAdapter adapter, OdooDiscoverySnapshot? snapshot,
        IOdooApiClient client, int uid, string apiKey, string db,
        string? connTz, string? connFmt,
        DateTimeOffset? fromDate, DateTimeOffset? toDate,
        string mode, bool dryRun,
        DateTimeOffset? detectedFrom,
        string ingestUrl, HttpClient httpClient,
        CancellationToken ct)
    {
        var modelName = adapter.ModelName;

        // Build search domain: start from since=fromDate, then append to-filter manually.
        var domain = new List<object[]>(adapter.BuildSearchDomain(fromDate) ?? []);
        if (toDate.HasValue)
        {
            var toStr = toDate.Value.UtcDateTime.ToString("yyyy-MM-dd HH:mm:ss");
            domain.Add(["write_date", "<=", toStr]);
        }

        var availableFields = GetAvailableFieldsForModel(snapshot, modelName);
        var fieldList       = adapter.BuildFieldList(availableFields);

        OdooFetchRecordsResult fetchResult;
        try
        {
            fetchResult = await client.FetchRecordsAsync(
                db, uid, apiKey, modelName,
                domain.Count > 0 ? domain : null,
                fieldList, limit: 500, ct);
        }
        catch (Exception ex)
        {
            logger.LogWarning(
                "Backfill fetch threw model={Model} connector={ConnectorId}: {Error}",
                modelName, connectorId, ex.Message);
            return new OdooBackfillModelResult
            {
                Model  = modelName, Status = "failed",
                Error  = ex.Message,
            };
        }

        if (!fetchResult.Success)
        {
            return new OdooBackfillModelResult
            {
                Model  = modelName, Status = "failed",
                Error  = fetchResult.Error,
            };
        }

        // For rebuild_missing_events: load set of already-present (recordId, eventType) from ClickHouse.
        IReadOnlySet<(string, string)> existingKeys = new HashSet<(string, string)>();
        if (mode == "rebuild_missing_events")
        {
            existingKeys = await eventRepository.GetExistingEventKeysForModelAsync(
                organizationId, connectorId.ToString(), modelName,
                fromDate, toDate, ct);
        }

        var scanned         = fetchResult.Records.Count;
        var missing         = 0;
        var republished     = 0;
        var present         = 0;
        var failed          = 0;
        string? firstError  = null;
        var failedIds       = new List<string>();

        foreach (var record in fetchResult.Records)
        {
            AdapterEvent? mapped;
            try
            {
                mapped = adapter.MapRecord(
                    record, connectorId.ToString(), organizationId, connTz, connFmt);
            }
            catch (Exception ex)
            {
                logger.LogWarning(
                    "Backfill MapRecord threw model={Model} connector={ConnectorId}: {Error}",
                    modelName, connectorId, ex.Message);
                firstError ??= $"MapRecord error: {ex.Message}";
                failed++;
                continue;
            }

            if (mapped is null) { firstError ??= "Adapter returned null for a record"; failed++; continue; }

            // Idempotency key (same algorithm as normal sync).
            var iKey = ComputeIdempotencyKey(
                organizationId, connectorId.ToString(),
                modelName, mapped.RecordId, mapped.EventType, mapped.WriteDate);

            if (mode == "rebuild_missing_events")
            {
                var alreadyPresent = existingKeys.Contains((mapped.RecordId, mapped.EventType));
                if (alreadyPresent) { present++; continue; }
                missing++;
            }

            if (dryRun) { if (mode != "rebuild_missing_events") missing++; continue; }

            // Dispatch to ingest — bypass normal idempotency claim for backfill.
            try
            {
                var json    = JsonSerializer.Serialize(mapped.Payload, JsonOpts);
                using var c = new StringContent(json, Encoding.UTF8, "application/json");
                using var r = await httpClient.PostAsync($"{ingestUrl}/v1/events", c, ct);

                if (r.IsSuccessStatusCode)
                {
                    // Re-claim the record so future syncs recognise it as dispatched.
                    await syncHistoryRepository.TryClaimSyncedRecordAsync(
                        organizationId, connectorId, modelName, mapped.RecordId, iKey, ct);
                    await syncHistoryRepository.MarkDispatchedAsync(organizationId, iKey, ct);
                    republished++;
                }
                else
                {
                    var body = await r.Content.ReadAsStringAsync(ct);
                    var bodySnippet = body.Length > 200 ? body[..200] : body;
                    var errMsg = $"Ingest rejected record {mapped.RecordId}: HTTP {(int)r.StatusCode} — {bodySnippet}";
                    logger.LogWarning(
                        "Backfill ingest rejected model={Model} record={RecordId}: HTTP {Status} body={Body}",
                        modelName, mapped.RecordId, (int)r.StatusCode, bodySnippet);
                    firstError ??= errMsg;
                    if (failedIds.Count < 10) failedIds.Add(mapped.RecordId);
                    failed++;
                }
            }
            catch (Exception ex)
            {
                var errMsg = $"Dispatch exception for record {mapped.RecordId}: {ex.Message}";
                logger.LogError(
                    "Backfill dispatch threw model={Model} record={RecordId}: {Error}",
                    modelName, mapped.RecordId, ex.Message);
                firstError ??= errMsg;
                if (failedIds.Count < 10) failedIds.Add(mapped.RecordId);
                failed++;
            }
        }

        var status = failed == 0 ? "success"
            : republished > 0 ? "partial_success"
            : "failed";

        return new OdooBackfillModelResult
        {
            Model                = modelName,
            RecordsScanned       = scanned,
            EventsMissing        = missing + republished,
            EventsRepublished    = republished,
            EventsAlreadyPresent = present,
            FailedRecords        = failed,
            Status               = dryRun ? "dry_run" : status,
            Error                = failed > 0 ? firstError : null,
            FailedRecordIds      = failedIds.Count > 0 ? failedIds : null,
            DetectedFrom         = detectedFrom,
        };
    }

    // ── Auth resolution ───────────────────────────────────────────────────────

    private async Task<(IOdooApiClient? Client, int Uid, string? Error)>
        ResolveClientAndAuthAsync(
            Dictionary<string, string> config,
            string url, string db, string username, string apiKey,
            CancellationToken ct)
    {
        var detectedMode = config.GetValueOrDefault("detected_api_mode");
        var apiMode      = config.GetValueOrDefault("api_mode") ?? OdooApiMode.Auto;

        var modeToTry = !string.IsNullOrEmpty(detectedMode) ? detectedMode
            : apiMode != OdooApiMode.Auto ? apiMode
            : null;

        if (modeToTry is not null)
        {
            var c = apiClientFactory.Create(url, modeToTry);
            var a = await c.AuthenticateAsync(db, username, apiKey, ct);
            return a.Success ? (c, a.Uid, null) : (null, 0, a.Error ?? "Authentication failed");
        }

        var xmlC = apiClientFactory.Create(url, OdooApiMode.XmlRpc);
        var xmlA = await xmlC.AuthenticateAsync(db, username, apiKey, ct);
        if (xmlA.Success) return (xmlC, xmlA.Uid, null);

        var j2C = apiClientFactory.Create(url, OdooApiMode.Json2);
        var j2A = await j2C.AuthenticateAsync(db, username, apiKey, ct);
        if (j2A.Success) return (j2C, j2A.Uid, null);

        return (null, 0, $"Auth failed. XmlRpc: {xmlA.Error}. Json2: {j2A.Error}");
    }

    // ── Helpers ───────────────────────────────────────────────────────────────

    private Task<ConnectorRecord> GetOdooConnectorAsync(
        string organizationId, Guid connectorId, CancellationToken ct)
        => OdooConnectorInstance.RequireAsync(connectorRepository, organizationId, connectorId, ct);

    private async Task<(IReadOnlyList<string> Models, List<string> Warnings)> ResolveTargetModelsAsync(
        string organizationId, Guid connectorId,
        OdooBackfillRequest request, CancellationToken ct)
    {
        var warnings = new List<string>();

        if (request.Models is { Count: > 0 })
            return (request.Models, warnings);

        // Tenant-safe: always use THIS tenant's discovery snapshot.
        var snapshot = await discoveryRepository.GetLatestSnapshotAsync(
            organizationId, connectorId, ct);

        if (snapshot is null || snapshot.Status == "failed")
        {
            warnings.Add(
                "No discovery snapshot found for this connector. Falling back to sale.order only. " +
                "Run Discovery first to enable multi-model backfill.");
            return (["sale.order"], warnings);
        }

        var models = new List<string>();
        foreach (var domain in snapshot.SyncPlan.Domains)
        {
            foreach (var m in domain.Models)
            {
                if (m.SyncEnabledRecommended && m.Accessible)
                    models.Add(m.Model);
            }
        }

        if (models.Count == 0)
        {
            warnings.Add(
                "Discovery snapshot exists but no models are marked accessible and recommended. " +
                "Falling back to sale.order only.");
            return (["sale.order"], warnings);
        }

        return (models, warnings);
    }

    private static IReadOnlySet<string> GetAvailableFieldsForModel(
        OdooDiscoverySnapshot? snapshot, string modelName)
    {
        if (snapshot is null) return new HashSet<string>(StringComparer.Ordinal);
        foreach (var domain in snapshot.SyncPlan.Domains)
        {
            foreach (var m in domain.Models)
            {
                if (m.Model == modelName)
                    return new HashSet<string>(m.AvailableFields, StringComparer.Ordinal);
            }
        }
        return new HashSet<string>(StringComparer.Ordinal);
    }

    // GetOdooConfig was REMOVED in D5-B — see OdooDiscoveryService for the reasoning.

    /// <summary>
    /// The resolved configuration in the flat shape ResolveClientAndAuthAsync still reads.
    /// A translation at the boundary, not a store: the helper keeps its signature while its INPUT
    /// stops being "whatever happened to be in ues_mapping".
    /// </summary>
    private static Dictionary<string, string> RuntimeAsLegacyMap(OdooRuntimeConfiguration runtime)
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["url"] = runtime.Url,
            ["database"] = runtime.Database,
            ["username"] = runtime.Username,
            ["api_mode"] = runtime.ApiMode,
        };
        if (runtime.DetectedApiMode is { } dm) map["detected_api_mode"] = dm;
        if (runtime.Timezone is { } tz) map["connector_timezone"] = tz;
        if (runtime.DateFormat is { } df) map["date_format"] = df;
        return map;
    }

    private static string ComputeIdempotencyKey(
        string organizationId, string connectorId,
        string modelName, string recordId, string eventType, string writeDate)
    {
        var input = $"{organizationId}:{connectorId}:odoo:{modelName}:{recordId}:{eventType}:{writeDate}";
        var hash  = SHA256.HashData(Encoding.UTF8.GetBytes(input));
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    private static DateTimeOffset? TryParseDate(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        if (DateTimeOffset.TryParse(value, out var dto)) return dto;
        return null;
    }

    private string IngestBaseUrl() =>
        configuration["Odoo:IngestUrl"]
        ?? configuration["INGEST_BASE_URL"]
        ?? configuration["IngestBaseUrl"]
        ?? "http://localhost:3001";

    private static void ValidateMode(string mode)
    {
        if (mode is not ("rebuild_missing_events" or "force_republish" or "reset_sync_state"))
            throw new ArgumentException(
                $"Unknown backfill mode '{mode}'. " +
                "Allowed: rebuild_missing_events, force_republish, reset_sync_state.");
    }

    // ── Audit log ─────────────────────────────────────────────────────────────

    private async Task WriteAuditLogAsync(
        string organizationId, Guid connectorId,
        string? actorUserId,
        string mode, IReadOnlyList<string> models, bool dryRun,
        string? from, string? to, CancellationToken ct)
    {
        if (!Guid.TryParse(organizationId, out var orgGuid))
            throw new AuditLogWriteException(
                "Cannot write backfill audit log entry: organization id is not a valid UUID.",
                new ArgumentException("organization_id is not a valid UUID", nameof(organizationId)));

        var cs = configuration.GetConnectionString("Postgres");
        if (string.IsNullOrEmpty(cs))
            throw new AuditLogWriteException(
                "Cannot write backfill audit log entry: PostgreSQL connection is not configured.",
                new InvalidOperationException("ConnectionStrings:Postgres is missing or empty."));

        try
        {
            using var conn = new NpgsqlConnection(cs);
            await conn.OpenAsync(ct);

            // Establish the RLS tenant context on THIS connection before the insert so the
            // audit_log tenant_isolation WITH CHECK passes under a non-BYPASSRLS role.
            using (var rls = conn.CreateCommand())
            {
                rls.CommandText = "SELECT set_config('app.current_organization_id', @orgCtx, false)";
                rls.Parameters.AddWithValue("orgCtx", orgGuid.ToString());
                await rls.ExecuteNonQueryAsync(ct);
            }

            using var cmd = conn.CreateCommand();
            cmd.CommandText = @"
                INSERT INTO audit_log
                    (organization_id, actor_user_id, action, resource_type, resource_id, changes)
                VALUES
                    (@org_id, @actor, 'backfill_started', 'connector', @resource_id, @changes::jsonb)";

            cmd.Parameters.AddWithValue("@org_id", NpgsqlDbType.Uuid, orgGuid);
            cmd.Parameters.Add(new NpgsqlParameter("@actor", NpgsqlDbType.Uuid)
            {
                Value = Guid.TryParse(actorUserId, out var actorGuid)
                    ? actorGuid : (object)DBNull.Value,
            });
            cmd.Parameters.AddWithValue("@resource_id", connectorId.ToString());

            var changes = JsonSerializer.Serialize(new
            {
                mode,
                models,
                dry_run = dryRun,
                from,
                to,
            });
            cmd.Parameters.AddWithValue("@changes", changes);

            await cmd.ExecuteNonQueryAsync(ct);
        }
        catch (Exception ex) when (ex is not AuditLogWriteException)
        {
            // Audit integrity is mandatory. Log safe metadata only — never the connection
            // string, credentials, tokens, or payload — then fail the operation. The caller
            // must not report a successful or degraded backfill when the audit entry is missing.
            logger.LogError(
                ex,
                "Backfill audit_log write failed org={OrganizationId} connector={ConnectorId} action={Action}",
                organizationId, connectorId, "backfill_started");

            throw new AuditLogWriteException(
                "Failed to write the mandatory backfill audit log entry; backfill aborted.", ex);
        }
    }
}
