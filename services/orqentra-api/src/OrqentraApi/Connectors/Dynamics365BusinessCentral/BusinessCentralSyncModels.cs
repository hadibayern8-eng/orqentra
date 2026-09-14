using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace OrqentraApi.Connectors.Dynamics365BusinessCentral;

/// <summary>
/// The KIND of one selected Business Central value. Closed, because canonicalization must be decided
/// per kind and a default case would silently invent a representation.
/// </summary>
public enum BusinessCentralValueKind
{
    Null,
    Text,
    Boolean,
    Integer,
    Decimal,
    Date,
    Timestamp,
    Uuid,
}

/// <summary>
/// ONE selected source value, with EXACTLY ONE canonical form used for BOTH the idempotency fingerprint
/// and the dispatched JSON.
///
/// THIS SHARED CANONICALIZATION IS THE POINT. The connector's claim key and the ingest boundary's own
/// key are different mechanisms, but a retry of the same source version must produce identical bytes
/// for the second to absorb the first. If the fingerprint normalized a decimal while the JSON kept the
/// parser's scale, <c>1.00</c> and <c>1.0</c> would collide in the claim ledger yet hash differently
/// downstream — the worst of both. Every value therefore passes through one representation here.
///
/// Decimal scale is normalized on construction, so <c>1</c>, <c>1.0</c> and <c>1.00</c> are the same
/// value in both directions.
/// </summary>
public readonly record struct BusinessCentralValue
{
    private readonly string? _text;
    private readonly bool _boolean;
    private readonly long _integer;
    private readonly decimal _decimal;
    private readonly DateOnly _date;
    private readonly DateTimeOffset _timestamp;
    private readonly Guid _uuid;

    private BusinessCentralValue(
        BusinessCentralValueKind kind,
        string? text = null,
        bool boolean = false,
        long integer = 0,
        decimal number = 0m,
        DateOnly date = default,
        DateTimeOffset timestamp = default,
        Guid uuid = default)
    {
        Kind = kind;
        _text = text;
        _boolean = boolean;
        _integer = integer;
        _decimal = number;
        _date = date;
        _timestamp = timestamp;
        _uuid = uuid;
    }

    public BusinessCentralValueKind Kind { get; }

    public static BusinessCentralValue Null() => new(BusinessCentralValueKind.Null);

    public static BusinessCentralValue Text(string? value) =>
        value is null ? Null() : new BusinessCentralValue(BusinessCentralValueKind.Text, text: value);

    public static BusinessCentralValue Boolean(bool? value) =>
        value is null ? Null() : new BusinessCentralValue(BusinessCentralValueKind.Boolean, boolean: value.Value);

    public static BusinessCentralValue Integer(long? value) =>
        value is null ? Null() : new BusinessCentralValue(BusinessCentralValueKind.Integer, integer: value.Value);

    /// <summary>Scale is normalized here, once, so no later consumer can reintroduce 1.00 vs 1.0.</summary>
    public static BusinessCentralValue Decimal(decimal? value) =>
        value is null
            ? Null()
            : new BusinessCentralValue(BusinessCentralValueKind.Decimal, number: NormalizeScale(value.Value));

    public static BusinessCentralValue Date(DateOnly? value) =>
        value is null ? Null() : new BusinessCentralValue(BusinessCentralValueKind.Date, date: value.Value);

    public static BusinessCentralValue Timestamp(DateTimeOffset? value) =>
        value is null
            ? Null()
            : new BusinessCentralValue(BusinessCentralValueKind.Timestamp, timestamp: value.Value.ToUniversalTime());

    public static BusinessCentralValue Uuid(Guid? value) =>
        value is null ? Null() : new BusinessCentralValue(BusinessCentralValueKind.Uuid, uuid: value.Value);

    /// <summary>
    /// The canonical text of this value, or null for an absent one. Culture-invariant by construction:
    /// every branch formats explicitly and none relies on a current culture.
    /// </summary>
    public string? CanonicalText() => Kind switch
    {
        BusinessCentralValueKind.Null => null,
        BusinessCentralValueKind.Text => _text,
        BusinessCentralValueKind.Boolean => _boolean ? "true" : "false",
        BusinessCentralValueKind.Integer => _integer.ToString(CultureInfo.InvariantCulture),
        BusinessCentralValueKind.Decimal => FormatDecimal(_decimal),
        BusinessCentralValueKind.Date => _date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        BusinessCentralValueKind.Timestamp => FormatTimestamp(_timestamp),
        BusinessCentralValueKind.Uuid => _uuid.ToString("D"),
        _ => throw new InvalidOperationException("The Business Central value kind has no canonical form."),
    };

    /// <summary>The JSON node for this value, derived from the SAME canonical decision.</summary>
    public JsonNode? ToJsonNode() => Kind switch
    {
        BusinessCentralValueKind.Null => null,
        BusinessCentralValueKind.Text => JsonValue.Create(_text),
        BusinessCentralValueKind.Boolean => JsonValue.Create(_boolean),
        BusinessCentralValueKind.Integer => JsonValue.Create(_integer),
        BusinessCentralValueKind.Decimal => JsonValue.Create(_decimal),
        BusinessCentralValueKind.Date => JsonValue.Create(CanonicalText()),
        BusinessCentralValueKind.Timestamp => JsonValue.Create(CanonicalText()),
        BusinessCentralValueKind.Uuid => JsonValue.Create(CanonicalText()),
        _ => throw new InvalidOperationException("The Business Central value kind has no JSON form."),
    };

    /// <summary>
    /// UTC with exactly three fractional digits. Business Central trims trailing zeros on the wire —
    /// <c>…38.5Z</c>, <c>…21.73Z</c>, <c>…31Z</c> all occur — so a fixed width is what makes two
    /// spellings of one instant hash identically.
    /// </summary>
    public static string FormatTimestamp(DateTimeOffset value) =>
        value.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture);

    private static string FormatDecimal(decimal value)
    {
        var text = value.ToString("0.############################", CultureInfo.InvariantCulture);
        return text == "-0" ? "0" : text;
    }

    /// <summary>Drops insignificant trailing zeros so semantic equality is representational equality.</summary>
    private static decimal NormalizeScale(decimal value)
        => decimal.Parse(
            value.ToString("0.############################", CultureInfo.InvariantCulture),
            NumberStyles.Float,
            CultureInfo.InvariantCulture);
}

/// <summary>One named selected field. The ORDER a row lists these in is part of the contract.</summary>
public readonly record struct BusinessCentralField(string Name, BusinessCentralValue Value);

/// <summary>
/// One typed Business Central record, reduced to the approved allowlist.
///
/// NO RAW DOCUMENT, NO DICTIONARY, NO EXTENSION FIELDS. Unknown vendor properties are ignored rather
/// than copied: Business Central supports table extensions, so an un-allowlisted projection would
/// silently widen what leaves the tenant the moment somebody installs an app.
/// </summary>
public abstract record BusinessCentralSourceRow
{
    public required Guid Id { get; init; }

    /// <summary>The source version timestamp — the cursor, the event time and a key component.</summary>
    public required DateTimeOffset LastModifiedDateTime { get; init; }

    public abstract BusinessCentralSyncStream Stream { get; }

    /// <summary>
    /// The selected BUSINESS fields, in fixed order, EXCLUDING <c>id</c> and
    /// <c>lastModifiedDateTime</c>: those are separate components of the idempotency preimage, so
    /// including them in the fingerprint would only double-count them.
    /// </summary>
    public abstract IReadOnlyList<BusinessCentralField> BusinessFields { get; }

    /// <summary>Everything the emitted payload carries, identity first, in fixed order.</summary>
    public IReadOnlyList<BusinessCentralField> PayloadFields()
    {
        var fields = new List<BusinessCentralField>(BusinessFields.Count + 2)
        {
            new("id", BusinessCentralValue.Uuid(Id)),
            new("lastModifiedDateTime", BusinessCentralValue.Timestamp(LastModifiedDateTime)),
        };
        fields.AddRange(BusinessFields);
        return fields;
    }

    /// <summary>
    /// SHA-256 (lowercase hex) over a LENGTH-PREFIXED canonical encoding of the selected business
    /// fields. Length prefixing removes any need for escaping, so no value can impersonate a field
    /// boundary; an absent value is an explicit marker rather than an empty string, so null and "" stay
    /// distinguishable.
    /// </summary>
    public string SelectedPayloadFingerprint()
    {
        var builder = new StringBuilder();

        foreach (var field in BusinessFields)
        {
            if (builder.Length > 0) builder.Append('|');

            var canonical = field.Value.CanonicalText();
            if (canonical is null)
            {
                builder.Append(field.Name).Append(":~");
                continue;
            }

            builder.Append(field.Name)
                   .Append(':')
                   .Append(Encoding.UTF8.GetByteCount(canonical).ToString(CultureInfo.InvariantCulture))
                   .Append(':')
                   .Append(canonical);
        }

        return Convert.ToHexString(
            System.Security.Cryptography.SHA256.HashData(
                Encoding.UTF8.GetBytes(builder.ToString()))).ToLowerInvariant();
    }
}

/// <summary>One sales order, exactly the approved allowlist. No customer name, address, phone or email.</summary>
public sealed record BusinessCentralSalesOrderRow : BusinessCentralSourceRow
{
    public override BusinessCentralSyncStream Stream => BusinessCentralSyncStream.SalesOrders;

    public BusinessCentralValue Number { get; init; }
    public BusinessCentralValue OrderDate { get; init; }
    public BusinessCentralValue PostingDate { get; init; }
    public BusinessCentralValue RequestedDeliveryDate { get; init; }
    public BusinessCentralValue CustomerId { get; init; }
    public BusinessCentralValue CustomerNumber { get; init; }
    public BusinessCentralValue CurrencyCode { get; init; }
    public BusinessCentralValue TotalAmountExcludingTax { get; init; }
    public BusinessCentralValue TotalTaxAmount { get; init; }
    public BusinessCentralValue TotalAmountIncludingTax { get; init; }
    public BusinessCentralValue FullyShipped { get; init; }
    public BusinessCentralValue Status { get; init; }

    public override IReadOnlyList<BusinessCentralField> BusinessFields =>
    [
        new("number", Number),
        new("orderDate", OrderDate),
        new("postingDate", PostingDate),
        new("requestedDeliveryDate", RequestedDeliveryDate),
        new("customerId", CustomerId),
        new("customerNumber", CustomerNumber),
        new("currencyCode", CurrencyCode),
        new("totalAmountExcludingTax", TotalAmountExcludingTax),
        new("totalTaxAmount", TotalTaxAmount),
        new("totalAmountIncludingTax", TotalAmountIncludingTax),
        new("fullyShipped", FullyShipped),
        new("status", Status),
    ];
}

/// <summary>One item ledger entry, exactly the approved allowlist. No description free text.</summary>
public sealed record BusinessCentralItemLedgerEntryRow : BusinessCentralSourceRow
{
    public override BusinessCentralSyncStream Stream => BusinessCentralSyncStream.ItemLedgerEntries;

    public BusinessCentralValue EntryNumber { get; init; }
    public BusinessCentralValue ItemNumber { get; init; }
    public BusinessCentralValue PostingDate { get; init; }
    public BusinessCentralValue EntryType { get; init; }
    public BusinessCentralValue DocumentNumber { get; init; }
    public BusinessCentralValue DocumentType { get; init; }
    public BusinessCentralValue SourceType { get; init; }
    public BusinessCentralValue SourceNumber { get; init; }
    public BusinessCentralValue Quantity { get; init; }
    public BusinessCentralValue CostAmountActual { get; init; }
    public BusinessCentralValue SalesAmountActual { get; init; }

    public override IReadOnlyList<BusinessCentralField> BusinessFields =>
    [
        new("entryNumber", EntryNumber),
        new("itemNumber", ItemNumber),
        new("postingDate", PostingDate),
        new("entryType", EntryType),
        new("documentNumber", DocumentNumber),
        new("documentType", DocumentType),
        new("sourceType", SourceType),
        new("sourceNumber", SourceNumber),
        new("quantity", Quantity),
        new("costAmountActual", CostAmountActual),
        new("salesAmountActual", SalesAmountActual),
    ];
}

/// <summary>
/// Turns one bounded response body into typed rows.
///
/// FAIL CLOSED ON IDENTITY AND ORDER. A row without a usable <c>id</c> or <c>lastModifiedDateTime</c>
/// is a PROTOCOL failure, never a skipped record and never a permanent per-record rejection: those two
/// fields are what the cursor and the idempotency key are built from, so corrupted input there
/// invalidates the algorithm rather than one record.
///
/// DEGRADE OPEN ON BUSINESS VALUES. A selected business field of the wrong JSON kind becomes null and
/// raises ONE warning for the whole stream. One odd optional value must not be able to block a stream
/// forever, and the malformed value itself is never echoed into a warning, a log or a payload.
/// </summary>
public static class BusinessCentralSyncRowParser
{
    private const string NextLinkProperty = "@odata.nextLink";

    public static BusinessCentralParseResult Parse(BusinessCentralSyncStream stream, string body)
    {
        try
        {
            using var document = JsonDocument.Parse(body);
            var root = document.RootElement;

            if (root.ValueKind is not JsonValueKind.Object
                || !root.TryGetProperty("value", out var value)
                || value.ValueKind is not JsonValueKind.Array)
            {
                return BusinessCentralParseResult.Fail(
                    BusinessCentralSourceMessages.BusinessCentralResponseInvalid);
            }

            var rows = new List<BusinessCentralSourceRow>(value.GetArrayLength());
            var degraded = false;

            foreach (var element in value.EnumerateArray())
            {
                if (element.ValueKind is not JsonValueKind.Object)
                {
                    return BusinessCentralParseResult.Fail(
                        BusinessCentralSourceMessages.BusinessCentralResponseInvalid);
                }

                if (!TryIdentity(element, out var id, out var lastModified))
                {
                    return BusinessCentralParseResult.Fail(
                        BusinessCentralSourceMessages.SourceRecordIdentityInvalid);
                }

                rows.Add(stream switch
                {
                    BusinessCentralSyncStream.SalesOrders => SalesOrder(element, id, lastModified, ref degraded),
                    BusinessCentralSyncStream.ItemLedgerEntries =>
                        ItemLedgerEntry(element, id, lastModified, ref degraded),
                    _ => throw new InvalidOperationException("The Business Central sync stream is not approved."),
                });
            }

            string? nextLink = null;
            if (root.TryGetProperty(NextLinkProperty, out var link))
            {
                if (link.ValueKind is not JsonValueKind.String)
                {
                    return BusinessCentralParseResult.Fail(
                        BusinessCentralSourceMessages.BusinessCentralResponseInvalid);
                }

                nextLink = link.GetString();
            }

            return BusinessCentralParseResult.Ok(
                new BusinessCentralParsedPage(rows, nextLink) { HadDegradedValues = degraded });
        }
        catch (JsonException)
        {
            return BusinessCentralParseResult.Fail(
                BusinessCentralSourceMessages.BusinessCentralResponseInvalid);
        }
    }

    private static bool TryIdentity(JsonElement element, out Guid id, out DateTimeOffset lastModified)
    {
        id = Guid.Empty;
        lastModified = default;

        if (!element.TryGetProperty("id", out var idElement)
            || idElement.ValueKind is not JsonValueKind.String
            || !Guid.TryParse(idElement.GetString(), out id)
            || id == Guid.Empty)
        {
            return false;
        }

        if (!element.TryGetProperty("lastModifiedDateTime", out var stamp)
            || stamp.ValueKind is not JsonValueKind.String
            || !DateTimeOffset.TryParse(
                stamp.GetString(),
                CultureInfo.InvariantCulture,
                DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal,
                out lastModified))
        {
            return false;
        }

        return true;
    }

    private static BusinessCentralSourceRow SalesOrder(
        JsonElement element, Guid id, DateTimeOffset lastModified, ref bool degraded)
        => new BusinessCentralSalesOrderRow
        {
            Id = id,
            LastModifiedDateTime = lastModified,
            Number = ReadText(element, "number", ref degraded),
            OrderDate = ReadDate(element, "orderDate", ref degraded),
            PostingDate = ReadDate(element, "postingDate", ref degraded),
            RequestedDeliveryDate = ReadDate(element, "requestedDeliveryDate", ref degraded),
            CustomerId = ReadUuid(element, "customerId", ref degraded),
            CustomerNumber = ReadText(element, "customerNumber", ref degraded),
            CurrencyCode = ReadText(element, "currencyCode", ref degraded),
            TotalAmountExcludingTax = ReadDecimal(element, "totalAmountExcludingTax", ref degraded),
            TotalTaxAmount = ReadDecimal(element, "totalTaxAmount", ref degraded),
            TotalAmountIncludingTax = ReadDecimal(element, "totalAmountIncludingTax", ref degraded),
            FullyShipped = ReadBoolean(element, "fullyShipped", ref degraded),
            Status = ReadText(element, "status", ref degraded),
        };

    private static BusinessCentralSourceRow ItemLedgerEntry(
        JsonElement element, Guid id, DateTimeOffset lastModified, ref bool degraded)
        => new BusinessCentralItemLedgerEntryRow
        {
            Id = id,
            LastModifiedDateTime = lastModified,
            EntryNumber = ReadInteger(element, "entryNumber", ref degraded),
            ItemNumber = ReadText(element, "itemNumber", ref degraded),
            PostingDate = ReadDate(element, "postingDate", ref degraded),
            EntryType = ReadText(element, "entryType", ref degraded),
            DocumentNumber = ReadText(element, "documentNumber", ref degraded),
            DocumentType = ReadText(element, "documentType", ref degraded),
            SourceType = ReadText(element, "sourceType", ref degraded),
            SourceNumber = ReadText(element, "sourceNumber", ref degraded),
            Quantity = ReadDecimal(element, "quantity", ref degraded),
            CostAmountActual = ReadDecimal(element, "costAmountActual", ref degraded),
            SalesAmountActual = ReadDecimal(element, "salesAmountActual", ref degraded),
        };

    // An ABSENT property is absent, not degraded: the source is entitled to omit an optional field.
    // A property of the WRONG KIND is degraded, because something was there and could not be trusted.

    private static BusinessCentralValue ReadText(JsonElement element, string name, ref bool degraded)
    {
        if (!element.TryGetProperty(name, out var value) || value.ValueKind is JsonValueKind.Null)
            return BusinessCentralValue.Null();

        if (value.ValueKind is not JsonValueKind.String) { degraded = true; return BusinessCentralValue.Null(); }

        // Vendor enum spellings (including XML-name escaping such as _x0020_) pass through verbatim:
        // decoding them would be inventing semantics the connector does not own.
        return BusinessCentralValue.Text(value.GetString());
    }

    private static BusinessCentralValue ReadUuid(JsonElement element, string name, ref bool degraded)
    {
        if (!element.TryGetProperty(name, out var value) || value.ValueKind is JsonValueKind.Null)
            return BusinessCentralValue.Null();

        if (value.ValueKind is not JsonValueKind.String || !Guid.TryParse(value.GetString(), out var parsed))
        {
            degraded = true;
            return BusinessCentralValue.Null();
        }

        return BusinessCentralValue.Uuid(parsed);
    }

    private static BusinessCentralValue ReadDate(JsonElement element, string name, ref bool degraded)
    {
        if (!element.TryGetProperty(name, out var value) || value.ValueKind is JsonValueKind.Null)
            return BusinessCentralValue.Null();

        if (value.ValueKind is not JsonValueKind.String
            || !DateOnly.TryParseExact(
                value.GetString(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed))
        {
            degraded = true;
            return BusinessCentralValue.Null();
        }

        return BusinessCentralValue.Date(parsed);
    }

    private static BusinessCentralValue ReadDecimal(JsonElement element, string name, ref bool degraded)
    {
        if (!element.TryGetProperty(name, out var value) || value.ValueKind is JsonValueKind.Null)
            return BusinessCentralValue.Null();

        if (value.ValueKind is not JsonValueKind.Number || !value.TryGetDecimal(out var parsed))
        {
            degraded = true;
            return BusinessCentralValue.Null();
        }

        return BusinessCentralValue.Decimal(parsed);
    }

    private static BusinessCentralValue ReadInteger(JsonElement element, string name, ref bool degraded)
    {
        if (!element.TryGetProperty(name, out var value) || value.ValueKind is JsonValueKind.Null)
            return BusinessCentralValue.Null();

        if (value.ValueKind is not JsonValueKind.Number || !value.TryGetInt64(out var parsed))
        {
            degraded = true;
            return BusinessCentralValue.Null();
        }

        return BusinessCentralValue.Integer(parsed);
    }

    private static BusinessCentralValue ReadBoolean(JsonElement element, string name, ref bool degraded)
    {
        if (!element.TryGetProperty(name, out var value) || value.ValueKind is JsonValueKind.Null)
            return BusinessCentralValue.Null();

        if (value.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
        {
            degraded = true;
            return BusinessCentralValue.Null();
        }

        return BusinessCentralValue.Boolean(value.GetBoolean());
    }
}
