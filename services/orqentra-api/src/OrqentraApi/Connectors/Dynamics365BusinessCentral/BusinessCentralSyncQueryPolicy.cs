using System.Globalization;
using Microsoft.AspNetCore.WebUtilities;

namespace OrqentraApi.Connectors.Dynamics365BusinessCentral;

/// <summary>
/// THE ONLY builder of a Business Central SYNC request, and the only code that decides whether a
/// vendor-supplied continuation may be followed.
///
/// THE QUERY. One bounded, closed window per stream:
/// <c>lastModifiedDateTime ge {lower} and lastModifiedDateTime le {cutoff}</c>, ordered
/// <c>lastModifiedDateTime asc</c>, projecting exactly the approved allowlist. Microsoft documents this
/// as the incremental pattern for these APIs, and documents that OR cannot span two fields — which is
/// why there is no tuple cursor here and why resume is inclusive instead.
///
/// NO CLIENT PAGING. <c>$skip</c> is never sent, and <c>$top</c> is never sent either: in OData it caps
/// the RESULT SET, so treating it as a page size is exactly how a sync silently truncates. Page size is
/// requested through the documented <c>Prefer: odata.maxpagesize</c> header and the service's own
/// continuation link carries us forward.
///
/// CONTINUATION IS THE ONE PLACE A VENDOR STRING COULD BECOME A DESTINATION, so it is validated
/// structurally before the outbound guard sees it, and it is never persisted anywhere.
/// </summary>
public static class BusinessCentralSyncQueryPolicy
{
    public const string PreferHeader = "Prefer";
    public const string DataAccessIntentHeader = "Data-Access-Intent";

    /// <summary>
    /// Ask for the primary (read-write) replica rather than the read-scale-out replica.
    ///
    /// Business Central online uses read-only intent for almost all OData GETs, and read scale-out has
    /// NO documented lag bound. Asking for ReadWrite reduces exposure to that lag. It is NOT a guarantee:
    /// an administrator's Database Access Intent List entry takes precedence over this header, and the
    /// interaction with the server-level read-only setting is undocumented.
    /// </summary>
    public const string DataAccessIntentReadWrite = "ReadWrite";

    public const string OrderByExpression = "lastModifiedDateTime asc";

    /// <summary>The approved sales-order projection. Adding a field here widens what leaves a tenant.</summary>
    public const string SalesOrderSelect =
        "id,number,orderDate,postingDate,requestedDeliveryDate,customerId,customerNumber,currencyCode," +
        "totalAmountExcludingTax,totalTaxAmount,totalAmountIncludingTax,fullyShipped,status," +
        "lastModifiedDateTime";

    /// <summary>The approved item-ledger projection. No <c>description</c>: it is operator free text.</summary>
    public const string ItemLedgerEntrySelect =
        "id,entryNumber,itemNumber,postingDate,entryType,documentNumber,documentType,sourceType," +
        "sourceNumber,quantity,costAmountActual,salesAmountActual,lastModifiedDateTime";

    private static readonly string[] AllowedContinuationKeys =
        ["$skiptoken", "$select", "$filter", "$orderby"];

    public static string SelectFor(BusinessCentralSyncStream stream) => stream switch
    {
        BusinessCentralSyncStream.SalesOrders => SalesOrderSelect,
        BusinessCentralSyncStream.ItemLedgerEntries => ItemLedgerEntrySelect,
        _ => throw new BusinessCentralOutboundPolicyException(
            "The Business Central sync stream is not in the approved set."),
    };

    public static string SourceKeyFor(BusinessCentralSyncStream stream) => stream switch
    {
        BusinessCentralSyncStream.SalesOrders => "salesOrders",
        BusinessCentralSyncStream.ItemLedgerEntries => "itemLedgerEntries",
        _ => throw new BusinessCentralOutboundPolicyException(
            "The Business Central sync stream is not in the approved set."),
    };

    /// <summary>The company-scoped collection path of one stream, without any query.</summary>
    public static string CollectionPath(
        string environmentName, Guid companyId, BusinessCentralSyncStream stream)
        => BusinessCentralEndpointPolicy.ApiPrefix(environmentName)
           + $"companies({companyId:D})/"
           + SourceKeyFor(stream);

    /// <summary>
    /// The bounded window filter. Both bounds are on ONE field and joined with <c>and</c> — Business
    /// Central refuses OR across two different fields, and this design never needs it.
    /// </summary>
    public static string FilterFor(DateTimeOffset lower, DateTimeOffset cutoff)
        => $"lastModifiedDateTime ge {Instant(lower)} and lastModifiedDateTime le {Instant(cutoff)}";

    /// <summary>The first request of one stream: collection path plus the three query options.</summary>
    public static string InitialPath(
        string environmentName,
        Guid companyId,
        BusinessCentralSyncStream stream,
        DateTimeOffset lower,
        DateTimeOffset cutoff)
        => QueryHelpers.AddQueryString(
            CollectionPath(environmentName, companyId, stream),
            new Dictionary<string, string?>(StringComparer.Ordinal)
            {
                ["$filter"] = FilterFor(lower, cutoff),
                ["$orderby"] = OrderByExpression,
                ["$select"] = SelectFor(stream),
            });

    /// <summary>
    /// Whether a continuation link may be dereferenced, and as what path.
    ///
    /// Absolute links must match the pinned origin exactly; relative links are resolved beneath it.
    /// A SCHEME-RELATIVE link (<c>//host/…</c>) is refused outright rather than resolved, because it
    /// moves the host while looking relative. The normalized path must EQUAL the collection path this
    /// stream is reading — not merely start with it, which would accept a deeper sibling resource.
    ///
    /// The query is allowlisted, duplicates are refused, and every option we sent must come back
    /// unchanged if it comes back at all. <c>$skiptoken</c> is opaque: it is passed through verbatim and
    /// never decoded, inspected or persisted.
    /// </summary>
    public static bool TryAcceptContinuation(
        string? nextLink,
        string expectedCollectionPath,
        string expectedFilter,
        string expectedSelect,
        out string pathAndQuery)
    {
        pathAndQuery = string.Empty;

        if (string.IsNullOrWhiteSpace(nextLink)) return false;

        // Scheme-relative authority: refuse before any resolution can move the host.
        if (nextLink.StartsWith("//", StringComparison.Ordinal)) return false;

        Uri absolute;
        if (Uri.TryCreate(nextLink, UriKind.Absolute, out var parsed))
        {
            absolute = parsed;
        }
        else if (Uri.TryCreate(nextLink, UriKind.Relative, out var relative))
        {
            if (!Uri.TryCreate(new Uri(BusinessCentralEndpointPolicy.ApiOrigin, UriKind.Absolute),
                    relative, out absolute!))
            {
                return false;
            }
        }
        else
        {
            return false;
        }

        if (!string.Equals(absolute.Scheme, Uri.UriSchemeHttps, StringComparison.Ordinal)) return false;
        if (!string.Equals(absolute.Host, BusinessCentralEndpointPolicy.ApiHost, StringComparison.Ordinal))
            return false;
        if (absolute.HostNameType is not UriHostNameType.Dns) return false;
        if (!absolute.IsDefaultPort) return false;
        if (!string.IsNullOrEmpty(absolute.UserInfo)) return false;

        var path = absolute.AbsolutePath;
        if (path.Contains("..", StringComparison.Ordinal)) return false;

        // Exact collection equality: same environment, same company, same entity, no deeper segment.
        if (!string.Equals(path, expectedCollectionPath, StringComparison.Ordinal)) return false;

        if (!TryAcceptQuery(absolute.Query, expectedFilter, expectedSelect)) return false;

        pathAndQuery = absolute.PathAndQuery;
        return true;
    }

    private static bool TryAcceptQuery(string query, string expectedFilter, string expectedSelect)
    {
        // Framework parsing, on the DECODED values: comparing percent-encoded text would make an
        // equivalent-but-differently-escaped filter look like a mutated one, and vice versa.
        var parsed = QueryHelpers.ParseQuery(query);

        foreach (var (key, values) in parsed)
        {
            if (!AllowedContinuationKeys.Contains(key, StringComparer.Ordinal)) return false;
            if (values.Count != 1) return false;   // a duplicated option is ambiguous: fail closed
        }

        if (parsed.TryGetValue("$select", out var select)
            && !string.Equals(select.ToString(), expectedSelect, StringComparison.Ordinal))
        {
            return false;
        }

        if (parsed.TryGetValue("$filter", out var filter)
            && !string.Equals(filter.ToString(), expectedFilter, StringComparison.Ordinal))
        {
            return false;
        }

        if (parsed.TryGetValue("$orderby", out var orderBy)
            && !string.Equals(orderBy.ToString(), OrderByExpression, StringComparison.Ordinal))
        {
            return false;
        }

        // Absence of $select/$filter/$orderby is legitimate: the opaque token may encode them.
        return true;
    }

    /// <summary>
    /// An OData datetime literal: unquoted ISO-8601 UTC with milliseconds, exactly as Microsoft's own
    /// incremental-extraction example writes it.
    /// </summary>
    public static string Instant(DateTimeOffset value)
        => value.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture);
}
