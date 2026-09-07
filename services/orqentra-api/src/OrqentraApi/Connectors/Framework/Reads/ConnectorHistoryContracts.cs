using System.Text.Json.Serialization;
using OrqentraApi.Common;

namespace OrqentraApi.Connectors.Framework.Reads;

/// <summary>
/// One synchronization run, source-independent.
///
/// Field-for-field identical to the existing <c>OrqentraApi.Connectors.Odoo.OdooSyncRun</c> — every
/// field there was already adapter-independent (verified against the live Odoo sync-history read
/// path), so nothing is renamed and no per-model breakdown is added here. This is the wire shape
/// <c>GET /v1/connectors/{connectorId}/sync-history</c> will return once C+1-C1 implements the
/// route; nothing in C+1-B wires it to any HTTP path.
/// </summary>
public sealed record ConnectorSyncRun(
    [property: JsonPropertyName("sync_run_id")]        Guid            SyncRunId,
    [property: JsonPropertyName("connector_id")]       Guid            ConnectorId,
    [property: JsonPropertyName("organization_id")]    string          OrganizationId,
    [property: JsonPropertyName("mode")]               string          Mode,
    [property: JsonPropertyName("trigger")]            string          Trigger,
    [property: JsonPropertyName("started_at")]         DateTimeOffset  StartedAt,
    [property: JsonPropertyName("finished_at")]        DateTimeOffset? FinishedAt,
    [property: JsonPropertyName("status")]             string          Status,
    [property: JsonPropertyName("records_fetched")]    int             RecordsFetched,
    [property: JsonPropertyName("events_dispatched")]  int             EventsDispatched,
    [property: JsonPropertyName("duplicates_skipped")] int             DuplicatesSkipped,
    [property: JsonPropertyName("failed_records")]     int             FailedRecords,
    [property: JsonPropertyName("error_message")]      string?         ErrorMessage
);

/// <summary>
/// A history-read request, independent of any HTTP transport. <see cref="ApiPagination"/> and the
/// ASP.NET response envelope belong to the controller layer C+1-C1 adds — this type carries only
/// what a provider needs to answer one page.
/// </summary>
public sealed record ConnectorHistoryQuery
{
    /// <summary>The default page size when a caller does not specify one.</summary>
    public const int DefaultLimit = 20;

    /// <summary>The largest page size any caller may request.</summary>
    public const int MaxLimit = 100;

    /// <summary>
    /// How many runs to return, in the inclusive range [1, <see cref="MaxLimit"/>]. Validating a
    /// caller-supplied value against these bounds is the responsibility of whatever constructs this
    /// query (the future route/service layer); this type does not clamp or silently correct one.
    /// </summary>
    public required int Limit { get; init; }

    /// <summary>
    /// The decoded position to resume after, or <see langword="null"/> to start from the newest run.
    /// Decoding the opaque wire cursor into this value is <see cref="ConnectorHistoryCursorCodec"/>'s
    /// job, not this type's.
    /// </summary>
    public ConnectorHistoryCursor? Cursor { get; init; }
}

/// <summary>
/// One page of synchronization history, independent of any HTTP transport.
///
/// Ordering is always <c>started_at DESC</c>, with <c>sync_run_id</c> (descending) as the
/// deterministic tiebreak for equal timestamps — see <see cref="IConnectorHistoryProvider"/>.
/// </summary>
public sealed record ConnectorHistoryPage
{
    /// <summary>At most <see cref="ConnectorHistoryQuery.Limit"/> items, newest first.</summary>
    public required IReadOnlyList<ConnectorSyncRun> Items { get; init; }

    /// <summary>Whether more runs exist beyond this page.</summary>
    public required bool HasMore { get; init; }

    /// <summary>
    /// The decoded position to resume from for the next page, derived from the last item actually
    /// RETURNED in <see cref="Items"/>. Always <see langword="null"/> when <see cref="HasMore"/> is
    /// false — there is nothing further to encode. Encoding this into the opaque wire cursor is
    /// <see cref="ConnectorHistoryCursorCodec"/>'s job.
    /// </summary>
    public ConnectorHistoryCursor? NextCursor { get; init; }
}
