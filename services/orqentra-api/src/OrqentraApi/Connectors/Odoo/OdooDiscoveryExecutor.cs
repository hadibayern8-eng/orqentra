using OrqentraApi.Connectors.Framework;
using OrqentraApi.Connectors.Framework.Execution;
using OrqentraApi.Secrets;

namespace OrqentraApi.Connectors.Odoo;

/// <summary>
/// THE Odoo source implementation of ordinary discovery — the first production
/// <see cref="IConnectorOperationExecutor{TConfiguration, TRequest, TResult}"/>.
///
/// IT DECIDES NOTHING ABOUT ELIGIBILITY. It is reached only after
/// <see cref="IConnectorExecutionEligibilityService{TConfiguration}"/> has satisfied the generic
/// operational invariant and <see cref="ConnectorOperationOrchestrator{TConfiguration, TRequest, TResult}"/>
/// has proved this executor's source identity against the persisted one. It receives an
/// already-approved <see cref="OdooRuntimeConfiguration"/> rather than a connector id, holds no
/// configuration repository, no eligibility service, no runtime-configuration builder and no
/// source-specific execution resolver — so it cannot re-open the decision, cannot perform a second
/// ownership read, and has nothing to run an unadmitted connector WITH.
///
/// NO <c>ConnectorRecord</c>. Discovery writes no health, so nothing here needs the connector row;
/// admitting it would carry <c>ues_mapping</c> — including the frozen legacy snapshot — into source
/// execution, which is the second path into persistence state the generic boundary exists to close.
///
/// IT DOES NOT KNOW WHERE ITS CONFIGURATION CAME FROM. A generic document and a source-managed
/// legacy fallback both arrive as the same projected type, and discovery reads no
/// <see cref="OdooConfigurationScope"/>: the fields it uses — url, database, username, api mode,
/// timezone, date format and the credential reference — mean the same thing in both stores.
/// </summary>
public sealed class OdooDiscoveryExecutor(
    ISecretStore secretStore,
    IOdooApiClientFactory apiClientFactory,
    IOdooDiscoveryRepository discoveryRepo,
    ILogger<OdooDiscoveryExecutor> logger)
    : IConnectorOperationExecutor<OdooRuntimeConfiguration, OdooDiscoveryRequest, OdooDiscoverySnapshot>
{
    /// <summary>
    /// The canonical persisted identity, compared ORDINALLY against the persisted
    /// <c>source_system</c> by the orchestrator before this executor is ever invoked.
    /// </summary>
    public string SourceSystem => OdooConnectorAdapter.OdooSourceSystem;

    // ── Model catalog ─────────────────────────────────────────────────────────

    private sealed record ModelSpec(
        string Model,
        string Priority,
        string Domain,
        string[] RequiredFields,
        bool SyncRecommended,
        string SyncType = "event_and_snapshot");

    private static readonly IReadOnlyList<ModelSpec> Catalog =
    [
        // ── Company/context ────────────────────────────────────────────
        new("res.company",    ModelPriority.Context,  ModelDomain.CompanyContext,
            ["name"], false, "snapshot"),
        new("res.users",      ModelPriority.Context,  ModelDomain.CompanyContext,
            ["name", "tz"], false, "snapshot"),
        new("res.partner",    ModelPriority.Core,     ModelDomain.Sales,
            ["name", "email"], true),
        new("res.currency",   ModelPriority.Context,  ModelDomain.CompanyContext,
            ["name", "symbol"], false, "snapshot"),
        new("res.country",    ModelPriority.Context,  ModelDomain.CompanyContext,
            ["name", "code"], false, "snapshot"),
        new("res.lang",       ModelPriority.Context,  ModelDomain.CompanyContext,
            ["name", "code"], false, "snapshot"),

        // ── Sales/CRM ──────────────────────────────────────────────────
        new("sale.order",     ModelPriority.Core,     ModelDomain.Sales,
            ["name", "state", "date_order", "partner_id", "amount_total"], true),
        new("sale.order.line",ModelPriority.Core,     ModelDomain.Sales,
            ["order_id", "product_id", "price_unit", "product_uom_qty"], true),
        new("crm.lead",       ModelPriority.Optional, ModelDomain.Crm,
            ["name", "partner_id", "expected_revenue", "stage_id"], true),
        new("crm.stage",      ModelPriority.Context,  ModelDomain.Crm,
            ["name", "sequence"], false, "snapshot"),

        // ── Finance ────────────────────────────────────────────────────
        new("account.move",   ModelPriority.Core,     ModelDomain.Finance,
            ["name", "partner_id", "amount_total", "state", "move_type"], true),
        new("account.move.line",ModelPriority.Core,   ModelDomain.Finance,
            ["move_id", "account_id", "debit", "credit"], true),
        new("account.payment",ModelPriority.Core,     ModelDomain.Finance,
            ["name", "amount", "payment_type", "state"], true),
        new("account.journal",ModelPriority.Context,  ModelDomain.Finance,
            ["name", "type"], false, "snapshot"),
        new("account.account",ModelPriority.Context,  ModelDomain.Finance,
            ["name", "code"], false, "snapshot"),
        new("account.tax",    ModelPriority.Context,  ModelDomain.Finance,
            ["name", "amount", "type_tax_use"], false, "snapshot"),

        // ── Inventory/Warehouse ────────────────────────────────────────
        new("stock.picking",  ModelPriority.Core,     ModelDomain.Inventory,
            ["name", "state", "partner_id", "picking_type_id"], true),
        new("stock.move",     ModelPriority.Core,     ModelDomain.Inventory,
            ["product_id", "product_uom_qty", "state", "picking_id"], true),
        new("stock.move.line",ModelPriority.Optional, ModelDomain.Inventory,
            ["move_id", "product_id", "qty_done"], true),
        new("stock.quant",    ModelPriority.Optional, ModelDomain.Inventory,
            ["product_id", "location_id", "quantity"], true),
        new("stock.warehouse",ModelPriority.Context,  ModelDomain.Inventory,
            ["name", "code"], false, "snapshot"),
        new("stock.location", ModelPriority.Context,  ModelDomain.Inventory,
            ["name", "usage"], false, "snapshot"),

        // ── Purchase ───────────────────────────────────────────────────
        new("purchase.order",     ModelPriority.Core, ModelDomain.Purchase,
            ["name", "state", "partner_id", "amount_total"], true),
        new("purchase.order.line",ModelPriority.Core, ModelDomain.Purchase,
            ["order_id", "product_id", "price_unit", "product_qty"], true),

        // ── Products ───────────────────────────────────────────────────
        new("product.product",  ModelPriority.Core,    ModelDomain.Products,
            ["name", "default_code", "list_price"], true),
        new("product.template", ModelPriority.Core,    ModelDomain.Products,
            ["name", "list_price", "type"], true),
        new("product.category", ModelPriority.Context, ModelDomain.Products,
            ["name"], false, "snapshot"),
        new("product.pricelist",ModelPriority.Optional,ModelDomain.Products,
            ["name", "currency_id"], true),
        new("product.pricelist.item",ModelPriority.Optional,ModelDomain.Products,
            ["pricelist_id", "compute_price", "price_discount"], true),
        new("uom.uom",          ModelPriority.Context, ModelDomain.Products,
            ["name", "category_id"], false, "snapshot"),

        // ── POS ────────────────────────────────────────────────────────
        new("pos.order",        ModelPriority.Optional,ModelDomain.Pos,
            ["name", "state", "amount_total", "date_order"], true),
        new("pos.order.line",   ModelPriority.Optional,ModelDomain.Pos,
            ["order_id", "product_id", "qty", "price_unit"], true),
        new("pos.session",      ModelPriority.Optional,ModelDomain.Pos,
            ["name", "state", "config_id"], true),
        new("pos.config",       ModelPriority.Context, ModelDomain.Pos,
            ["name"], false, "snapshot"),

        // ── Manufacturing ─────────────────────────────────────────────
        new("mrp.production",   ModelPriority.Optional,ModelDomain.Manufacturing,
            ["name", "state", "product_id", "product_qty"], true),
        new("mrp.workorder",    ModelPriority.Optional,ModelDomain.Manufacturing,
            ["name", "state", "production_id"], true),
        new("mrp.bom",          ModelPriority.Optional,ModelDomain.Manufacturing,
            ["product_tmpl_id", "product_qty"], false, "snapshot"),
        new("mrp.bom.line",     ModelPriority.Optional,ModelDomain.Manufacturing,
            ["bom_id", "product_id", "product_qty"], false, "snapshot"),
        new("quality.check",    ModelPriority.Optional,ModelDomain.Manufacturing,
            ["name", "quality_state"], true),
        new("maintenance.request",ModelPriority.Optional,ModelDomain.Manufacturing,
            ["name", "stage_id", "equipment_id"], true),

        // ── Projects/Service ──────────────────────────────────────────
        new("project.project",  ModelPriority.Optional,ModelDomain.Projects,
            ["name", "partner_id", "date_start"], true),
        new("project.task",     ModelPriority.Optional,ModelDomain.Projects,
            ["name", "project_id", "stage_id", "user_ids"], true),
        new("helpdesk.ticket",  ModelPriority.Optional,ModelDomain.Projects,
            ["name", "team_id", "stage_id", "partner_id"], true),
        new("calendar.event",   ModelPriority.Optional,ModelDomain.Projects,
            ["name", "start", "stop", "partner_ids"], true),
        new("mail.activity",    ModelPriority.Optional,ModelDomain.Projects,
            ["activity_type_id", "res_model", "user_id", "date_deadline"], true),
        new("mail.message",     ModelPriority.Optional,ModelDomain.Projects,
            ["res_model", "res_id", "message_type", "body"], true),
    ];

    private static readonly IReadOnlyDictionary<string, string> DomainPriority =
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [ModelDomain.CompanyContext] = ModelPriority.Context,
            [ModelDomain.Sales]         = ModelPriority.Core,
            [ModelDomain.Crm]           = ModelPriority.Optional,
            [ModelDomain.Finance]       = ModelPriority.Core,
            [ModelDomain.Inventory]     = ModelPriority.Core,
            [ModelDomain.Purchase]      = ModelPriority.Core,
            [ModelDomain.Products]      = ModelPriority.Core,
            [ModelDomain.Pos]           = ModelPriority.Optional,
            [ModelDomain.Manufacturing] = ModelPriority.Optional,
            [ModelDomain.Projects]      = ModelPriority.Optional,
        };

    /// <summary>
    /// The Odoo source's real discovery work, and nothing else.
    ///
    /// EVERY LINE BELOW IS THE PRE-CUTOVER IMPLEMENTATION, MOVED RATHER THAN REWRITTEN. The
    /// per-model try/catch stays inside the loop, the context-info catch stays around that one
    /// call, and the snapshot-persistence catch stays non-fatal — moving code is exactly when those
    /// boundaries drift, so they were copied line-for-line and are pinned by regression tests.
    /// </summary>
    public async Task<OdooDiscoverySnapshot> ExecuteAsync(
        ConnectorExecutionContext context,
        OdooRuntimeConfiguration configuration,
        OdooDiscoveryRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(configuration);

        // The tenant and the instance arrive on the trusted context; the connection fields arrive
        // on the ALREADY-APPROVED configuration. Nothing here re-derives either.
        var organizationId = context.OrganizationId;
        var connectorId = context.ConnectorId
            ?? throw new ArgumentException(
                "Odoo discovery requires an explicit ConnectorId on the execution context.",
                nameof(context));
        var runtime = configuration;
        var reference = runtime.CredentialReference;
        var hasKey    = await secretStore.HasSecretAsync(reference, "api_key", ct);

        if (!hasKey)
            return OdooDiscoverySnapshotFactory.Failed(organizationId, connectorId,
                "No API key configured — cannot run discovery");

        var apiKey   = (await secretStore.GetSecretAsync(reference, "api_key", ct))!;
        var url      = runtime.Url;
        var db       = runtime.Database;
        var username = runtime.Username;
        var apiMode  = runtime.ApiMode;
        var connTz   = runtime.Timezone;
        var connFmt  = runtime.DateFormat;

        // Resolve real API mode (first successful auth wins)
        var (client, resolvedMode) = await ResolveClientAsync(url, db, username, apiKey, apiMode, ct);
        if (client is null)
            return OdooDiscoverySnapshotFactory.Failed(organizationId, connectorId,
                $"Cannot authenticate — check URL, database, username, and API key");

        var authResult = await client.AuthenticateAsync(db, username, apiKey, ct);
        if (!authResult.Success)
            return OdooDiscoverySnapshotFactory.Failed(organizationId, connectorId,
                $"Authentication failed: {authResult.Error}");

        var uid     = authResult.Uid;
        var version = authResult.OdooVersion;

        // Read contextual info (timezone, lang, company)
        OdooContextInfo ctx;
        try { ctx = await client.GetContextInfoAsync(db, uid, apiKey, ct); }
        catch { ctx = new OdooContextInfo(null, null, null); }

        var effectiveTz = connTz ?? ctx.UserTimezone;

        // Discover all models
        var discoveryResults = new Dictionary<string, ModelDiscoveryInfo>(StringComparer.Ordinal);
        foreach (var spec in Catalog)
        {
            try
            {
                var info = await client.DiscoverModelAsync(db, uid, apiKey, spec.Model, ct);
                discoveryResults[spec.Model] = info;
            }
            catch (Exception ex)
            {
                discoveryResults[spec.Model] = new ModelDiscoveryInfo(
                    spec.Model, false, false,
                    new HashSet<string>(StringComparer.Ordinal),
                    ex.Message);
                logger.LogWarning(
                    "Discovery failed for model {Model} org={OrgId}: {Error}",
                    spec.Model, organizationId, ex.Message);
            }
        }

        var syncPlan = BuildSyncPlan(
            organizationId, connectorId.ToString(),
            version, resolvedMode, effectiveTz, connFmt,
            discoveryResults);

        var snapshot = new OdooDiscoverySnapshot
        {
            SnapshotId      = Guid.NewGuid(),
            OrganizationId  = organizationId,
            ConnectorId     = connectorId.ToString(),
            OdooVersion     = version,
            ApiMode         = resolvedMode,
            Timezone        = effectiveTz,
            DateFormat      = connFmt,
            Modules         = [],
            SyncPlan        = syncPlan,
            Status          = "success",
            Error           = null,
            DiscoveredAt    = DateTimeOffset.UtcNow,
        };

        try
        {
            await discoveryRepo.SaveSnapshotAsync(snapshot, ct);
        }
        catch (Exception ex)
        {
            logger.LogWarning(
                "Failed to persist discovery snapshot org={OrgId}: {Error}",
                organizationId, ex.Message);
            // Return the snapshot anyway; persistence failure doesn't fail discovery
        }

        return snapshot;
    }

    // ── Sync plan builder ─────────────────────────────────────────────────────

    private static OdooSyncPlanResponse BuildSyncPlan(
        string organizationId,
        string connectorId,
        string? version,
        string? apiMode,
        string? timezone,
        string? dateFormat,
        IReadOnlyDictionary<string, ModelDiscoveryInfo> discovered)
    {
        // Group specs by domain
        var domainGroups = Catalog.GroupBy(s => s.Domain);

        var domainResults = new List<OdooDiscoveryDomain>();
        var recommended   = new List<string>();

        foreach (var group in domainGroups.OrderBy(g => g.Key))
        {
            var modelResults = new List<OdooDiscoveryModelResult>();
            foreach (var spec in group)
            {
                discovered.TryGetValue(spec.Model, out var info);
                var available   = info?.Exists    == true;
                var accessible  = info?.Accessible == true;
                var fields      = info?.AvailableFields ?? new HashSet<string>(StringComparer.Ordinal);
                var missingRequired = spec.RequiredFields
                    .Where(f => !fields.Contains(f))
                    .ToList();
                var requiredOk  = accessible && missingRequired.Count == 0;

                var warnings = new List<string>();
                if (available && !accessible && info?.AccessError is not null)
                    warnings.Add($"Access denied: {info.AccessError}");
                if (accessible && missingRequired.Count > 0)
                    warnings.Add($"Missing recommended fields: {string.Join(", ", missingRequired)}");

                var result = new OdooDiscoveryModelResult
                {
                    Model                  = spec.Model,
                    Available              = available,
                    Accessible             = accessible,
                    SyncEnabledRecommended = spec.SyncRecommended && requiredOk,
                    SyncType               = accessible ? spec.SyncType : "none",
                    Priority               = spec.Priority,
                    RequiredFieldsAvailable= requiredOk,
                    AvailableFields        = fields.OrderBy(f => f).ToList(),
                    MissingFields          = missingRequired,
                    Warnings               = warnings,
                    AccessError            = info?.AccessError,
                };
                modelResults.Add(result);

                if (result.SyncEnabledRecommended)
                    recommended.Add(spec.Model);
            }

            var accessibleCount = modelResults.Count(m => m.Accessible);
            string domainStatus;
            if      (accessibleCount == 0)                        domainStatus = "unavailable";
            else if (accessibleCount == modelResults.Count)       domainStatus = "available";
            else                                                   domainStatus = "partial";

            domainResults.Add(new OdooDiscoveryDomain
            {
                Domain   = group.Key,
                Status   = domainStatus,
                Priority = DomainPriority.GetValueOrDefault(group.Key, ModelPriority.Optional),
                Models   = modelResults,
            });
        }

        return new OdooSyncPlanResponse
        {
            OrganizationId     = organizationId,
            ConnectorId        = connectorId,
            OdooVersion        = version,
            ApiMode            = apiMode,
            Timezone           = timezone,
            DateFormat         = dateFormat,
            ModulesDetected    = [],
            Domains            = domainResults,
            RecommendedNextSyncs = recommended
                .OrderBy(m => GetModelSortKey(m))
                .ToList(),
        };
    }

    private static int GetModelSortKey(string model) => model switch
    {
        "res.partner"      => 1,
        "product.product"  => 2,
        "product.template" => 3,
        "sale.order"       => 4,
        "sale.order.line"  => 5,
        "account.move"     => 6,
        "account.payment"  => 7,
        "stock.picking"    => 8,
        "stock.move"       => 9,
        "purchase.order"   => 10,
        _                  => 100,
    };

    // ── Helpers ───────────────────────────────────────────────────────────────

    private async Task<(IOdooApiClient? Client, string? Mode)> ResolveClientAsync(
        string url, string db, string username, string apiKey,
        string apiMode, CancellationToken ct)
    {
        if (apiMode != OdooApiMode.Auto)
        {
            var c = apiClientFactory.Create(url, apiMode);
            return (c, apiMode);
        }

        // Auto-detect: try XmlRpc → Json2 → LegacyJsonRpc
        foreach (var mode in new[] { OdooApiMode.XmlRpc, OdooApiMode.Json2, OdooApiMode.LegacyJsonRpc })
        {
            var c    = apiClientFactory.Create(url, mode);
            var auth = await c.AuthenticateAsync(db, username, apiKey, ct);
            if (auth.Success) return (c, mode);
        }
        return (null, null);
    }
}
