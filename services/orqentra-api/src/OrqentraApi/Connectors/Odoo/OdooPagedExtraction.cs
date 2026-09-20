using System.Globalization;
using System.Runtime.CompilerServices;
using OrqentraApi.Connectors.Odoo.Outbound;

namespace OrqentraApi.Connectors.Odoo;

/// <summary>
/// The explicit <c>search_read</c> orders paged extraction uses (Item 11, O1b). Callers pass one of these; no
/// client invents its own. Anything else is refused by the clients rather than forwarded to Odoo.
/// </summary>
public static class OdooSourceOrder
{
    /// <summary>The main page order: oldest source change first, id breaking ties inside a write.</summary>
    public const string WriteDateAscIdAsc = "write_date asc, id asc";

    /// <summary>The cutoff probe: the newest source change.</summary>
    public const string WriteDateDescIdDesc = "write_date desc, id desc";

    /// <summary>The single-second cohort: a strict id keyset.</summary>
    public const string IdAsc = "id asc";

    /// <summary>The pre-O1b order, kept for callers that do not page.</summary>
    public const string IdDesc = "id desc";

    public static bool IsSupported(string? order) =>
        order is WriteDateAscIdAsc or WriteDateDescIdDesc or IdAsc or IdDesc;
}

/// <summary>
/// THE SOURCE CURSOR IS ODOO'S OWN RAW <c>write_date</c>, NEVER A NORMALIZED EVENT TIME.
///
/// Odoo returns <c>write_date</c> as a UTC string with second precision ("yyyy-MM-dd HH:mm:ss") while the
/// database compares the full microsecond timestamp. Every boundary here is therefore a whole second, and
/// every value is formatted in exactly that shape. Event-time normalization (which a connector timezone can
/// influence) is a separate concern and is not consulted.
/// </summary>
public static class OdooSourceTime
{
    public const string Format = "yyyy-MM-dd HH:mm:ss";

    private static readonly string[] RowFormats =
    [
        Format,
        "yyyy-MM-dd HH:mm:ss.F", "yyyy-MM-dd HH:mm:ss.FF", "yyyy-MM-dd HH:mm:ss.FFF",
        "yyyy-MM-dd HH:mm:ss.FFFF", "yyyy-MM-dd HH:mm:ss.FFFFF", "yyyy-MM-dd HH:mm:ss.FFFFFF",
    ];

    /// <summary>
    /// A STORED watermark is trusted only in the exact approved shape. Anything else — a legacy value, a
    /// hand edit, a different format — is untrusted and the model reconciles from scratch (H1).
    /// </summary>
    public static bool TryParseWatermark(string? value, out DateTime second)
    {
        second = default;
        if (value is null || value.Length != Format.Length) return false;
        if (!DateTime.TryParseExact(value, Format, CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var parsed))
            return false;
        second = DateTime.SpecifyKind(parsed, DateTimeKind.Utc);
        return true;
    }

    /// <summary>A record's raw <c>write_date</c>, floored to its second. Fractional seconds are tolerated.</summary>
    public static bool TryParseRowWriteDate(object? value, out DateTime second)
    {
        second = default;
        if (value is not string s) return false;
        if (!DateTime.TryParseExact(s, RowFormats, CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var parsed))
            return false;
        second = Floor(DateTime.SpecifyKind(parsed, DateTimeKind.Utc));
        return true;
    }

    public static DateTime Floor(DateTime value) =>
        new(value.Ticks - value.Ticks % TimeSpan.TicksPerSecond, DateTimeKind.Utc);

    public static DateTime Floor(DateTimeOffset value) => Floor(value.UtcDateTime);

    public static string ToSource(DateTime second) =>
        second.ToString(Format, CultureInfo.InvariantCulture);
}

/// <summary>
/// The safety ceilings for one model in one Sync or Backfill operation. <see cref="Default"/> is the approved
/// production value; tests may pass smaller ceilings, never a different algorithm.
/// </summary>
public sealed record OdooScanLimits(int PageSize, int MaxPagesPerModel, TimeSpan ModelTimeBudget, int CohortCeiling)
{
    public static readonly OdooScanLimits Default = new(
        PageSize: 200,
        MaxPagesPerModel: 250,
        ModelTimeBudget: TimeSpan.FromMinutes(10),
        CohortCeiling: 20_000);
}

/// <summary>Why a window scan ended.</summary>
public enum OdooScanStop
{
    /// <summary>Still running, or abandoned by its consumer.</summary>
    None,
    /// <summary>Every row of the fixed window was read.</summary>
    Complete,
    PageCeiling,
    TimeBudget,
    /// <summary>More rows share one write_date second than can be paged safely.</summary>
    CohortCeiling,
    /// <summary>The source call failed.</summary>
    SourceError,
    /// <summary>The source answered with rows that violate the requested bounds, order or limit.</summary>
    ProtocolError,
}

/// <summary>One source row with its identity and raw write_date second already validated.</summary>
public sealed record OdooSourceRow(int Id, DateTime Second, IReadOnlyDictionary<string, object?> Record);

/// <summary>
/// Rows to process IN ORDER. After they are processed, every second at or before
/// <see cref="ClosesThrough"/> has been read completely; null means the batch closed nothing (an intermediate
/// cohort page).
/// </summary>
public sealed record OdooScanBatch(IReadOnlyList<OdooSourceRow> Rows, DateTime? ClosesThrough);

/// <summary>The target of a scan: the credentials, the model and the fields to read.</summary>
public sealed record OdooScanSource(
    IOdooApiClient Client, string Database, int Uid, string ApiKey, string Model, IReadOnlyList<string> Fields);

/// <summary>
/// PAGED EXTRACTION IS VERIFIED ONLY FOR search_read. XML-RPC is the real-development protocol and legacy
/// JSON-RPC calls the same ORM method with the same domain and order. The json2 client builds a REST URL whose
/// paging semantics have not been verified, so Sync and Backfill fail closed for it instead of silently
/// falling back to a capped read.
/// </summary>
public static class OdooPagedExtraction
{
    public const string UnverifiedModeReason =
        "Paged extraction is not verified for the json2 API mode; this model was not read.";

    public const string ProtocolErrorReason =
        "Odoo returned rows that violate the requested bounds, order or limit; the model was stopped.";

    public static bool IsVerifiedFor(string? apiMode) =>
        apiMode is OdooApiMode.XmlRpc or OdooApiMode.LegacyJsonRpc;

    public static string CohortCeilingReason(int ceiling) =>
        $"More than {ceiling} records share one write_date second; the model cannot be paged safely and was " +
        "stopped before that second.";

    /// <summary>The field list a scan needs: the adapter's fields plus the identity and cursor fields.</summary>
    public static IReadOnlyList<string> WithScanFields(IReadOnlyList<string> fields)
    {
        var result = new List<string>(fields);
        if (!result.Contains("id", StringComparer.Ordinal)) result.Add("id");
        if (!result.Contains("write_date", StringComparer.Ordinal)) result.Add("write_date");
        return result;
    }
}

/// <summary>The result of a cutoff probe.</summary>
public sealed record OdooCutoffProbe(bool Success, DateTime? LatestSecond, OdooScanStop Failure, string? Error)
{
    /// <summary>The exclusive source cutoff: the newest observed second plus one second.</summary>
    public DateTime? Cutoff => LatestSecond?.AddSeconds(1);
}

/// <summary>
/// THE SECOND-BOUNDARY WINDOW SCANNER (Item 11, O1b).
///
/// A window is <c>[lower, cutoff)</c> on the source's own write_date. The cutoff comes from a probe of the
/// source, never from Orqentra's clock, so rows changed while the scan runs land beyond it and belong to a
/// later window.
///
/// MAIN PAGES are ordered <c>write_date asc, id asc</c> with a fixed page size and NO offset. A short page is
/// the tail: every row in it is read. A full page ends in some second F; rows from earlier seconds are
/// complete and are released, while rows of F are discarded here because F may continue on the next page and,
/// within one displayed second, Odoo orders by the hidden microseconds rather than by id.
///
/// COHORT MODE re-reads second F by a strict id keyset — <c>write_date &gt;= F, write_date &lt; F+1s,
/// id &gt; lastId</c>, <c>id asc</c> — until a short page proves F is exhausted. Only then does the main scan
/// continue from F+1s. No page offset and no cross-page id set is ever held.
///
/// Every response is validated against the bounds, order and limit that were asked for; a source that ignores
/// them stops the scan with <see cref="OdooScanStop.ProtocolError"/> rather than silently skipping rows.
/// </summary>
public sealed class OdooWindowScanner
{
    private readonly OdooScanSource _source;
    private readonly DateTime? _lower;
    private readonly DateTime _cutoff;
    private readonly OdooScanLimits _limits;
    private readonly TimeProvider _clock;
    private readonly DateTimeOffset _budgetStartedAt;

    public OdooWindowScanner(
        OdooScanSource source, DateTime? lowerInclusive, DateTime cutoffExclusive,
        OdooScanLimits limits, TimeProvider clock, DateTimeOffset budgetStartedAt)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(limits);
        if (limits.PageSize <= 0 || limits.MaxPagesPerModel <= 0 || limits.CohortCeiling <= 0)
            throw new ArgumentOutOfRangeException(nameof(limits));

        _source = source;
        _lower = lowerInclusive;
        _cutoff = cutoffExclusive;
        _limits = limits;
        _clock = clock;
        _budgetStartedAt = budgetStartedAt;
    }

    public int PagesFetched { get; private set; }
    public OdooScanStop Stop { get; private set; } = OdooScanStop.None;
    public string? Error { get; private set; }

    /// <summary>
    /// Finds the newest source second at or after <paramref name="lowerInclusive"/> (and before
    /// <paramref name="upperExclusive"/> when one is given). No rows is a successful probe with no cutoff.
    /// </summary>
    public static async Task<OdooCutoffProbe> ProbeAsync(
        OdooScanSource source, DateTime? lowerInclusive, DateTime? upperExclusive, CancellationToken ct)
    {
        var domain = new List<object[]>();
        if (lowerInclusive is { } lower) domain.Add(["write_date", ">=", OdooSourceTime.ToSource(lower)]);
        if (upperExclusive is { } upper) domain.Add(["write_date", "<", OdooSourceTime.ToSource(upper)]);

        var (rows, stop, error) = await FetchAsync(
            source, domain, ["id", "write_date"], OdooSourceOrder.WriteDateDescIdDesc, 1, ct);
        if (rows is null) return new OdooCutoffProbe(false, null, stop, error);
        if (rows.Count == 0) return new OdooCutoffProbe(true, null, OdooScanStop.None, null);

        var row = rows[0];
        var valid = rows.Count == 1
                    && (lowerInclusive is null || row.Second >= lowerInclusive)
                    && (upperExclusive is null || row.Second < upperExclusive);
        return valid
            ? new OdooCutoffProbe(true, row.Second, OdooScanStop.None, null)
            : new OdooCutoffProbe(false, null, OdooScanStop.ProtocolError, OdooPagedExtraction.ProtocolErrorReason);
    }

    public async IAsyncEnumerable<OdooScanBatch> ReadAsync([EnumeratorCancellation] CancellationToken ct)
    {
        var pageSize = _limits.PageSize;
        var lower = _lower;

        while (true)
        {
            if (lower is { } l && l >= _cutoff) { Stop = OdooScanStop.Complete; yield break; }
            if (!TryBeginPage()) yield break;

            var domain = new List<object[]>();
            if (lower is { } lo) domain.Add(["write_date", ">=", OdooSourceTime.ToSource(lo)]);
            domain.Add(["write_date", "<", OdooSourceTime.ToSource(_cutoff)]);

            var (page, stop, error) = await FetchAsync(
                _source, domain, _source.Fields, OdooSourceOrder.WriteDateAscIdAsc, pageSize, ct);
            if (page is null) { Fail(stop, error); yield break; }
            if (!IsValidMainPage(page, lower, pageSize)) { Fail(OdooScanStop.ProtocolError, OdooPagedExtraction.ProtocolErrorReason); yield break; }

            // THE TAIL: a short page reads every remaining row of the window.
            if (page.Count < pageSize)
            {
                if (page.Count > 0) yield return new OdooScanBatch(page, page[^1].Second);
                Stop = OdooScanStop.Complete;
                yield break;
            }

            // A FULL PAGE: release the complete earlier seconds, discard second F.
            var boundary = page[^1].Second;
            var earlier = page.TakeWhile(r => r.Second < boundary).ToList();
            if (earlier.Count > 0) yield return new OdooScanBatch(earlier, earlier[^1].Second);

            // COHORT MODE for second F.
            var lastId = 0;
            var cohortRows = 0;
            while (true)
            {
                if (!TryBeginPage()) yield break;

                var (cohort, cohortStop, cohortError) = await FetchAsync(
                    _source,
                    [
                        ["write_date", ">=", OdooSourceTime.ToSource(boundary)],
                        ["write_date", "<", OdooSourceTime.ToSource(boundary.AddSeconds(1))],
                        ["id", ">", lastId],
                    ],
                    _source.Fields, OdooSourceOrder.IdAsc, pageSize, ct);
                if (cohort is null) { Fail(cohortStop, cohortError); yield break; }
                if (!IsValidCohortPage(cohort, boundary, lastId, pageSize)) { Fail(OdooScanStop.ProtocolError, OdooPagedExtraction.ProtocolErrorReason); yield break; }

                if (cohortRows + cohort.Count > _limits.CohortCeiling)
                {
                    Fail(OdooScanStop.CohortCeiling, OdooPagedExtraction.CohortCeilingReason(_limits.CohortCeiling));
                    yield break;
                }
                cohortRows += cohort.Count;

                var exhausted = cohort.Count < pageSize;
                yield return new OdooScanBatch(cohort, exhausted ? boundary : null);
                if (exhausted) break;
                lastId = cohort[^1].Id;
            }

            lower = boundary.AddSeconds(1);
        }
    }

    private bool TryBeginPage()
    {
        if (PagesFetched >= _limits.MaxPagesPerModel) { Stop = OdooScanStop.PageCeiling; return false; }
        if (_clock.GetUtcNow() - _budgetStartedAt >= _limits.ModelTimeBudget) { Stop = OdooScanStop.TimeBudget; return false; }
        PagesFetched++;
        return true;
    }

    private void Fail(OdooScanStop stop, string? error)
    {
        Stop = stop;
        Error = error;
    }

    private bool IsValidMainPage(IReadOnlyList<OdooSourceRow> rows, DateTime? lower, int pageSize)
    {
        if (rows.Count > pageSize) return false;
        DateTime? previous = null;
        foreach (var row in rows)
        {
            if (lower is { } l && row.Second < l) return false;
            if (row.Second >= _cutoff) return false;
            if (previous is { } p && row.Second < p) return false;
            previous = row.Second;
        }
        return true;
    }

    private static bool IsValidCohortPage(IReadOnlyList<OdooSourceRow> rows, DateTime second, int lastId, int pageSize)
    {
        if (rows.Count > pageSize) return false;
        var previousId = lastId;
        foreach (var row in rows)
        {
            if (row.Second != second) return false;
            if (row.Id <= previousId) return false;
            previousId = row.Id;
        }
        return true;
    }

    /// <summary>
    /// One source call. Clients convert their own failures into results; a caller cancellation that a client
    /// swallowed is still a cancellation and propagates here.
    /// </summary>
    private static async Task<(IReadOnlyList<OdooSourceRow>? Rows, OdooScanStop Stop, string? Error)> FetchAsync(
        OdooScanSource source, IReadOnlyList<object[]> domain, IReadOnlyList<string> fields,
        string order, int limit, CancellationToken ct)
    {
        OdooFetchRecordsResult result;
        try
        {
            result = await source.Client.FetchRecordsAsync(
                source.Database, source.Uid, source.ApiKey, source.Model,
                domain.Count > 0 ? domain : null, fields, limit, order, ct);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            // O2c: OdooScanStop already carries the meaning — this is the only place the scan ever attached a
            // free-form string to it, and the string was whatever .NET or Odoo happened to say. The classified
            // sentence replaces it; `result.Error` on the line below is already one of the fixed catalog
            // sentences, because the clients now produce nothing else.
            return (null, OdooScanStop.SourceError, OdooFailure.FromException(ex).Message);
        }

        ct.ThrowIfCancellationRequested();

        if (!result.Success)
            return (null, OdooScanStop.SourceError, result.Error);

        var rows = new List<OdooSourceRow>(result.Records.Count);
        foreach (var record in result.Records)
        {
            if (!record.TryGetValue("id", out var rawId) || rawId is not int id || id <= 0
                || !record.TryGetValue("write_date", out var rawWriteDate)
                || !OdooSourceTime.TryParseRowWriteDate(rawWriteDate, out var second))
                return (null, OdooScanStop.ProtocolError, OdooPagedExtraction.ProtocolErrorReason);
            rows.Add(new OdooSourceRow(id, second, record));
        }
        return (rows, OdooScanStop.None, null);
    }
}

/// <summary>
/// THE CLOSED TERMINAL PREFIX. Scan progress and watermark progress are separate: the scan may continue past
/// a record that did not finish, but the watermark may never pass the first second that holds one.
///
/// A second becomes eligible only once it is CLOSED — every row in it has been read — and every row observed
/// so far, in it and before it, was terminal. After the first non-terminal row the candidate freezes for the
/// rest of the run.
/// </summary>
public sealed class OdooTerminalPrefix
{
    private DateTime? _open;
    private bool _openTerminal;

    /// <summary>The newest closed second of an unbroken terminal prefix: the watermark candidate.</summary>
    public DateTime? ClosedTerminalThrough { get; private set; }

    /// <summary>True once any observed row was not terminal.</summary>
    public bool Broken { get; private set; }

    public void Observe(DateTime second, bool terminal)
    {
        if (_open is { } open)
        {
            if (second < open)
                throw new InvalidOperationException("Rows must be observed in non-decreasing source order.");
            if (second > open) CloseOpen();
        }

        if (_open is null)
        {
            _open = second;
            _openTerminal = true;
        }

        if (!terminal)
        {
            _openTerminal = false;
            Broken = true;
        }
    }

    /// <summary>Records that every row at or before <paramref name="second"/> has been read.</summary>
    public void CloseThrough(DateTime second)
    {
        if (_open is { } open && open <= second) CloseOpen();
    }

    private void CloseOpen()
    {
        if (!Broken && _openTerminal) ClosedTerminalThrough = _open;
        _open = null;
    }
}
