using OrqentraApi.Connectors.Framework;
using OrqentraApi.Connectors.Odoo;

namespace OrqentraApi.Tests.Connectors;

/// <summary>
/// In-memory test double for IOdooBackfillService.
/// Captures calls and returns deterministic responses without making HTTP or DB calls.
/// </summary>
public sealed class InMemoryOdooBackfillService : IOdooBackfillService
{
    /// <summary>
    /// One recorded call. The CONTEXT is kept whole rather than flattened, so a test can assert the
    /// actor and the request provenance a ConnectorManage operation carried — the attribution the
    /// adapter used to discard on its way into execution.
    /// </summary>
    public record BackfillCall(
        string OrgId,
        ConnectorBackfillRequest Request,
        string? ActorUserId,
        Guid ConnectorId = default,
        ConnectorExecutionContext? Context = null);

    public List<BackfillCall> Calls { get; } = new();

    /// <summary>Override to change what the service returns from RunBackfillAsync.</summary>
    public OdooBackfillResult? NextResult { get; set; }

    /// <summary>Set to throw an exception on the next call.</summary>
    public Exception? NextException { get; set; }

    public Task<OdooBackfillResult> RunBackfillAsync(
        ConnectorExecutionContext context,
        ConnectorBackfillRequest request,
        CancellationToken ct = default)
    {
        Calls.Add(new BackfillCall(
            context.OrganizationId, request, context.ActorUserId,
            context.ConnectorId ?? Guid.Empty, context));

        if (NextException is not null)
        {
            var ex = NextException;
            NextException = null;
            throw ex;
        }

        var result = NextResult ?? BuildDefaultResult(request);
        NextResult = null;
        return Task.FromResult(result);
    }

    private static OdooBackfillResult BuildDefaultResult(ConnectorBackfillRequest request) =>
        new()
        {
            Mode                      = OdooBackfillModes.ToWire(request.Mode),
            DryRun                    = request.DryRun,
            Models                    =
            [
                new OdooBackfillModelResult
                {
                    Model                = "sale.order",
                    RecordsScanned       = 3,
                    EventsMissing        = 3,
                    EventsRepublished    = request.DryRun ? 0 : 3,
                    EventsAlreadyPresent = 0,
                    FailedRecords        = 0,
                    Status               = request.DryRun ? "dry_run" : "success",
                },
            ],
            TotalRecordsScanned       = 3,
            TotalEventsMissing        = 3,
            TotalEventsRepublished    = request.DryRun ? 0 : 3,
            TotalEventsAlreadyPresent = 0,
            TotalFailedRecords        = 0,
            Status                    = request.DryRun ? "dry_run" : "success",
            StartedAt                 = DateTimeOffset.UtcNow.AddSeconds(-1),
            CompletedAt               = DateTimeOffset.UtcNow,
            Warnings                  = [],
        };
}
