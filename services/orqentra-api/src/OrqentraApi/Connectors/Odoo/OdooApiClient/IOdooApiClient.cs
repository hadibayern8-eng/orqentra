namespace OrqentraApi.Connectors.Odoo;

/// <summary>Odoo authentication result.</summary>
public sealed record OdooAuthResult(
    bool    Success,
    int     Uid,
    string? OdooVersion,
    string? Error);

/// <summary>Intermediate typed representation of an Odoo sale.order record.</summary>
public sealed record OdooSaleOrder(
    int    Id,
    string Name,
    string State,
    string DateOrder,
    string WriteDate,
    int    PartnerId,
    string PartnerName,
    double AmountTotal,
    string Currency,
    string Warehouse,
    string TeamName,
    string Salesperson,
    int    LineCount);

/// <summary>Result of fetching sale.order records from Odoo.</summary>
public sealed record OdooFetchResult(
    bool                          Success,
    IReadOnlyList<OdooSaleOrder>? Orders,
    string?                       Error,
    IReadOnlyList<string>?        SkippedFields = null);

/// <summary>
/// Result of a generic model fetch. Records are keyed dictionaries where:
///   integer fields → boxed int, string/date fields → boxed string,
///   double fields → boxed double, bool → boxed bool,
///   many2one fields → object[] { int id, string name }.
/// </summary>
public sealed record OdooFetchRecordsResult(
    bool                                                         Success,
    IReadOnlyList<IReadOnlyDictionary<string, object?>>          Records,
    string?                                                      Error);

/// <summary>
/// Contextual info read from the authenticated Odoo instance (version, timezone, lang).
/// All fields are nullable — never throws when individual fields are missing.
/// </summary>
public sealed record OdooContextInfo(
    string? UserTimezone,
    string? UserLang,
    string? CompanyName);

/// <summary>
/// Result of discovering a single Odoo model's availability, field set, and access rights.
/// Never throws — returns Exists=false / Accessible=false on any error.
/// </summary>
public sealed record ModelDiscoveryInfo(
    string  Model,
    bool    Exists,
    bool    Accessible,
    IReadOnlySet<string>  AvailableFields,
    string? AccessError);

/// <summary>
/// Abstraction over different Odoo API protocols (XML-RPC, JSON-2, legacy JSON-RPC).
/// Each implementation targets a specific Odoo version range.
/// </summary>
public interface IOdooApiClient
{
    string ApiMode { get; }

    Task<OdooAuthResult> AuthenticateAsync(
        string db, string username, string apiKey, CancellationToken ct = default);

    /// <summary>
    /// Returns the set of field names available on the given model.
    /// Returns an empty set when the call fails — never throws.
    /// An empty set signals the caller to fall back to requesting all known fields.
    /// </summary>
    Task<IReadOnlySet<string>> GetAvailableFieldsAsync(
        string db, int uid, string apiKey, string model, CancellationToken ct = default);

    /// <summary>
    /// Fetches sale.order records using exactly the fields in <paramref name="fields"/>.
    /// The caller is responsible for building a safe field list (required + supported optional).
    /// </summary>
    Task<OdooFetchResult> FetchSaleOrdersAsync(
        string db, int uid, string apiKey,
        IReadOnlyList<string> fields,
        int limit = 20, CancellationToken ct = default);

    /// <summary>
    /// Discovers a single model: checks existence, access rights, and available fields.
    /// Never throws — all errors are reflected in Exists/Accessible/AccessError fields.
    /// </summary>
    Task<ModelDiscoveryInfo> DiscoverModelAsync(
        string db, int uid, string apiKey,
        string model, CancellationToken ct = default);

    /// <summary>
    /// Reads contextual info (user timezone, language, company name) from the Odoo instance.
    /// Never throws — returns a result with null fields when individual lookups fail.
    /// </summary>
    Task<OdooContextInfo> GetContextInfoAsync(
        string db, int uid, string apiKey, CancellationToken ct = default);

    /// <summary>
    /// Generic search_read for any Odoo model. Returns raw records as typed dictionaries.
    /// domain: list of [field, op, value] filter tuples, combined with AND; null means no filter.
    /// order: one of <see cref="OdooSourceOrder"/> — explicit, because paged extraction depends on it
    /// (Item 11, O1b). An unsupported order is refused, never forwarded or replaced.
    /// Never throws — errors are captured in OdooFetchRecordsResult.Error.
    /// </summary>
    Task<OdooFetchRecordsResult> FetchRecordsAsync(
        string db, int uid, string apiKey,
        string model,
        IReadOnlyList<object[]>? domain,
        IReadOnlyList<string> fields,
        int limit,
        string order,
        CancellationToken ct = default);
}

/// <summary>Creates an IOdooApiClient for a given base URL and requested API mode.</summary>
public interface IOdooApiClientFactory
{
    IOdooApiClient Create(string baseUrl, string apiMode);
}
