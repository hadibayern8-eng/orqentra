using OrqentraApi.Connectors.Framework;
using OrqentraApi.Connectors.Framework.Reads;

namespace OrqentraApi.Connectors.Odoo;

/// <summary>
/// The Odoo implementation of the generic connector-ID history read
/// (<c>GET /v1/connectors/{connectorId}/sync-history</c>, Phase C+1-C1).
///
/// A PURE READ of already-persisted <c>odoo_sync_runs</c> rows for exactly the connector instance
/// named in <see cref="ConnectorExecutionContext.ConnectorId"/> — see <see cref="IConnectorHistoryProvider"/>
/// for the full contract. It never infers a tenant's sole instance, never contacts Vault, never
/// calls the Odoo API, never runs a sync or discovery, and never mutates any connector state.
///
/// Scoped, like <see cref="OdooConnectorAdapter"/>: it delegates to a scoped repository and caches
/// nothing across requests.
/// </summary>
public sealed class OdooConnectorHistoryProvider(IOdooSyncHistoryRepository historyRepository)
    : IConnectorHistoryProvider
{
    /// <summary>
    /// Must stay exactly <see cref="OdooConnectorAdapter.OdooSourceSystem"/> — the same canonical
    /// identity every other Odoo-keyed registry (adapter, configuration) uses, so execution,
    /// configuration and history reads can never disagree about which adapter a connector belongs to.
    /// </summary>
    public string SourceSystem => OdooConnectorAdapter.OdooSourceSystem;

    public async Task<ConnectorHistoryPage> GetHistoryAsync(
        ConnectorExecutionContext context, ConnectorHistoryQuery query, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(query);

        if (context.ConnectorId is not { } connectorId)
        {
            throw new ArgumentException(
                "A history read requires an explicit connector id; this provider never infers a " +
                "tenant's sole instance the way the legacy source-wide route does.",
                nameof(context));
        }

        // Fetch one extra row so has_more is answered from the data itself — no COUNT query.
        var fetchLimit = query.Limit + 1;
        var cursor = query.Cursor;

        var rows = await historyRepository.GetHistoryPageAsync(
            context.OrganizationId, connectorId, fetchLimit,
            cursor?.StartedAt, cursor?.SyncRunId, ct);

        var hasMore = rows.Count > query.Limit;
        var items = (hasMore ? rows.Take(query.Limit) : rows)
            .Select(ToConnectorSyncRun)
            .ToList();

        ConnectorHistoryCursor? nextCursor = null;
        if (hasMore)
        {
            var lastReturned = rows[query.Limit - 1];
            nextCursor = new ConnectorHistoryCursor
            {
                Version = ConnectorHistoryCursorCodec.CurrentVersion,
                StartedAt = lastReturned.StartedAt,
                SyncRunId = lastReturned.SyncRunId,
            };
        }

        return new ConnectorHistoryPage
        {
            Items = items,
            HasMore = hasMore,
            NextCursor = nextCursor,
        };
    }

    private static ConnectorSyncRun ToConnectorSyncRun(OdooSyncRun run) => new(
        SyncRunId:         run.SyncRunId,
        ConnectorId:       run.ConnectorId,
        OrganizationId:    run.OrganizationId,
        Mode:              run.Mode,
        Trigger:           run.Trigger,
        StartedAt:         run.StartedAt,
        FinishedAt:        run.FinishedAt,
        Status:            run.Status,
        RecordsFetched:    run.RecordsFetched,
        EventsDispatched:  run.EventsDispatched,
        DuplicatesSkipped: run.DuplicatesSkipped,
        FailedRecords:     run.FailedRecords,
        ErrorMessage:      run.ErrorMessage);
}
