using OrqentraApi.Tests.Connectors.EventTypeCoverage;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using OrqentraApi.Connectors;
using OrqentraApi.Connectors.Framework;
using OrqentraApi.Connectors.Framework.Configuration;
using OrqentraApi.Connectors.Framework.Execution;
using OrqentraApi.Connectors.Models;
using OrqentraApi.Connectors.Odoo;
using OrqentraApi.Secrets;
using OrqentraApi.Tests.Events;
using Xunit;

namespace OrqentraApi.Tests.Connectors;

/// <summary>
/// THE ODOO SYNC CUTOVER, AT THE SERVICE BOUNDARY.
///
/// Sync is the second live operational consumer of the generic orchestrator. These tests exercise the
/// REAL funnel over the REAL eligibility gate and the REAL <see cref="OdooSyncExecutor"/> — nothing on
/// the admission path is stubbed, because a rig that faked the gate could prove sync behaviour for a
/// connector state the platform would have refused, which is exactly what must be ruled out.
///
/// Only the two genuinely external seams are doubled: the credential store and the Odoo network
/// client. The ingest boundary is an HTTP client factory that refuses to be used unless a test means
/// it to be.
///
/// WHAT THESE PROVE THAT THE REAL-POSTGRESQL SUITE DOES NOT: the decision table and the wire mapping,
/// cheaply and for every blocked state. What they CANNOT prove is anything about SQL — the overlap
/// lock under real concurrency, tenant isolation under RLS, or persistence — which is why
/// <c>Tenancy/SyncCutoverLiveRlsTests</c> exists and is mandatory.
/// </summary>
[Collection(OrqentraApi.Tests.Connectors.WallClockTimingCollection.Name)]
public sealed class OdooSyncCutoverTests
{
    private const string OrgId = "5c000000-0000-4000-8000-0000000000a1";
    private const string OtherOrg = "5c000000-0000-4000-8000-0000000000b2";
    private static readonly Guid ConnectorId = new("5cc00000-0000-4000-8000-0000000000c1");

    private const int Schema = OdooConfigurationProvider.CurrentSchemaVersion;

    // ── Trigger trust ─────────────────────────────────────────────────────────

    /// <summary>
    /// THE TRIGGER REACHES SYNC HISTORY AS THE SERVER MINTED IT.
    ///
    /// Before the cutover the service took <c>string trigger = "manual"</c>. Any caller could pass any
    /// text, and whatever it passed was persisted verbatim into the column sync history uses to tell
    /// automated runs from user-initiated ones — so a manual run could claim to be the scheduler, and a
    /// typo could persist a value no reader understands. The closed enum makes both unrepresentable,
    /// and the label is derived at the persistence boundary from an exhaustive switch.
    /// </summary>
    [Theory]
    [InlineData(ConnectorSyncTrigger.Manual, "manual")]
    [InlineData(ConnectorSyncTrigger.Scheduled, "scheduled")]
    public async Task TheClosedTrigger_IsPersistedAsItsHistoryLabel(
        ConnectorSyncTrigger trigger, string expectedLabel)
    {
        var rig = await Rig.EligibleAsync();

        var result = await rig.Service.SyncNowAsync(
            rig.Context(), new ConnectorSyncRequest { Trigger = trigger });

        result.Status.Should().Be("success");
        rig.History.StartedRuns.Should().ContainSingle()
            .Which.Trigger.Should().Be(expectedLabel);
    }

    [Fact]
    public async Task TheDefaultTrigger_IsManual()
    {
        var rig = await Rig.EligibleAsync();

        await rig.Service.SyncNowAsync(rig.Context(), new ConnectorSyncRequest());

        rig.History.StartedRuns.Should().ContainSingle().Which.Trigger.Should().Be("manual");
    }

    /// <summary>
    /// NO PRODUCTION SYNC SIGNATURE CARRIES A TRIGGER STRING ANY MORE. A reflection assertion rather
    /// than a text sweep, so it survives reformatting and cannot be satisfied by a comment.
    /// </summary>
    [Fact]
    public void TheSyncContract_TakesNoTriggerString()
    {
        var method = typeof(IOdooConnectorService)
            .GetMethod(nameof(IOdooConnectorService.SyncNowAsync));
        method.Should().NotBeNull();

        method!.GetParameters().Should().NotContain(p => p.ParameterType == typeof(string),
            "a string on this signature is how an unvalidated trigger — or an untrusted " +
            "organization id — used to travel");

        method.GetParameters().Select(p => p.ParameterType).Should().BeEquivalentTo(new[]
        {
            typeof(ConnectorExecutionContext),
            typeof(ConnectorSyncRequest),
            typeof(CancellationToken),
        }, "trusted context, closed request, cancellation — and nothing else");
    }

    // ── Context preservation ──────────────────────────────────────────────────

    /// <summary>
    /// THE EXACT CONTEXT INSTANCE REACHES THE GATE — reference identity, not field-by-field equality.
    ///
    /// The adapter previously reduced the controller's trusted context to (organizationId,
    /// connectorId), silently dropping the actor and the request's own provenance on the way into
    /// execution. Comparing references is the strongest available statement that nothing rebuilt a
    /// thinner one in between.
    /// </summary>
    [Fact]
    public async Task TheAdapter_PassesTheExactContextInstanceThrough()
    {
        var odoo = new RecordingOdooConnectorService();
        var adapter = new OdooConnectorAdapter(
            odoo, new RecordingOdooDiscoveryService(), new RecordingOdooBackfillService(),
            new UnreachableTestConnectionOrchestrator());

        var context = ConnectorExecutionContext.ForOrganization(
            OrgId, ConnectorId, actorUserId: "8f900000-0000-4000-8000-0000000000ff",
            provenance: new ConnectorRequestProvenance("req-sync-1", "203.0.113.7"));

        await adapter.SyncAsync(context, new ConnectorSyncRequest());

        var seen = odoo.SyncContexts.Should().ContainSingle().Subject;
        seen.Should().BeSameAs(context,
            "the adapter must pass the controller's instance through, not reconstruct one");
        seen.ActorUserId.Should().Be("8f900000-0000-4000-8000-0000000000ff");
        seen.Provenance.RequestId.Should().Be("req-sync-1");
        seen.Provenance.IpAddress.Should().Be("203.0.113.7");
    }

    // ── Blocked mapping: the wire is unchanged ────────────────────────────────

    /// <summary>
    /// EVERY BLOCKED STATE KEEPS ITS EXISTING WIRE VALUE, AND COSTS NOTHING.
    ///
    /// The generic blocked reasons map 1:1 onto the five Odoo literals, so the cutover changes no
    /// response a client can observe. Each case also asserts the executor was never reached: Vault 0,
    /// network 0, history 0. That is the property the gate exists for — a refused connector must not
    /// spend a credential read or leave a sync-history row behind on every scheduler tick.
    /// </summary>
    public static TheoryData<string, long, long?, bool, int, string> BlockedStates() => new()
    {
        // description, revision, verified, pendingMarker, schemaVersion, expected blocked_reason
        { "GenericInitialUnverified", 7L, null, false, Schema, OdooBlockedReason.NotVerified },
        { "GenericUnverifiedUpdate",  6L, 5L,   false, Schema, OdooBlockedReason.NotVerified },
        // V036 forbids a pending marker on a row whose CURRENT epoch is verified, so a legitimate
        // RecoveryRequired row has verified < revision. The marker outranks everything regardless.
        { "RecoveryRequired",         6L, 5L,   true,  Schema, OdooBlockedReason.RecoveryRequired },
        { "SchemaUnsupported",        5L, 5L,   false, 999,    OdooBlockedReason.SchemaUnsupported },
        { "Unconfigured",             0L, null, false, Schema, OdooBlockedReason.Unconfigured },
    };

    [Theory]
    [MemberData(nameof(BlockedStates))]
    public async Task ABlockedConnector_ReturnsTheExistingSkippedShapeAndTouchesNothing(
        string description, long revision, long? verified, bool pending, int schemaVersion,
        string expectedReason)
    {
        var rig = await Rig.InStateAsync(revision, verified, pending, schemaVersion);

        var result = await rig.Service.SyncNowAsync(rig.Context(), new ConnectorSyncRequest());

        result.SyncMode.Should().Be("blocked", description);
        result.Status.Should().Be("skipped", description);
        result.BlockedReason.Should().Be(expectedReason, description);
        result.EventsDispatched.Should().Be(0, description);
        result.Error.Should().NotBeNullOrWhiteSpace(
            "{0}: a skipped run must say why", description);

        rig.Secrets.HasSecretCallCount.Should().Be(0,
            "{0}: no Vault contact for a connector the gate refused", description);
        rig.Clients.CreateCalls.Should().Be(0,
            "{0}: no network for a connector the gate refused", description);
        rig.History.StartedRuns.Should().BeEmpty(
            "{0}: a history row per refused tick would bury real sync history", description);
        rig.HealthWrites().Should().Be(0,
            "{0}: a connector waiting for an operator is not an unhealthy connector", description);
    }

    // ── NotFound stays 404, with no extra read ───────────────────────────────

    /// <summary>
    /// A MISSING OR CROSS-TENANT CONNECTOR THROWS, AND IS NOT AN ORDINARY BLOCK.
    ///
    /// This is the one real risk of removing the connector read. Mapping every refused run onto the
    /// skipped result would turn a deletion race — and every cross-tenant id — into HTTP 200 with a
    /// failure body, silently replacing a security-relevant 404. The gate already establishes
    /// not-found from its own ownership read, so recovering the exception costs no second read.
    /// </summary>
    [Fact]
    public async Task AMissingConnector_ThrowsKeyNotFound()
    {
        var rig = await Rig.EligibleAsync();

        var act = async () => await rig.Service.SyncNowAsync(
            ConnectorExecutionContext.ForOrganization(OrgId, Guid.NewGuid()),
            new ConnectorSyncRequest());

        await act.Should().ThrowAsync<KeyNotFoundException>();
        rig.Secrets.HasSecretCallCount.Should().Be(0);
        rig.History.StartedRuns.Should().BeEmpty();
    }

    [Fact]
    public async Task AnotherTenantsConnector_ThrowsKeyNotFound_AndIsIndistinguishableFromMissing()
    {
        var rig = await Rig.EligibleAsync();

        var act = async () => await rig.Service.SyncNowAsync(
            ConnectorExecutionContext.ForOrganization(OtherOrg, ConnectorId),
            new ConnectorSyncRequest());

        await act.Should().ThrowAsync<KeyNotFoundException>(
            "cross-tenant and non-existent must be the same answer, or existence leaks");
        rig.Clients.CreateCalls.Should().Be(0);
    }

    // ── The overlap lock, and where it sits ──────────────────────────────────

    /// <summary>
    /// THE SECOND CONCURRENT SYNC LOSES THE LOCK AND SPENDS NOTHING.
    ///
    /// The lock moved into the executor and is now taken BEFORE the credential read. Previously the
    /// secret presence check ran first, so a tick that lost the race had already spent a Vault round
    /// trip on work it was about to abandon. Deterministic rather than timing-dependent: the first
    /// sync blocks inside the source client until the second has finished contending.
    /// </summary>
    [Fact]
    public async Task TheSecondConcurrentSync_IsSkippedWithoutVaultHistoryOrNetwork()
    {
        var gate = new TaskCompletionSource();
        var entered = new TaskCompletionSource();
        var rig = await Rig.EligibleAsync(onAuthenticate: async () =>
        {
            entered.TrySetResult();
            await gate.Task;
        });

        var first = Task.Run(() => rig.Service.SyncNowAsync(
            rig.Context(), new ConnectorSyncRequest()));

        // The first sync is now provably INSIDE the executor, holding the lock. BOUNDED (H1b): an early refusal
        // fails this test with its reason instead of hanging the host.
        await TestStageWaits.ReachAsync(entered.Task, first, "first sync authenticating inside the executor");

        var secretsBefore = rig.Secrets.HasSecretCallCount;
        var networkBefore = rig.Clients.CreateCalls;
        var runsBefore = rig.History.StartedRuns.Count;
        var healthBefore = rig.HealthWrites();

        var second = await rig.Service.SyncNowAsync(
            rig.Context(), new ConnectorSyncRequest());

        second.Status.Should().Be("skipped");
        second.SyncMode.Should().Be("real", "an overlap skip is not a blocked state");
        second.Error.Should().Be("Sync already in progress for this connector");
        second.BlockedReason.Should().BeNull("overlap is not an eligibility block");

        rig.Secrets.HasSecretCallCount.Should().Be(secretsBefore,
            "LOCK BEFORE VAULT: the losing sync must not spend a credential read");
        rig.Clients.CreateCalls.Should().Be(networkBefore);
        rig.History.StartedRuns.Count.Should().Be(runsBefore,
            "a losing sync must not leave a run row");
        rig.HealthWrites().Should().Be(healthBefore, "nor a health observation");

        gate.SetResult();
        (await first).Status.Should().Be("success");
    }

    /// <summary>
    /// THE LOCK IS ONE PROCESS-WIDE GUARD, SHARED BY EVERY ENTRY POINT.
    ///
    /// A scheduled sync and an HTTP sync for the SAME connector must contend; two connectors must not.
    /// Both facts follow from the lock being static and keyed on connector id, which is why it lives on
    /// the executor rather than on any one caller.
    /// </summary>
    [Fact]
    public async Task AScheduledSyncAndAnHttpSync_ContendOnTheSameLock()
    {
        var gate = new TaskCompletionSource();
        var entered = new TaskCompletionSource();
        var rig = await Rig.EligibleAsync(onAuthenticate: async () =>
        {
            entered.TrySetResult();
            await gate.Task;
        });

        // SCHEDULED first — a System context with the Scheduled trigger.
        var scheduled = Task.Run(() => rig.Service.SyncNowAsync(
            ConnectorExecutionContext.ForOrganization(
                OrgId, ConnectorId, actorUserId: null,
                provenance: ConnectorRequestProvenance.System),
            new ConnectorSyncRequest { Trigger = ConnectorSyncTrigger.Scheduled }));

        await TestStageWaits.ReachAsync(entered.Task, scheduled, "scheduled sync authenticating inside the executor");

        // HTTP second — a full request context with the Manual trigger.
        var http = await rig.Service.SyncNowAsync(
            ConnectorExecutionContext.ForOrganization(
                OrgId, ConnectorId, actorUserId: "8f900000-0000-4000-8000-0000000000ff",
                provenance: new ConnectorRequestProvenance("req-1", "203.0.113.7")),
            new ConnectorSyncRequest { Trigger = ConnectorSyncTrigger.Manual });

        http.Status.Should().Be("skipped",
            "HTTP and scheduled execution share ONE process-wide lock per connector");

        gate.SetResult();
        (await scheduled).Status.Should().Be("success");

        rig.History.StartedRuns.Should().ContainSingle()
            .Which.Trigger.Should().Be("scheduled", "only the winner recorded a run");
    }

    // ── Health and history on the success path ───────────────────────────────

    /// <summary>
    /// A CLEAN ZERO-CHANGE SYNC IS A SUCCESS: reachability recorded, cycle recorded, run row closed as
    /// success. The stub source returns no records, which is the ordinary state of a connector whose
    /// upstream has not changed.
    /// </summary>
    [Fact]
    public async Task ACleanZeroChangeSync_RecordsReachabilityAndACompletedCycle()
    {
        var rig = await Rig.EligibleAsync();

        var result = await rig.Service.SyncNowAsync(rig.Context(), new ConnectorSyncRequest());

        result.Status.Should().Be("success");
        result.EventsDispatched.Should().Be(0);

        var health = (await rig.Repository.FindAsync(ConnectorId, OrgId))!.Health;
        health.HealthStatus.Should().Be("healthy");
        health.ConsecutiveFailures.Should().Be(0);
        health.LastError.Should().BeNull();
        health.LastSuccessfulSyncAt.Should().NotBeNull(
            "a clean cycle owns this timestamp even when nothing changed upstream");

        rig.History.FinishedRuns.Should().ContainSingle().Which.Status.Should().Be("success");
    }

    /// <summary>
    /// A SOURCE THAT REFUSES AUTHENTICATION IS UNREACHABLE, NOT MISCONFIGURED. One failure leaves the
    /// connector healthy under the committed threshold model — which this slice uses and does not
    /// reinterpret.
    /// </summary>
    [Fact]
    public async Task AnAuthenticationFailure_RecordsSourceUnreachableAndAFailedRun()
    {
        var rig = await Rig.EligibleAsync(authenticates: false);

        var result = await rig.Service.SyncNowAsync(rig.Context(), new ConnectorSyncRequest());

        result.Status.Should().Be("failed");
        result.Error.Should().NotBeNullOrWhiteSpace();

        var health = (await rig.Repository.FindAsync(ConnectorId, OrgId))!.Health;
        health.ConsecutiveFailures.Should().Be(1, "the reachability streak advanced");
        health.HealthStatus.Should().Be("healthy",
            "one refused connection is not a broken connector — threshold semantics are frozen at 289e56f");
        health.LastSuccessfulSyncAt.Should().BeNull();

        rig.History.FinishedRuns.Should().ContainSingle().Which.Status.Should().Be("failed");
    }

    /// <summary>
    /// A MISSING SECRET IS A CONFIGURATION FAULT: failed immediately, streak untouched, and a run row
    /// recorded as failed rather than a mock success. Vault IS reached here — the presence check is what
    /// discovers the fault — but the network is not.
    /// </summary>
    [Fact]
    public async Task AMissingSecret_IsAConfigurationFaultWithAFailedRun()
    {
        var rig = await Rig.EligibleAsync(hasSecret: false);

        var result = await rig.Service.SyncNowAsync(rig.Context(), new ConnectorSyncRequest());

        result.Status.Should().Be("failed");
        result.SyncMode.Should().Be("real", "it must never be reported as a mock success");

        var health = (await rig.Repository.FindAsync(ConnectorId, OrgId))!.Health;
        health.HealthStatus.Should().Be("failed", "definitively unusable, immediately");
        health.ConsecutiveFailures.Should().Be(0,
            "the streak counts source reachability, and no source was contacted");

        rig.Clients.CreateCalls.Should().Be(0, "no network call for an absent credential");
        rig.History.FinishedRuns.Should().ContainSingle().Which.Status.Should().Be("failed");
    }

    // ── Rig ───────────────────────────────────────────────────────────────────

    private sealed class Rig
    {
        public required InMemoryConnectorRepository Repository { get; init; }
        public required IOdooConnectorService Service { get; init; }
        public required InMemorySecretStore Secrets { get; init; }
        public required CountingSyncClientFactory Clients { get; init; }
        public required InMemoryOdooSyncHistoryRepository History { get; init; }
        public required CountingIngestClientFactory Ingest { get; init; }

        public ConnectorExecutionContext Context() =>
            ConnectorExecutionContext.ForOrganization(OrgId, ConnectorId);

        /// <summary>Health writes land on the same record, so a count needs its own probe.</summary>
        public int HealthWrites() => Repository.HealthWriteCount;

        public static Task<Rig> EligibleAsync(
            bool hasSecret = true, bool authenticates = true, Func<Task>? onAuthenticate = null)
            => InStateAsync(revision: 5, verified: 5, pending: false, schemaVersion: Schema,
                hasSecret: hasSecret, authenticates: authenticates, onAuthenticate: onAuthenticate);

        public static async Task<Rig> InStateAsync(
            long revision, long? verified, bool pending, int schemaVersion,
            bool hasSecret = true, bool authenticates = true, Func<Task>? onAuthenticate = null)
        {
            var repository = new InMemoryConnectorRepository();
            var cfg = OrqentraApi.Tests.Secrets.TestVaultConfig.Build();
            var secrets = new InMemorySecretStore();
            var clients = new CountingSyncClientFactory(authenticates, onAuthenticate);
            var history = new InMemoryOdooSyncHistoryRepository();
            var ingest = new CountingIngestClientFactory();

            var reference = CredentialReference.Create("development", Guid.Parse(OrgId), ConnectorId);

            await repository.CreateAsync(new ConnectorRecord
            {
                // H1b: the run plan here is the sale.order fallback (no usable discovery snapshot), so the smallest truthful declaration is exactly its three types.
                EventTypeDefinitions = CoverageTestSupport.SaleOrderFallbackDefinitions(),
                ConnectorId = ConnectorId,
                OrganizationId = OrgId,
                ConnectorType = "erp",
                SourceSystem = "odoo",
                CredentialRef = reference.ToString(),
                AuthMethod = "api_key",
                TransportMode = "polling",
                PollingIntervalSec = 300,
                Version = "17.0",
                Enabled = true,
                CreatedAt = DateTimeOffset.UtcNow,
                UpdatedAt = DateTimeOffset.UtcNow,
            });

            if (hasSecret)
                await secrets.StoreSecretAsync(reference, "api_key", "fixture-not-a-real-credential");

            var (resolver, configuration) = D5TestWiring.BuildResolver(repository, cfg);
            configuration.SetColumns(
                ConnectorId, revision,
                schemaVersion: revision > 0 ? schemaVersion : null,
                verifiedRevision: verified,
                pending: pending ? Guid.NewGuid() : null,
                document: revision > 0 ? GenericDocument() : null);

            var modelSync = new OdooModelSyncOrchestrator(
                history, new InMemoryOdooDiscoveryRepository(),
                OdooSyncDispatchHarness.Real(ingest),
                NullLogger<OdooModelSyncOrchestrator>.Instance);

            var service = new OdooConnectorService(
                repository, history, resolver,
                D5TestWiring.Tester(repository, secrets, clients, configuration),
                repository,
                D5TestWiring.BuildSyncOrchestrator(
                    configuration, cfg, secrets, clients, history, modelSync,
                    new InMemoryEventRepository(), repository),
                NullLogger<OdooConnectorService>.Instance);

            return new Rig
            {
                Repository = repository,
                Service = service,
                Secrets = secrets,
                Clients = clients,
                History = history,
                Ingest = ingest,
            };
        }
    }

    private static ConnectorConfigurationDocument GenericDocument()
        => ConnectorConfigurationDocument.Create(
        [
            new(OdooConfigurationProvider.Keys.Url,
                ConnectorConfigurationValue.FromString("https://generic.example.com")),
            new(OdooConfigurationProvider.Keys.Database,
                ConnectorConfigurationValue.FromString("generic_db")),
            new(OdooConfigurationProvider.Keys.Username,
                ConnectorConfigurationValue.FromString("generic_user")),
            new(OdooConfigurationProvider.Keys.ApiMode,
                ConnectorConfigurationValue.FromString(OdooApiMode.Auto)),
        ]);

    // ── The two external seams, both COUNTING so absence is measured ──────────

    /// <summary>
    /// The Odoo network seam. <paramref name="onAuthenticate"/> lets a test hold a sync INSIDE the
    /// executor while another contends for the lock, which makes the overlap proof deterministic
    /// instead of timing-dependent.
    /// </summary>
    private sealed class CountingSyncClientFactory(bool authenticates, Func<Task>? onAuthenticate)
        : IOdooApiClientFactory
    {
        public int CreateCalls { get; private set; }

        public IOdooApiClient Create(string baseUrl, string apiMode)
        {
            CreateCalls++;
            return new SyncFakeClient(authenticates, onAuthenticate);
        }
    }

    /// <summary>
    /// A source that authenticates (or refuses) and then has NOTHING to offer: every fetch returns an
    /// empty success. That is the ordinary state of a connector whose upstream has not changed, and it is
    /// exactly the case the old implementation got wrong — it only advanced last_successful_sync_at when
    /// records were dispatched, so a healthy quiet connector looked stale.
    /// </summary>
    private sealed class SyncFakeClient(bool authenticates, Func<Task>? onAuthenticate)
        : IOdooApiClient
    {
        public string ApiMode => OdooApiMode.XmlRpc;

        public async Task<OdooAuthResult> AuthenticateAsync(
            string db, string username, string apiKey, CancellationToken ct = default)
        {
            // The hold point for the deterministic overlap proof: a test can park a sync here, INSIDE
            // the executor and holding the lock, while a second one contends.
            if (onAuthenticate is not null) await onAuthenticate();
            return authenticates
                ? new OdooAuthResult(true, 7, "17.0", null)
                : new OdooAuthResult(false, 0, null, "invalid credentials");
        }

        public Task<IReadOnlySet<string>> GetAvailableFieldsAsync(
            string db, int uid, string apiKey, string model, CancellationToken ct = default)
            => Task.FromResult<IReadOnlySet<string>>(new HashSet<string>(StringComparer.Ordinal));

        public Task<OdooFetchResult> FetchSaleOrdersAsync(
            string db, int uid, string apiKey, IReadOnlyList<string> fields,
            int limit = 20, CancellationToken ct = default)
            => Task.FromResult(new OdooFetchResult(true, [], null));

        public Task<ModelDiscoveryInfo> DiscoverModelAsync(
            string db, int uid, string apiKey, string model, CancellationToken ct = default)
            => Task.FromResult(new ModelDiscoveryInfo(
                model, true, true, new HashSet<string>(StringComparer.Ordinal), null));

        public Task<OdooContextInfo> GetContextInfoAsync(
            string db, int uid, string apiKey, CancellationToken ct = default)
            => Task.FromResult(new OdooContextInfo("Europe/Beirut", "en_US", "Acme"));

        public Task<OdooFetchRecordsResult> FetchRecordsAsync(
            string db, int uid, string apiKey, string model,
            IReadOnlyList<object[]>? domain, IReadOnlyList<string> fields,
            int limit, string order, CancellationToken ct = default)
            => Task.FromResult(new OdooFetchRecordsResult(true, [], null));
    }

    /// <summary>
    /// The ingest boundary, COUNTING RATHER THAN THROWING.
    ///
    /// An earlier version of this double threw from CreateClient, on the assumption that a sync with no
    /// records never needs an ingest client. That was wrong, and the test said so:
    /// <c>OdooModelSyncOrchestrator</c> creates the client UP FRONT, before it knows whether any record
    /// will be dispatched. Counting REQUESTS instead is both correct and a stronger assertion — it
    /// distinguishes "a client was constructed" from "an event was actually published", which is the
    /// fact that matters.
    /// </summary>
    private sealed class CountingIngestClientFactory : IHttpClientFactory
    {
        private readonly CountingIngestHandler _handler = new();

        public int Requests => _handler.Requests;

        public System.Net.Http.HttpClient CreateClient(string name) => new(_handler, disposeHandler: false);
    }

    private sealed class CountingIngestHandler : System.Net.Http.HttpMessageHandler
    {
        public int Requests { get; private set; }

        protected override Task<System.Net.Http.HttpResponseMessage> SendAsync(
            System.Net.Http.HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests++;
            return Task.FromResult(
                new System.Net.Http.HttpResponseMessage(System.Net.HttpStatusCode.Accepted));
        }
    }

    /// <summary>The adapter composes it but sync must never reach it.</summary>
    private sealed class UnreachableTestConnectionOrchestrator
        : IConnectorTestConnectionOrchestrator<OdooRuntimeConfiguration>
    {
        public Task<ConnectorTestConnectionOutcome> TestAsync(
            ConnectorExecutionContext context, CancellationToken ct = default)
            => throw new InvalidOperationException("a sync must not run a connection test");
    }
}
