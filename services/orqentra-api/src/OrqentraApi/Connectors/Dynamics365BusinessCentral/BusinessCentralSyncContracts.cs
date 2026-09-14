namespace OrqentraApi.Connectors.Dynamics365BusinessCentral;

/// <summary>
/// The two approved v1 sync streams. A closed enum, so an unmapped value is a compile error rather
/// than a silently unsynced entity.
/// </summary>
public enum BusinessCentralSyncStream
{
    SalesOrders,
    ItemLedgerEntries,
}

/// <summary>
/// The persisted checkpoint <c>stream_key</c> of each stream.
///
/// DELIBERATELY NOT THE ODATA PATH SEGMENT. The checkpoint key is durable state whose meaning must
/// survive a vendor renaming a resource; the path segment lives in
/// <see cref="BusinessCentralEndpointPolicy"/>. Keeping them separate also stops a key from ever
/// looking like something dereferenceable.
/// </summary>
public static class BusinessCentralStreamKeys
{
    public const string SalesOrders = "sales_orders";
    public const string ItemLedgerEntries = "item_ledger_entries";

    public static string For(BusinessCentralSyncStream stream) => stream switch
    {
        BusinessCentralSyncStream.SalesOrders => SalesOrders,
        BusinessCentralSyncStream.ItemLedgerEntries => ItemLedgerEntries,
        _ => throw new InvalidOperationException("The Business Central sync stream has no stream key."),
    };
}

/// <summary>
/// Every numeric bound one Business Central sync operation obeys. Injected rather than hard-coded so a
/// test can prove real behaviour with small values instead of simulating it.
///
/// <see cref="ResumeOverlap"/> IS A RECONCILIATION HEURISTIC, NOT A GUARANTEE. Microsoft documents that
/// read scale-out "might introduce a slight delay" and publishes NO bound on it — the underlying
/// platform states outright that there is no fixed upper limit on replication lag. Ten minutes is an
/// Orqentra product constant chosen to absorb ordinary late visibility and clock/commit timing. It is
/// not derived from the HTTP deadline, the claim lease or the token lifetime, and it is neither a
/// replica-lag SLA nor an exactly-once proof. Residual late-visibility risk beyond it is accepted and
/// documented.
///
/// <see cref="ClaimLease"/> is the maximum legitimate per-record ownership duration: one ingest
/// deadline (15s) plus two single-statement database writes, with a wide margin for scheduling and GC
/// pauses. It must always exceed the dispatch deadline, which a test pins.
/// </summary>
public sealed record BusinessCentralSyncLimits(
    TimeSpan ResumeOverlap,
    int PageSize,
    int MaxPagesPerStream,
    TimeSpan OperationBudget,
    TimeSpan ClaimLease,
    int PageMaxBytes)
{
    public static BusinessCentralSyncLimits Default { get; } = new(
        ResumeOverlap: TimeSpan.FromMinutes(10),
        PageSize: 200,
        MaxPagesPerStream: 200,
        OperationBudget: TimeSpan.FromMinutes(5),
        ClaimLease: TimeSpan.FromMinutes(5),
        PageMaxBytes: 2 * 1024 * 1024);
}

/// <summary>
/// The bounded retry policy for ONE Business Central source request.
///
/// Microsoft's guidance is explicit about which conditions deserve a cool-off retry (429 and 503, with
/// 502 documented as a temporary data-plane failure) and equally explicit that a 504 requires SPLITTING
/// the request rather than repeating it — which server-driven paging already does. 408 is another
/// timeout signal with no documented cool-off guidance, so it ends the stream rather than looping.
/// </summary>
public sealed record BusinessCentralSourceRetryPolicy(
    int MaxAttempts,
    IReadOnlyList<TimeSpan> Delays,
    double JitterFraction,
    TimeSpan MaxHonouredRetryAfter,
    TimeSpan MaxTotalDelay)
{
    public static BusinessCentralSourceRetryPolicy Default { get; } = new(
        MaxAttempts: 3,
        Delays: [TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(8)],
        JitterFraction: 0.2,
        MaxHonouredRetryAfter: TimeSpan.FromSeconds(15),
        MaxTotalDelay: TimeSpan.FromSeconds(30));
}

/// <summary>
/// The waiting seam. Production sleeps; a test records the requested delays and returns immediately, so
/// retry ORDERING and BUDGETS are proven without a suite that actually waits seconds.
/// </summary>
public interface IBusinessCentralDelay
{
    Task WaitAsync(TimeSpan delay, CancellationToken ct);
}

public sealed class BusinessCentralDelay : IBusinessCentralDelay
{
    public Task WaitAsync(TimeSpan delay, CancellationToken ct) => Task.Delay(delay, ct);
}

/// <summary>
/// What one source page request produced: either a body, or a classified failure. The BODY IS BOUNDED
/// before it reaches this type, and no vendor text ever occupies <see cref="Message"/>.
/// </summary>
public readonly record struct BusinessCentralPageResponse(
    bool Succeeded, BusinessCentralPageFailure Failure, string Message, string? Body)
{
    public static BusinessCentralPageResponse Ok(string body) =>
        new(true, BusinessCentralPageFailure.None, string.Empty, body);

    public static BusinessCentralPageResponse Fail(BusinessCentralPageFailure failure, string message) =>
        new(false, failure, message, null);
}

/// <summary>
/// WHY a page request failed, at the granularity the run needs — not a status code.
///
/// The distinction that matters is scope. A CREDENTIAL refusal will refuse every other stream with the
/// same token, so continuing would only burn the tenant's request quota. An ENTITY refusal or an absent
/// entity is specific to one stream, and the other enabled stream deserves its chance to run.
/// </summary>
public enum BusinessCentralPageFailure
{
    None,

    /// <summary>401 — the token itself is not accepted. Global to the operation.</summary>
    CredentialRefused,

    /// <summary>403 — authenticated but refused this resource. Scoped to the stream.</summary>
    EntityRefused,

    /// <summary>404 — the environment does not expose this collection. Scoped to the stream.</summary>
    EntityNotAvailable,

    /// <summary>Throttled, unavailable, timed out or a transport fault. Scoped to the stream.</summary>
    Transient,

    /// <summary>A redirect, an oversized body or a response outside the contract. Scoped to the stream.</summary>
    Protocol,
}

/// <summary>
/// One parsed page: the typed rows in the order the source returned them, plus the raw continuation
/// link exactly as received. THE LINK IS NEVER PERSISTED and is validated before it is dereferenced.
/// </summary>
public sealed record BusinessCentralParsedPage(
    IReadOnlyList<BusinessCentralSourceRow> Rows,
    string? NextLink)
{
    /// <summary>
    /// A selected BUSINESS value arrived in an unusable shape and became null. Reported once per stream
    /// as a warning; never a failure, and the offending value is never carried out of the parser.
    /// </summary>
    public bool HadDegradedValues { get; init; }
}

/// <summary>A parse verdict: typed rows, or a protocol failure with fixed connector-authored text.</summary>
public readonly record struct BusinessCentralParseResult(
    bool Succeeded, string Message, BusinessCentralParsedPage? Page)
{
    public static BusinessCentralParseResult Ok(BusinessCentralParsedPage page) =>
        new(true, string.Empty, page);

    public static BusinessCentralParseResult Fail(string message) => new(false, message, null);
}
