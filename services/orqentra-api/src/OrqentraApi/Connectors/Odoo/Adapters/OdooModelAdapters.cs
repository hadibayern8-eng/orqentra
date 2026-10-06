// ModelDomain lives in OrqentraApi.Connectors.Odoo (OdooDiscoveryModels.cs)
using OrqentraApi.Connectors.Framework;
using OrqentraApi.Connectors.Odoo;
using static OrqentraApi.Connectors.Odoo.Adapters.OdooRecordReader;

namespace OrqentraApi.Connectors.Odoo.Adapters;

/// <summary>
/// Carries how event_time was resolved from source fields. Embedded in event payload as
/// _source_event_time_* fields for observability and debugging.
/// </summary>
public sealed record EventTimeInfo(
    string Value,    // Normalized UTC ISO 8601 event_time to store in ClickHouse
    string Raw,      // Original raw value from the Odoo source record
    string Field,    // Odoo field name that provided the value (e.g. "date_order", "write_date")
    string Tz,       // IANA timezone used for normalization
    string NormType, // Parser path used (e.g. "yyyy-MM-dd_HH:mm:ss", "fallback_missing_source_timestamp")
    bool   Fallback) // True only when no usable source timestamp existed and UtcNow was substituted
{
    public string? FallbackReason => Fallback ? "missing_source_timestamp" : null;
}

// ── Base class ────────────────────────────────────────────────────────────────

/// <summary>
/// Provides the default BuildFieldList and BuildSearchDomain implementations.
/// Concrete adapters only override what they need.
/// </summary>
public abstract class OdooAdapterBase : IOdooModelSyncAdapter
{
    public abstract string ModelName  { get; }
    public abstract string DomainName { get; }
    public abstract string SyncKind   { get; }
    public abstract IReadOnlyList<string> RequiredFields { get; }
    public virtual  IReadOnlyList<string> OptionalFields { get; } = [];
    public virtual  bool SupportsIncrementalSync { get; } = true;

    /// <summary>
    /// The complete branch vocabulary of <see cref="MapRecord"/> (H1a). Every concrete adapter lists exactly the
    /// catalog entries its mapper selects — pinned both ways against real mapping by OdooEmittableEventTypesTests.
    /// </summary>
    public abstract IReadOnlyList<DeclarableEventType> EmittableEventTypes { get; }

    public virtual IReadOnlyList<object[]>? BuildSearchDomain(DateTimeOffset? since)
    {
        if (since is null) return null;
        var sinceStr = since.Value.UtcDateTime.ToString("yyyy-MM-dd HH:mm:ss");
        return [["write_date", ">=", sinceStr]];
    }

    public IReadOnlyList<string> BuildFieldList(IReadOnlySet<string> availableFields)
        => IntersectFields(RequiredFields, OptionalFields, availableFields);

    /// <summary>
    /// BUILD ORDER STEP 13, S13-1 — this model's entity subject (catalog metadata). Null for every model except
    /// the approved ones (D-S13-2): <c>res.partner</c> → <c>party</c> and <c>product.template</c> → <c>product</c>.
    /// </summary>
    public virtual OdooEntitySubject? EntitySubject => null;

    /// <summary>
    /// THE MAPPING ENTRY POINT, for every Odoo execution path (incremental sync and backfill alike): the model's own
    /// <see cref="MapRecordCore"/>, then ONE catalog-driven entity-subject stamping step. No model can skip or
    /// re-implement the stamping, and none ever chooses an entity type itself.
    /// </summary>
    public AdapterEvent? MapRecord(
        IReadOnlyDictionary<string, object?> record,
        string connectorId, string organizationId,
        string? connectorTimezone, string? dateFormat)
    {
        var mapped = MapRecordCore(record, connectorId, organizationId, connectorTimezone, dateFormat);
        return mapped is null ? null : OdooEntitySubject.Stamp(mapped, EntitySubject, record);
    }

    /// <summary>The model's own record → envelope mapping. Never stamps entity-subject carriers.</summary>
    protected abstract AdapterEvent? MapRecordCore(
        IReadOnlyDictionary<string, object?> record,
        string connectorId, string organizationId,
        string? connectorTimezone, string? dateFormat);

    /// <summary>
    /// Resolves event_time from a prioritized set of source fields.
    /// Tries primaryField first; if missing/unrecognized, tries fallbackField; then falls back to UtcNow.
    /// Returns full normalization metadata so adapters can embed it in event payloads.
    /// </summary>
    protected static EventTimeInfo ResolveEventTime(
        IReadOnlyDictionary<string, object?> record,
        string primaryField, string? fallbackField,
        string? connectorTimezone, string? dateFormat)
    {
        var fallbackIso = DateTimeOffset.UtcNow.ToString("O");
        foreach (var field in new[] { primaryField, fallbackField })
        {
            if (field is null || IsMissing(record, field)) continue;
            var raw = GetStr(record, field);
            if (string.IsNullOrEmpty(raw)) continue;
            var res = OdooDateTimeNormalizer.Normalize(raw, fallbackIso, connectorTimezone, dateFormat);
            if (!res.FallbackUsed)
                return new(res.NormalizedValue, res.OriginalValue, field, res.AssumedTimezone, res.ParserUsed, false);
        }
        return new(fallbackIso, "(null)", primaryField, "UTC", "fallback_missing_source_timestamp", true);
    }

    protected static object BuildBaseEvent(
        string connectorId, string organizationId,
        string eventTime, string sourceRaw,
        DeclarableEventType eventType, string recordId, string model, string syncKind,
        string writeDate, object rawPayload,
        string? displayTitle = null, string? displaySubtitle = null,
        EventTimeInfo? eti = null)
        => new
        {
            organization_id = organizationId,
            connector_id    = connectorId,
            event_time      = eventTime,
            source_category = "erp",
            source_system   = "odoo",
            source_raw      = sourceRaw,
            payload         = new
            {
                _source_event_type            = eventType.EventType,
                _source_record_id             = recordId,
                _source_record_model          = model,
                _category                     = eventType.DefaultCategory,
                _subcategory                  = eventType.DefaultSubcategory,
                _preliminary_severity         = eventType.DefaultSeverity,
                _sync_kind                    = syncKind,
                _display_title                = displayTitle ?? sourceRaw,
                _display_subtitle             = displaySubtitle,
                _source_event_time_raw        = eti?.Raw,
                _source_event_time_field      = eti?.Field,
                _event_time_normalization     = eti?.NormType,
                _source_timezone              = eti?.Tz,
                _event_time_fallback          = eti is { Fallback: true } ? (bool?)true : null,
                _event_time_fallback_reason   = eti?.FallbackReason,
                _payload                      = rawPayload,
            },
        };

    protected static string NormalizeDate(
        IReadOnlyDictionary<string, object?> record, string field,
        string? connectorTimezone, string? dateFormat)
    {
        var raw = GetStr(record, field);
        if (string.IsNullOrEmpty(raw)) return DateTimeOffset.UtcNow.ToString("O");
        var result = OdooDateTimeNormalizer.Normalize(
            raw, fallbackIso: DateTimeOffset.UtcNow.ToString("O"),
            connectorTimezone: connectorTimezone, dateFormat: dateFormat);
        return result.NormalizedValue;
    }

    // Builds a subtitle string from non-null, non-empty parts joined by " · "
    protected static string? JoinSubtitle(params string?[] parts)
    {
        var joined = string.Join(" · ", parts.Where(p => !string.IsNullOrEmpty(p)));
        return string.IsNullOrEmpty(joined) ? null : joined;
    }
}

// ── Partners ──────────────────────────────────────────────────────────────────

public sealed class OdooPartnerAdapter : OdooAdapterBase
{
    public override string ModelName  => "res.partner";
    public override OdooEntitySubject? EntitySubject { get; } = new(EntitySubjectTypes.Party, "name");
    public override IReadOnlyList<DeclarableEventType> EmittableEventTypes { get; } = [OdooEventTypes.CustomerSnapshot, OdooEventTypes.VendorSnapshot, OdooEventTypes.PartnerSnapshot];
    public override string DomainName => ModelDomain.CompanyContext;
    public override string SyncKind   => Adapters.SyncKind.Snapshot;
    public override IReadOnlyList<string> RequiredFields =>
        ["id", "name", "email", "active", "write_date", "create_date"];
    public override IReadOnlyList<string> OptionalFields =>
        ["phone", "mobile", "customer_rank", "supplier_rank"];

    protected override AdapterEvent? MapRecordCore(
        IReadOnlyDictionary<string, object?> r,
        string connectorId, string organizationId,
        string? tz, string? dtFmt)
    {
        var id        = GetInt(r, "id");
        var name      = GetStr(r, "name");
        var eti       = ResolveEventTime(r, "write_date", null, tz, dtFmt);
        var writeDate = eti.Value;
        var custRank  = GetInt(r, "customer_rank");
        var suppRank  = GetInt(r, "supplier_rank");
        var eventType = custRank > 0 ? OdooEventTypes.CustomerSnapshot
                      : suppRank > 0 ? OdooEventTypes.VendorSnapshot
                      : OdooEventTypes.PartnerSnapshot;

        var prefix    = custRank > 0 ? "Customer" : suppRank > 0 ? "Vendor" : "Partner";
        var sourceRaw = $"{prefix}: {name}";
        var email     = GetStr(r, "email");
        var subtitle  = string.IsNullOrEmpty(email) ? null : $"Email: {email}";

        var payload = new
        {
            id             = id,
            name           = name,
            email          = email,
            phone          = GetStr(r, "phone"),
            mobile         = GetStr(r, "mobile"),
            customer_rank  = custRank,
            supplier_rank  = suppRank,
            active         = GetBool(r, "active"),
            write_date     = writeDate,
            create_date    = GetStr(r, "create_date"),
        };

        var evt = BuildBaseEvent(connectorId, organizationId, writeDate, sourceRaw,
            eventType, id.ToString(), ModelName, SyncKind, writeDate, payload,
            sourceRaw, subtitle, eti);
        return new AdapterEvent(evt, id.ToString(), writeDate, eventType.EventType);
    }
}

// ── Products ──────────────────────────────────────────────────────────────────

public sealed class OdooProductTemplateAdapter : OdooAdapterBase
{
    public override string ModelName  => "product.template";
    public override OdooEntitySubject? EntitySubject { get; } = new(EntitySubjectTypes.Product, "name");
    public override IReadOnlyList<DeclarableEventType> EmittableEventTypes { get; } = [OdooEventTypes.ProductSnapshot];
    public override string DomainName => ModelDomain.Products;
    public override string SyncKind   => Adapters.SyncKind.Snapshot;
    public override IReadOnlyList<string> RequiredFields =>
        ["id", "name", "list_price", "active", "write_date", "create_date"];
    public override IReadOnlyList<string> OptionalFields =>
        ["default_code", "barcode", "standard_price", "categ_id"];

    protected override AdapterEvent? MapRecordCore(
        IReadOnlyDictionary<string, object?> r,
        string connectorId, string organizationId,
        string? tz, string? dtFmt)
    {
        var id        = GetInt(r, "id");
        var name      = GetStr(r, "name");
        var eti       = ResolveEventTime(r, "write_date", null, tz, dtFmt);
        var writeDate = eti.Value;
        var sku       = GetStr(r, "default_code");
        var price     = GetDouble(r, "list_price");
        var sourceRaw = $"Product: {name}";
        var subtitle  = JoinSubtitle(
            string.IsNullOrEmpty(sku) ? null : $"SKU: {sku}",
            price > 0 ? $"Price: {price:F2}" : null);

        var payload = new
        {
            id            = id,
            name          = name,
            default_code  = sku,
            barcode       = GetStr(r, "barcode"),
            list_price    = price,
            standard_price= IsMissing(r, "standard_price") ? (double?)null : GetDouble(r, "standard_price"),
            categ_id      = GetM2OId(r, "categ_id"),
            categ_name    = GetM2OName(r, "categ_id"),
            active        = GetBool(r, "active"),
            write_date    = writeDate,
            create_date   = GetStr(r, "create_date"),
        };

        var evt = BuildBaseEvent(connectorId, organizationId, writeDate, sourceRaw,
            OdooEventTypes.ProductSnapshot, id.ToString(), ModelName, SyncKind, writeDate, payload,
            sourceRaw, subtitle, eti);
        return new AdapterEvent(evt, id.ToString(), writeDate, OdooEventTypes.ProductSnapshot.EventType);
    }
}

public sealed class OdooProductVariantAdapter : OdooAdapterBase
{
    public override string ModelName  => "product.product";
    public override IReadOnlyList<DeclarableEventType> EmittableEventTypes { get; } = [OdooEventTypes.ProductSnapshot];
    public override string DomainName => ModelDomain.Products;
    public override string SyncKind   => Adapters.SyncKind.Snapshot;
    public override IReadOnlyList<string> RequiredFields =>
        ["id", "name", "active", "write_date", "create_date"];
    public override IReadOnlyList<string> OptionalFields =>
        ["default_code", "barcode", "product_tmpl_id"];

    protected override AdapterEvent? MapRecordCore(
        IReadOnlyDictionary<string, object?> r,
        string connectorId, string organizationId,
        string? tz, string? dtFmt)
    {
        var id        = GetInt(r, "id");
        var name      = GetStr(r, "name");
        var eti       = ResolveEventTime(r, "write_date", null, tz, dtFmt);
        var writeDate = eti.Value;
        var sku       = GetStr(r, "default_code");
        var sourceRaw = $"Product: {name}";
        var subtitle  = string.IsNullOrEmpty(sku) ? null : $"SKU: {sku}";

        var payload = new
        {
            id               = id,
            name             = name,
            default_code     = sku,
            barcode          = GetStr(r, "barcode"),
            product_tmpl_id  = GetM2OId(r, "product_tmpl_id"),
            product_tmpl_name= GetM2OName(r, "product_tmpl_id"),
            active           = GetBool(r, "active"),
            write_date       = writeDate,
            create_date      = GetStr(r, "create_date"),
        };

        var evt = BuildBaseEvent(connectorId, organizationId, writeDate, sourceRaw,
            OdooEventTypes.ProductSnapshot, id.ToString(), ModelName, SyncKind, writeDate, payload,
            sourceRaw, subtitle, eti);
        return new AdapterEvent(evt, id.ToString(), writeDate, OdooEventTypes.ProductSnapshot.EventType);
    }
}

public sealed class OdooPricelistAdapter : OdooAdapterBase
{
    public override string ModelName  => "product.pricelist";
    public override IReadOnlyList<DeclarableEventType> EmittableEventTypes { get; } = [OdooEventTypes.PricelistSnapshot];
    public override string DomainName => ModelDomain.Products;
    public override string SyncKind   => Adapters.SyncKind.Snapshot;
    public override IReadOnlyList<string> RequiredFields =>
        ["id", "name", "active", "write_date", "create_date"];
    public override IReadOnlyList<string> OptionalFields => ["currency_id"];
    public override bool SupportsIncrementalSync => false; // always full snapshot

    public override IReadOnlyList<object[]>? BuildSearchDomain(DateTimeOffset? since) => null;

    protected override AdapterEvent? MapRecordCore(
        IReadOnlyDictionary<string, object?> r,
        string connectorId, string organizationId,
        string? tz, string? dtFmt)
    {
        var id        = GetInt(r, "id");
        var name      = GetStr(r, "name");
        var eti       = ResolveEventTime(r, "write_date", null, tz, dtFmt);
        var writeDate = eti.Value;
        var currency  = GetM2OName(r, "currency_id");
        var sourceRaw = $"Pricelist: {name}";
        var subtitle  = string.IsNullOrEmpty(currency) ? null : $"Currency: {currency}";

        var payload = new
        {
            id           = id,
            name         = name,
            currency_id  = GetM2OId(r, "currency_id"),
            currency_name= currency,
            active       = GetBool(r, "active"),
            write_date   = writeDate,
            create_date  = GetStr(r, "create_date"),
        };

        var evt = BuildBaseEvent(connectorId, organizationId, writeDate, sourceRaw,
            OdooEventTypes.PricelistSnapshot, id.ToString(), ModelName, SyncKind, writeDate, payload,
            sourceRaw, subtitle, eti);
        return new AdapterEvent(evt, id.ToString(), writeDate, OdooEventTypes.PricelistSnapshot.EventType);
    }
}

public sealed class OdooPricelistItemAdapter : OdooAdapterBase
{
    public override string ModelName  => "product.pricelist.item";
    public override IReadOnlyList<DeclarableEventType> EmittableEventTypes { get; } = [OdooEventTypes.PricelistItemSnapshot];
    public override string DomainName => ModelDomain.Products;
    public override string SyncKind   => Adapters.SyncKind.Snapshot;
    public override IReadOnlyList<string> RequiredFields =>
        ["id", "pricelist_id", "write_date", "create_date"];
    public override IReadOnlyList<string> OptionalFields =>
        ["product_tmpl_id", "product_id", "fixed_price", "percent_price",
         "date_start", "date_end"];
    public override bool SupportsIncrementalSync => false;

    public override IReadOnlyList<object[]>? BuildSearchDomain(DateTimeOffset? since) => null;

    protected override AdapterEvent? MapRecordCore(
        IReadOnlyDictionary<string, object?> r,
        string connectorId, string organizationId,
        string? tz, string? dtFmt)
    {
        var id            = GetInt(r, "id");
        var eti           = ResolveEventTime(r, "write_date", null, tz, dtFmt);
        var writeDate     = eti.Value;
        var pricelistName = GetM2OName(r, "pricelist_id");
        var productName   = GetM2OName(r, "product_tmpl_id") ?? GetM2OName(r, "product_id");
        var sourceRaw     = string.IsNullOrEmpty(pricelistName)
            ? $"Pricelist Item: {id}"
            : $"Pricelist Item: {pricelistName}";
        var subtitle = string.IsNullOrEmpty(productName) ? null : $"Product: {productName}";

        var payload = new
        {
            id              = id,
            pricelist_id    = GetM2OId(r, "pricelist_id"),
            pricelist_name  = pricelistName,
            product_tmpl_id = GetM2OId(r, "product_tmpl_id"),
            product_id      = GetM2OId(r, "product_id"),
            fixed_price     = GetDouble(r, "fixed_price"),
            percent_price   = GetDouble(r, "percent_price"),
            date_start      = GetStr(r, "date_start"),
            date_end        = GetStr(r, "date_end"),
            write_date      = writeDate,
            create_date     = GetStr(r, "create_date"),
        };

        var evt = BuildBaseEvent(connectorId, organizationId, writeDate, sourceRaw,
            OdooEventTypes.PricelistItemSnapshot, id.ToString(), ModelName, SyncKind, writeDate, payload,
            sourceRaw, subtitle, eti);
        return new AdapterEvent(evt, id.ToString(), writeDate, OdooEventTypes.PricelistItemSnapshot.EventType);
    }
}

// ── Sales ─────────────────────────────────────────────────────────────────────

public sealed class OdooSaleOrderAdapter : OdooAdapterBase
{
    public override string ModelName  => "sale.order";
    public override IReadOnlyList<DeclarableEventType> EmittableEventTypes { get; } = [OdooEventTypes.SaleOrderCancelled, OdooEventTypes.SaleOrderConfirmed, OdooEventTypes.SaleOrderCreated];
    public override string DomainName => ModelDomain.Sales;
    public override string SyncKind   => Adapters.SyncKind.Event;
    public override IReadOnlyList<string> RequiredFields =>
        ["id", "name", "partner_id", "state", "amount_total", "write_date", "create_date"];
    public override IReadOnlyList<string> OptionalFields =>
        ["user_id", "date_order", "amount_untaxed", "currency_id", "invoice_status"];

    protected override AdapterEvent? MapRecordCore(
        IReadOnlyDictionary<string, object?> r,
        string connectorId, string organizationId,
        string? tz, string? dtFmt)
    {
        var id        = GetInt(r, "id");
        var name      = GetStr(r, "name");
        var state     = GetStr(r, "state");
        var writeDate = NormalizeDate(r, "write_date", tz, dtFmt);
        var eti       = ResolveEventTime(r, "date_order", "write_date", tz, dtFmt);
        var eventDate = eti.Value;

        var eventType = state switch
        {
            "cancel" => OdooEventTypes.SaleOrderCancelled,
            "sale"   => OdooEventTypes.SaleOrderConfirmed,
            _        => OdooEventTypes.SaleOrderCreated,
        };

        var partnerName  = GetM2OName(r, "partner_id");
        var amountTotal  = GetDouble(r, "amount_total");
        var currency     = GetM2OName(r, "currency_id");
        var sourceRaw    = $"Sale Order: {name}";
        var subtitle     = JoinSubtitle(
            string.IsNullOrEmpty(partnerName) ? null : $"Customer: {partnerName}",
            amountTotal > 0 ? $"Total: {amountTotal:F2} {currency}".TrimEnd() : null);

        var payload = new
        {
            id             = id,
            name           = name,
            partner_id     = GetM2OId(r, "partner_id"),
            partner_name   = partnerName,
            user_id        = GetM2OId(r, "user_id"),
            user_name      = GetM2OName(r, "user_id"),
            date_order     = eventDate,
            state          = state,
            amount_total   = amountTotal,
            amount_untaxed = GetDouble(r, "amount_untaxed"),
            currency       = currency,
            invoice_status = GetStr(r, "invoice_status"),
            write_date     = writeDate,
            create_date    = GetStr(r, "create_date"),
        };

        var evt = BuildBaseEvent(connectorId, organizationId, eventDate, sourceRaw,
            eventType, id.ToString(), ModelName, SyncKind, writeDate, payload,
            sourceRaw, subtitle, eti);
        return new AdapterEvent(evt, id.ToString(), writeDate, eventType.EventType);
    }
}

public sealed class OdooSaleOrderLineAdapter : OdooAdapterBase
{
    public override string ModelName  => "sale.order.line";
    public override IReadOnlyList<DeclarableEventType> EmittableEventTypes { get; } = [OdooEventTypes.SaleOrderLineSnapshot];
    public override string DomainName => ModelDomain.Sales;
    public override string SyncKind   => Adapters.SyncKind.Snapshot;
    public override IReadOnlyList<string> RequiredFields =>
        ["id", "order_id", "product_id", "product_uom_qty", "price_unit", "write_date", "create_date"];
    public override IReadOnlyList<string> OptionalFields =>
        ["name", "price_subtotal", "discount"];

    protected override AdapterEvent? MapRecordCore(
        IReadOnlyDictionary<string, object?> r,
        string connectorId, string organizationId,
        string? tz, string? dtFmt)
    {
        var id          = GetInt(r, "id");
        var eti         = ResolveEventTime(r, "write_date", null, tz, dtFmt);
        var writeDate   = eti.Value;
        var orderId     = GetM2OId(r, "order_id");
        var orderName   = GetM2OName(r, "order_id");
        var productName = GetM2OName(r, "product_id");
        var qty         = GetDouble(r, "product_uom_qty");
        var price       = GetDouble(r, "price_unit");

        var sourceRaw = string.IsNullOrEmpty(productName)
            ? $"Order Line: {orderName}"
            : $"Order Line: {orderName} / {productName}";
        var subtitle = JoinSubtitle(
            string.IsNullOrEmpty(orderName) ? null : $"Order: {orderName}",
            qty > 0 ? $"Qty: {qty:F0}" : null,
            price > 0 ? $"Unit price: {price:F2}" : null);

        var payload = new
        {
            id             = id,
            order_id       = orderId,
            order_name     = orderName,
            product_id     = GetM2OId(r, "product_id"),
            product_name   = productName,
            name           = GetStr(r, "name"),
            product_uom_qty= qty,
            price_unit     = price,
            price_subtotal = GetDouble(r, "price_subtotal"),
            discount       = GetDouble(r, "discount"),
            write_date     = writeDate,
            create_date    = GetStr(r, "create_date"),
        };

        var evt = BuildBaseEvent(connectorId, organizationId, writeDate, sourceRaw,
            OdooEventTypes.SaleOrderLineSnapshot, id.ToString(), ModelName, SyncKind, writeDate, payload,
            sourceRaw, subtitle, eti);
        return new AdapterEvent(evt, id.ToString(), writeDate, OdooEventTypes.SaleOrderLineSnapshot.EventType);
    }
}

public sealed class OdooCrmLeadAdapter : OdooAdapterBase
{
    public override string ModelName  => "crm.lead";
    public override IReadOnlyList<DeclarableEventType> EmittableEventTypes { get; } = [OdooEventTypes.OpportunitySnapshot, OdooEventTypes.OpportunityLost];
    public override string DomainName => ModelDomain.Crm;
    public override string SyncKind   => Adapters.SyncKind.Event;
    public override IReadOnlyList<string> RequiredFields =>
        ["id", "name", "partner_id", "stage_id", "write_date", "create_date"];
    public override IReadOnlyList<string> OptionalFields =>
        ["expected_revenue", "user_id", "probability", "active"];

    protected override AdapterEvent? MapRecordCore(
        IReadOnlyDictionary<string, object?> r,
        string connectorId, string organizationId,
        string? tz, string? dtFmt)
    {
        var id          = GetInt(r, "id");
        var name        = GetStr(r, "name");
        var eti         = ResolveEventTime(r, "write_date", null, tz, dtFmt);
        var writeDate   = eti.Value;
        var active      = IsMissing(r, "active") || GetBool(r, "active");
        var eventType   = active ? OdooEventTypes.OpportunitySnapshot : OdooEventTypes.OpportunityLost;
        var partnerName = GetM2OName(r, "partner_id");
        var revenue     = GetDouble(r, "expected_revenue");
        var sourceRaw   = $"Opportunity: {name}";
        var subtitle    = JoinSubtitle(
            string.IsNullOrEmpty(partnerName) ? null : $"Partner: {partnerName}",
            revenue > 0 ? $"Revenue: {revenue:F2}" : null);

        var payload = new
        {
            id               = id,
            name             = name,
            partner_id       = GetM2OId(r, "partner_id"),
            partner_name     = partnerName,
            stage_id         = GetM2OId(r, "stage_id"),
            stage_name       = GetM2OName(r, "stage_id"),
            expected_revenue = revenue,
            user_id          = GetM2OId(r, "user_id"),
            probability      = GetDouble(r, "probability"),
            write_date       = writeDate,
            create_date      = GetStr(r, "create_date"),
        };

        var evt = BuildBaseEvent(connectorId, organizationId, writeDate, sourceRaw,
            eventType, id.ToString(), ModelName, SyncKind, writeDate, payload,
            sourceRaw, subtitle, eti);
        return new AdapterEvent(evt, id.ToString(), writeDate, eventType.EventType);
    }
}

// ── Finance ───────────────────────────────────────────────────────────────────

public sealed class OdooInvoiceAdapter : OdooAdapterBase
{
    public override string ModelName  => "account.move";
    public override IReadOnlyList<DeclarableEventType> EmittableEventTypes { get; } = [OdooEventTypes.InvoicePaid, OdooEventTypes.InvoiceOverdue, OdooEventTypes.InvoicePosted, OdooEventTypes.InvoiceSnapshot];
    public override string DomainName => ModelDomain.Finance;
    public override string SyncKind   => Adapters.SyncKind.Event;
    public override IReadOnlyList<string> RequiredFields =>
        ["id", "name", "move_type", "partner_id", "state", "amount_total", "write_date", "create_date"];
    public override IReadOnlyList<string> OptionalFields =>
        ["invoice_date", "invoice_date_due", "payment_state", "amount_residual", "currency_id"];

    protected override AdapterEvent? MapRecordCore(
        IReadOnlyDictionary<string, object?> r,
        string connectorId, string organizationId,
        string? tz, string? dtFmt)
    {
        var id           = GetInt(r, "id");
        var name         = GetStr(r, "name");
        var state        = GetStr(r, "state");
        var paymentState = GetStr(r, "payment_state");
        var writeDate    = NormalizeDate(r, "write_date", tz, dtFmt);
        var eti          = ResolveEventTime(r, "invoice_date", "write_date", tz, dtFmt);
        var invoiceDate  = eti.Value;

        var dueDateStr = GetStr(r, "invoice_date_due");
        var isOverdue  = !string.IsNullOrEmpty(dueDateStr)
            && DateTimeOffset.TryParse(dueDateStr, out var dueDate)
            && dueDate < DateTimeOffset.UtcNow
            && paymentState != "paid";

        var eventType = paymentState == "paid" ? OdooEventTypes.InvoicePaid
                      : isOverdue              ? OdooEventTypes.InvoiceOverdue
                      : state == "posted"      ? OdooEventTypes.InvoicePosted
                      : OdooEventTypes.InvoiceSnapshot;

        var partnerName = GetM2OName(r, "partner_id");
        var amountTotal = GetDouble(r, "amount_total");
        var currency    = GetM2OName(r, "currency_id");
        var sourceRaw   = $"Invoice: {name}";
        var subtitle    = JoinSubtitle(
            string.IsNullOrEmpty(partnerName) ? null : $"Customer: {partnerName}",
            amountTotal > 0 ? $"Amount: {amountTotal:F2} {currency}".TrimEnd() : null,
            $"Status: {state}");

        var payload = new
        {
            id             = id,
            name           = name,
            move_type      = GetStr(r, "move_type"),
            partner_id     = GetM2OId(r, "partner_id"),
            partner_name   = partnerName,
            invoice_date   = invoiceDate,
            invoice_date_due = dueDateStr,
            payment_state  = paymentState,
            state          = state,
            amount_total   = amountTotal,
            amount_residual= GetDouble(r, "amount_residual"),
            currency       = currency,
            write_date     = writeDate,
            create_date    = GetStr(r, "create_date"),
        };

        var evt = BuildBaseEvent(connectorId, organizationId, invoiceDate, sourceRaw,
            eventType, id.ToString(), ModelName, SyncKind, writeDate, payload,
            sourceRaw, subtitle, eti);
        return new AdapterEvent(evt, id.ToString(), writeDate, eventType.EventType);
    }
}

public sealed class OdooPaymentAdapter : OdooAdapterBase
{
    public override string ModelName  => "account.payment";
    public override IReadOnlyList<DeclarableEventType> EmittableEventTypes { get; } = [OdooEventTypes.PaymentReceived];
    public override string DomainName => ModelDomain.Finance;
    public override string SyncKind   => Adapters.SyncKind.Event;
    public override IReadOnlyList<string> RequiredFields =>
        ["id", "name", "partner_id", "payment_type", "amount", "state", "write_date", "create_date"];
    public override IReadOnlyList<string> OptionalFields =>
        ["currency_id", "date"];

    protected override AdapterEvent? MapRecordCore(
        IReadOnlyDictionary<string, object?> r,
        string connectorId, string organizationId,
        string? tz, string? dtFmt)
    {
        var id          = GetInt(r, "id");
        var name        = GetStr(r, "name");
        var writeDate   = NormalizeDate(r, "write_date", tz, dtFmt);
        var eti         = ResolveEventTime(r, "date", "write_date", tz, dtFmt);
        var payDate     = eti.Value;
        var partnerName = GetM2OName(r, "partner_id");
        var amount      = GetDouble(r, "amount");
        var currency    = GetM2OName(r, "currency_id");
        var sourceRaw   = $"Payment: {name}";
        var subtitle    = JoinSubtitle(
            string.IsNullOrEmpty(partnerName) ? null : $"Partner: {partnerName}",
            amount > 0 ? $"Amount: {amount:F2} {currency}".TrimEnd() : null);

        var payload = new
        {
            id           = id,
            name         = name,
            partner_id   = GetM2OId(r, "partner_id"),
            partner_name = partnerName,
            payment_type = GetStr(r, "payment_type"),
            amount       = amount,
            currency     = currency,
            date         = payDate,
            state        = GetStr(r, "state"),
            write_date   = writeDate,
            create_date  = GetStr(r, "create_date"),
        };

        var evt = BuildBaseEvent(connectorId, organizationId, payDate, sourceRaw,
            OdooEventTypes.PaymentReceived, id.ToString(), ModelName, SyncKind, writeDate, payload,
            sourceRaw, subtitle, eti);
        return new AdapterEvent(evt, id.ToString(), writeDate, OdooEventTypes.PaymentReceived.EventType);
    }
}

public sealed class OdooMoveLineAdapter : OdooAdapterBase
{
    public override string ModelName  => "account.move.line";
    public override IReadOnlyList<DeclarableEventType> EmittableEventTypes { get; } = [OdooEventTypes.JournalLineSnapshot];
    public override string DomainName => ModelDomain.Finance;
    public override string SyncKind   => Adapters.SyncKind.Snapshot;
    public override IReadOnlyList<string> RequiredFields =>
        ["id", "move_id", "account_id", "debit", "credit", "write_date", "create_date"];
    public override IReadOnlyList<string> OptionalFields =>
        ["partner_id", "balance", "date"];

    protected override AdapterEvent? MapRecordCore(
        IReadOnlyDictionary<string, object?> r,
        string connectorId, string organizationId,
        string? tz, string? dtFmt)
    {
        var id          = GetInt(r, "id");
        var writeDate   = NormalizeDate(r, "write_date", tz, dtFmt);
        // Per spec: use move date (date field = parent move date) first, then write_date.
        var eti         = ResolveEventTime(r, "date", "write_date", tz, dtFmt);
        var moveName    = GetM2OName(r, "move_id");
        var accountName = GetM2OName(r, "account_id");
        var sourceRaw   = string.IsNullOrEmpty(moveName)
            ? $"Journal Line: {id}"
            : $"Journal Line: {moveName}";
        var subtitle = string.IsNullOrEmpty(accountName) ? null : $"Account: {accountName}";

        var payload = new
        {
            id           = id,
            move_id      = GetM2OId(r, "move_id"),
            move_name    = moveName,
            account_id   = GetM2OId(r, "account_id"),
            account_name = accountName,
            partner_id   = GetM2OId(r, "partner_id"),
            partner_name = GetM2OName(r, "partner_id"),
            debit        = GetDouble(r, "debit"),
            credit       = GetDouble(r, "credit"),
            balance      = GetDouble(r, "balance"),
            date         = IsMissing(r, "date") ? writeDate : NormalizeDate(r, "date", tz, dtFmt),
            write_date   = writeDate,
            create_date  = GetStr(r, "create_date"),
        };

        var evt = BuildBaseEvent(connectorId, organizationId, eti.Value, sourceRaw,
            OdooEventTypes.JournalLineSnapshot, id.ToString(), ModelName, SyncKind, writeDate, payload,
            sourceRaw, subtitle, eti);
        return new AdapterEvent(evt, id.ToString(), writeDate, OdooEventTypes.JournalLineSnapshot.EventType);
    }
}

// ── Activities ────────────────────────────────────────────────────────────────

public sealed class OdooMailActivityAdapter : OdooAdapterBase
{
    public override string ModelName  => "mail.activity";
    public override IReadOnlyList<DeclarableEventType> EmittableEventTypes { get; } = [OdooEventTypes.ActivityOverdue, OdooEventTypes.ActivityDone, OdooEventTypes.ActivityCreated];
    public override string DomainName => ModelDomain.Sales; // cross-domain, assigned to sales
    public override string SyncKind   => Adapters.SyncKind.Event;
    public override IReadOnlyList<string> RequiredFields =>
        ["id", "res_model", "res_id", "user_id", "date_deadline", "write_date", "create_date"];
    public override IReadOnlyList<string> OptionalFields =>
        ["activity_type_id", "summary", "note", "state"];

    protected override AdapterEvent? MapRecordCore(
        IReadOnlyDictionary<string, object?> r,
        string connectorId, string organizationId,
        string? tz, string? dtFmt)
    {
        var id        = GetInt(r, "id");
        var eti       = ResolveEventTime(r, "write_date", null, tz, dtFmt);
        var writeDate = eti.Value;
        // date_deadline is a future target, not the business event time — keep it in payload only.
        var deadline  = IsMissing(r, "date_deadline")
            ? writeDate : NormalizeDate(r, "date_deadline", tz, dtFmt);
        var state     = GetStr(r, "state");

        var eventType = state == "overdue" ? OdooEventTypes.ActivityOverdue
                      : state == "done"    ? OdooEventTypes.ActivityDone
                      : OdooEventTypes.ActivityCreated;

        var typeName    = GetM2OName(r, "activity_type_id");
        var summary     = GetStr(r, "summary");
        var actLabel    = !string.IsNullOrEmpty(summary) ? summary
                        : !string.IsNullOrEmpty(typeName) ? typeName
                        : "Activity";
        var sourceRaw   = $"Activity: {actLabel}";
        var userName    = GetM2OName(r, "user_id");
        var deadlineStr = GetStr(r, "date_deadline");
        var subtitle    = JoinSubtitle(
            string.IsNullOrEmpty(userName) ? null : $"Assigned to: {userName}",
            string.IsNullOrEmpty(deadlineStr) ? null : $"Due: {deadlineStr}");

        var payload = new
        {
            id                = id,
            res_model         = GetStr(r, "res_model"),
            res_id            = GetInt(r, "res_id"),
            activity_type_id  = GetM2OId(r, "activity_type_id"),
            activity_type_name= typeName,
            user_id           = GetM2OId(r, "user_id"),
            user_name         = userName,
            date_deadline     = deadline,
            summary           = summary,
            state             = state,
            write_date        = writeDate,
            create_date       = GetStr(r, "create_date"),
        };

        var evt = BuildBaseEvent(connectorId, organizationId, writeDate, sourceRaw,
            eventType, id.ToString(), ModelName, SyncKind, writeDate, payload,
            sourceRaw, subtitle, eti);
        return new AdapterEvent(evt, id.ToString(), writeDate, eventType.EventType);
    }
}

// ── Inventory ─────────────────────────────────────────────────────────────────

public sealed class OdooStockPickingAdapter : OdooAdapterBase
{
    public override string ModelName  => "stock.picking";
    public override IReadOnlyList<DeclarableEventType> EmittableEventTypes { get; } = [OdooEventTypes.DeliveryDone, OdooEventTypes.DeliverySnapshot];
    public override string DomainName => ModelDomain.Inventory;
    public override string SyncKind   => Adapters.SyncKind.Event;
    public override IReadOnlyList<string> RequiredFields =>
        ["id", "name", "picking_type_id", "state", "write_date", "create_date"];
    public override IReadOnlyList<string> OptionalFields =>
        ["partner_id", "scheduled_date", "date_done"];

    protected override AdapterEvent? MapRecordCore(
        IReadOnlyDictionary<string, object?> r,
        string connectorId, string organizationId,
        string? tz, string? dtFmt)
    {
        var id          = GetInt(r, "id");
        var name        = GetStr(r, "name");
        var state       = GetStr(r, "state");
        var writeDate   = NormalizeDate(r, "write_date", tz, dtFmt);
        var eventType   = state == "done" ? OdooEventTypes.DeliveryDone : OdooEventTypes.DeliverySnapshot;
        // Use done timestamp when delivered; otherwise planned date; fallback to write_date.
        var primaryDateField = state == "done" ? "date_done" : "scheduled_date";
        var eti         = ResolveEventTime(r, primaryDateField, "write_date", tz, dtFmt);
        var partnerName = GetM2OName(r, "partner_id");
        var sourceRaw   = $"Delivery: {name}";
        var subtitle    = string.IsNullOrEmpty(partnerName) ? null : $"Partner: {partnerName}";

        var payload = new
        {
            id               = id,
            name             = name,
            picking_type_id  = GetM2OId(r, "picking_type_id"),
            picking_type_name= GetM2OName(r, "picking_type_id"),
            partner_id       = GetM2OId(r, "partner_id"),
            partner_name     = partnerName,
            state            = state,
            scheduled_date   = GetStr(r, "scheduled_date"),
            date_done        = GetStr(r, "date_done"),
            write_date       = writeDate,
            create_date      = GetStr(r, "create_date"),
        };

        var evt = BuildBaseEvent(connectorId, organizationId, eti.Value, sourceRaw,
            eventType, id.ToString(), ModelName, SyncKind, writeDate, payload,
            sourceRaw, subtitle, eti);
        return new AdapterEvent(evt, id.ToString(), writeDate, eventType.EventType);
    }
}

public sealed class OdooStockMoveAdapter : OdooAdapterBase
{
    public override string ModelName  => "stock.move";
    public override IReadOnlyList<DeclarableEventType> EmittableEventTypes { get; } = [OdooEventTypes.StockMoveSnapshot];
    public override string DomainName => ModelDomain.Inventory;
    public override string SyncKind   => Adapters.SyncKind.Snapshot;
    public override IReadOnlyList<string> RequiredFields =>
        ["id", "product_id", "picking_id", "product_uom_qty", "state", "write_date", "create_date"];
    public override IReadOnlyList<string> OptionalFields =>
        ["qty_done", "picking_type_id"];

    protected override AdapterEvent? MapRecordCore(
        IReadOnlyDictionary<string, object?> r,
        string connectorId, string organizationId,
        string? tz, string? dtFmt)
    {
        var id          = GetInt(r, "id");
        var eti         = ResolveEventTime(r, "write_date", null, tz, dtFmt);
        var writeDate   = eti.Value;
        var productName = GetM2OName(r, "product_id");
        var pickingName = GetM2OName(r, "picking_id");
        var sourceRaw   = string.IsNullOrEmpty(productName)
            ? $"Stock Move: {id}"
            : $"Stock Move: {productName}";
        var subtitle = string.IsNullOrEmpty(pickingName) ? null : $"Delivery: {pickingName}";

        var payload = new
        {
            id                = id,
            product_id        = GetM2OId(r, "product_id"),
            product_name      = productName,
            picking_id        = GetM2OId(r, "picking_id"),
            picking_name      = pickingName,
            product_uom_qty   = GetDouble(r, "product_uom_qty"),
            qty_done          = GetDouble(r, "qty_done"),
            state             = GetStr(r, "state"),
            picking_type_id   = GetM2OId(r, "picking_type_id"),
            write_date        = writeDate,
            create_date       = GetStr(r, "create_date"),
        };

        var evt = BuildBaseEvent(connectorId, organizationId, writeDate, sourceRaw,
            OdooEventTypes.StockMoveSnapshot, id.ToString(), ModelName, SyncKind, writeDate, payload,
            sourceRaw, subtitle, eti);
        return new AdapterEvent(evt, id.ToString(), writeDate, OdooEventTypes.StockMoveSnapshot.EventType);
    }
}

// ── Purchase ──────────────────────────────────────────────────────────────────

public sealed class OdooPurchaseOrderAdapter : OdooAdapterBase
{
    public override string ModelName  => "purchase.order";
    public override IReadOnlyList<DeclarableEventType> EmittableEventTypes { get; } = [OdooEventTypes.PurchaseOrderConfirmed, OdooEventTypes.PurchaseOrderSnapshot];
    public override string DomainName => ModelDomain.Purchase;
    public override string SyncKind   => Adapters.SyncKind.Event;
    public override IReadOnlyList<string> RequiredFields =>
        ["id", "name", "partner_id", "state", "amount_total", "write_date", "create_date"];
    public override IReadOnlyList<string> OptionalFields =>
        ["currency_id", "date_approve", "date_planned"];

    protected override AdapterEvent? MapRecordCore(
        IReadOnlyDictionary<string, object?> r,
        string connectorId, string organizationId,
        string? tz, string? dtFmt)
    {
        var id          = GetInt(r, "id");
        var name        = GetStr(r, "name");
        var state       = GetStr(r, "state");
        var writeDate   = NormalizeDate(r, "write_date", tz, dtFmt);
        var eti         = ResolveEventTime(r, "date_approve", "write_date", tz, dtFmt);
        var eventType   = state == "purchase" ? OdooEventTypes.PurchaseOrderConfirmed : OdooEventTypes.PurchaseOrderSnapshot;
        var partnerName = GetM2OName(r, "partner_id");
        var amountTotal = GetDouble(r, "amount_total");
        var currency    = GetM2OName(r, "currency_id");
        var sourceRaw   = $"Purchase: {name}";
        var subtitle    = JoinSubtitle(
            string.IsNullOrEmpty(partnerName) ? null : $"Vendor: {partnerName}",
            amountTotal > 0 ? $"Total: {amountTotal:F2} {currency}".TrimEnd() : null);

        var payload = new
        {
            id           = id,
            name         = name,
            partner_id   = GetM2OId(r, "partner_id"),
            partner_name = partnerName,
            state        = state,
            amount_total = amountTotal,
            currency     = currency,
            date_approve = GetStr(r, "date_approve"),
            date_planned = GetStr(r, "date_planned"),
            write_date   = writeDate,
            create_date  = GetStr(r, "create_date"),
        };

        var evt = BuildBaseEvent(connectorId, organizationId, eti.Value, sourceRaw,
            eventType, id.ToString(), ModelName, SyncKind, writeDate, payload,
            sourceRaw, subtitle, eti);
        return new AdapterEvent(evt, id.ToString(), writeDate, eventType.EventType);
    }
}

// ── POS ───────────────────────────────────────────────────────────────────────

public sealed class OdooPosOrderAdapter : OdooAdapterBase
{
    public override string ModelName  => "pos.order";
    public override IReadOnlyList<DeclarableEventType> EmittableEventTypes { get; } = [OdooEventTypes.PosOrderPaid, OdooEventTypes.PosOrderSnapshot];
    public override string DomainName => ModelDomain.Pos;
    public override string SyncKind   => Adapters.SyncKind.Event;
    public override IReadOnlyList<string> RequiredFields =>
        ["id", "name", "partner_id", "state", "amount_total", "write_date", "create_date"];
    public override IReadOnlyList<string> OptionalFields =>
        ["date_order", "session_id", "currency_id"];

    protected override AdapterEvent? MapRecordCore(
        IReadOnlyDictionary<string, object?> r,
        string connectorId, string organizationId,
        string? tz, string? dtFmt)
    {
        var id          = GetInt(r, "id");
        var name        = GetStr(r, "name");
        var state       = GetStr(r, "state");
        var writeDate   = NormalizeDate(r, "write_date", tz, dtFmt);
        var eti         = ResolveEventTime(r, "date_order", "write_date", tz, dtFmt);
        var eventType   = state == "paid" ? OdooEventTypes.PosOrderPaid : OdooEventTypes.PosOrderSnapshot;
        var partnerName = GetM2OName(r, "partner_id");
        var amountTotal = GetDouble(r, "amount_total");
        var currency    = GetM2OName(r, "currency_id");
        var sourceRaw   = $"POS Order: {name}";
        var subtitle    = JoinSubtitle(
            string.IsNullOrEmpty(partnerName) ? null : $"Customer: {partnerName}",
            amountTotal > 0 ? $"Total: {amountTotal:F2} {currency}".TrimEnd() : null);

        var payload = new
        {
            id           = id,
            name         = name,
            partner_id   = GetM2OId(r, "partner_id"),
            partner_name = partnerName,
            state        = state,
            amount_total = amountTotal,
            date_order   = IsMissing(r, "date_order") ? writeDate : NormalizeDate(r, "date_order", tz, dtFmt),
            session_id   = GetM2OId(r, "session_id"),
            session_name = GetM2OName(r, "session_id"),
            write_date   = writeDate,
            create_date  = GetStr(r, "create_date"),
        };

        var evt = BuildBaseEvent(connectorId, organizationId, eti.Value, sourceRaw,
            eventType, id.ToString(), ModelName, SyncKind, writeDate, payload,
            sourceRaw, subtitle, eti);
        return new AdapterEvent(evt, id.ToString(), writeDate, eventType.EventType);
    }
}

// ── Manufacturing ─────────────────────────────────────────────────────────────

public sealed class OdooManufacturingOrderAdapter : OdooAdapterBase
{
    public override string ModelName  => "mrp.production";
    public override IReadOnlyList<DeclarableEventType> EmittableEventTypes { get; } = [OdooEventTypes.ManufacturingOrderDone, OdooEventTypes.ManufacturingOrderSnapshot];
    public override string DomainName => ModelDomain.Manufacturing;
    public override string SyncKind   => Adapters.SyncKind.Event;
    public override IReadOnlyList<string> RequiredFields =>
        ["id", "name", "product_id", "state", "product_qty", "write_date", "create_date"];
    public override IReadOnlyList<string> OptionalFields =>
        ["date_planned_start", "date_finished"];

    protected override AdapterEvent? MapRecordCore(
        IReadOnlyDictionary<string, object?> r,
        string connectorId, string organizationId,
        string? tz, string? dtFmt)
    {
        var id          = GetInt(r, "id");
        var name        = GetStr(r, "name");
        var state       = GetStr(r, "state");
        var writeDate   = NormalizeDate(r, "write_date", tz, dtFmt);
        // When done use actual completion time; otherwise use planned start; fallback write_date.
        var moPrimaryField = state == "done" ? "date_finished" : "date_planned_start";
        var eti         = ResolveEventTime(r, moPrimaryField, "write_date", tz, dtFmt);
        var eventType   = state == "done" ? OdooEventTypes.ManufacturingOrderDone : OdooEventTypes.ManufacturingOrderSnapshot;
        var productName = GetM2OName(r, "product_id");
        var sourceRaw   = $"MO: {name}";
        var subtitle    = string.IsNullOrEmpty(productName) ? null : $"Product: {productName}";

        var payload = new
        {
            id           = id,
            name         = name,
            product_id   = GetM2OId(r, "product_id"),
            product_name = productName,
            state        = state,
            product_qty  = GetDouble(r, "product_qty"),
            date_planned = GetStr(r, "date_planned_start"),
            date_finished= GetStr(r, "date_finished"),
            write_date   = writeDate,
            create_date  = GetStr(r, "create_date"),
        };

        var evt = BuildBaseEvent(connectorId, organizationId, eti.Value, sourceRaw,
            eventType, id.ToString(), ModelName, SyncKind, writeDate, payload,
            sourceRaw, subtitle, eti);
        return new AdapterEvent(evt, id.ToString(), writeDate, eventType.EventType);
    }
}

// ── Projects / Helpdesk ───────────────────────────────────────────────────────

public sealed class OdooProjectTaskAdapter : OdooAdapterBase
{
    public override string ModelName  => "project.task";
    public override IReadOnlyList<DeclarableEventType> EmittableEventTypes { get; } = [OdooEventTypes.TaskSnapshot];
    public override string DomainName => ModelDomain.Projects;
    public override string SyncKind   => Adapters.SyncKind.Event;
    public override IReadOnlyList<string> RequiredFields =>
        ["id", "name", "project_id", "stage_id", "write_date", "create_date"];
    public override IReadOnlyList<string> OptionalFields =>
        ["user_ids", "date_deadline", "priority"];

    protected override AdapterEvent? MapRecordCore(
        IReadOnlyDictionary<string, object?> r,
        string connectorId, string organizationId,
        string? tz, string? dtFmt)
    {
        var id          = GetInt(r, "id");
        var name        = GetStr(r, "name");
        var eti         = ResolveEventTime(r, "write_date", null, tz, dtFmt);
        var writeDate   = eti.Value;
        var projectName = GetM2OName(r, "project_id");
        var stageName   = GetM2OName(r, "stage_id");
        var sourceRaw   = $"Task: {name}";
        var subtitle    = JoinSubtitle(
            string.IsNullOrEmpty(projectName) ? null : $"Project: {projectName}",
            string.IsNullOrEmpty(stageName) ? null : $"Stage: {stageName}");

        var payload = new
        {
            id           = id,
            name         = name,
            project_id   = GetM2OId(r, "project_id"),
            project_name = projectName,
            stage_id     = GetM2OId(r, "stage_id"),
            stage_name   = stageName,
            date_deadline= GetStr(r, "date_deadline"),
            priority     = GetStr(r, "priority"),
            write_date   = writeDate,
            create_date  = GetStr(r, "create_date"),
        };

        var evt = BuildBaseEvent(connectorId, organizationId, writeDate, sourceRaw,
            OdooEventTypes.TaskSnapshot, id.ToString(), ModelName, SyncKind, writeDate, payload,
            sourceRaw, subtitle, eti);
        return new AdapterEvent(evt, id.ToString(), writeDate, OdooEventTypes.TaskSnapshot.EventType);
    }
}

public sealed class OdooHelpdeskTicketAdapter : OdooAdapterBase
{
    public override string ModelName  => "helpdesk.ticket";
    public override IReadOnlyList<DeclarableEventType> EmittableEventTypes { get; } = [OdooEventTypes.HelpdeskTicketSnapshot];
    public override string DomainName => ModelDomain.Projects;
    public override string SyncKind   => Adapters.SyncKind.Event;
    public override IReadOnlyList<string> RequiredFields =>
        ["id", "name", "partner_id", "stage_id", "write_date", "create_date"];
    public override IReadOnlyList<string> OptionalFields =>
        ["user_id", "priority", "sla_deadline"];

    protected override AdapterEvent? MapRecordCore(
        IReadOnlyDictionary<string, object?> r,
        string connectorId, string organizationId,
        string? tz, string? dtFmt)
    {
        var id          = GetInt(r, "id");
        var name        = GetStr(r, "name");
        var eti         = ResolveEventTime(r, "write_date", null, tz, dtFmt);
        var writeDate   = eti.Value;
        var partnerName = GetM2OName(r, "partner_id");
        var sourceRaw   = $"Ticket: {name}";
        var subtitle    = string.IsNullOrEmpty(partnerName) ? null : $"Customer: {partnerName}";

        var payload = new
        {
            id           = id,
            name         = name,
            partner_id   = GetM2OId(r, "partner_id"),
            partner_name = partnerName,
            stage_id     = GetM2OId(r, "stage_id"),
            stage_name   = GetM2OName(r, "stage_id"),
            user_id      = GetM2OId(r, "user_id"),
            user_name    = GetM2OName(r, "user_id"),
            priority     = GetStr(r, "priority"),
            sla_deadline = GetStr(r, "sla_deadline"),
            write_date   = writeDate,
            create_date  = GetStr(r, "create_date"),
        };

        var evt = BuildBaseEvent(connectorId, organizationId, writeDate, sourceRaw,
            OdooEventTypes.HelpdeskTicketSnapshot, id.ToString(), ModelName, SyncKind, writeDate, payload,
            sourceRaw, subtitle, eti);
        return new AdapterEvent(evt, id.ToString(), writeDate, OdooEventTypes.HelpdeskTicketSnapshot.EventType);
    }
}

// ── Registry ──────────────────────────────────────────────────────────────────

/// <summary>
/// Global registry of all Odoo model adapters.
/// Adapters are instantiated once and shared — they are stateless.
/// Only adapters whose ModelName appears in the tenant's discovery plan will be activated.
/// </summary>
public static class OdooAdapterRegistry
{
    private static readonly IReadOnlyDictionary<string, IOdooModelSyncAdapter> _adapters;

    static OdooAdapterRegistry()
    {
        var list = new IOdooModelSyncAdapter[]
        {
            new OdooPartnerAdapter(),
            new OdooProductTemplateAdapter(),
            new OdooProductVariantAdapter(),
            new OdooPricelistAdapter(),
            new OdooPricelistItemAdapter(),
            new OdooSaleOrderAdapter(),
            new OdooSaleOrderLineAdapter(),
            new OdooCrmLeadAdapter(),
            new OdooInvoiceAdapter(),
            new OdooPaymentAdapter(),
            new OdooMoveLineAdapter(),
            new OdooMailActivityAdapter(),
            new OdooStockPickingAdapter(),
            new OdooStockMoveAdapter(),
            new OdooPurchaseOrderAdapter(),
            new OdooPosOrderAdapter(),
            new OdooManufacturingOrderAdapter(),
            new OdooProjectTaskAdapter(),
            new OdooHelpdeskTicketAdapter(),
        };
        _adapters = list.ToDictionary(a => a.ModelName, StringComparer.Ordinal);
    }

    public static bool TryGet(string modelName, out IOdooModelSyncAdapter adapter)
        => _adapters.TryGetValue(modelName, out adapter!);

    public static IReadOnlyDictionary<string, IOdooModelSyncAdapter> All => _adapters;
}
