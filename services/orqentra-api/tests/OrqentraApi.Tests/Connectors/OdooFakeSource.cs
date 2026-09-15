using System.Collections;
using System.Globalization;
using OrqentraApi.Connectors.Odoo;

namespace OrqentraApi.Tests.Connectors;

/// <summary>
/// search_read SEMANTICS OVER AN IN-MEMORY RECORD SET, for every Odoo test double that returns records.
///
/// A fake that ignores the domain, the order or the limit would make paging tests vacuous — and, since the O1b
/// scanner validates every page against what it asked for, would simply fail them. This evaluator honours the
/// domain (terms combined with AND), the four orders paged extraction uses, and the limit, and it REFUSES anything
/// it does not understand instead of guessing.
///
/// Comparisons on <c>write_date</c> use the record's TRUE timestamp when one is supplied (the hidden microseconds
/// Odoo keeps in the database), while the returned <c>write_date</c> string is second precision — exactly the
/// mismatch that makes the second-boundary cohort necessary.
/// </summary>
public static class OdooFakeSearch
{
    /// <summary>A record key holding the true <see cref="DateTime"/> write time. Never returned to callers.</summary>
    public const string TrueWriteTimeKey = "__true_write_time";

    public static OdooFetchRecordsResult Apply(
        IEnumerable<IReadOnlyDictionary<string, object?>> records,
        IReadOnlyList<object[]>? domain, int limit, string order)
    {
        if (limit <= 0)
            return new OdooFetchRecordsResult(false, [], "fake: limit must be positive");

        Func<IReadOnlyDictionary<string, object?>, bool> predicate = _ => true;
        foreach (var term in domain ?? [])
        {
            if (term.Length != 3 || term[0] is not string field || term[1] is not string op)
                return new OdooFetchRecordsResult(false, [], "fake: malformed domain term");

            Func<IReadOnlyDictionary<string, object?>, bool>? termPredicate = field switch
            {
                "write_date" when term[2] is string s
                    && DateTime.TryParseExact(s, OdooSourceTime.Format, CultureInfo.InvariantCulture,
                        DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var bound)
                    => Compare(r => TrueWriteTime(r).CompareTo(DateTime.SpecifyKind(bound, DateTimeKind.Utc)), op),
                "id" when term[2] is int bound => Compare(r => Id(r).CompareTo(bound), op),
                _ => null,
            };
            if (termPredicate is null)
                return new OdooFetchRecordsResult(false, [], $"fake: unsupported domain term on {field}");

            var previous = predicate;
            predicate = r => previous(r) && termPredicate(r);
        }

        // Odoo's default active_test: archived records are invisible to search_read.
        IEnumerable<IReadOnlyDictionary<string, object?>> query =
            records.Where(r => !(r.TryGetValue("active", out var active) && active is false)).Where(predicate);
        query = order switch
        {
            OdooSourceOrder.WriteDateAscIdAsc => query.OrderBy(TrueWriteTime).ThenBy(Id),
            OdooSourceOrder.WriteDateDescIdDesc => query.OrderByDescending(TrueWriteTime).ThenByDescending(Id),
            OdooSourceOrder.IdAsc => query.OrderBy(Id),
            OdooSourceOrder.IdDesc => query.OrderByDescending(Id),
            _ => null!,
        };
        if (query is null)
            return new OdooFetchRecordsResult(false, [], "fake: unsupported order");

        return new OdooFetchRecordsResult(true, query.Take(limit).Select(Visible).ToList(), null);
    }

    private static Func<IReadOnlyDictionary<string, object?>, bool>? Compare(
        Func<IReadOnlyDictionary<string, object?>, int> compare, string op) => op switch
    {
        ">=" => r => compare(r) >= 0,
        ">"  => r => compare(r) > 0,
        "<"  => r => compare(r) < 0,
        "<=" => r => compare(r) <= 0,
        "="  => r => compare(r) == 0,
        _    => null,
    };

    private static int Id(IReadOnlyDictionary<string, object?> r) => r.TryGetValue("id", out var v) && v is int i ? i : 0;

    private static DateTime TrueWriteTime(IReadOnlyDictionary<string, object?> r)
    {
        if (r is PoisonedRecord poisoned) return poisoned.TrueWriteTime;
        if (r.TryGetValue(TrueWriteTimeKey, out var t) && t is DateTime dt) return dt;
        return r.TryGetValue("write_date", out var w) && w is string s
               && DateTime.TryParseExact(s, OdooSourceTime.Format, CultureInfo.InvariantCulture,
                   DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var parsed)
            ? DateTime.SpecifyKind(parsed, DateTimeKind.Utc)
            : DateTime.MinValue;
    }

    private static IReadOnlyDictionary<string, object?> Visible(IReadOnlyDictionary<string, object?> r)
    {
        if (r is PoisonedRecord) return r;
        if (!r.ContainsKey(TrueWriteTimeKey)) return r;
        return r.Where(kv => kv.Key != TrueWriteTimeKey).ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.Ordinal);
    }
}

/// <summary>
/// A record whose adapter mapping throws: reading <see cref="PoisonedField"/> raises. Identity and write_date read
/// normally, so the scanner accepts it and the REAL adapter's MapRecord is what fails.
/// </summary>
public sealed class PoisonedRecord(IReadOnlyDictionary<string, object?> inner, DateTime trueWriteTime, string poisonedField = "name")
    : IReadOnlyDictionary<string, object?>
{
    public string PoisonedField { get; } = poisonedField;
    public DateTime TrueWriteTime { get; } = trueWriteTime;

    public object? this[string key] => TryGetValue(key, out var v) ? v : throw new KeyNotFoundException(key);
    public IEnumerable<string> Keys => inner.Keys;
    public IEnumerable<object?> Values => inner.Values;
    public int Count => inner.Count;
    public bool ContainsKey(string key) => inner.ContainsKey(key);

    public bool TryGetValue(string key, out object? value)
    {
        if (key == PoisonedField) throw new InvalidOperationException("poisoned field for a mapping-failure test");
        return inner.TryGetValue(key, out value);
    }

    public IEnumerator<KeyValuePair<string, object?>> GetEnumerator() => inner.GetEnumerator();
    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}

/// <summary>One search_read call as the source saw it.</summary>
public sealed record OdooFakeRequest(string Model, IReadOnlyList<object[]> Domain, int Limit, string Order, IReadOnlyList<string> Fields)
{
    public bool IsProbe => Order == OdooSourceOrder.WriteDateDescIdDesc;
    public bool IsCohort => Order == OdooSourceOrder.IdAsc;
    public bool IsMain => Order == OdooSourceOrder.WriteDateAscIdAsc;

    /// <summary>The value of the first term on <paramref name="field"/> with <paramref name="op"/>, if any.</summary>
    public object? Term(string field, string op) =>
        Domain.FirstOrDefault(t => (string)t[0] == field && (string)t[1] == op)?[2];
}

/// <summary>
/// A STATEFUL ODOO SOURCE: records per model with hidden true write times, mutable between calls, honouring
/// search_read semantics, and logging every request so tests can assert the domain, order, limit and page/cohort
/// transitions.
/// </summary>
public sealed class StatefulOdooSource : IOdooApiClient
{
    private readonly Dictionary<string, SortedDictionary<int, IReadOnlyDictionary<string, object?>>> _models =
        new(StringComparer.Ordinal);

    public string ApiMode { get; set; } = OdooApiMode.XmlRpc;

    public List<OdooFakeRequest> Requests { get; } = [];

    /// <summary>Runs before each request is answered (after it is logged). Return a result to answer with it instead.</summary>
    public Func<OdooFakeRequest, int, OdooFetchRecordsResult?>? BeforeAnswer { get; set; }

    public IEnumerable<OdooFakeRequest> RequestsFor(string model) => Requests.Where(r => r.Model == model);

    // ── Record maintenance ────────────────────────────────────────────────────

    public static DateTime Utc(string sourceSecond, int microseconds = 0) =>
        DateTime.SpecifyKind(
            DateTime.ParseExact(sourceSecond, OdooSourceTime.Format, CultureInfo.InvariantCulture), DateTimeKind.Utc)
        .AddTicks(microseconds * 10L);

    /// <summary>Inserts or replaces a sale.order-shaped record (or any model) with a true write time.</summary>
    public void Put(string model, int id, DateTime trueWriteTime, string state = "sale", Action<Dictionary<string, object?>>? customize = null)
    {
        var record = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["id"]           = id,
            ["name"]         = $"REC/{id:D6}",
            ["state"]        = state,
            ["write_date"]   = OdooSourceTime.ToSource(OdooSourceTime.Floor(trueWriteTime)),
            ["date_order"]   = "2026-01-01 09:00:00",
            ["partner_id"]   = new object[] { 10, "Partner" },
            ["amount_total"] = 100d + id,
            ["create_date"]  = "2026-01-01 08:00:00",
            [OdooFakeSearch.TrueWriteTimeKey] = trueWriteTime,
        };
        customize?.Invoke(record);
        Store(model)[id] = record;
    }

    /// <summary>Stores a record whose mapping throws.</summary>
    public void PutPoisoned(string model, int id, DateTime trueWriteTime)
    {
        var inner = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["id"] = id,
            ["write_date"] = OdooSourceTime.ToSource(OdooSourceTime.Floor(trueWriteTime)),
            ["name"] = "never read",
        };
        Store(model)[id] = new PoisonedRecord(inner, trueWriteTime);
    }

    public void Remove(string model, int id) => Store(model).Remove(id);

    /// <summary>The stored record, hidden true write time included — for tests that evaluate a query themselves.</summary>
    public IReadOnlyDictionary<string, object?> GetRaw(string model, int id) => Store(model)[id];

    /// <summary>The record as a caller would receive it (hidden true write time removed).</summary>
    public IReadOnlyDictionary<string, object?> Get(string model, int id)
    {
        var record = Store(model)[id];
        return record is PoisonedRecord
            ? record
            : record.Where(kv => kv.Key != OdooFakeSearch.TrueWriteTimeKey)
                .ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.Ordinal);
    }

    public int Count(string model) => Store(model).Count;

    private SortedDictionary<int, IReadOnlyDictionary<string, object?>> Store(string model)
    {
        if (!_models.TryGetValue(model, out var store))
            _models[model] = store = new SortedDictionary<int, IReadOnlyDictionary<string, object?>>();
        return store;
    }

    // ── IOdooApiClient ────────────────────────────────────────────────────────

    public Task<OdooFetchRecordsResult> FetchRecordsAsync(
        string db, int uid, string apiKey, string model,
        IReadOnlyList<object[]>? domain, IReadOnlyList<string> fields,
        int limit, string order, CancellationToken ct = default)
    {
        var request = new OdooFakeRequest(model, domain?.ToList() ?? [], limit, order, fields.ToList());
        int index;
        List<IReadOnlyDictionary<string, object?>> snapshot;
        lock (_models)
        {
            Requests.Add(request);
            index = Requests.Count - 1;
            snapshot = Store(model).Values.ToList();
        }
        if (BeforeAnswer?.Invoke(request, index) is { } injected)
            return Task.FromResult(injected);
        if (BeforeAnswer is not null)
            lock (_models) snapshot = Store(model).Values.ToList();
        return Task.FromResult(OdooFakeSearch.Apply(snapshot, domain, limit, order));
    }

    public Task<OdooAuthResult> AuthenticateAsync(string db, string username, string apiKey, CancellationToken ct = default)
        => Task.FromResult(new OdooAuthResult(true, 7, "17.0", null));

    public Task<IReadOnlySet<string>> GetAvailableFieldsAsync(string db, int uid, string apiKey, string model, CancellationToken ct = default)
        => Task.FromResult<IReadOnlySet<string>>(new HashSet<string>(StringComparer.Ordinal));

    public Task<OdooFetchResult> FetchSaleOrdersAsync(string db, int uid, string apiKey, IReadOnlyList<string> fields, int limit = 20, CancellationToken ct = default)
        => Task.FromResult(new OdooFetchResult(true, [], null));

    public Task<ModelDiscoveryInfo> DiscoverModelAsync(string db, int uid, string apiKey, string model, CancellationToken ct = default)
        => Task.FromResult(new ModelDiscoveryInfo(model, true, true, new HashSet<string>(StringComparer.Ordinal), null));

    public Task<OdooContextInfo> GetContextInfoAsync(string db, int uid, string apiKey, CancellationToken ct = default)
        => Task.FromResult(new OdooContextInfo("UTC", "en_US", "Fixture"));
}
