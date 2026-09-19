using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using OrqentraApi.Connectors.Framework;
using OrqentraApi.Connectors.Framework.Execution;
using OrqentraApi.Connectors.Odoo;
using OrqentraApi.Connectors.Odoo.Adapters;
using OrqentraApi.Connectors.Odoo.Outbound;
using OrqentraApi.Secrets;
using OrqentraApi.Tests.Events;

namespace OrqentraApi.Tests.Connectors;

/// <summary>
/// ITEM 11, O2b — AN OPERATION BUDGET BOUNDS WORK ALREADY IN FLIGHT, not only work not yet started.
///
/// O1 checks its 10-minute model budget BETWEEN pages and discovery had no budget at all, so a source that
/// answered slowly — or an ingest that stopped answering — could run either operation far past the time it was
/// given: the check simply never came round again. Both budgets are now TOKENS as well as checks, linked to the
/// caller's, so every exchange underneath is bounded by min(its category deadline, what is left of the budget).
///
/// WHOSE TOKEN FIRED DECIDES WHAT IT MEANS, and these tests separate the three cases that look identical in a
/// stack trace: the caller went away (propagates), Orqentra's own budget ended (partial, with fixed text, no
/// source blamed) and one exchange timed out (that call failed, the operation continues).
///
/// Every test is wrapped in a safety window that FAILS rather than letting the suite hang, because the
/// regression these guard against is precisely "it never comes back".
/// </summary>
public sealed class OdooOperationBudgetTests
{
    private const string OrgId = "0f2b0000-0000-4000-8000-00000000000b";
    private static readonly Guid ConnectorId = Guid.Parse("0f2b0000-0000-4000-8000-0000000000c1");
    private static readonly TimeSpan SafetyWindow = TimeSpan.FromSeconds(20);

    // ── DISCOVERY: the operation budget ───────────────────────────────────────

    [Fact]
    public async Task AWalkThatOutlastsItsBudget_IsPartial_AndOmitsTheModelsItNeverAttempted()
    {
        var client = new PacedDiscoveryClient { PerModel = TimeSpan.FromMilliseconds(40) };
        var snapshots = new InMemoryOdooDiscoveryRepository();

        var snapshot = await WithinWindow(() => RunDiscoveryAsync(
            client, snapshots, TimeSpan.FromMilliseconds(400)));

        snapshot.Status.Should().Be("partial");
        snapshot.Error.Should().Be(OdooTransportMessages.DiscoveryBudgetExhausted);

        var models = snapshot.SyncPlan!.Domains.SelectMany(d => d.Models).ToList();
        models.Should().NotBeEmpty("what the walk did read is real and is kept");
        models.Should().HaveCount(client.Calls,
            "a model that was never attempted is OMITTED, never recorded as unavailable");
        models.Should().OnlyContain(m => m.Available && m.Accessible,
            "the budget is Orqentra's own limit and must never be reported as a source refusal");
    }

    [Fact]
    public async Task NoModelIsStartedAfterTheBudgetHasGone()
    {
        var client = new PacedDiscoveryClient { PerModel = TimeSpan.FromMilliseconds(40) };

        await WithinWindow(() => RunDiscoveryAsync(
            client, new InMemoryOdooDiscoveryRepository(), TimeSpan.FromMilliseconds(400)));

        var before = client.Calls;
        await Task.Delay(300);
        client.Calls.Should().Be(before, "the walk stopped; nothing is still dialling out");
        client.Calls.Should().BeLessThan(46, "the full catalogue cannot have been walked inside the budget");
    }

    [Fact]
    public async Task ASingleSlowModel_IsEndedByWhatIsLeftOfTheBudget_NotAllowedToRunOn()
    {
        // ONE model that answers far slower than the whole budget. The per-call deadline is not what bounds
        // this — the remaining budget is — which is the clamp min(category deadline, remaining budget).
        var client = new PacedDiscoveryClient { PerModel = TimeSpan.FromSeconds(8) };

        var started = System.Diagnostics.Stopwatch.StartNew();
        var snapshot = await WithinWindow(() => RunDiscoveryAsync(
            client, new InMemoryOdooDiscoveryRepository(), TimeSpan.FromMilliseconds(300)));
        started.Stop();

        started.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(4),
            "the model's call had to end when the budget did, not when the model felt like answering");
        snapshot.Status.Should().Be("partial");
        client.Calls.Should().Be(0, "no model completed, so none is recorded at all");
    }

    [Fact]
    public async Task ABudgetedWalk_IsStillPersisted()
    {
        var snapshots = new InMemoryOdooDiscoveryRepository();

        await WithinWindow(() => RunDiscoveryAsync(
            new PacedDiscoveryClient { PerModel = TimeSpan.FromMilliseconds(40) },
            snapshots, TimeSpan.FromMilliseconds(400)));

        // The database write keeps the CALLER's token, so the budget cannot throw the walk away.
        var stored = await snapshots.GetLatestSnapshotAsync(OrgId, ConnectorId);
        stored.Should().NotBeNull();
        stored!.Status.Should().Be("partial");
    }

    [Fact]
    public async Task AWalkThatFinishesInsideItsBudget_IsStillASuccess()
    {
        var snapshot = await WithinWindow(() => RunDiscoveryAsync(
            new PacedDiscoveryClient(), new InMemoryOdooDiscoveryRepository(), TimeSpan.FromMinutes(5)));

        snapshot.Status.Should().Be("success");
        snapshot.Error.Should().BeNull();
    }

    [Fact]
    public async Task ACallerWhoGoesAway_IsNotADiscoveryOutcome_AndPersistsNothing()
    {
        var client = new PacedDiscoveryClient { PerModel = TimeSpan.FromMilliseconds(40) };
        var snapshots = new InMemoryOdooDiscoveryRepository();
        using var caller = new CancellationTokenSource(TimeSpan.FromMilliseconds(200));

        var act = async () => await RunDiscoveryAsync(
            client, snapshots, TimeSpan.FromMinutes(5), caller.Token);

        await WithinWindow(async () =>
        {
            await act.Should().ThrowAsync<OperationCanceledException>(
                "a cancelled caller gets no snapshot at all — partial would be a claim about Odoo");
            return 0;
        });

        // The BUDGET persists what it read; a CANCELLED CALLER does not. The two must not be conflated.
        var stored = await snapshots.GetLatestSnapshotAsync(OrgId, ConnectorId);
        stored.Should().BeNull("nobody asked for this walk any more, so nothing of it is written");
    }

    // ── SYNC: the model budget, extended over work in flight ──────────────────

    [Fact]
    public async Task AStalledProbe_CannotOutliveTheModelBudget()
    {
        var source = new StallingSource { StallFrom = 1 };
        var rig = new BudgetRig { Source = source, ModelBudget = TimeSpan.FromMilliseconds(300) };

        var outcome = await WithinWindow(() => rig.RunAsync());

        outcome.Models.Should().ContainSingle()
            .Which.Status.Should().Be("failed", "nothing could be read, so the model made no progress");
        outcome.Warnings.Should().Contain(w => w.Contains("time budget"));
    }

    [Fact]
    public async Task AStalledPageRead_EndsTheModelAsPartialSuccess_NotAsASourceFailure()
    {
        // The probe answers; the first page then never does.
        var source = new StallingSource { StallFrom = 2 };
        var rig = new BudgetRig { Source = source, ModelBudget = TimeSpan.FromMilliseconds(300) };

        var outcome = await WithinWindow(() => rig.RunAsync());

        outcome.Models.Should().ContainSingle().Which.Status.Should().Be("partial_success");
        outcome.Warnings.Should().Contain(w => w.Contains("time budget"));
    }

    [Fact]
    public async Task AStalledIngestDispatch_CannotOutliveTheModelBudget()
    {
        var source = new StatefulOdooSource();
        source.Put("sale.order", 1, StatefulOdooSource.Utc("2030-01-01 09:00:00"));

        var rig = new BudgetRig
        {
            Source      = source,
            ModelBudget = TimeSpan.FromMilliseconds(400),
            // A dispatch deadline far longer than the budget: only the budget can end this run.
            Deadlines   = OdooHttpDeadlines.Default with { Ingest = TimeSpan.FromMinutes(5) },
            IngestStalls = true,
        };

        var outcome = await WithinWindow(() => rig.RunAsync());

        outcome.Models.Should().ContainSingle().Which.Status.Should().Be("partial_success");
        outcome.TotalDispatched.Should().Be(0);

        // AMBIGUOUS DELIVERY IS NEVER MARKED FAILED: the claim stays owned for lease recovery.
        var claim = await rig.History.GetSyncedRecordClaimStateAsync(OrgId, ConnectorId, rig.KeyFor(1));
        claim.Should().Be(OdooClaimState.Claimed);
    }

    [Fact]
    public async Task ADispatchThatTimesOutOnItsOwn_LeavesTheClaimOwned_BecauseDeliveryIsAmBiguous()
    {
        // A DEADLINE MEANS NO ANSWER ARRIVED, NOT THAT NOTHING WAS DELIVERED. Ingest answers 202 once it has
        // enqueued, so a slow answer and a lost one look identical from here; downstream suppression is a
        // one-hour Redis window, not an exactly-once guarantee. O1a's rule therefore applies: a fenced claim is
        // never marked on a guess.
        var source = new StatefulOdooSource();
        source.Put("sale.order", 1, StatefulOdooSource.Utc("2030-01-01 09:00:00"));

        var rig = new BudgetRig
        {
            Source       = source,
            ModelBudget  = TimeSpan.FromMinutes(10),
            Deadlines    = OdooHttpDeadlines.Default with { Ingest = TimeSpan.FromMilliseconds(200) },
            IngestStalls = true,
        };

        var outcome = await WithinWindow(() => rig.RunAsync());

        var model = outcome.Models.Should().ContainSingle().Subject;
        model.FailedRecords.Should().Be(1, "it is not confirmed delivered, so it is not counted as dispatched");
        model.Status.Should().Be("failed");

        var claim = await rig.History.GetSyncedRecordClaimStateAsync(OrgId, ConnectorId, rig.KeyFor(1));
        claim.Should().Be(OdooClaimState.Claimed,
            "the lease recovers an ambiguous dispatch; marking it failed would invite an immediate replay");
    }

    [Fact]
    public async Task ADispatchThatCouldNotConnect_IsMarkedFailed_BecauseDeliveryWasImpossible()
    {
        // The other side of the same boundary: a connect-phase failure happens before one request byte can be
        // written. Nothing was delivered and we KNOW it, so the record is released for the very next run
        // instead of waiting out a fifteen-minute lease — which is exactly the "ingest is down" shape.
        var source = new StatefulOdooSource();
        source.Put("sale.order", 1, StatefulOdooSource.Utc("2030-01-01 09:00:00"));

        var rig = new BudgetRig { Source = source, IngestRefusesToConnect = true };

        var outcome = await WithinWindow(() => rig.RunAsync());

        outcome.Models.Should().ContainSingle().Which.FailedRecords.Should().Be(1);

        var claim = await rig.History.GetSyncedRecordClaimStateAsync(OrgId, ConnectorId, rig.KeyFor(1));
        claim.Should().Be(OdooClaimState.Failed);
    }

    [Fact]
    public async Task ABudgetThatExpiresBeforeADispatchStarts_ReleasesThatRecordsClaim()
    {
        // Row 1 is dispatched while the budget quietly runs out; row 2 is therefore reached with the budget
        // already gone and is never sent at all. A record nobody tried to send must not hold its claim.
        var source = new StatefulOdooSource();
        source.Put("sale.order", 1, StatefulOdooSource.Utc("2030-01-01 09:00:00"));
        source.Put("sale.order", 2, StatefulOdooSource.Utc("2030-01-01 09:00:01"));

        var rig = new BudgetRig
        {
            Source      = source,
            ModelBudget = TimeSpan.FromMilliseconds(250),
            // The first dispatch deliberately ignores the token and outlives the budget; the second is never
            // started, because the budget has gone by the time it is reached.
            SlowFirstDispatch = TimeSpan.FromMilliseconds(600),
        };

        var outcome = await WithinWindow(() => rig.RunAsync());

        outcome.Models.Should().ContainSingle().Which.Status.Should().Be("partial_success");

        var dispatched = await rig.History.GetSyncedRecordClaimStateAsync(OrgId, ConnectorId, rig.KeyFor(1));
        var unstarted  = await rig.History.GetSyncedRecordClaimStateAsync(OrgId, ConnectorId, rig.KeyFor(2));

        dispatched.Should().Be(OdooClaimState.Dispatched);
        unstarted.Should().Be(OdooClaimState.Failed,
            "nothing was sent for it, so the next run must be able to claim it at once");
    }

    // ── BACKFILL: the same budget, over a republish ───────────────────────────

    [Fact]
    public async Task ABackfillDispatchThatStalls_CannotOutliveTheModelBudget()
    {
        var rig = new BackfillBudgetRig
        {
            ModelBudget  = TimeSpan.FromMilliseconds(400),
            Deadlines    = OdooHttpDeadlines.Default with { Ingest = TimeSpan.FromMinutes(5) },
            IngestStalls = true,
        };

        var result = await WithinWindow(() => rig.RunAsync());

        result.Status.Should().Be("partial_success");
        result.Models.Should().ContainSingle().Which.Status.Should().Be("partial_success");
        result.Warnings.Should().Contain(w => w.Contains("time budget"));
        result.TotalEventsRepublished.Should().Be(0);
    }

    [Fact]
    public async Task ABackfillDispatchThatTimesOutOnItsOwn_IsAFailedRecord_WithFixedText()
    {
        var rig = new BackfillBudgetRig
        {
            ModelBudget  = TimeSpan.FromMinutes(10),
            Deadlines    = OdooHttpDeadlines.Default with { Ingest = TimeSpan.FromMilliseconds(200) },
            IngestStalls = true,
        };

        var result = await WithinWindow(() => rig.RunAsync());

        var model = result.Models.Should().ContainSingle().Subject;
        model.FailedRecords.Should().Be(1);
        model.Error.Should().Contain(OdooTransportMessages.IngestTimedOut);
        model.Error.Should().NotContain("odoo.example.com").And.NotContain("ingest.invalid");
    }

    // ── helpers ───────────────────────────────────────────────────────────────

    private static async Task<OdooDiscoverySnapshot> RunDiscoveryAsync(
        IOdooApiClient client, IOdooDiscoveryRepository snapshots, TimeSpan budget,
        CancellationToken ct = default)
    {
        var secrets = new InMemorySecretStore();
        var reference = CredentialReference.Create("development", Guid.Parse(OrgId), ConnectorId);
        await secrets.StoreSecretAsync(reference, "api_key", "fixture-not-a-real-credential");

        var executor = new OdooDiscoveryExecutor(
            secrets, new FixedClientFactory(client), snapshots,
            NullLogger<OdooDiscoveryExecutor>.Instance,
            OdooHttpDeadlines.Default with { DiscoveryOperation = budget });

        return await executor.ExecuteAsync(
            ConnectorExecutionContext.ForOrganization(OrgId, ConnectorId),
            new OdooRuntimeConfiguration
            {
                Scope                 = OdooConfigurationScope.Generic,
                Url                   = "https://odoo.example.com",
                Database              = "db",
                Username              = "user",
                ApiMode               = OdooApiMode.XmlRpc,
                CredentialReference   = reference,
                ConfigurationRevision = 5,
            },
            default,
            ct);
    }

    /// <summary>Runs work that must END — the window FAILS the test instead of letting the suite hang.</summary>
    private static async Task<T> WithinWindow<T>(Func<Task<T>> work)
    {
        var task = work();
        var finished = await Task.WhenAny(task, Task.Delay(SafetyWindow));
        finished.Should().BeSameAs(task, "the operation must end at its own budget rather than hang");
        return await task;
    }

    /// <summary>One sync run with the budget, the deadlines and the ingest behaviour under test.</summary>
    private sealed class BudgetRig
    {
        public required IOdooApiClient Source { get; init; }
        public TimeSpan ModelBudget { get; init; } = TimeSpan.FromMinutes(10);
        public OdooHttpDeadlines Deadlines { get; init; } = OdooHttpDeadlines.Default;
        public bool IngestStalls { get; init; }
        public bool IngestRefusesToConnect { get; init; }
        public TimeSpan? SlowFirstDispatch { get; init; }

        public InMemoryOdooSyncHistoryRepository History { get; } = new();

        public Task<MultiModelSyncOutcome> RunAsync(CancellationToken ct = default)
        {
            if (IngestRefusesToConnect)
            {
                return Run(new RefusingIngest());
            }

            var ingest = new RecordingIngest();
            if (IngestStalls) ingest.DuringSend = (_, token) => Task.Delay(Timeout.Infinite, token);
            if (SlowFirstDispatch is { } slow)
            {
                var calls = 0;
                // Deliberately does NOT observe the token: this dispatch completes, and the budget expires
                // underneath it, which is the only way to reach the next record with the budget already gone.
                ingest.DuringSend = (_, _) =>
                    Interlocked.Increment(ref calls) == 1 ? Task.Delay(slow) : Task.CompletedTask;
            }

            return Run(ingest);

            Task<MultiModelSyncOutcome> Run(IHttpClientFactory clients) => new OdooModelSyncOrchestrator(
                    History, new FixedDiscovery(null), clients, new ConfigurationBuilder().Build(),
                    NullLogger<OdooModelSyncOrchestrator>.Instance, TimeProvider.System,
                    OdooScanLimits.Default with { ModelTimeBudget = ModelBudget },
                    Deadlines, OdooResponseLimits.Default)
                .RunAsync(Guid.NewGuid(), ConnectorId, OrgId, Source, 7, "fixture-key", "db",
                    null, null, "http://ingest.invalid", ct);
        }

        public string KeyFor(int id) => OdooBudgetKeys.For(OrgId, ConnectorId, Source, id);
    }

    /// <summary>One force_republish backfill of a single record, with the budget and deadlines under test.</summary>
    private sealed class BackfillBudgetRig
    {
        public TimeSpan ModelBudget { get; init; } = TimeSpan.FromMinutes(10);
        public OdooHttpDeadlines Deadlines { get; init; } = OdooHttpDeadlines.Default;
        public bool IngestStalls { get; init; }

        public async Task<OdooBackfillResult> RunAsync()
        {
            var source = new StatefulOdooSource();
            source.Put("sale.order", 1, StatefulOdooSource.Utc("2030-01-01 09:00:00"));

            var secrets = new InMemorySecretStore();
            var reference = CredentialReference.Create("development", Guid.Parse(OrgId), ConnectorId);
            await secrets.StoreSecretAsync(reference, "api_key", "fixture-not-a-real-credential");

            var ingest = new RecordingIngest();
            if (IngestStalls) ingest.DuringSend = (_, token) => Task.Delay(Timeout.Infinite, token);

            var executor = new OdooBackfillExecutor(
                secrets, new FixedClientFactory(source), new InMemoryOdooSyncHistoryRepository(),
                new InMemoryEventRepository(), ingest, new ConfigurationBuilder().Build(),
                NullLogger<OdooBackfillExecutor>.Instance, TimeProvider.System,
                OdooScanLimits.Default with { ModelTimeBudget = ModelBudget },
                Deadlines, OdooResponseLimits.Default);

            return await executor.ExecuteAsync(
                ConnectorExecutionContext.ForOrganization(OrgId, ConnectorId),
                new OdooRuntimeConfiguration
                {
                    Scope                 = OdooConfigurationScope.Generic,
                    Url                   = "https://odoo.example.com",
                    Database              = "db",
                    Username              = "user",
                    ApiMode               = OdooApiMode.XmlRpc,
                    CredentialReference   = reference,
                    ConfigurationRevision = 5,
                },
                new OdooBackfillExecution
                {
                    Mode   = ConnectorBackfillMode.ForceRepublish,
                    DryRun = false,
                    Plan   = new OdooBackfillPlan
                    {
                        Models   = ["sale.order"],
                        Warnings = [],
                        AvailableFieldsByModel =
                            new Dictionary<string, IReadOnlySet<string>>(StringComparer.Ordinal),
                    },
                });
        }
    }
}

/// <summary>An ingest that never completes a connection — the typed error .NET raises before any byte is sent.</summary>
file sealed class RefusingIngest : IHttpClientFactory
{
    public HttpClient CreateClient(string name) => new(new Handler());

    private sealed class Handler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct)
            => throw new HttpRequestException(HttpRequestError.ConnectionError, "connection refused");
    }
}

/// <summary>The idempotency key the orchestrator computes, recomputed the same way for assertions.</summary>
file static class OdooBudgetKeys
{
    public static string For(string organizationId, Guid connectorId, IOdooApiClient source, int id)
    {
        var stateful = (StatefulOdooSource)source;
        OdooAdapterRegistry.TryGet("sale.order", out var adapter);
        var mapped = adapter!.MapRecord(stateful.Get("sale.order", id), connectorId.ToString(), organizationId, null, null)!;
        var input = $"{organizationId}:{connectorId}:odoo:sale.order:{mapped.RecordId}:{mapped.EventType}:{mapped.WriteDate}";
        return Convert.ToHexString(
            System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(input)))
            .ToLowerInvariant();
    }
}

/// <summary>
/// A source that answers the first <c>StallFrom - 1</c> reads and then never answers again — the shape a slow
/// Odoo instance takes once it stops making progress.
/// </summary>
file sealed class StallingSource : IOdooApiClient
{
    private int _calls;

    /// <summary>The 1-based call number from which every read stalls until its token says otherwise.</summary>
    public required int StallFrom { get; init; }

    public string ApiMode => OdooApiMode.XmlRpc;

    public Task<OdooAuthResult> AuthenticateAsync(string db, string username, string apiKey, CancellationToken ct = default)
        => Task.FromResult(new OdooAuthResult(true, 7, "17.0", null));

    public Task<IReadOnlySet<string>> GetAvailableFieldsAsync(
        string db, int uid, string apiKey, string model, CancellationToken ct = default)
        => Task.FromResult<IReadOnlySet<string>>(new HashSet<string>(StringComparer.Ordinal));

    public Task<OdooContextInfo> GetContextInfoAsync(string db, int uid, string apiKey, CancellationToken ct = default)
        => Task.FromResult(new OdooContextInfo(null, null, null));

    public Task<ModelDiscoveryInfo> DiscoverModelAsync(
        string db, int uid, string apiKey, string model, CancellationToken ct = default)
        => throw new NotSupportedException("this source is only used for sync");

    public Task<OdooFetchResult> FetchSaleOrdersAsync(
        string db, int uid, string apiKey, IReadOnlyList<string> fields, int limit = 20, CancellationToken ct = default)
        => throw new NotSupportedException("paged sync never calls this");

    public async Task<OdooFetchRecordsResult> FetchRecordsAsync(
        string db, int uid, string apiKey, string model,
        IReadOnlyList<object[]>? domain, IReadOnlyList<string> fields,
        int limit, string order, CancellationToken ct = default)
    {
        var call = Interlocked.Increment(ref _calls);
        if (call >= StallFrom)
        {
            await Task.Delay(Timeout.Infinite, ct);
            throw new InvalidOperationException("unreachable");
        }

        // The probe: one row, so the window has a cutoff and the scan proceeds to a page.
        return new OdooFetchRecordsResult(true,
        [
            new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["id"] = 1,
                ["write_date"] = "2030-01-01 09:00:00",
            },
        ], null);
    }
}

/// <summary>Discovers every model, taking <see cref="PerModel"/> over each one, and counts what it was asked.</summary>
file sealed class PacedDiscoveryClient : IOdooApiClient
{
    private int _calls;

    public TimeSpan PerModel { get; init; } = TimeSpan.Zero;

    public int Calls => Volatile.Read(ref _calls);

    public string ApiMode => OdooApiMode.XmlRpc;

    public Task<OdooAuthResult> AuthenticateAsync(string db, string username, string apiKey, CancellationToken ct = default)
        => Task.FromResult(new OdooAuthResult(true, 7, "17.0", null));

    public Task<OdooContextInfo> GetContextInfoAsync(string db, int uid, string apiKey, CancellationToken ct = default)
        => Task.FromResult(new OdooContextInfo("Europe/Beirut", "en_US", "Acme"));

    public Task<IReadOnlySet<string>> GetAvailableFieldsAsync(
        string db, int uid, string apiKey, string model, CancellationToken ct = default)
        => Task.FromResult<IReadOnlySet<string>>(new HashSet<string>(StringComparer.Ordinal));

    public async Task<ModelDiscoveryInfo> DiscoverModelAsync(
        string db, int uid, string apiKey, string model, CancellationToken ct = default)
    {
        if (PerModel > TimeSpan.Zero) await Task.Delay(PerModel, ct);
        Interlocked.Increment(ref _calls);

        return new ModelDiscoveryInfo(model, true, true, new HashSet<string>(StringComparer.Ordinal)
        {
            "id", "name", "state", "date_order", "partner_id", "amount_total", "email", "tz",
            "symbol", "code", "sequence", "move_type", "body", "res_model", "res_id",
            "message_type", "order_id", "product_id", "price_unit", "product_uom_qty",
            "expected_revenue", "stage_id",
        }, null);
    }

    public Task<OdooFetchResult> FetchSaleOrdersAsync(
        string db, int uid, string apiKey, IReadOnlyList<string> fields, int limit = 20, CancellationToken ct = default)
        => throw new NotSupportedException("discovery never fetches records");

    public Task<OdooFetchRecordsResult> FetchRecordsAsync(
        string db, int uid, string apiKey, string model,
        IReadOnlyList<object[]>? domain, IReadOnlyList<string> fields,
        int limit, string order, CancellationToken ct = default)
        => throw new NotSupportedException("discovery never fetches records");
}
