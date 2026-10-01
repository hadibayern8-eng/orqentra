using System.Text.Json;
using System.Text.Json.Nodes;
using OrqentraApi.Connectors;
using OrqentraApi.Connectors.Dynamics365BusinessCentral;
using OrqentraApi.Connectors.Framework;
using OrqentraApi.Connectors.Framework.Dispatch;
using OrqentraApi.Connectors.Framework.Persistence;
using OrqentraApi.Connectors.Framework.EventTypeFence;

namespace OrqentraApi.Tests.Connectors.Dynamics365BusinessCentral;

/// <summary>
/// Sync fixtures. Every business value is a LEAK CANARY: if any of them ever reaches a log line, a run
/// message, a warning or a checkpoint, a test can find it by searching for the literal.
/// </summary>
public static class BusinessCentralSyncFixtures
{
    public const string CustomerNumberCanary = "CANARY-CUST-4711";
    public const string ItemNumberCanary = "CANARY-ITEM-991";
    public const string DocumentNumberCanary = "CANARY-DOC-2002";
    public const string OrderNumberCanary = "CANARY-SO-1001";

    /// <summary>PII that must NEVER be selected, and therefore never appear in a dispatched payload.</summary>
    public const string CustomerNameCanary = "CANARY-CUSTOMER-NAME";
    public const string EmailCanary = "canary.person@example.invalid";
    public const string PhoneCanary = "+1-555-CANARY";
    public const string AddressCanary = "CANARY-STREET-1";
    public const string DescriptionCanary = "CANARY-FREE-TEXT-DESCRIPTION";

    public static readonly Guid SalesOrderId = Guid.Parse("0bc50000-0000-4000-8000-0000000005a1");
    public static readonly Guid SalesOrderId2 = Guid.Parse("0bc50000-0000-4000-8000-0000000005a2");
    public static readonly Guid LedgerId = Guid.Parse("0bc50000-0000-4000-8000-0000000005b1");
    public static readonly Guid CustomerId = Guid.Parse("0bc50000-0000-4000-8000-0000000005c1");

    /// <summary>
    /// The instants fixtures use, RELATIVE TO NOW. They must sit inside the operation's own bounded
    /// window — an absolute date would drift out of the lookback as the calendar moves, and the window
    /// guard would (correctly) reject every row for a reason the test never intended.
    /// </summary>
    public static readonly DateTimeOffset Recent = Truncate(DateTimeOffset.UtcNow.AddHours(-1));

    public static readonly DateTimeOffset Earlier = Recent.AddMinutes(-5);

    public static string Text(DateTimeOffset value) =>
        value.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ss.fffZ", System.Globalization.CultureInfo.InvariantCulture);

    public static readonly string RecentText = Text(Recent);
    public static readonly string EarlierText = Text(Earlier);

    private static DateTimeOffset Truncate(DateTimeOffset value)
        => new(value.Ticks - (value.Ticks % TimeSpan.TicksPerMillisecond), value.Offset);

    /// <summary>One sales order, with every excluded PII field present in the vendor body.</summary>
    public static string SalesOrderBody(
        Guid? id = null,
        string? stamp = null,
        string? nextLink = null,
        string number = OrderNumberCanary,
        string total = "1250.50")
    {
        stamp ??= RecentText;
        return Body(
            $$"""
              {
                "id": "{{(id ?? SalesOrderId):D}}",
                "number": "{{number}}",
                "externalDocumentNumber": "{{DocumentNumberCanary}}",
                "orderDate": "2026-02-27",
                "postingDate": "2026-02-28",
                "requestedDeliveryDate": "2026-03-05",
                "customerId": "{{CustomerId:D}}",
                "customerNumber": "{{CustomerNumberCanary}}",
                "customerName": "{{CustomerNameCanary}}",
                "billToName": "{{CustomerNameCanary}}",
                "shipToContact": "{{CustomerNameCanary}}",
                "sellToAddressLine1": "{{AddressCanary}}",
                "phoneNumber": "{{PhoneCanary}}",
                "email": "{{EmailCanary}}",
                "salesperson": "{{CustomerNameCanary}}",
                "currencyCode": "EUR",
                "totalAmountExcludingTax": {{total}},
                "totalTaxAmount": 237.60,
                "totalAmountIncludingTax": 1488.10,
                "fullyShipped": false,
                "status": "Open",
                "lastModifiedDateTime": "{{stamp}}"
              }
              """,
            nextLink);
    }

    public static string LedgerBody(Guid? id = null, string? stamp = null, string? nextLink = null)
    {
        stamp ??= RecentText;
        return Body(
            $$"""
              {
                "id": "{{(id ?? LedgerId):D}}",
                "entryNumber": 4711,
                "itemNumber": "{{ItemNumberCanary}}",
                "postingDate": "2026-02-28",
                "entryType": "Positive_x0020_Adjmt_x002E_",
                "documentNumber": "{{DocumentNumberCanary}}",
                "documentType": "_x0020_",
                "sourceType": "_x0020_",
                "sourceNumber": "{{CustomerNumberCanary}}",
                "description": "{{DescriptionCanary}}",
                "quantity": 12.000,
                "costAmountActual": 480.00,
                "salesAmountActual": 0,
                "lastModifiedDateTime": "{{stamp}}"
              }
              """,
            nextLink);
    }

    /// <summary>A page of N rows sharing ONE timestamp — the equal-cohort case.</summary>
    public static string CohortBody(IEnumerable<Guid> ids, string stamp, string? nextLink = null)
        => Body(string.Join(",\n", ids.Select(id =>
            $$"""
              {
                "id": "{{id:D}}",
                "number": "{{OrderNumberCanary}}",
                "currencyCode": "EUR",
                "totalAmountExcludingTax": 10,
                "totalTaxAmount": 0,
                "totalAmountIncludingTax": 10,
                "fullyShipped": false,
                "status": "Open",
                "lastModifiedDateTime": "{{stamp}}"
              }
              """)), nextLink);

    public static string EmptyBody(string? nextLink = null) => Body(null, nextLink);

    public static string Body(string? rows, string? nextLink = null)
    {
        var next = nextLink is null ? string.Empty : $",\n  \"@odata.nextLink\": \"{nextLink}\"";
        return $"{{\n  \"@odata.context\": \"ctx\",\n  \"value\": [{rows}]{next}\n}}";
    }

    public static readonly string[] PiiCanaries =
    [
        CustomerNameCanary, EmailCanary, PhoneCanary, AddressCanary, DescriptionCanary,
    ];
}

/// <summary>
/// A full in-memory implementation of the S3 sync store: it RECORDS every call and enforces the real
/// compare-and-set semantics, so a test can prove ordering, contention and terminality without a
/// database and without a mock that agrees with whatever the caller expected.
/// </summary>
public sealed class RecordingSyncStateRepository : IConnectorSyncStateRepository
{
    public sealed record ClaimRow(string Key, string Status, Guid Token, string? FailureClass, Guid RunId);

    private readonly Dictionary<string, ClaimRow> _claims = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (DateTimeOffset Watermark, string? Tie, long Version)> _checkpoints =
        new(StringComparer.Ordinal);

    public List<(Guid RunId, ConnectorSyncTrigger Trigger, long Revision)> Runs { get; } = [];
    public List<(Guid RunId, ConnectorRunStatus Status, ConnectorRunCounters Counters, string? Error)> Completions { get; } = [];
    public List<(string StreamKey, long ExpectedVersion, DateTimeOffset Watermark, string? Tie)> Advances { get; } = [];
    public List<string> Acquisitions { get; } = [];
    public List<string> Dispatched { get; } = [];
    public List<(string Key, ConnectorClaimFailureClass Class)> Failed { get; } = [];
    public List<string> CheckpointReads { get; } = [];

    /// <summary>Seed an existing checkpoint, as a previous run would have left it.</summary>
    public void SeedCheckpoint(string streamKey, DateTimeOffset watermark, long version = 1)
        => _checkpoints[streamKey] = (watermark, null, version);

    public (DateTimeOffset Watermark, string? Tie, long Version)? Checkpoint(string streamKey)
        => _checkpoints.TryGetValue(streamKey, out var row) ? row : null;

    public void SeedClaim(string key, string status, ConnectorClaimFailureClass? failureClass = null)
        => _claims[key] = new ClaimRow(
            key, status, Guid.NewGuid(),
            failureClass is null ? null : failureClass.Value.ToString().ToLowerInvariant(), Guid.NewGuid());

    /// <summary>Force the NEXT acquisition of this key to report another run's live ownership.</summary>
    public HashSet<string> InFlightKeys { get; } = new(StringComparer.Ordinal);

    public Exception? FailBeginRunWith { get; set; }
    public Exception? FailAcquireWith { get; set; }
    public Exception? FailCompleteWith { get; set; }
    public bool RefuseCheckpointAdvance { get; set; }
    public bool RefuseMarkDispatched { get; set; }

    public Task<Guid> BeginRunAsync(
        string organizationId, Guid connectorId, ConnectorSyncTrigger trigger, long configurationRevision,
        CancellationToken ct = default)
    {
        if (FailBeginRunWith is not null) throw FailBeginRunWith;
        var runId = Guid.NewGuid();
        Runs.Add((runId, trigger, configurationRevision));
        return Task.FromResult(runId);
    }

    public Task<bool> CompleteRunAsync(
        string organizationId, Guid connectorId, Guid syncRunId, ConnectorRunStatus status,
        ConnectorRunCounters counters, string? errorMessage, CancellationToken ct = default)
    {
        if (FailCompleteWith is not null) throw FailCompleteWith;
        Completions.Add((syncRunId, status, counters, errorMessage));
        return Task.FromResult(true);
    }

    public Task<ConnectorSyncCheckpoint?> GetCheckpointAsync(
        string organizationId, Guid connectorId, string streamKey, CancellationToken ct = default)
    {
        CheckpointReads.Add(streamKey);

        if (!_checkpoints.TryGetValue(streamKey, out var row)) return Task.FromResult<ConnectorSyncCheckpoint?>(null);

        return Task.FromResult<ConnectorSyncCheckpoint?>(new ConnectorSyncCheckpoint
        {
            OrganizationId = organizationId,
            ConnectorId = connectorId,
            StreamKey = streamKey,
            WatermarkAt = row.Watermark,
            TieBreakerKey = row.Tie,
            Version = row.Version,
            LastSyncRunId = Guid.NewGuid(),
            UpdatedAt = DateTimeOffset.UtcNow,
        });
    }

    public Task<bool> TryAdvanceCheckpointAsync(
        string organizationId, Guid connectorId, string streamKey, long expectedVersion,
        DateTimeOffset watermarkAt, string? tieBreakerKey, Guid syncRunId, CancellationToken ct = default)
    {
        Advances.Add((streamKey, expectedVersion, watermarkAt, tieBreakerKey));

        if (RefuseCheckpointAdvance) return Task.FromResult(false);

        var current = _checkpoints.TryGetValue(streamKey, out var row) ? row : default;
        var currentVersion = _checkpoints.ContainsKey(streamKey) ? current.Version : 0;

        if (currentVersion != expectedVersion) return Task.FromResult(false);
        if (_checkpoints.ContainsKey(streamKey) && watermarkAt < current.Watermark) return Task.FromResult(false);

        _checkpoints[streamKey] = (watermarkAt, tieBreakerKey, currentVersion + 1);
        return Task.FromResult(true);
    }

    public Task<ConnectorClaimAcquisitionResult> AcquireClaimAsync(
        string organizationId, Guid connectorId, Guid syncRunId, string idempotencyKey,
        Guid candidateClaimToken, TimeSpan staleAfter, CancellationToken ct = default)
    {
        if (FailAcquireWith is not null) throw FailAcquireWith;

        Acquisitions.Add(idempotencyKey);
        LeaseSeen = staleAfter;

        if (InFlightKeys.Contains(idempotencyKey))
            return Task.FromResult(ConnectorClaimAcquisitionResult.InFlight());

        if (_claims.TryGetValue(idempotencyKey, out var existing))
        {
            if (existing.Status == "dispatched")
                return Task.FromResult(ConnectorClaimAcquisitionResult.AlreadyDispatched());

            if (existing is { Status: "failed", FailureClass: "permanent" })
                return Task.FromResult(ConnectorClaimAcquisitionResult.PermanentlyFailed());
        }

        _claims[idempotencyKey] = new ClaimRow(idempotencyKey, "claimed", candidateClaimToken, null, syncRunId);
        return Task.FromResult(ConnectorClaimAcquisitionResult.Acquired(candidateClaimToken));
    }

    public TimeSpan? LeaseSeen { get; private set; }

    public Task<bool> MarkDispatchedAsync(
        string organizationId, Guid connectorId, string idempotencyKey, Guid claimToken,
        CancellationToken ct = default)
    {
        Dispatched.Add(idempotencyKey);

        if (RefuseMarkDispatched) return Task.FromResult(false);

        if (!_claims.TryGetValue(idempotencyKey, out var row) || row.Token != claimToken || row.Status != "claimed")
            return Task.FromResult(false);

        _claims[idempotencyKey] = row with { Status = "dispatched", FailureClass = null };
        return Task.FromResult(true);
    }

    public Task<bool> MarkFailedAsync(
        string organizationId, Guid connectorId, string idempotencyKey, Guid claimToken,
        ConnectorClaimFailureClass failureClass, CancellationToken ct = default)
    {
        Failed.Add((idempotencyKey, failureClass));

        if (!_claims.TryGetValue(idempotencyKey, out var row) || row.Token != claimToken || row.Status != "claimed")
            return Task.FromResult(false);

        _claims[idempotencyKey] = row with
        {
            Status = "failed",
            FailureClass = failureClass.ToString().ToLowerInvariant(),
        };
        return Task.FromResult(true);
    }

    public Task<ConnectorPersistedSyncRunPage> GetHistoryPageAsync(
        string organizationId, Guid connectorId, int limit, DateTimeOffset? afterStartedAt = null,
        Guid? afterSyncRunId = null, CancellationToken ct = default)
        => Task.FromResult(new ConnectorPersistedSyncRunPage
        {
            Items = HistoryRows.Take(limit).ToList(),
            HasMore = HistoryRows.Count > limit,
            NextStartedAt = null,
            NextSyncRunId = null,
        });

    public List<ConnectorPersistedSyncRun> HistoryRows { get; } = [];
}

/// <summary>Records every dispatched event and answers with a scripted outcome queue.</summary>
public sealed class RecordingRawEventDispatcher : IConnectorRawEventDispatcher
{
    private readonly Queue<ConnectorDispatchResult> _results = new();

    public List<ConnectorRawEvent> Events { get; } = [];
    public List<string> Bodies { get; } = [];

    /// <summary>The provenance each dispatch was made under, index-aligned with <see cref="Events"/>.</summary>
    public List<ConnectorRequestProvenance> Provenances { get; } = [];

    /// <summary>H1c-F3: the fence each dispatch carried, index-aligned with <see cref="Events"/>.</summary>
    public List<ConnectorEventTypeFence> Fences { get; } = [];
    public ConnectorDispatchResult Default { get; set; } = ConnectorDispatchResult.Accepted();
    public Exception? ThrowWith { get; set; }

    /// <summary>
    /// H1c-F3: a deterministic barrier, called after each dispatch is recorded with its zero-based index — e.g. to
    /// commit a declaration change (advance the persisted fence generation) in the middle of a run.
    /// </summary>
    public Action<int>? AfterDispatch { get; set; }

    public RecordingRawEventDispatcher Respond(params ConnectorDispatchResult[] results)
    {
        foreach (var result in results) _results.Enqueue(result);
        return this;
    }

    public Task<ConnectorDispatchResult> DispatchAsync(
        ConnectorRawEvent rawEvent, ConnectorEventTypeFence fence, ConnectorRequestProvenance provenance,
        CancellationToken ct = default)
    {
        if (ThrowWith is not null) throw ThrowWith;

        ct.ThrowIfCancellationRequested();
        Events.Add(rawEvent);
        Provenances.Add(provenance);
        Fences.Add(fence);

        // The serialized payload is what the ingest boundary hashes, so tests compare THESE bytes.
        Bodies.Add(rawEvent.Payload.ToJsonString(new JsonSerializerOptions(JsonSerializerDefaults.Web)));

        var result = _results.Count > 0 ? _results.Dequeue() : Default;
        AfterDispatch?.Invoke(Events.Count - 1);
        return Task.FromResult(result);
    }
}

/// <summary>A delay that never sleeps but records exactly what was asked for.</summary>
public sealed class RecordingDelay : IBusinessCentralDelay
{
    public List<TimeSpan> Waits { get; } = [];

    public Task WaitAsync(TimeSpan delay, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        Waits.Add(delay);
        return Task.CompletedTask;
    }
}

/// <summary>Records every health observation, with its kind, so "at most one" is provable.</summary>
public sealed class RecordingHealthWriter : IConnectorHealthWriter
{
    public List<string> Observations { get; } = [];

    public Task<bool> RecordSourceReachableAsync(string o, Guid c, CancellationToken ct = default)
    {
        Observations.Add("reachable");
        return Task.FromResult(true);
    }

    public Task<bool> RecordSourceUnreachableAsync(string o, Guid c, string m, CancellationToken ct = default)
    {
        Observations.Add("unreachable");
        return Task.FromResult(true);
    }

    public Task<bool> RecordConfigurationFaultAsync(string o, Guid c, string m, CancellationToken ct = default)
    {
        Observations.Add("configuration_fault");
        return Task.FromResult(true);
    }

    public Task<bool> RecordSuccessfulSyncAsync(string o, Guid c, CancellationToken ct = default)
    {
        Observations.Add("successful_sync");
        return Task.FromResult(true);
    }
}

/// <summary>
/// A factory that serves ANY client name over one recording handler, for boundaries that are not the
/// Business Central vendor clients (which have their own guarded factory).
/// </summary>
public sealed class PlainClientFactory(RecordingHttpHandler handler) : IHttpClientFactory
{
    public RecordingHttpHandler Handler { get; } = handler;

    public HttpClient CreateClient(string name) => new(Handler, disposeHandler: false);
}
