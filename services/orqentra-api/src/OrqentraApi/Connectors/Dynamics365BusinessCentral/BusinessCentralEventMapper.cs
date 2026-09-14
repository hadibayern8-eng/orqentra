using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using OrqentraApi.Connectors.Framework.Dispatch;

namespace OrqentraApi.Connectors.Dynamics365BusinessCentral;

/// <summary>
/// Turns ONE typed Business Central record into the raw event the ingest boundary accepts, and into the
/// idempotency key its dispatch claim is taken under.
///
/// THE EVENT VOCABULARY IS NOT RE-TYPED HERE. Both families come from
/// <see cref="BusinessCentralEventTypes"/>, the same production constants the adapter declares as its
/// required registration set. That is what makes "the connector only emits what registration proved was
/// declared" true by construction rather than by review — and it is why this mapper performs no
/// registration lookup of its own: the executor holds no connector repository, and enforcement already
/// happened at the registration boundary.
///
/// UPSERT ONLY. Standard-API polling exposes no reliable deletion signal — delta links are deprecated,
/// item ledger entries have no webhook support, and nothing publishes tombstones — so a delete event
/// would be an inference presented as an observation. A status change is simply another upserted
/// version of the same record.
/// </summary>
public static class BusinessCentralEventMapper
{
    /// <summary>
    /// The idempotency NAMESPACE. Dispatch claims are permanent and have no delete, so a future change
    /// that alters the emitted event for UNCHANGED selected source values must bump this deliberately
    /// rather than silently reuse a key whose meaning has moved.
    /// </summary>
    public const string IdempotencyNamespace = "v1";

    public const string IdempotencyScope = "orqentra.connector.sync";

    /// <summary>The ingest boundary's category vocabulary. Business Central is an ERP.</summary>
    public const string SourceCategory = "erp";

    /// <summary>
    /// Classification hints travel INSIDE the payload because the raw ingest contract has no event-type
    /// field: the downstream rule engine reads these. They must equal the registration's declared
    /// defaults for each family, which a test pins against the registration fixture.
    /// </summary>
    public const string PreliminarySeverity = "info";

    public const string SalesOrderCategory = "commercial";
    public const string SalesOrderSubcategory = "sales_order";
    public const string ItemLedgerEntryCategory = "inventory";
    public const string ItemLedgerEntrySubcategory = "item_ledger_entry";

    private static readonly Regex LowercaseSha256Hex =
        new("^[0-9a-f]{64}$", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));

    public static string EventTypeFor(BusinessCentralSyncStream stream) => stream switch
    {
        BusinessCentralSyncStream.SalesOrders => BusinessCentralEventTypes.SalesOrderUpserted,
        BusinessCentralSyncStream.ItemLedgerEntries => BusinessCentralEventTypes.InventoryLedgerEntryUpserted,
        _ => throw new InvalidOperationException("The Business Central sync stream has no event type."),
    };

    public static string CategoryFor(BusinessCentralSyncStream stream) => stream switch
    {
        BusinessCentralSyncStream.SalesOrders => SalesOrderCategory,
        BusinessCentralSyncStream.ItemLedgerEntries => ItemLedgerEntryCategory,
        _ => throw new InvalidOperationException("The Business Central sync stream has no category."),
    };

    public static string SubcategoryFor(BusinessCentralSyncStream stream) => stream switch
    {
        BusinessCentralSyncStream.SalesOrders => SalesOrderSubcategory,
        BusinessCentralSyncStream.ItemLedgerEntries => ItemLedgerEntrySubcategory,
        _ => throw new InvalidOperationException("The Business Central sync stream has no subcategory."),
    };

    /// <summary>
    /// A stable, non-personal reference to the observed record: entity key and opaque id, never a
    /// document number, a customer or any free text.
    /// </summary>
    public static string SourceRawFor(BusinessCentralSourceRow row)
        => $"{BusinessCentralSyncQueryPolicy.SourceKeyFor(row.Stream)}/{row.Id:D}";

    /// <summary>
    /// The claim key of one SOURCE VERSION.
    ///
    /// The preimage names the tenant, the connector instance, the source system, the stream, the event
    /// type, the record, its modification instant AND a fingerprint of the selected payload. The
    /// fingerprint is what closes the same-millisecond hole: Business Central timestamps are
    /// millisecond-precision and Microsoft documents no guarantee of one modification per millisecond,
    /// so id + timestamp alone would silently collapse two genuinely different versions into one claim.
    ///
    /// A change confined to fields Orqentra deliberately does NOT select produces the same key, which is
    /// correct: the emitted event is unchanged.
    /// </summary>
    public static string IdempotencyKey(string organizationId, Guid connectorId, BusinessCentralSourceRow row)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(organizationId);
        ArgumentNullException.ThrowIfNull(row);

        var preimage = string.Join('|',
            IdempotencyNamespace,
            IdempotencyScope,
            organizationId,
            connectorId.ToString("D"),
            BusinessCentralSourceIdentity.SourceSystem,
            BusinessCentralStreamKeys.For(row.Stream),
            EventTypeFor(row.Stream),
            row.Id.ToString("D"),
            BusinessCentralValue.FormatTimestamp(row.LastModifiedDateTime),
            row.SelectedPayloadFingerprint());

        var key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(preimage))).ToLowerInvariant();

        // The database CHECK enforces this shape too, but a malformed key must fail as a validation
        // fault here rather than as a driver exception three layers down.
        if (!LowercaseSha256Hex.IsMatch(key))
            throw new InvalidOperationException("The Business Central idempotency key is not lowercase SHA-256 hex.");

        return key;
    }

    /// <summary>
    /// The raw event, in the CURRENT ingest contract and nothing more. The connector supplies no
    /// event_id, no source_idempotency_key, no processing_time, no arrival_lag_sec and no normalized
    /// Universal Event field: the platform owns all of those, and sending them would either be stripped
    /// or, worse, believed.
    ///
    /// <c>event_time</c> is the modification instant. These are change observations, so the modification
    /// IS the occurrence; orderDate and postingDate are date-only business facts and travel in the
    /// payload, where inventing a midnight instant for them cannot distort arrival lag.
    /// </summary>
    public static ConnectorRawEvent ToRawEvent(
        string organizationId, Guid connectorId, BusinessCentralSourceRow row)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(organizationId);
        ArgumentNullException.ThrowIfNull(row);

        var selected = new JsonObject();
        foreach (var field in row.PayloadFields())
            selected[field.Name] = field.Value.ToJsonNode();

        // Fixed insertion order: the ingest boundary hashes the serialized payload, so a retry of the
        // same version must produce identical bytes.
        var payload = new JsonObject
        {
            ["_source_event_type"] = EventTypeFor(row.Stream),
            ["_source_record_id"] = row.Id.ToString("D"),
            ["_source_record_model"] = BusinessCentralSyncQueryPolicy.SourceKeyFor(row.Stream),
            ["_category"] = CategoryFor(row.Stream),
            ["_subcategory"] = SubcategoryFor(row.Stream),
            ["_preliminary_severity"] = PreliminarySeverity,
            ["_payload"] = selected,
        };

        return new ConnectorRawEvent
        {
            OrganizationId = organizationId,
            ConnectorId = connectorId,
            EventTime = row.LastModifiedDateTime,
            SourceCategory = SourceCategory,
            SourceSystem = BusinessCentralSourceIdentity.SourceSystem,
            SourceRaw = SourceRawFor(row),
            Payload = payload,
        };
    }
}
