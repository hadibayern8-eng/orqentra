using OrqentraApi.Connectors.Framework;
using OrqentraApi.Connectors.Framework.Persistence;
using OrqentraApi.Connectors.Framework.Reads;

namespace OrqentraApi.Connectors.Dynamics365BusinessCentral;

/// <summary>
/// Business Central's sync history: the generic run store, projected onto the generic wire contract.
///
/// IT HOLDS THE STORE AND NOTHING ELSE. No connector repository, no adapter, no executor — a history
/// read is a tenant-scoped SELECT, and anything more here would be a second place that could decide who
/// may see what.
///
/// <c>mode</c> IS A PROJECTION, NOT A COLUMN. The wire contract still carries the legacy field, and the
/// generic tables deliberately do not store it: every run this provider can return was a real sync, so
/// the constant is supplied here rather than persisted on every row forever.
///
/// <c>configuration_revision</c> STAYS BEHIND. It is descriptive provenance for operators reading the
/// database, and the public history contract has never exposed it. S5 does not widen a public DTO.
/// </summary>
public sealed class BusinessCentralConnectorHistoryProvider(IConnectorSyncStateRepository syncState)
    : IConnectorHistoryProvider
{
    /// <summary>The only mode a generic run can be: these rows are produced by real source execution.</summary>
    private const string RealMode = "real";

    public string SourceSystem => BusinessCentralSourceIdentity.SourceSystem;

    public async Task<ConnectorHistoryPage> GetHistoryAsync(
        ConnectorExecutionContext context, ConnectorHistoryQuery query, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(query);

        if (context.ConnectorId is not { } connectorId)
        {
            throw new ArgumentException(
                "A sync-history read requires an explicit connector id; this provider never infers a " +
                "tenant's sole instance for a source system.",
                nameof(context));
        }

        // One extra row is the has-more probe: a COUNT would be a second query whose answer could
        // already be stale by the time the page is returned.
        var page = await syncState.GetHistoryPageAsync(
            context.OrganizationId,
            connectorId,
            query.Limit + 1,
            query.Cursor?.StartedAt,
            query.Cursor?.SyncRunId,
            ct);

        var rows = page.Items;
        var hasMore = rows.Count > query.Limit;
        var items = (hasMore ? rows.Take(query.Limit) : rows).Select(Project).ToList();

        ConnectorHistoryCursor? next = null;
        if (hasMore && items.Count > 0)
        {
            var last = items[^1];
            next = new ConnectorHistoryCursor
            {
                Version = ConnectorHistoryCursorCodec.CurrentVersion,
                StartedAt = last.StartedAt,
                SyncRunId = last.SyncRunId,
            };
        }

        return new ConnectorHistoryPage { Items = items, HasMore = hasMore, NextCursor = next };
    }

    private static ConnectorSyncRun Project(ConnectorPersistedSyncRun run) => new(
        SyncRunId:         run.SyncRunId,
        ConnectorId:       run.ConnectorId,
        OrganizationId:    run.OrganizationId,
        Mode:              RealMode,
        Trigger:           Label(run.Trigger),
        StartedAt:         run.StartedAt,
        FinishedAt:        run.FinishedAt,
        Status:            Label(run.Status),
        RecordsFetched:    run.Counters.RecordsFetched,
        EventsDispatched:  run.Counters.EventsDispatched,
        DuplicatesSkipped: run.Counters.DuplicatesSkipped,
        FailedRecords:     run.Counters.FailedRecords,
        ErrorMessage:      run.ErrorMessage);

    /// <summary>Exhaustive by design: an unmapped value throws rather than inventing a wire string.</summary>
    private static string Label(ConnectorSyncTrigger trigger) => trigger switch
    {
        ConnectorSyncTrigger.Manual => "manual",
        ConnectorSyncTrigger.Scheduled => "scheduled",
        _ => throw new InvalidOperationException("The persisted run trigger is outside the vocabulary."),
    };

    private static string Label(ConnectorRunStatus status) => status switch
    {
        ConnectorRunStatus.Running => "running",
        ConnectorRunStatus.Success => "success",
        ConnectorRunStatus.PartiallySucceeded => "partial_success",
        ConnectorRunStatus.Failed => "failed",
        ConnectorRunStatus.Skipped => "skipped",
        _ => throw new InvalidOperationException("The persisted run status is outside the vocabulary."),
    };
}
