using System.Net;
using FluentAssertions;
using Microsoft.AspNetCore.WebUtilities;
using OrqentraApi.Connectors.Dynamics365BusinessCentral;
using OrqentraApi.Connectors.Framework;
using OrqentraApi.Connectors.Framework.Dispatch;
using OrqentraApi.Connectors.Framework.Persistence;
using OrqentraApi.Secrets;
using static OrqentraApi.Tests.Connectors.Dynamics365BusinessCentral.BusinessCentralSyncFixtures;
using static OrqentraApi.Tests.Connectors.Dynamics365BusinessCentral.BusinessCentralS2Fixtures;

namespace OrqentraApi.Tests.Connectors.Dynamics365BusinessCentral;

/// <summary>
/// Business Central S5 — the sync executor, with the REAL token and API clients over a scripted
/// Microsoft, the real claim/checkpoint semantics in memory, and a recording ingest boundary.
///
/// THE CONTRACT UNDER TEST: one secret, one token, a bounded window per enabled stream; a claim before
/// every dispatch and a mark after it; a checkpoint that moves only across a contiguous TERMINAL prefix
/// and only to an OBSERVED row's timestamp; zero rows moving nothing; and a run status chosen by one
/// policy rather than by whichever branch ran last.
/// </summary>
[Collection(OrqentraApi.Tests.Connectors.WallClockTimingCollection.Name)]
public sealed class BusinessCentralSyncExecutorTests
{
    private const string Org = "0bc90000-0000-4000-8000-0000000000a1";
    private static readonly Guid Connector = Guid.Parse("0bc90000-0000-4000-8000-000000000001");
    private const long AdmittedRevision = 11;

    private sealed record Rig(
        BusinessCentralSyncExecutor Executor,
        RecordingHttpHandler Http,
        RecordingSyncStateRepository Store,
        RecordingRawEventDispatcher Ingest,
        RecordingHealthWriter Health,
        List<string> Logs)
    {
        public List<HttpRequestMessage> Gets => Http.Requests.Where(r => r.Method == HttpMethod.Get).ToList();
        public int TokenRequests => Http.Requests.Count(r => r.Method == HttpMethod.Post);
    }

    private static CredentialReference Reference()
        => CredentialReference.Create("development", Guid.Parse(Org), Connector);

    private static BusinessCentralRuntimeConfiguration Configuration(
        bool sales = true, bool ledger = true, int lookbackDays = 30) => new()
    {
        OrganizationId = Org,
        ConnectorId = Connector,
        EntraTenantId = TenantId,
        ClientId = BusinessCentralS2Fixtures.ClientId,
        EnvironmentName = BusinessCentralS2Fixtures.EnvironmentName,
        CompanyId = BusinessCentralS2Fixtures.CompanyId,
        SyncSalesOrders = sales,
        SyncInventoryLedgerEntries = ledger,
        InitialLookbackDays = lookbackDays,
        CredentialReference = Reference(),
        ConfigurationRevision = AdmittedRevision,
    };

    private static Rig Build(
        bool withSecret = true,
        ISecretStore? store = null,
        BusinessCentralSyncLimits? limits = null,
        RecordingSyncStateRepository? syncStore = null,
        RecordingRawEventDispatcher? ingest = null)
    {
        var inner = new InMemorySecretStore();
        if (withSecret)
        {
            inner.StoreSecretAsync(Reference(), BusinessCentralConfigurationProvider.Keys.ClientSecret, ClientSecret)
                .GetAwaiter().GetResult();
        }

        var logs = new List<string>();
        var http = new RecordingHttpHandler();
        var factory = new BusinessCentralClientFactory(http);
        var deadlines = BusinessCentralHttpDeadlines.Default;
        var state = syncStore ?? new RecordingSyncStateRepository();
        var dispatcher = ingest ?? new RecordingRawEventDispatcher();
        var health = new RecordingHealthWriter();

        var executor = new BusinessCentralSyncExecutor(
            store ?? inner,
            new BusinessCentralTokenClient(factory, deadlines, new DiscoveryCapturingLogger<BusinessCentralTokenClient>(logs)),
            new BusinessCentralApiClient(factory, deadlines, new DiscoveryCapturingLogger<BusinessCentralApiClient>(logs)),
            state,
            dispatcher,
            health,
            limits ?? BusinessCentralSyncLimits.Default,
            new DiscoveryCapturingLogger<BusinessCentralSyncExecutor>(logs));

        return new Rig(executor, http, state, dispatcher, health, logs);
    }

    private static ConnectorExecutionContext Context()
        => ConnectorExecutionContext.ForOrganization(Org, connectorId: Connector);

    private static Task<ConnectorSyncOutcome> RunAsync(
        Rig rig, BusinessCentralRuntimeConfiguration? configuration = null, CancellationToken ct = default)
        => rig.Executor.ExecuteAsync(
            Context(), configuration ?? Configuration(), new ConnectorSyncRequest(), TestEventTypeFences.One, ct);

    private static void Token(RecordingHttpHandler http) => http.Respond(HttpStatusCode.OK, TokenSuccessBody());

    // ── The happy path ────────────────────────────────────────────────────────

    [Fact]
    public async Task ASuccessfulSync_ReadsOneSecret_OneToken_OnePagePerStream_AndDispatchesEachRecordOnce()
    {
        var rig = Build();
        Token(rig.Http);
        rig.Http.Respond(HttpStatusCode.OK, SalesOrderBody());
        rig.Http.Respond(HttpStatusCode.OK, LedgerBody());

        var outcome = await RunAsync(rig);

        outcome.Status.Should().Be(ConnectorOperationStatus.Succeeded, outcome.Message ?? "(no message)");
        outcome.RecordsFetched.Should().Be(2);
        outcome.EventsPublished.Should().Be(2);
        outcome.DuplicatesSkipped.Should().Be(0);
        outcome.FailedRecords.Should().Be(0);

        rig.TokenRequests.Should().Be(1, "one token serves every stream and page");
        rig.Gets.Should().HaveCount(2, "one page per enabled stream");
        rig.Ingest.Events.Should().HaveCount(2);
        rig.Store.Dispatched.Should().HaveCount(2, "every accepted event is marked dispatched");
        rig.Store.Completions.Should().ContainSingle()
            .Which.Status.Should().Be(ConnectorRunStatus.Success);
    }

    [Fact]
    public async Task TheRunRowIsCreatedBeforeAnySideEffect_WithTheAdmittedRevisionAndTheMintedTrigger()
    {
        var rig = Build();
        Token(rig.Http);
        rig.Http.Respond(HttpStatusCode.OK, EmptyBody());
        rig.Http.Respond(HttpStatusCode.OK, EmptyBody());

        await RunAsync(rig);

        var run = rig.Store.Runs.Should().ContainSingle().Subject;
        run.Revision.Should().Be(AdmittedRevision, "the run records the epoch the gate admitted, not what is current");
        run.Trigger.Should().Be(ConnectorSyncTrigger.Manual);
    }

    [Fact]
    public async Task ADatabaseFailureBeginningTheRun_ContactsNothing_AndLeavesNoPhantomRun()
    {
        var rig = Build();
        rig.Store.FailBeginRunWith = new InvalidOperationException("begin run failed");
        Token(rig.Http);

        var act = () => RunAsync(rig);

        await act.Should().ThrowAsync<InvalidOperationException>();
        rig.Http.CallCount.Should().Be(0, "zero Vault, zero Microsoft, zero ingest");
        rig.Store.Runs.Should().BeEmpty();
        rig.Health.Observations.Should().BeEmpty();
    }

    // ── Enabled streams ───────────────────────────────────────────────────────

    [Theory]
    [InlineData(true, false, "sales_orders", "salesOrders")]
    [InlineData(false, true, "item_ledger_entries", "itemLedgerEntries")]
    public async Task ADisabledStream_IsNeverQueried_ClaimedOrCheckpointed(
        bool sales, bool ledger, string expectedStreamKey, string expectedResource)
    {
        var rig = Build();
        Token(rig.Http);
        rig.Http.Respond(HttpStatusCode.OK, sales ? SalesOrderBody() : LedgerBody());

        await RunAsync(rig, Configuration(sales, ledger));

        rig.Gets.Should().ContainSingle()
            .Which.RequestUri!.AbsolutePath.Should().EndWith(expectedResource);
        rig.Store.CheckpointReads.Should().Equal(expectedStreamKey);
        rig.Store.Advances.Should().OnlyContain(a => a.StreamKey == expectedStreamKey);
    }

    [Fact]
    public async Task AConfigurationWithNoEnabledStream_FailsClosed_AndReachesNothing()
    {
        var rig = Build();

        var outcome = await RunAsync(rig, Configuration(sales: false, ledger: false));

        outcome.Status.Should().Be(ConnectorOperationStatus.Failed);
        outcome.Message.Should().Be(BusinessCentralSourceMessages.SyncNoStreamsEnabled);
        rig.Store.Runs.Should().BeEmpty("nothing is persisted for a configuration that cannot run");
        rig.Http.CallCount.Should().Be(0);
    }

    // ── The window, the cursor and the checkpoint ─────────────────────────────

    [Fact]
    public async Task AFirstSync_QueriesTheInitialLookbackWindow_AndCheckpointsTheObservedTimestamp()
    {
        var rig = Build();
        Token(rig.Http);
        rig.Http.Respond(HttpStatusCode.OK, SalesOrderBody(stamp: RecentText));
        rig.Http.Respond(HttpStatusCode.OK, EmptyBody());

        var before = DateTimeOffset.UtcNow;
        await RunAsync(rig, Configuration(lookbackDays: 30));

        var query = QueryHelpers.ParseQuery(rig.Gets[0].RequestUri!.Query);
        var filter = query["$filter"].ToString();

        filter.Should().Contain("lastModifiedDateTime ge ").And.Contain(" and lastModifiedDateTime le ");
        filter.Should().NotContain(" or ", "Business Central refuses OR across two fields; this design never needs it");

        var lower = DateTimeOffset.Parse(filter.Split("ge ")[1].Split(" and")[0]);
        lower.Should().BeCloseTo(before.AddDays(-30), TimeSpan.FromMinutes(1));

        var advance = rig.Store.Advances.Should().ContainSingle().Subject;
        advance.Watermark.Should().Be(Recent, "the watermark is an OBSERVED row's own timestamp");
        advance.Tie.Should().BeNull("Business Central documents no usable ordering at equal timestamps");
        advance.ExpectedVersion.Should().Be(0, "a first advance expects no row");
    }

    [Fact]
    public async Task EverySourceRequest_CarriesServerDrivenPagingAndTheReadWriteAccessIntent()
    {
        var collection = BusinessCentralSyncQueryPolicy.CollectionPath(
            BusinessCentralS2Fixtures.EnvironmentName, BusinessCentralS2Fixtures.CompanyId,
            BusinessCentralSyncStream.SalesOrders);

        var rig = Build();
        Token(rig.Http);
        rig.Http.Respond(HttpStatusCode.OK, SalesOrderBody(
            nextLink: $"https://api.businesscentral.dynamics.com{collection}?$skiptoken=p2"));
        rig.Http.Respond(HttpStatusCode.OK, EmptyBody());

        await RunAsync(rig, Configuration(sales: true, ledger: false));

        rig.Gets.Should().HaveCount(2, "the initial request and its continuation");

        foreach (var request in rig.Gets)
        {
            request.Headers.GetValues(BusinessCentralSyncQueryPolicy.PreferHeader)
                .Should().ContainSingle("server-driven paging is the documented way to bound a page")
                .Which.Should().Be("odata.maxpagesize=200");

            request.Headers.GetValues(BusinessCentralSyncQueryPolicy.DataAccessIntentHeader)
                .Should().ContainSingle(
                    "asking for the primary replica reduces read-scale-out lag exposure on EVERY " +
                    "request, continuations included; it is never a visibility guarantee")
                .Which.Should().Be("ReadWrite");
        }
    }

    [Fact]
    public async Task AnIncrementalSync_ResumesInclusivelyFromTheWatermarkMinusTheOverlap()
    {
        var rig = Build();
        var watermark = Earlier;
        rig.Store.SeedCheckpoint("sales_orders", watermark, version: 4);
        Token(rig.Http);
        rig.Http.Respond(HttpStatusCode.OK, EmptyBody());

        await RunAsync(rig, Configuration(sales: true, ledger: false));

        var filter = QueryHelpers.ParseQuery(rig.Gets[0].RequestUri!.Query)["$filter"].ToString();
        filter.Should().Contain(
            BusinessCentralSyncQueryPolicy.Instant(watermark - TimeSpan.FromMinutes(10)),
            "resume is inclusive and reconciles a bounded overlap; the cohort at the watermark is re-read");
    }

    [Fact]
    public async Task AZeroRowFirstSync_CreatesNoCheckpoint_AndIsStillACleanSuccess()
    {
        var rig = Build();
        Token(rig.Http);
        rig.Http.Respond(HttpStatusCode.OK, EmptyBody());
        rig.Http.Respond(HttpStatusCode.OK, EmptyBody());

        var outcome = await RunAsync(rig);

        outcome.Status.Should().Be(ConnectorOperationStatus.Succeeded);
        rig.Store.Advances.Should().BeEmpty(
            "a wall clock cannot attest to source completeness, so an empty scan manufactures no watermark");
        rig.Store.Checkpoint("sales_orders").Should().BeNull();
        rig.Health.Observations.Should().Contain("successful_sync");
    }

    [Fact]
    public async Task AZeroRowIncrementalSync_LeavesTheExistingCheckpointUntouched()
    {
        var rig = Build();
        var watermark = Earlier;
        rig.Store.SeedCheckpoint("sales_orders", watermark, version: 4);
        Token(rig.Http);
        rig.Http.Respond(HttpStatusCode.OK, EmptyBody());

        var outcome = await RunAsync(rig, Configuration(sales: true, ledger: false));

        outcome.Status.Should().Be(ConnectorOperationStatus.Succeeded);
        rig.Store.Advances.Should().BeEmpty();
        rig.Store.Checkpoint("sales_orders")!.Value.Version.Should().Be(4, "version and row are unchanged");
        rig.Store.Checkpoint("sales_orders")!.Value.Watermark.Should().Be(watermark);
    }

    // ── Paging, window and ordering ───────────────────────────────────────────

    [Fact]
    public async Task AnEqualTimestampCohortSpanningThreePages_IsFullyDispatched_WithoutAnyLoss()
    {
        var ids = Enumerable.Range(0, 9)
            .Select(i => Guid.Parse($"0bc5000{i}-0000-4000-8000-0000000005a1")).ToList();
        var stamp = RecentText;
        var collection = BusinessCentralSyncQueryPolicy.CollectionPath(
            BusinessCentralS2Fixtures.EnvironmentName, BusinessCentralS2Fixtures.CompanyId,
            BusinessCentralSyncStream.SalesOrders);

        var rig = Build();
        Token(rig.Http);
        rig.Http.Respond(HttpStatusCode.OK, CohortBody(ids.Take(3), stamp,
            $"https://api.businesscentral.dynamics.com{collection}?$skiptoken=p2"));
        rig.Http.Respond(HttpStatusCode.OK, CohortBody(ids.Skip(3).Take(3), stamp,
            $"https://api.businesscentral.dynamics.com{collection}?$skiptoken=p3"));
        rig.Http.Respond(HttpStatusCode.OK, CohortBody(ids.Skip(6), stamp));

        var outcome = await RunAsync(rig, Configuration(sales: true, ledger: false));

        outcome.Status.Should().Be(ConnectorOperationStatus.Succeeded);
        outcome.EventsPublished.Should().Be(9, "every member of the cohort is dispatched exactly once");
        rig.Ingest.Events.Select(e => e.SourceRaw).Distinct().Should().HaveCount(9);
        rig.Store.Advances.Should().HaveCount(3, "one advance per completed page, each to the observed T");
        rig.Store.Advances.Should().OnlyContain(a => a.Tie == null);
    }

    [Fact]
    public async Task ARowOutsideTheRequestedWindow_StopsTheStream_AndCheckpointsNothingPastIt()
    {
        var rig = Build();
        Token(rig.Http);
        // Well beyond the captured cutoff: the extraction boundary was violated.
        rig.Http.Respond(HttpStatusCode.OK, SalesOrderBody(stamp: "2099-01-01T00:00:00.0Z"));

        var outcome = await RunAsync(rig, Configuration(sales: true, ledger: false));

        outcome.Status.Should().Be(ConnectorOperationStatus.Failed);
        outcome.Message.Should().Be(BusinessCentralSourceMessages.SourceRecordOutsideWindow);
        rig.Ingest.Events.Should().BeEmpty("an out-of-window row is never claimed or dispatched");
        rig.Store.Advances.Should().BeEmpty();
        rig.Health.Observations.Should().Equal("unreachable");
    }

    [Fact]
    public async Task ATimestampThatDecreasesAcrossAPageBoundary_StopsTheStream()
    {
        var collection = BusinessCentralSyncQueryPolicy.CollectionPath(
            BusinessCentralS2Fixtures.EnvironmentName, BusinessCentralS2Fixtures.CompanyId,
            BusinessCentralSyncStream.SalesOrders);

        var rig = Build();
        Token(rig.Http);
        rig.Http.Respond(HttpStatusCode.OK, SalesOrderBody(stamp: RecentText,
            nextLink: $"https://api.businesscentral.dynamics.com{collection}?$skiptoken=p2"));
        rig.Http.Respond(HttpStatusCode.OK, SalesOrderBody(id: SalesOrderId2, stamp: EarlierText));

        var outcome = await RunAsync(rig, Configuration(sales: true, ledger: false));

        outcome.Status.Should().Be(ConnectorOperationStatus.PartiallySucceeded,
            "the first page's record was genuinely dispatched before the contradiction appeared");
        outcome.Message.Should().Be(BusinessCentralSourceMessages.SourceOrderViolated);
        rig.Ingest.Events.Should().HaveCount(1);
    }

    [Fact]
    public async Task ARecordWithoutUsableIdentity_IsAProtocolFailure_NotAPermanentRecordRejection()
    {
        var rig = Build();
        Token(rig.Http);
        rig.Http.Respond(HttpStatusCode.OK, Body($$"""{ "number": "X", "lastModifiedDateTime": "{{RecentText}}" }"""));

        var outcome = await RunAsync(rig, Configuration(sales: true, ledger: false));

        outcome.Status.Should().Be(ConnectorOperationStatus.Failed);
        outcome.Message.Should().Be(BusinessCentralSourceMessages.SourceRecordIdentityInvalid);
        rig.Store.Failed.Should().BeEmpty("cursor corruption must never mark a record permanently failed");
        rig.Store.Advances.Should().BeEmpty();
    }

    [Fact]
    public async Task ARefusedContinuationLink_StopsTheStream_AndIsNeverDereferenced()
    {
        var rig = Build();
        Token(rig.Http);
        rig.Http.Respond(HttpStatusCode.OK, SalesOrderBody(nextLink: "https://evil.example.com/v2.0/x"));

        var outcome = await RunAsync(rig, Configuration(sales: true, ledger: false));

        outcome.Message.Should().Be(BusinessCentralSourceMessages.ContinuationRefused);
        rig.Gets.Should().ContainSingle("the refused link is never followed");
        rig.Gets[0].RequestUri!.Host.Should().Be("api.businesscentral.dynamics.com");
    }

    [Fact]
    public async Task ThePageCeiling_EndsTheStream_AsPartialSuccess_NeverSkipped()
    {
        var collection = BusinessCentralSyncQueryPolicy.CollectionPath(
            BusinessCentralS2Fixtures.EnvironmentName, BusinessCentralS2Fixtures.CompanyId,
            BusinessCentralSyncStream.SalesOrders);
        var link = $"https://api.businesscentral.dynamics.com{collection}?$skiptoken=more";

        var rig = Build(limits: BusinessCentralSyncLimits.Default with { MaxPagesPerStream = 2 });
        Token(rig.Http);
        for (var i = 0; i < 4; i++)
            rig.Http.Respond(HttpStatusCode.OK, CohortBody([Guid.NewGuid()], RecentText, link));

        var outcome = await RunAsync(rig, Configuration(sales: true, ledger: false));

        outcome.Status.Should().Be(ConnectorOperationStatus.PartiallySucceeded);
        outcome.Message.Should().Be(BusinessCentralSourceMessages.PageLimitReached);
        rig.Gets.Should().HaveCount(2);
    }

    // ── Claims, dispatch and counters ─────────────────────────────────────────

    [Fact]
    public async Task EveryDispatch_IsPrecededByAnAcquiredClaim_AndFollowedByAMark()
    {
        var rig = Build();
        Token(rig.Http);
        rig.Http.Respond(HttpStatusCode.OK, SalesOrderBody());
        rig.Http.Respond(HttpStatusCode.OK, EmptyBody());

        await RunAsync(rig);

        rig.Store.Acquisitions.Should().ContainSingle();
        rig.Store.Dispatched.Should().ContainSingle();
        rig.Store.Acquisitions[0].Should().MatchRegex("^[0-9a-f]{64}$");
        rig.Store.Dispatched[0].Should().Be(rig.Store.Acquisitions[0]);
        rig.Store.LeaseSeen.Should().Be(TimeSpan.FromMinutes(5), "the caller supplies the lease on every call");
    }

    [Fact]
    public async Task AnAlreadyDispatchedVersion_IsNotRedispatched_AndCountsAsADuplicate()
    {
        var rig = Build();
        Token(rig.Http);
        rig.Http.Respond(HttpStatusCode.OK, SalesOrderBody());
        rig.Http.Respond(HttpStatusCode.OK, EmptyBody());

        // Learn the key the first run would take, then pre-terminate it.
        var probe = Build();
        Token(probe.Http);
        probe.Http.Respond(HttpStatusCode.OK, SalesOrderBody());
        probe.Http.Respond(HttpStatusCode.OK, EmptyBody());
        await RunAsync(probe);
        rig.Store.SeedClaim(probe.Store.Acquisitions[0], "dispatched");

        var outcome = await RunAsync(rig);

        outcome.Status.Should().Be(ConnectorOperationStatus.Succeeded, "a duplicate is not a failure");
        outcome.RecordsFetched.Should().Be(1);
        outcome.DuplicatesSkipped.Should().Be(1);
        outcome.EventsPublished.Should().Be(0);
        rig.Ingest.Events.Should().BeEmpty("a terminal version is never sent again");
        rig.Store.Advances.Should().ContainSingle("an already-dispatched row is terminal, so the prefix continues");
    }

    [Fact]
    public async Task APermanentlyFailedVersion_IsNotRedispatched_CountsAsFailed_AndBlocksACleanSuccess()
    {
        var probe = Build();
        Token(probe.Http);
        probe.Http.Respond(HttpStatusCode.OK, SalesOrderBody());
        probe.Http.Respond(HttpStatusCode.OK, EmptyBody());
        await RunAsync(probe);

        var rig = Build();
        rig.Store.SeedClaim(probe.Store.Acquisitions[0], "failed", ConnectorClaimFailureClass.Permanent);
        Token(rig.Http);
        rig.Http.Respond(HttpStatusCode.OK, SalesOrderBody());
        rig.Http.Respond(HttpStatusCode.OK, EmptyBody());

        var outcome = await RunAsync(rig);

        outcome.Status.Should().Be(ConnectorOperationStatus.PartiallySucceeded);
        outcome.FailedRecords.Should().Be(1, "a terminal rejection is not a duplicate");
        outcome.DuplicatesSkipped.Should().Be(0);
        rig.Ingest.Events.Should().BeEmpty();
        rig.Health.Observations.Should().NotContain("successful_sync");
        rig.Store.Advances.Should().ContainSingle("a permanently rejected version is still terminal for the cursor");
    }

    [Fact]
    public async Task AnInFlightRecord_StopsTheStreamWithoutDispatching_AndIsNotAFailure()
    {
        var probe = Build();
        Token(probe.Http);
        probe.Http.Respond(HttpStatusCode.OK, SalesOrderBody());
        probe.Http.Respond(HttpStatusCode.OK, EmptyBody());
        await RunAsync(probe);

        var rig = Build();
        rig.Store.InFlightKeys.Add(probe.Store.Acquisitions[0]);
        Token(rig.Http);
        rig.Http.Respond(HttpStatusCode.OK, SalesOrderBody());
        rig.Http.Respond(HttpStatusCode.OK, EmptyBody());

        var outcome = await RunAsync(rig);

        outcome.FailedRecords.Should().Be(0, "contention is not a failure");
        outcome.EventsPublished.Should().Be(0);
        rig.Ingest.Events.Should().BeEmpty();
        rig.Store.Advances.Should().BeEmpty("an in-flight record is not terminal, so the prefix ends before it");
        rig.Health.Observations.Should().NotContain("unreachable");
    }

    [Theory]
    [InlineData(ConnectorDispatchOutcome.PermanentRejected, ConnectorClaimFailureClass.Permanent, true)]
    [InlineData(ConnectorDispatchOutcome.TransientFailed, ConnectorClaimFailureClass.Transient, false)]
    [InlineData(ConnectorDispatchOutcome.ProtocolFailed, ConnectorClaimFailureClass.Transient, false)]
    public async Task AnIngestRefusal_MarksTheClaimWithTheRightClass_AndOnlyAPermanentOneIsTerminal(
        ConnectorDispatchOutcome outcome, ConnectorClaimFailureClass expected, bool terminal)
    {
        var ingest = new RecordingRawEventDispatcher();
        ingest.Respond(new ConnectorDispatchResult(outcome, "fixed"));

        var rig = Build(ingest: ingest);
        Token(rig.Http);
        rig.Http.Respond(HttpStatusCode.OK, SalesOrderBody());
        rig.Http.Respond(HttpStatusCode.OK, EmptyBody());

        var result = await RunAsync(rig);

        rig.Store.Failed.Should().ContainSingle().Which.Class.Should().Be(expected);
        result.FailedRecords.Should().Be(1);

        if (terminal)
        {
            rig.Store.Advances.Should().ContainSingle(
                "a permanently rejected version is terminal for that key, so the prefix may pass it");
        }
        else
        {
            rig.Store.Advances.Should().BeEmpty(
                "a transient failure leaves the record unfinished, so the prefix ends before it");
        }
    }

    [Fact]
    public async Task AnIngestDeploymentRefusal_AbortsTheWholeRun_AndNeverMarksTheRecordPermanent()
    {
        var ingest = new RecordingRawEventDispatcher();
        ingest.Respond(ConnectorDispatchResult.ProtocolFailed());

        var rig = Build(ingest: ingest);
        Token(rig.Http);
        rig.Http.Respond(HttpStatusCode.OK, SalesOrderBody());
        rig.Http.Respond(HttpStatusCode.OK, LedgerBody());

        var outcome = await RunAsync(rig);

        outcome.Status.Should().Be(ConnectorOperationStatus.Failed);
        rig.Store.Failed.Should().ContainSingle().Which.Class.Should().Be(ConnectorClaimFailureClass.Transient);
        rig.Gets.Should().ContainSingle("the run aborts rather than starting the second stream");
        rig.Health.Observations.Should().NotContain("reachable",
            "the source answered fine; the ingest deployment did not");
    }

    /// <summary>
    /// ITEM 12, S5a — a DEPLOYMENT failure proven before the send (the service token could not be obtained)
    /// is handled exactly like any other <c>ProtocolFailed</c>: Business Central reads the OUTCOME, so the run
    /// aborts and the record is a transient failure. Built with the real factory.
    /// </summary>
    [Fact]
    public async Task AProtocolFailureBeforeSend_AbortsTheWholeRun_ExactlyLikeProtocolFailed()
    {
        var ingest = new RecordingRawEventDispatcher();
        ingest.Respond(ConnectorDispatchResult.ProtocolFailedBeforeSend());

        var rig = Build(ingest: ingest);
        Token(rig.Http);
        rig.Http.Respond(HttpStatusCode.OK, SalesOrderBody());
        rig.Http.Respond(HttpStatusCode.OK, LedgerBody());

        var outcome = await RunAsync(rig);

        outcome.Status.Should().Be(ConnectorOperationStatus.Failed);
        rig.Store.Failed.Should().ContainSingle().Which.Class.Should().Be(ConnectorClaimFailureClass.Transient);
        rig.Gets.Should().ContainSingle("the run aborts rather than starting the second stream");
    }

    [Fact]
    public async Task AnAcceptedEventWhoseMarkIsLost_StillCounts_ButEndsTheTerminalPrefix()
    {
        var rig = Build();
        rig.Store.RefuseMarkDispatched = true;
        Token(rig.Http);
        rig.Http.Respond(HttpStatusCode.OK, SalesOrderBody());
        rig.Http.Respond(HttpStatusCode.OK, EmptyBody());

        var outcome = await RunAsync(rig);

        outcome.EventsPublished.Should().Be(1, "the event genuinely reached the boundary");
        outcome.FailedRecords.Should().Be(0);
        rig.Store.Advances.Should().BeEmpty("ownership is uncertain, so the record cannot end a terminal prefix");
    }

    [Fact]
    public async Task ALostCheckpointCompareAndSet_StopsTheStream_AndIsNeverOverwritten()
    {
        var rig = Build();
        rig.Store.RefuseCheckpointAdvance = true;
        Token(rig.Http);
        rig.Http.Respond(HttpStatusCode.OK, SalesOrderBody());
        rig.Http.Respond(HttpStatusCode.OK, LedgerBody());

        var outcome = await RunAsync(rig);

        outcome.Status.Should().Be(ConnectorOperationStatus.PartiallySucceeded,
            "this run dispatched a real event, so losing the race is not a skipped run");
        outcome.Message.Should().Be(BusinessCentralSourceMessages.CheckpointContended);

        rig.Store.Advances.Should().HaveCount(2,
            "each enabled stream attempts its compare-and-set exactly once and never retries against " +
            "the winner's state");
        rig.Gets.Should().HaveCount(2, "each contended stream stops rather than paging on");
        rig.Health.Observations.Should().NotContain("unreachable", "contention is not a source failure");
        rig.Health.Observations.Should().NotContain("successful_sync");
    }

    [Fact]
    public async Task ALostCompareAndSetWithNoDispatchOfItsOwn_IsSkipped_NotFailed()
    {
        var probe = Build();
        Token(probe.Http);
        probe.Http.Respond(HttpStatusCode.OK, SalesOrderBody());
        probe.Http.Respond(HttpStatusCode.OK, EmptyBody());
        await RunAsync(probe);

        var rig = Build();
        rig.Store.SeedClaim(probe.Store.Acquisitions[0], "dispatched");
        rig.Store.RefuseCheckpointAdvance = true;
        Token(rig.Http);
        rig.Http.Respond(HttpStatusCode.OK, SalesOrderBody());

        var outcome = await RunAsync(rig, Configuration(sales: true, ledger: false));

        outcome.Status.Should().Be(ConnectorOperationStatus.Skipped,
            "safe concurrency with no authoritative progress is exactly what skipped means");
        outcome.FailedRecords.Should().Be(0);
    }

    // ── Source failures, isolation and health ─────────────────────────────────

    [Fact]
    public async Task AMissingSecret_IsAConfigurationFault_ContactsNothing_AndFailsTheRun()
    {
        var rig = Build(withSecret: false);

        var outcome = await RunAsync(rig);

        outcome.Status.Should().Be(ConnectorOperationStatus.Failed);
        outcome.Message.Should().Be(BusinessCentralSourceMessages.MissingClientSecret);
        rig.Http.CallCount.Should().Be(0);
        rig.Health.Observations.Should().Equal("configuration_fault");
        rig.Store.Completions.Should().ContainSingle().Which.Status.Should().Be(ConnectorRunStatus.Failed);
    }

    [Fact]
    public async Task ASource401_IsGlobal_AndStopsTheSecondStream()
    {
        var rig = Build();
        Token(rig.Http);
        rig.Http.Respond(HttpStatusCode.Unauthorized, ErrorBodyText());

        var outcome = await RunAsync(rig);

        outcome.Status.Should().Be(ConnectorOperationStatus.Failed);
        rig.Gets.Should().ContainSingle("the same token would be refused identically for the other stream");
        rig.Health.Observations.Should().Equal("unreachable");
    }

    [Theory]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.NotFound)]
    public async Task AStreamScopedSourceRefusal_FailsThatStreamOnly_AndTheOtherStreamStillRuns(
        HttpStatusCode status)
    {
        var rig = Build();
        Token(rig.Http);
        rig.Http.Respond(status, ErrorBodyText());
        rig.Http.Respond(HttpStatusCode.OK, LedgerBody());

        var outcome = await RunAsync(rig);

        outcome.Status.Should().Be(ConnectorOperationStatus.PartiallySucceeded);
        rig.Gets.Should().HaveCount(2, "checkpoints are per stream, so one refused entity must not starve the other");
        outcome.EventsPublished.Should().Be(1);
        rig.Health.Observations.Should().Equal("unreachable");
    }

    [Fact]
    public async Task ASingleEnabledStreamRefusedBeforeAnyProgress_IsAFailedRun_NeverSkipped()
    {
        var rig = Build();
        Token(rig.Http);
        rig.Http.Respond(HttpStatusCode.Forbidden, ErrorBodyText());

        var outcome = await RunAsync(rig, Configuration(sales: true, ledger: false));

        outcome.Status.Should().Be(ConnectorOperationStatus.Failed);
        rig.Health.Observations.Should().Equal("unreachable");
    }

    [Fact]
    public async Task ACleanRun_RecordsReachabilityOnce_AndAdvancesFreshnessOnce()
    {
        var rig = Build();
        Token(rig.Http);
        rig.Http.Respond(HttpStatusCode.OK, SalesOrderBody());
        rig.Http.Respond(HttpStatusCode.OK, LedgerBody());

        await RunAsync(rig);

        rig.Health.Observations.Should().Equal("reachable", "successful_sync");
    }

    [Fact]
    public async Task NoHealthIsWritten_WhenOnlyTheIngestBoundaryFails()
    {
        var ingest = new RecordingRawEventDispatcher();
        ingest.Respond(ConnectorDispatchResult.TransientFailed(), ConnectorDispatchResult.TransientFailed());

        var rig = Build(ingest: ingest);
        Token(rig.Http);
        rig.Http.Respond(HttpStatusCode.OK, SalesOrderBody());
        rig.Http.Respond(HttpStatusCode.OK, LedgerBody());

        var outcome = await RunAsync(rig);

        outcome.Status.Should().Be(ConnectorOperationStatus.PartiallySucceeded);
        rig.Health.Observations.Should().ContainSingle(
            "the source was reachable; a downstream failure is not Microsoft's fault, and it is not a clean sync")
            .Which.Should().Be("reachable");
    }

    // ── Cancellation and cleanup ──────────────────────────────────────────────

    [Fact]
    public async Task CallerCancellation_Propagates_WritesNoHealth_AndStillClosesTheRunRow()
    {
        var rig = Build();
        using var cts = new CancellationTokenSource();
        rig.Ingest.ThrowWith = new OperationCanceledException();
        Token(rig.Http);
        rig.Http.Respond(HttpStatusCode.OK, SalesOrderBody());

        var act = () => RunAsync(rig, Configuration(sales: true, ledger: false), cts.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
        rig.Health.Observations.Should().BeEmpty("cancellation says nothing about the source");
        rig.Store.Completions.Should().ContainSingle()
            .Which.Status.Should().Be(ConnectorRunStatus.Failed,
                "the run row is closed by bounded cleanup rather than stranded in running");
    }

    [Fact]
    public async Task AFailureAfterTheRunBegan_ClosesTheRunRow_AndRethrowsTheOriginalFault()
    {
        var rig = Build();
        rig.Store.FailAcquireWith = new InvalidOperationException("claim store unavailable");
        Token(rig.Http);
        rig.Http.Respond(HttpStatusCode.OK, SalesOrderBody());

        var act = () => RunAsync(rig, Configuration(sales: true, ledger: false));

        (await act.Should().ThrowAsync<InvalidOperationException>())
            .Which.Message.Should().Be("claim store unavailable");
        rig.Store.Completions.Should().ContainSingle();
        rig.Health.Observations.Should().BeEmpty("a database failure is never blamed on Microsoft");
    }

    // ── Data minimization ─────────────────────────────────────────────────────

    [Fact]
    public async Task NoPiiAndNoVendorPayload_ReachesAnEvent_AWarning_AMessageOrALog()
    {
        var rig = Build();
        Token(rig.Http);
        rig.Http.Respond(HttpStatusCode.OK, SalesOrderBody());
        rig.Http.Respond(HttpStatusCode.OK, LedgerBody());

        var outcome = await RunAsync(rig);

        var surfaces = rig.Ingest.Bodies
            .Concat(rig.Logs)
            .Append(outcome.Message ?? string.Empty)
            .Concat(outcome.Warnings)
            .Concat(rig.Store.Completions.Select(c => c.Error ?? string.Empty))
            .ToList();

        foreach (var canary in PiiCanaries)
            surfaces.Should().NotContain(s => s.Contains(canary, StringComparison.Ordinal), $"'{canary}' is excluded");

        rig.Logs.Should().NotContain(l => l.Contains(ClientSecret, StringComparison.Ordinal));
        rig.Logs.Should().NotContain(l => l.Contains(AccessToken, StringComparison.Ordinal));
        rig.Logs.Should().NotContain(l => l.Contains(CustomerNumberCanary, StringComparison.Ordinal),
            "record identifiers are payload facts, never log lines");
    }

    // ── The operation's request id reaches every dispatch of the run ──────────

    private static ConnectorExecutionContext Operation(string requestId)
        => ConnectorExecutionContext.ForOrganization(
            Org, connectorId: Connector, provenance: new ConnectorRequestProvenance(requestId, "203.0.113.7"));

    [Fact]
    public async Task EveryRowOfOneRun_IsDispatchedUnderTheOperationsProvenance_Unchanged()
    {
        var rig = Build();
        Token(rig.Http);
        rig.Http.Respond(HttpStatusCode.OK, SalesOrderBody());
        rig.Http.Respond(HttpStatusCode.OK, LedgerBody());
        var operation = Operation("req-bc-R");

        await rig.Executor.ExecuteAsync(operation, Configuration(), new ConnectorSyncRequest(), TestEventTypeFences.One);

        rig.Ingest.Events.Should().HaveCount(2);
        rig.Ingest.Provenances.Should().HaveCount(2).And.AllSatisfy(p => p.Should().Be(operation.Provenance,
            "the run state carries the operation's provenance to every row; nothing mints or substitutes one"));
        rig.Ingest.Events.Select(e => e.SourceRaw).Distinct().Should().HaveCount(2);
    }

    [Fact]
    public async Task ALaterRun_DispatchesUnderItsOwnRequestId()
    {
        var first = Build();
        Token(first.Http);
        first.Http.Respond(HttpStatusCode.OK, SalesOrderBody());
        first.Http.Respond(HttpStatusCode.OK, LedgerBody());
        await first.Executor.ExecuteAsync(Operation("req-run-1"), Configuration(), new ConnectorSyncRequest(), TestEventTypeFences.One);

        var second = Build();
        Token(second.Http);
        second.Http.Respond(HttpStatusCode.OK, SalesOrderBody());
        second.Http.Respond(HttpStatusCode.OK, LedgerBody());
        await second.Executor.ExecuteAsync(Operation("req-run-2"), Configuration(), new ConnectorSyncRequest(), TestEventTypeFences.One);

        first.Ingest.Provenances.Select(p => p.RequestId).Should().Equal("req-run-1", "req-run-1");
        second.Ingest.Provenances.Select(p => p.RequestId).Should().Equal("req-run-2", "req-run-2");
    }

    [Fact]
    public async Task ANonHttpRun_DispatchesWithSystemProvenance()
    {
        var rig = Build();
        Token(rig.Http);
        rig.Http.Respond(HttpStatusCode.OK, SalesOrderBody());
        rig.Http.Respond(HttpStatusCode.OK, LedgerBody());

        await RunAsync(rig);

        rig.Ingest.Provenances.Should().HaveCount(2)
            .And.AllSatisfy(p => p.Should().Be(ConnectorRequestProvenance.System));
    }

    // -- RUNTIME EVENT-TYPE H1c-F3: the run's frozen fence -----------------------------------------------------

    [Fact]
    public async Task EveryRecordOfEveryStream_IsDispatchedUnderTheRunsOneFrozenFence()
    {
        var rig = Build();
        Token(rig.Http);
        rig.Http.Respond(HttpStatusCode.OK, SalesOrderBody());
        rig.Http.Respond(HttpStatusCode.OK, LedgerBody());
        var fence = TestEventTypeFences.Of(7_340_033);

        await rig.Executor.ExecuteAsync(Context(), Configuration(), new ConnectorSyncRequest(), fence);

        rig.Ingest.Events.Should().HaveCount(2);
        rig.Ingest.Fences.Should().HaveCount(2).And.AllSatisfy(f => f.Should().BeSameAs(fence,
            "one fence for the whole run: both streams, every record - nothing re-reads or rebuilds it"));
    }

    [Fact]
    public async Task AFenceRefusal_StopsTheWholeRun_MarksTheClaimTransient_AndNeverBlamesTheSource()
    {
        var ingest = new RecordingRawEventDispatcher();
        ingest.Respond(ConnectorDispatchResult.FenceRejected());

        var rig = Build(ingest: ingest);
        Token(rig.Http);
        rig.Http.Respond(HttpStatusCode.OK, SalesOrderBody());
        rig.Http.Respond(HttpStatusCode.OK, LedgerBody());

        var outcome = await RunAsync(rig);

        outcome.Status.Should().Be(ConnectorOperationStatus.Failed, "the run is superseded");
        outcome.Message.Should().Be(OrqentraApi.Connectors.Framework.EventTypeFence.ConnectorEventTypeFenceMessages.Superseded);
        rig.Ingest.Events.Should().ContainSingle("nothing more is sent under the superseded fence: no retry, no second stream");
        rig.Store.Failed.Should().ContainSingle().Which.Class.Should().Be(ConnectorClaimFailureClass.Transient,
            "definitely not sent and not the record's fault: a later run under the current generation re-claims it");
        rig.Store.Dispatched.Should().BeEmpty();
        rig.Store.Advances.Should().BeEmpty("the checkpoint never passes a refused record");
        rig.Store.Completions.Should().ContainSingle().Which.Error.Should().StartWith("event_type_fence_superseded");
        rig.Health.Observations.Should().NotContain("unreachable", "Business Central answered every page; this is not a source failure");
        rig.Health.Observations.Should().NotContain("successful_sync");
    }

    private static string ErrorBodyText() => """{"error":{"code":"X","message":"CANARY-VENDOR-MESSAGE"}}""";
}
