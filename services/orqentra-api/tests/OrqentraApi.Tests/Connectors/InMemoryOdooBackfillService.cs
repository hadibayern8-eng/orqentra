using OrqentraApi.Connectors.Odoo;

namespace OrqentraApi.Tests.Connectors;

/// <summary>
/// In-memory test double for IOdooBackfillService.
/// Captures calls and returns deterministic responses without making HTTP or DB calls.
/// </summary>
public sealed class InMemoryOdooBackfillService : IOdooBackfillService
{
    public record BackfillCall(string OrgId, OdooBackfillRequest Request, string? ActorUserId, Guid ConnectorId = default);

    public List<BackfillCall> Calls { get; } = new();

    /// <summary>Override to change what the service returns from RunBackfillAsync.</summary>
    public OdooBackfillResult? NextResult { get; set; }

    /// <summary>Set to throw an exception on the next call.</summary>
    public Exception? NextException { get; set; }

    public Task<OdooBackfillResult> RunBackfillAsync(
        string organizationId,
        Guid connectorId,
        OdooBackfillRequest request,
        string? actorUserId = null,
        CancellationToken ct = default)
    {
        Calls.Add(new BackfillCall(organizationId, request, actorUserId, connectorId));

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

    private static OdooBackfillResult BuildDefaultResult(OdooBackfillRequest request) =>
        new()
        {
            Mode                      = request.Mode,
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
