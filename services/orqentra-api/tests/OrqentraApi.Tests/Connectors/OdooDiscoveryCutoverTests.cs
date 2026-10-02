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
using Xunit;
using OrqentraApi.Connectors.Framework.EventTypeFence;

namespace OrqentraApi.Tests.Connectors;

/// <summary>
/// THE DISCOVERY CUTOVER, PROVEN BEHAVIOURALLY.
///
/// Nothing on the admission path is stubbed: every test composes the REAL generic eligibility
/// service, the REAL generic operational orchestrator and the REAL
/// <see cref="OdooDiscoveryExecutor"/> over the shared configuration repository double. Only the two
/// genuinely external seams — the credential store and the Odoo network client — are faked, and both
/// COUNT their invocations so "blocked means nothing was reached" is measured rather than asserted.
///
/// The cutover is meant to be behaviour-preserving, so most of these tests are regressions: they
/// pin the failure semantics that a code move is most likely to break silently.
/// </summary>
public sealed class OdooDiscoveryCutoverTests
{
    private const string OrgA = "0f200000-0000-4000-8000-00000000000a";
    private const string OrgB = "0f200000-0000-4000-8000-00000000000b";

    private static readonly Dictionary<string, string> LegacySnapshot = new(StringComparer.Ordinal)
    {
        ["url"] = "https://legacy.example.com",
        ["database"] = "legacy_db",
        ["username"] = "legacy_user",
        ["api_mode"] = "auto",
    };

    // ── Counting external seams ───────────────────────────────────────────────

    /// <summary>Answers without a network, and counts every client it hands out.</summary>
    private sealed class CountingApiClientFactory(CutoverFakeClient client) : IOdooApiClientFactory
    {
        public int CreateCalls { get; private set; }

        public IOdooApiClient Create(string baseUrl, string apiMode)
        {
            CreateCalls++;
            LastBaseUrl = baseUrl;
            return client;
        }

        public string? LastBaseUrl { get; private set; }
    }

    private sealed class CutoverFakeClient : IOdooApiClient
    {
        public bool AuthSucceeds { get; init; } = true;
        public Exception? ContextInfoFault { get; init; }
        public string? FailModel { get; init; }
        public int DiscoverModelCalls { get; private set; }
        public int ContextInfoCalls { get; private set; }

        public Task<OdooAuthResult> AuthenticateAsync(
            string database, string username, string apiKey, CancellationToken ct = default)
            => Task.FromResult(AuthSucceeds
                ? new OdooAuthResult(true, 7, "17.0", null)
                : new OdooAuthResult(false, 0, null, "invalid credentials"));

        public Task<OdooContextInfo> GetContextInfoAsync(
            string database, int uid, string apiKey, CancellationToken ct = default)
        {
            ContextInfoCalls++;
            if (ContextInfoFault is not null) throw ContextInfoFault;
            return Task.FromResult(new OdooContextInfo("Europe/Beirut", "en_US", "Acme"));
        }

        public Task<ModelDiscoveryInfo> DiscoverModelAsync(
            string database, int uid, string apiKey, string model, CancellationToken ct = default)
        {
            DiscoverModelCalls++;
            if (FailModel is not null && string.Equals(model, FailModel, StringComparison.Ordinal))
                throw new InvalidOperationException("model probe exploded");

            return Task.FromResult(new ModelDiscoveryInfo(
                model, true, true, new HashSet<string>(StringComparer.Ordinal)
                {
                    "id", "name", "state", "date_order", "partner_id", "amount_total",
                    "email", "tz", "symbol", "code", "sequence", "move_type", "body",
                    "res_model", "res_id", "message_type", "order_id", "product_id",
                    "price_unit", "product_uom_qty", "expected_revenue", "stage_id",
                }, null));
        }

        public string ApiMode => OdooApiMode.XmlRpc;

        public Task<IReadOnlySet<string>> GetAvailableFieldsAsync(
            string db, int uid, string apiKey, string model, CancellationToken ct = default)
            => Task.FromResult<IReadOnlySet<string>>(new HashSet<string>(StringComparer.Ordinal));

        // Discovery ENUMERATES; it never fetches records. Throwing is the honest double: a call here
        // would mean discovery had started behaving like a sync.
        public Task<OdooFetchResult> FetchSaleOrdersAsync(
            string db, int uid, string apiKey, IReadOnlyList<string> fields,
            int limit = 20, CancellationToken ct = default)
            => throw new NotSupportedException("discovery never fetches records");

        public Task<OdooFetchRecordsResult> FetchRecordsAsync(
            string db, int uid, string apiKey, string model,
            IReadOnlyList<object[]>? domain, IReadOnlyList<string> fields,
            int limit, string order, CancellationToken ct = default)
            => throw new NotSupportedException("discovery never fetches records");
    }

    /// <summary>Throws on persistence, so the non-fatal contract is measured.</summary>
    private sealed class ThrowingDiscoveryRepository : IOdooDiscoveryRepository
    {
        public int SaveAttempts { get; private set; }

        public Task<Guid> SaveSnapshotAsync(OdooDiscoverySnapshot snapshot, CancellationToken ct = default)
        {
            SaveAttempts++;
            throw new InvalidOperationException("snapshot store unavailable");
        }

        public Task<OdooDiscoverySnapshot?> GetLatestSnapshotAsync(
            string organizationId, Guid connectorId, CancellationToken ct = default)
            => Task.FromResult<OdooDiscoverySnapshot?>(null);
    }

    // ── Rig ───────────────────────────────────────────────────────────────────

    private sealed class Rig
    {
        public required Guid ConnectorId { get; init; }
        public required IOdooDiscoveryService Discovery { get; init; }
        public required InMemorySecretStore Secrets { get; init; }
        public required CountingApiClientFactory Clients { get; init; }
        public required CutoverFakeClient Client { get; init; }
        public required LegacyBackedConfigurationRepository Configuration { get; init; }
        public required InMemoryOdooDiscoveryRepository Snapshots { get; init; }

        public ConnectorExecutionContext Context(string organizationId = OrgA) =>
            ConnectorExecutionContext.ForOrganization(organizationId, ConnectorId, "actor-1");
    }

    private static Rig Build(
        long revision = 5, long? verified = 5, Guid? pending = null, bool legacySnapshot = false,
        int? schemaVersion = null, string? credentialRef = null,
        bool hasKey = true, CutoverFakeClient? client = null,
        IOdooDiscoveryRepository? snapshotOverride = null)
    {
        var repo = new InMemoryConnectorRepository();
        var cfg = OrqentraApi.Tests.Secrets.TestVaultConfig.Build();
        var connectorId = Guid.NewGuid();

        var record = new ConnectorRecord
        {
            ConnectorId = connectorId,
            OrganizationId = OrgA,
            ConnectorType = "erp",
            SourceSystem = OdooConnectorAdapter.OdooSourceSystem,
            AuthMethod = "api_key",
            TransportMode = "polling",
            PollingIntervalSec = 300,
            CredentialRef = credentialRef
                ?? $"vault:secret/orqentra/development/organizations/{OrgA}/connectors/{connectorId}",
            Version = "17.0",
            Enabled = true,
            CreatedAt = DateTimeOffset.UtcNow,
            UpdatedAt = DateTimeOffset.UtcNow,
        };
        if (legacySnapshot)
            record.UesMapping["_odoo_config"] = new Dictionary<string, string>(LegacySnapshot);
        repo.CreateAsync(record).GetAwaiter().GetResult();

        var configuration = new LegacyBackedConfigurationRepository(repo);
        configuration.SetColumns(
            connectorId, revision,
            schemaVersion: revision > 0
                ? schemaVersion ?? OdooConfigurationProvider.CurrentSchemaVersion
                : null,
            verifiedRevision: verified,
            pending: pending,
            document: revision > 0 ? GenericDocument() : null);

        var fakeClient = client ?? new CutoverFakeClient();
        var secrets = new InMemorySecretStore();
        // Seed the credential ONLY when the reference is canonical. The credential-invalid row
        // deliberately supplies a non-canonical one, and that connector is refused by the gate
        // before any secret is ever needed — seeding it would be the fixture asserting something
        // the production path never does.
        if (hasKey && credentialRef is null)
        {
            var reference = CredentialReference.Parse(
                record.CredentialRef!, "development", Guid.Parse(OrgA), connectorId);
            secrets.StoreSecretAsync(reference, "api_key", "super-secret-key")
                .GetAwaiter().GetResult();
        }

        var clients = new CountingApiClientFactory(fakeClient);
        var snapshots = new InMemoryOdooDiscoveryRepository();

        // THE REAL gate, THE REAL orchestrator, THE REAL executor. Only the two genuinely external
        // seams are doubles, and both COUNT, so "nothing was reached" is measured, not asserted.
        var eligibility = new ConnectorExecutionEligibilityService<OdooRuntimeConfiguration>(
            configuration, D5TestWiring.Providers, cfg, new OdooRuntimeConfigurationBuilder());

        var executor = new OdooDiscoveryExecutor(
            secrets, clients, snapshotOverride ?? snapshots,
            NullLogger<OdooDiscoveryExecutor>.Instance);

        var orchestrator = new ConnectorOperationOrchestrator<
            OdooRuntimeConfiguration, OdooDiscoveryRequest, OdooDiscoverySnapshot>(
                eligibility, executor, CoverageTestSupport.Admission());

        var service = new OdooDiscoveryService(orchestrator);

        return new Rig
        {
            ConnectorId = connectorId,
            Discovery = service,
            Secrets = secrets,
            Clients = clients,
            Client = fakeClient,
            Configuration = configuration,
            Snapshots = snapshots,
        };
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

    // ── 1. ELIGIBLE ───────────────────────────────────────────────────────────

    [Fact]
    public async Task GenericActive_RunsDiscoveryAndPersistsTheSnapshot()
    {
        var rig = Build();

        var snapshot = await rig.Discovery.RunDiscoveryAsync(rig.Context());

        snapshot.Status.Should().Be("success");
        snapshot.Error.Should().BeNull();
        snapshot.OdooVersion.Should().Be("17.0");
        snapshot.SyncPlan.Domains.Should().NotBeEmpty();
        rig.Clients.LastBaseUrl.Should().Be("https://generic.example.com");
        rig.Snapshots.SnapshotCount.Should().Be(1);
    }

    /// <summary>
    /// Runtime Event-Type H1c: the real chain reports the NEXT normal run's coverage, judged against the declaration the
    /// gate read (this rig's connector declares nothing, so the report says so) — and a refused run reports none.
    /// Discovery itself still succeeds: the report is observational.
    /// </summary>
    [Fact]
    public async Task Discovery_ReportsTheNextRunsCoverage_Observationally_AndARefusedRunReportsNone()
    {
        var rig = Build();

        var run = await rig.Discovery.RunDiscoveryWithCoverageAsync(rig.Context());

        run.Snapshot.Status.Should().Be("success");
        run.EventTypeCoverage!.Outcome.Should().Be(
            OrqentraApi.Connectors.Framework.EventTypeCoverage.EventTypeCoverageOutcome.UnusableDeclaration);

        var blocked = Build(revision: 6, verified: 5);
        var refused = await blocked.Discovery.RunDiscoveryWithCoverageAsync(blocked.Context());
        refused.Snapshot.Status.Should().Be("failed");
        refused.EventTypeCoverage.Should().BeNull();
    }

    // ── 2. BLOCKED: NOTHING IS REACHED ────────────────────────────────────────

    public static TheoryData<string, long, long?, bool, bool, int?, string?, string> BlockedShapes() => new()
    {
        { "pending secret mutation", 5L, 5L, true, false, null, null,
          "A credential change is in flight and its outcome is not yet settled." },
        { "configuration changed since verification", 6L, 5L, false, false, null, null,
          "The configuration changed and has not been verified since." },
        { "never verified, no fallback", 1L, null, false, false, null, null,
          "The configuration has never been verified." },
        { "schema version the provider does not serve", 5L, 5L, false, false, 999, null,
          "The stored configuration was written for a different schema version." },
        { "nothing configured anywhere", 0L, null, false, false, null, null,
          "This connector has no configuration yet." },
        { "credential reference present but unusable", 5L, 5L, false, false, null, "not-a-reference",
          "This connector has no usable credential reference." },
    };

    [Theory]
    [MemberData(nameof(BlockedShapes))]
    public async Task ABlockedConnector_ReachesNoVaultNoNetworkAndNoPersistence(
        string description, long revision, long? verified, bool pending, bool legacySnapshot,
        int? schemaVersion, string? credentialRef, string expectedError)
    {
        var rig = Build(revision, verified, pending ? Guid.NewGuid() : null, legacySnapshot,
            schemaVersion, credentialRef);

        var snapshot = await rig.Discovery.RunDiscoveryAsync(rig.Context());

        snapshot.Status.Should().Be("failed", description);
        snapshot.Error.Should().Be(expectedError, description);
        snapshot.ConnectorId.Should().Be(rig.ConnectorId.ToString(), description);

        rig.Secrets.HasSecretCallCount.Should().Be(0, "{0}: no Vault contact for a refused connector", description);
        rig.Clients.CreateCalls.Should().Be(0, "{0}: no network for a refused connector", description);
        rig.Client.DiscoverModelCalls.Should().Be(0, description);
        rig.Snapshots.SnapshotCount.Should().Be(0, "{0}: a refused run persists nothing", description);
    }

    // ── 3. NOT FOUND IS NOT A BLOCK ───────────────────────────────────────────

    [Fact]
    public async Task ACrossTenantConnector_Throws404NotFound_NotAFailedSnapshot()
    {
        var rig = Build();

        var act = async () => await rig.Discovery.RunDiscoveryAsync(rig.Context(OrgB));

        // The pre-cutover connector read produced exactly this, and a caller must not be able to
        // tell the two implementations apart. A failed snapshot here would silently replace a
        // security-relevant 404 with HTTP 200.
        (await act.Should().ThrowAsync<KeyNotFoundException>())
            .WithMessage($"Connector {rig.ConnectorId} not found");

        rig.Secrets.HasSecretCallCount.Should().Be(0);
        rig.Clients.CreateCalls.Should().Be(0);
        rig.Snapshots.SnapshotCount.Should().Be(0);
    }

    [Fact]
    public async Task ADeletionRaceAfterIdResolution_Throws404NotFound()
    {
        var rig = Build();
        var context = rig.Context();

        // The id was resolved, then the connector vanished — the generic gate's ownership read finds
        // nothing. No second read is performed to discover this.
        rig.Configuration.SetColumns(rig.ConnectorId, revision: 0);
        var deleted = ConnectorExecutionContext.ForOrganization(OrgA, Guid.NewGuid(), "actor-1");

        var act = async () => await rig.Discovery.RunDiscoveryAsync(deleted);

        await act.Should().ThrowAsync<KeyNotFoundException>();
        rig.Snapshots.SnapshotCount.Should().Be(0);
    }

    // ── 4. LEGACY FALLBACK ────────────────────────────────────────────────────

    [Theory]
    [InlineData(0L, null, "legacy managed")]
    [InlineData(1L, null, "legacy adoption candidate")]
    public async Task ASourceManagedFallback_RunsAgainstTheLegacyConfiguration(
        long revision, long? verified, string description)
    {
        var rig = Build(revision, verified, legacySnapshot: true);

        var snapshot = await rig.Discovery.RunDiscoveryAsync(rig.Context());

        snapshot.Status.Should().Be("success", description);
        rig.Clients.LastBaseUrl.Should().Be("https://legacy.example.com",
            "{0}: the executor received the fallback configuration, and does not know it is one",
            description);
        rig.Snapshots.SnapshotCount.Should().Be(1, description);
    }

    // ── 5. SOURCE FAILURE SEMANTICS, PRESERVED ────────────────────────────────

    [Fact]
    public async Task AMissingVaultSecret_FailsAfterAdmission_WithTodaysMessage()
    {
        var rig = Build(hasKey: false);

        var snapshot = await rig.Discovery.RunDiscoveryAsync(rig.Context());

        snapshot.Status.Should().Be("failed");
        snapshot.Error.Should().Be("No API key configured — cannot run discovery");

        // The distinction that must not collapse: eligibility ADMITTED this connector, so Vault was
        // asked. A structurally invalid reference is refused before the executor and never asks.
        rig.Secrets.HasSecretCallCount.Should().Be(1);
        rig.Clients.CreateCalls.Should().Be(0);
        rig.Snapshots.SnapshotCount.Should().Be(0);
    }

    [Fact]
    public async Task ARefusedAuthentication_FailsWithTodaysMessage()
    {
        var rig = Build(client: new CutoverFakeClient { AuthSucceeds = false });

        var snapshot = await rig.Discovery.RunDiscoveryAsync(rig.Context());

        snapshot.Status.Should().Be("failed");
        snapshot.Error.Should().Contain("Cannot authenticate");
        rig.Snapshots.SnapshotCount.Should().Be(0);
    }

    [Fact]
    public async Task AContextInfoFailure_IsSwallowed_AndDiscoveryCompletes()
    {
        // The catch stays around that ONE call. Widening it while moving the code would have turned
        // a cosmetic failure into a total run failure.
        var rig = Build(client: new CutoverFakeClient
        {
            ContextInfoFault = new InvalidOperationException("context probe exploded"),
        });

        var snapshot = await rig.Discovery.RunDiscoveryAsync(rig.Context());

        snapshot.Status.Should().Be("success");
        snapshot.Error.Should().BeNull();
        rig.Client.ContextInfoCalls.Should().Be(1);
        rig.Client.DiscoverModelCalls.Should().BeGreaterThan(0,
            "the catalog walk must still happen after a context-info failure");
        snapshot.Timezone.Should().BeNull(
            "the connector configures no timezone, so the fallback is the failed context's null");
        rig.Snapshots.SnapshotCount.Should().Be(1);
    }

    [Fact]
    public async Task OneModelFailure_DoesNotAbortTheRun()
    {
        var rig = Build(client: new CutoverFakeClient { FailModel = "sale.order" });

        var snapshot = await rig.Discovery.RunDiscoveryAsync(rig.Context());

        snapshot.Status.Should().Be("success",
            "a single model probe failing is a per-model outcome, not a run failure");

        var models = snapshot.SyncPlan.Domains.SelectMany(d => d.Models).ToList();
        models.Should().Contain(m => m.Model == "sale.order" && !m.Available,
            "the failed model is represented, not omitted");
        models.Should().Contain(m => m.Model == "res.partner" && m.Available,
            "later models still ran — the try/catch is inside the loop");
        rig.Snapshots.SnapshotCount.Should().Be(1);
    }

    [Fact]
    public async Task ASnapshotPersistenceFailure_IsNonFatal()
    {
        var throwing = new ThrowingDiscoveryRepository();
        var rig = Build(snapshotOverride: throwing);

        var snapshot = await rig.Discovery.RunDiscoveryAsync(rig.Context());

        throwing.SaveAttempts.Should().Be(1, "persistence was attempted");
        snapshot.Status.Should().Be("success",
            "persistence failure does not fail discovery — the source genuinely answered");
        snapshot.Error.Should().BeNull();
        snapshot.SyncPlan.Domains.Should().NotBeEmpty("the full result is still returned");
    }

    // ── 6. READ COUNT ─────────────────────────────────────────────────────────

    [Fact]
    public async Task AnEligibleRun_ReadsOwnershipExactlyOnce_AndNeverAfterTheGate()
    {
        var rig = Build();

        await rig.Discovery.RunDiscoveryAsync(rig.Context());

        rig.Configuration.OwnershipReads.Should().Be(1,
            "one ownership row version backs the run. The pre-cutover path also read the connector " +
            "record separately, which added a second row version without adding a fact");
    }

    [Fact]
    public async Task ABlockedRun_ReadsOwnershipExactlyOnce()
    {
        var rig = Build(revision: 6, verified: 5);

        await rig.Discovery.RunDiscoveryAsync(rig.Context());

        rig.Configuration.OwnershipReads.Should().Be(1);
    }

    // ── 7. SOURCE IDENTITY ────────────────────────────────────────────────────

    [Fact]
    public void TheDiscoveryExecutor_DeclaresTheCanonicalOdooIdentity()
    {
        var executor = new OdooDiscoveryExecutor(
            new InMemorySecretStore(), new CountingApiClientFactory(new CutoverFakeClient()),
            new InMemoryOdooDiscoveryRepository(),
            NullLogger<OdooDiscoveryExecutor>.Instance);

        executor.SourceSystem.Should().Be(OdooConnectorAdapter.OdooSourceSystem);
        executor.SourceSystem.Should().Be("odoo", "exact and ordinal — no alias, trim or case-fold");
    }

    [Fact]
    public async Task AnExecutorForAnotherSourceSystem_FailsLoudly_BeforeAnySourceCall()
    {
        var rig = Build();
        var repo = new InMemoryConnectorRepository();
        var cfg = OrqentraApi.Tests.Secrets.TestVaultConfig.Build();

        // A deliberately mis-registered closed generic: the orchestrator must refuse before the
        // executor runs, rather than operating one source's logic on another source's instance.
        var foreign = new ForeignSourceExecutor();
        var eligibility = new ConnectorExecutionEligibilityService<OdooRuntimeConfiguration>(
            rig.Configuration, D5TestWiring.Providers, cfg, new OdooRuntimeConfigurationBuilder());
        var orchestrator = new ConnectorOperationOrchestrator<
            OdooRuntimeConfiguration, OdooDiscoveryRequest, OdooDiscoverySnapshot>(
                eligibility, foreign, CoverageTestSupport.Admission());
        var service = new OdooDiscoveryService(orchestrator);

        var act = async () => await service.RunDiscoveryAsync(rig.Context());

        await act.Should().ThrowAsync<InvalidOperationException>();
        foreign.Invocations.Should().Be(0);
    }

    private sealed class ForeignSourceExecutor
        : IConnectorOperationExecutor<OdooRuntimeConfiguration, OdooDiscoveryRequest, OdooDiscoverySnapshot>
    {
        // Runtime Event-Type H1b: a test double that dispatches no connector event.
        public Task<ConnectorRunPlan<OdooDiscoveryRequest>> FreezePlanAsync(
            ConnectorExecutionContext context, OdooRuntimeConfiguration configuration, OdooDiscoveryRequest request,
            CancellationToken ct = default)
            => Task.FromResult(ConnectorRunPlan<OdooDiscoveryRequest>.NonEmitting(request));

        public string SourceSystem => "wincc";
        public int Invocations { get; private set; }

        public Task<OdooDiscoverySnapshot> ExecuteAsync(
            ConnectorExecutionContext context, OdooRuntimeConfiguration configuration,
            OdooDiscoveryRequest request, ConnectorEventTypeFence fence, CancellationToken ct = default)
        {
            Invocations++;
            return Task.FromResult(Placeholder(context.OrganizationId));
        }
    }

    // ── 8. CONTEXT FIDELITY ───────────────────────────────────────────────────

    [Fact]
    public async Task TheTrustedContext_ReachesTheExecutorIntact()
    {
        var rig = Build();
        var provenance = new ConnectorRequestProvenance("req-42", "203.0.113.7");
        var context = ConnectorExecutionContext.ForOrganization(
            OrgA, rig.ConnectorId, "actor-9", provenance);

        var capturing = new CapturingExecutor();
        var cfg = OrqentraApi.Tests.Secrets.TestVaultConfig.Build();
        var eligibility = new ConnectorExecutionEligibilityService<OdooRuntimeConfiguration>(
            rig.Configuration, D5TestWiring.Providers, cfg, new OdooRuntimeConfigurationBuilder());
        var service = new OdooDiscoveryService(
            new ConnectorOperationOrchestrator<
                OdooRuntimeConfiguration, OdooDiscoveryRequest, OdooDiscoverySnapshot>(
                    eligibility, capturing, CoverageTestSupport.Admission()));

        await service.RunDiscoveryAsync(context);

        // The facade passes the context THROUGH. Rebuilding it from (org, id) would discard the
        // actor and the provenance the controller established.
        capturing.Seen.Should().BeSameAs(context);
        capturing.Seen!.ActorUserId.Should().Be("actor-9");
        capturing.Seen.Provenance.RequestId.Should().Be("req-42");
        capturing.Seen.Provenance.IpAddress.Should().Be("203.0.113.7");
    }

    private sealed class CapturingExecutor
        : IConnectorOperationExecutor<OdooRuntimeConfiguration, OdooDiscoveryRequest, OdooDiscoverySnapshot>
    {
        // Runtime Event-Type H1b: a test double that dispatches no connector event.
        public Task<ConnectorRunPlan<OdooDiscoveryRequest>> FreezePlanAsync(
            ConnectorExecutionContext context, OdooRuntimeConfiguration configuration, OdooDiscoveryRequest request,
            CancellationToken ct = default)
            => Task.FromResult(ConnectorRunPlan<OdooDiscoveryRequest>.NonEmitting(request));

        public ConnectorExecutionContext? Seen { get; private set; }
        public string SourceSystem => OdooConnectorAdapter.OdooSourceSystem;

        public Task<OdooDiscoverySnapshot> ExecuteAsync(
            ConnectorExecutionContext context, OdooRuntimeConfiguration configuration,
            OdooDiscoveryRequest request, ConnectorEventTypeFence fence, CancellationToken ct = default)
        {
            Seen = context;
            return Task.FromResult(Placeholder(context.OrganizationId));
        }
    }

    /// <summary>
    /// A minimal snapshot for executors whose RESULT is irrelevant to the assertion. Deliberately
    /// not OdooDiscoverySnapshotFactory: that helper is internal to the source assembly and should
    /// stay that way, and a test that needed it widened would be testing the wrong thing.
    /// </summary>
    private static OdooDiscoverySnapshot Placeholder(string organizationId) =>
        new()
        {
            SnapshotId = Guid.NewGuid(),
            OrganizationId = organizationId,
            ConnectorId = Guid.Empty.ToString(),
            Status = "failed",
            DiscoveredAt = DateTimeOffset.UtcNow,
            SyncPlan = new OdooSyncPlanResponse
            {
                OrganizationId = organizationId,
                ConnectorId = Guid.Empty.ToString(),
            },
        };
}
