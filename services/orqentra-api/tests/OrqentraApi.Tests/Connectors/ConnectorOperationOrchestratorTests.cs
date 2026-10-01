using OrqentraApi.Tests.Connectors.EventTypeCoverage;
using FluentAssertions;
using OrqentraApi.Connectors.Framework;
using OrqentraApi.Connectors.Framework.Configuration;
using OrqentraApi.Connectors.Framework.Execution;
using OrqentraApi.Connectors.Odoo;
using Xunit;
using OrqentraApi.Connectors.Framework.EventTypeFence;

namespace OrqentraApi.Tests.Connectors;

/// <summary>
/// THE GENERIC OPERATIONAL ADMISSION BOUNDARY, PROVEN.
///
/// The eligibility gate is NOT stubbed here. Every test composes the real
/// <see cref="ConnectorExecutionEligibilityService{TConfiguration}"/> over the real Odoo builder and
/// the shared configuration repository double, so "blocked means the executor is never reached" is
/// proven against the actual invariant rather than against a fake that returns whatever the test
/// wanted. Only the EXECUTOR is a double, because a real one does not exist yet and must not: this
/// foundation has zero live consumers.
///
/// <c>TRequest</c> and <c>TResult</c> are deliberately reference-typed test classes, so pass-through
/// is proven by reference identity — a value-equal copy would satisfy an equality assertion while
/// hiding a framework layer that re-created the value on the way past.
/// </summary>
public sealed class ConnectorOperationOrchestratorTests
{
    private const string OrgA = "0e300000-0000-4000-8000-00000000000a";
    private const string OrgB = "0e300000-0000-4000-8000-00000000000b";
    private static readonly Guid ConnectorId = Guid.Parse("0e300000-0000-4000-8000-000000000001");

    private static readonly Dictionary<string, string> LegacySnapshot = new(StringComparer.Ordinal)
    {
        ["url"] = "https://legacy.example.com",
        ["database"] = "legacy_db",
        ["username"] = "legacy_user",
        ["api_mode"] = "auto",
    };

    // ── Opaque operation types ────────────────────────────────────────────────

    /// <summary>Reference type on purpose: identity, not equality, is what pass-through means.</summary>
    private sealed class TestRequest
    {
        public string Marker { get; init; } = "request";
    }

    private sealed class TestResult
    {
        public string Marker { get; init; } = "result";
    }

    // ── Doubles ───────────────────────────────────────────────────────────────

    /// <summary>
    /// Records exactly what crossed the boundary. It never inspects the configuration and never
    /// tries to decide anything — an executor that could would be the defect this design removes.
    /// </summary>
    private sealed class RecordingExecutor
        : IConnectorOperationExecutor<OdooRuntimeConfiguration, TestRequest, TestResult>
    {
        // Runtime Event-Type H1b: a test double that dispatches no connector event.
        public Task<ConnectorRunPlan<TestRequest>> FreezePlanAsync(
            ConnectorExecutionContext context, OdooRuntimeConfiguration configuration, TestRequest request,
            CancellationToken ct = default)
            => Task.FromResult(ConnectorRunPlan<TestRequest>.NonEmitting(request));

        public string SourceSystem { get; init; } = OdooConnectorAdapter.OdooSourceSystem;
        public int Invocations { get; private set; }
        public OdooRuntimeConfiguration? SeenConfiguration { get; private set; }
        public TestRequest? SeenRequest { get; private set; }
        public ConnectorExecutionContext? SeenContext { get; private set; }
        public CancellationToken SeenToken { get; private set; }
        public TestResult Result { get; } = new();

        public Task<TestResult> ExecuteAsync(
            ConnectorExecutionContext context,
            OdooRuntimeConfiguration configuration,
            TestRequest request, ConnectorEventTypeFence fence,
            CancellationToken ct = default)
        {
            Invocations++;
            SeenContext = context;
            SeenConfiguration = configuration;
            SeenRequest = request;
            SeenToken = ct;
            return Task.FromResult(Result);
        }
    }

    /// <summary>
    /// Wraps the REAL gate and counts calls, so "the orchestrator resolves eligibility exactly once"
    /// is provable without replacing the thing being proven.
    /// </summary>
    private sealed class CountingEligibility(
        IConnectorExecutionEligibilityService<OdooRuntimeConfiguration> inner)
        : IConnectorExecutionEligibilityService<OdooRuntimeConfiguration>
    {
        public int OperationalCalls { get; private set; }
        public int DesiredCalls { get; private set; }

        public Task<ConnectorExecutionResolution<OdooRuntimeConfiguration>> ResolveOperationalAsync(
            ConnectorExecutionContext context, CancellationToken ct = default)
        {
            OperationalCalls++;
            return inner.ResolveOperationalAsync(context, ct);
        }

        public Task<ConnectorExecutionResolution<OdooRuntimeConfiguration>>
            ResolveDesiredForVerificationAsync(
                ConnectorExecutionContext context, CancellationToken ct = default)
        {
            DesiredCalls++;
            return inner.ResolveDesiredForVerificationAsync(context, ct);
        }
    }

    // ── Rig ───────────────────────────────────────────────────────────────────

    private sealed class Rig
    {
        public required CountingEligibility Eligibility { get; init; }
        public required RecordingExecutor Executor { get; init; }
        public required LegacyBackedConfigurationRepository Configuration { get; init; }
        public required IConnectorOperationOrchestrator<OdooRuntimeConfiguration, TestRequest, TestResult>
            Orchestrator { get; init; }
    }

    private static Rig Build(
        long revision, long? verified = null, Guid? pending = null, bool legacySnapshot = false,
        int? schemaVersion = null, string? credentialRef = null,
        string? executorSourceSystem = null)
    {
        var repo = new InMemoryConnectorRepository();
        var cfg = OrqentraApi.Tests.Secrets.TestVaultConfig.Build();

        var record = new OrqentraApi.Connectors.Models.ConnectorRecord
        {
            ConnectorId = ConnectorId,
            OrganizationId = OrgA,
            ConnectorType = "erp",
            SourceSystem = OdooConnectorAdapter.OdooSourceSystem,
            AuthMethod = "api_key",
            TransportMode = "polling",
            PollingIntervalSec = 300,
            CredentialRef = credentialRef
                ?? $"vault:secret/orqentra/development/organizations/{OrgA}/connectors/{ConnectorId}",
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
            ConnectorId, revision,
            schemaVersion: revision > 0
                ? schemaVersion ?? OdooConfigurationProvider.CurrentSchemaVersion
                : null,
            verifiedRevision: verified,
            pending: pending,
            document: revision > 0 ? GenericDocument() : null);

        // The REAL gate, composed exactly as DI composes it: the builder arrives through the
        // constructor, never into a resolve call.
        var eligibility = new CountingEligibility(
            new ConnectorExecutionEligibilityService<OdooRuntimeConfiguration>(
                configuration, D5TestWiring.Providers, cfg, new OdooRuntimeConfigurationBuilder()));

        var executor = new RecordingExecutor
        {
            SourceSystem = executorSourceSystem ?? OdooConnectorAdapter.OdooSourceSystem,
        };

        return new Rig
        {
            Eligibility = eligibility,
            Executor = executor,
            Configuration = configuration,
            Orchestrator =
                new ConnectorOperationOrchestrator<OdooRuntimeConfiguration, TestRequest, TestResult>(
                    eligibility, executor, CoverageTestSupport.Admission()),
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

    private static ConnectorExecutionContext Context(string organizationId = OrgA) =>
        ConnectorExecutionContext.ForOrganization(organizationId, ConnectorId);

    // ── 1. ADMITTED ───────────────────────────────────────────────────────────

    [Fact]
    public async Task AnEligibleConnector_ReachesTheExecutorExactlyOnce()
    {
        var rig = Build(revision: 5, verified: 5);

        var run = await rig.Orchestrator.RunAsync(Context(), new TestRequest());

        run.Ran.Should().BeTrue();
        run.Eligibility.Should().Be(ConnectorExecutionEligibility.Eligible);
        run.BlockedReason.Should().BeNull();
        rig.Executor.Invocations.Should().Be(1);
    }

    [Fact]
    public async Task TheExecutorReceives_TheExactConfigurationTheGateApproved()
    {
        var rig = Build(revision: 5, verified: 5);

        await rig.Orchestrator.RunAsync(Context(), new TestRequest());

        // Resolve independently through the same gate to obtain the configuration the invariant
        // produces, then compare the projected fields. The executor must not have been handed
        // something the source layer assembled for itself.
        var resolution = await rig.Eligibility.ResolveOperationalAsync(Context());
        resolution.IsEligible.Should().BeTrue();

        rig.Executor.SeenConfiguration.Should().NotBeNull();
        rig.Executor.SeenConfiguration!.Scope.Should().Be(resolution.Configuration!.Scope);
        rig.Executor.SeenConfiguration.Url.Should().Be(resolution.Configuration.Url);
        rig.Executor.SeenConfiguration.Database.Should().Be(resolution.Configuration.Database);
        rig.Executor.SeenConfiguration.Username.Should().Be(resolution.Configuration.Username);
        rig.Executor.SeenConfiguration.ConfigurationRevision
            .Should().Be(resolution.Configuration.ConfigurationRevision);
        rig.Executor.SeenConfiguration.CredentialReference.ToString()
            .Should().Be(resolution.Configuration.CredentialReference.ToString());
    }

    [Fact]
    public async Task TheRequestAndTheContext_CrossUntouched()
    {
        var rig = Build(revision: 5, verified: 5);
        var request = new TestRequest { Marker = "the-exact-instance" };
        var context = Context();

        await rig.Orchestrator.RunAsync(context, request);

        // Reference identity: the framework passed them through, it did not reconstruct them.
        rig.Executor.SeenRequest.Should().BeSameAs(request);
        rig.Executor.SeenContext.Should().BeSameAs(context);
    }

    [Fact]
    public async Task TheResult_IsTheExecutorsOwnInstance()
    {
        var rig = Build(revision: 5, verified: 5);

        var run = await rig.Orchestrator.RunAsync(Context(), new TestRequest());

        run.Result.Should().BeSameAs(rig.Executor.Result,
            "the framework carries the source's result, it does not re-project it");
    }

    [Fact]
    public async Task TheCancellationToken_ReachesTheExecutor()
    {
        var rig = Build(revision: 5, verified: 5);
        using var cts = new CancellationTokenSource();

        await rig.Orchestrator.RunAsync(Context(), new TestRequest(), cts.Token);

        rig.Executor.SeenToken.Should().Be(cts.Token);
    }

    [Fact]
    public async Task ASourceManagedFallback_IsAdmitted_LikeTheLiveResolverAllows()
    {
        // State 6: untouched legacy. Frozen fallback execution is permitted, and the generic layer
        // admits it without learning a single legacy key name.
        var rig = Build(revision: 0, legacySnapshot: true);

        var run = await rig.Orchestrator.RunAsync(Context(), new TestRequest());

        run.Ran.Should().BeTrue();
        rig.Executor.Invocations.Should().Be(1);
        rig.Executor.SeenConfiguration!.Scope.Should().Be(OdooConfigurationScope.Legacy);
    }

    // ── 2. REFUSED: THE EXECUTOR IS UNREACHABLE ───────────────────────────────

    public static TheoryData<string, long, long?, bool, bool, int?, ConnectorExecutionBlockedReason>
        BlockedShapes() => new()
    {
        // description, revision, verified, pending, legacySnapshot, schemaVersion, expected reason
        { "state 1 — pending secret mutation", 5L, 5L, true, false, null,
          ConnectorExecutionBlockedReason.RecoveryRequired },
        { "state 3 — configuration changed since verification", 6L, 5L, false, false, null,
          ConnectorExecutionBlockedReason.NotVerified },
        { "state 5 — never verified, no fallback", 1L, null, false, false, null,
          ConnectorExecutionBlockedReason.NotVerified },
        { "schema version mismatch", 5L, 5L, false, false, 999,
          ConnectorExecutionBlockedReason.SchemaUnsupported },
        { "state 7 — nothing configured anywhere", 0L, null, false, false, null,
          ConnectorExecutionBlockedReason.Unconfigured },
    };

    [Theory]
    [MemberData(nameof(BlockedShapes))]
    public async Task ABlockedConnector_NeverReachesTheExecutor(
        string description, long revision, long? verified, bool pending, bool legacySnapshot,
        int? schemaVersion, ConnectorExecutionBlockedReason expected)
    {
        var rig = Build(revision, verified, pending ? Guid.NewGuid() : null, legacySnapshot,
            schemaVersion);

        var run = await rig.Orchestrator.RunAsync(Context(), new TestRequest());

        run.Ran.Should().BeFalse(description);
        run.Eligibility.Should().Be(ConnectorExecutionEligibility.Blocked);
        run.BlockedReason.Should().Be(expected, description);
        run.Result.Should().BeNull();
        run.Reason.Should().NotBeNullOrWhiteSpace(
            "a refusal must carry a safe operator-facing diagnostic");

        rig.Executor.Invocations.Should().Be(0,
            "{0}: a connector refused by state must never reach source code", description);
    }

    [Fact]
    public async Task AnUnusableCredentialReference_BlocksBeforeTheExecutor()
    {
        var rig = Build(revision: 5, verified: 5, credentialRef: "not-a-vault-reference");

        var run = await rig.Orchestrator.RunAsync(Context(), new TestRequest());

        run.Ran.Should().BeFalse();
        run.BlockedReason.Should().Be(ConnectorExecutionBlockedReason.CredentialInvalid);
        rig.Executor.Invocations.Should().Be(0);
    }

    [Fact]
    public async Task ACrossTenantConnector_IsNotFound_AndNeverReachesTheExecutor()
    {
        var rig = Build(revision: 5, verified: 5);

        var run = await rig.Orchestrator.RunAsync(Context(OrgB), new TestRequest());

        run.Ran.Should().BeFalse();
        run.Eligibility.Should().Be(ConnectorExecutionEligibility.NotFound,
            "missing and another tenant's are deliberately the same answer");
        run.BlockedReason.Should().BeNull("not-found is not a connector STATE refusal");
        rig.Executor.Invocations.Should().Be(0);
    }

    [Fact]
    public async Task AMissingConnectorId_IsRefused_RatherThanInferringASoleInstance()
    {
        var rig = Build(revision: 5, verified: 5);
        var withoutConnector = ConnectorExecutionContext.ForOrganization(OrgA);

        var act = async () => await rig.Orchestrator.RunAsync(withoutConnector, new TestRequest());

        await act.Should().ThrowAsync<ArgumentException>();
        rig.Executor.Invocations.Should().Be(0);
    }

    // ── 3. SOURCE IDENTITY ────────────────────────────────────────────────────

    [Fact]
    public async Task AnExecutorForAnotherSourceSystem_FailsLoudly_AndIsNeverInvoked()
    {
        var rig = Build(revision: 5, verified: 5, executorSourceSystem: "wincc");

        var act = async () => await rig.Orchestrator.RunAsync(Context(), new TestRequest());

        var thrown = await act.Should().ThrowAsync<InvalidOperationException>();
        thrown.WithMessage("*wincc*").WithMessage("*odoo*");

        rig.Executor.Invocations.Should().Be(0,
            "running one source's logic against another source's instance — with that instance's " +
            "credential — must be impossible, not merely unlikely");
    }

    [Theory]
    [InlineData("Odoo")]      // case
    [InlineData("ODOO")]
    [InlineData(" odoo")]     // leading space
    [InlineData("odoo ")]     // trailing space
    [InlineData("odoo-erp")]  // alias-looking
    public async Task SourceIdentityIsOrdinalAndExact(string executorSourceSystem)
    {
        var rig = Build(revision: 5, verified: 5, executorSourceSystem: executorSourceSystem);

        var act = async () => await rig.Orchestrator.RunAsync(Context(), new TestRequest());

        await act.Should().ThrowAsync<InvalidOperationException>(
            "identity is ordinal: no trim, no case-fold, no alias");
        rig.Executor.Invocations.Should().Be(0);
    }

    [Fact]
    public async Task TheIdentityCheckHappens_BeforeTheExecutorButAfterTheGate()
    {
        // A blocked connector with a mismatched executor must report the BLOCK, not the mismatch:
        // the gate runs first, and a refused connector never reaches an identity comparison that
        // would turn a normal operator condition into a 409 composition fault.
        var rig = Build(revision: 6, verified: 5, executorSourceSystem: "wincc");

        var run = await rig.Orchestrator.RunAsync(Context(), new TestRequest());

        run.Ran.Should().BeFalse();
        run.BlockedReason.Should().Be(ConnectorExecutionBlockedReason.NotVerified);
        rig.Executor.Invocations.Should().Be(0);
    }

    // ── 4. ONE ROW VERSION, NO RE-READ ────────────────────────────────────────

    [Fact]
    public async Task OneRun_ResolvesEligibilityExactlyOnce()
    {
        var rig = Build(revision: 5, verified: 5);

        await rig.Orchestrator.RunAsync(Context(), new TestRequest());

        rig.Eligibility.OperationalCalls.Should().Be(1);
        rig.Eligibility.DesiredCalls.Should().Be(0,
            "an operational run must never relax the latch by reaching for the verification intent");
    }

    [Fact]
    public async Task OneRun_ReadsTheOwnershipRowExactlyOnce_AndNeverRereadsAfterTheGate()
    {
        var rig = Build(revision: 5, verified: 5);

        await rig.Orchestrator.RunAsync(Context(), new TestRequest());

        rig.Configuration.OwnershipReads.Should().Be(1,
            "ownership derived across two row versions can describe a state the database was " +
            "never in; the orchestrator adds no read of its own, before or after execution");
    }

    [Fact]
    public async Task ABlockedRun_ReadsTheOwnershipRowExactlyOnce()
    {
        var rig = Build(revision: 6, verified: 5);

        await rig.Orchestrator.RunAsync(Context(), new TestRequest());

        rig.Configuration.OwnershipReads.Should().Be(1);
    }

    [Fact]
    public async Task AConfigurationChangeAfterAdmission_DoesNotAbortTheRun()
    {
        // START-TIME ADMISSION, PROVEN. The epoch advances while the executor is running; the run
        // completes, because the generic layer writes no durable claim that an epoch is proven and
        // therefore has nothing a post-execution fence would protect.
        var rig = Build(revision: 5, verified: 5);

        var moved = false;
        var orchestrator =
            new ConnectorOperationOrchestrator<OdooRuntimeConfiguration, TestRequest, TestResult>(
                rig.Eligibility,
                new AdvancingExecutor(() =>
                {
                    rig.Configuration.SetColumns(
                        ConnectorId, revision: 6,
                        schemaVersion: OdooConfigurationProvider.CurrentSchemaVersion,
                        verifiedRevision: 5,
                        document: GenericDocument());
                    moved = true;
                }),
                CoverageTestSupport.Admission());

        var run = await orchestrator.RunAsync(Context(), new TestRequest());

        moved.Should().BeTrue("the fixture must actually have moved the epoch mid-execution");
        run.Ran.Should().BeTrue("the run was admitted at epoch 5 and completes at epoch 5");
        rig.Configuration.OwnershipReads.Should().Be(1,
            "no re-read means the change is not observed, which is the intended model");

        // And the NEXT operation is refused — admission belongs to the next call, not to this one.
        var next = await rig.Orchestrator.RunAsync(Context(), new TestRequest());
        next.Ran.Should().BeFalse();
        next.BlockedReason.Should().Be(ConnectorExecutionBlockedReason.NotVerified);
    }

    /// <summary>Mutates the row from inside the execution window, then returns normally.</summary>
    private sealed class AdvancingExecutor(Action onExecute)
        : IConnectorOperationExecutor<OdooRuntimeConfiguration, TestRequest, TestResult>
    {
        // Runtime Event-Type H1b: a test double that dispatches no connector event.
        public Task<ConnectorRunPlan<TestRequest>> FreezePlanAsync(
            ConnectorExecutionContext context, OdooRuntimeConfiguration configuration, TestRequest request,
            CancellationToken ct = default)
            => Task.FromResult(ConnectorRunPlan<TestRequest>.NonEmitting(request));

        public string SourceSystem => OdooConnectorAdapter.OdooSourceSystem;

        public Task<TestResult> ExecuteAsync(
            ConnectorExecutionContext context, OdooRuntimeConfiguration configuration,
            TestRequest request, ConnectorEventTypeFence fence, CancellationToken ct = default)
        {
            onExecute();
            return Task.FromResult(new TestResult());
        }
    }

    // ── 5. THE ORCHESTRATOR DOES NOTHING ELSE ─────────────────────────────────

    [Fact]
    public async Task ARefusedRun_TouchesNoSourceState()
    {
        // The gate reports from PostgreSQL alone. Nothing here contacts Vault or a network, and the
        // orchestrator writes no health, no history and no snapshot on any path — proven by the
        // fact that it holds no such dependency at all (see OperationalExecutionStructureTests) and
        // by the executor, the only thing that could, never being invoked.
        var rig = Build(revision: 5, verified: 5, pending: Guid.NewGuid());

        var run = await rig.Orchestrator.RunAsync(Context(), new TestRequest());

        run.BlockedReason.Should().Be(ConnectorExecutionBlockedReason.RecoveryRequired);
        rig.Executor.Invocations.Should().Be(0);
        rig.Executor.SeenConfiguration.Should().BeNull();
        rig.Executor.SeenRequest.Should().BeNull();
    }

    [Fact]
    public async Task AnExecutorFault_PropagatesUnchanged()
    {
        // The framework does not swallow, wrap or translate a source fault into a blocked run: a
        // caller that could not distinguish "state refused this" from "the source threw" would
        // report an operator condition for an outage.
        var rig = Build(revision: 5, verified: 5);
        var orchestrator =
            new ConnectorOperationOrchestrator<OdooRuntimeConfiguration, TestRequest, TestResult>(
                rig.Eligibility, new ThrowingExecutor(), CoverageTestSupport.Admission());

        var act = async () => await orchestrator.RunAsync(Context(), new TestRequest());

        await act.Should().ThrowAsync<TimeoutException>().WithMessage("the source went away");
    }

    private sealed class ThrowingExecutor
        : IConnectorOperationExecutor<OdooRuntimeConfiguration, TestRequest, TestResult>
    {
        // Runtime Event-Type H1b: a test double that dispatches no connector event.
        public Task<ConnectorRunPlan<TestRequest>> FreezePlanAsync(
            ConnectorExecutionContext context, OdooRuntimeConfiguration configuration, TestRequest request,
            CancellationToken ct = default)
            => Task.FromResult(ConnectorRunPlan<TestRequest>.NonEmitting(request));

        public string SourceSystem => OdooConnectorAdapter.OdooSourceSystem;

        public Task<TestResult> ExecuteAsync(
            ConnectorExecutionContext context, OdooRuntimeConfiguration configuration,
            TestRequest request, ConnectorEventTypeFence fence, CancellationToken ct = default)
            => throw new TimeoutException("the source went away");
    }

    [Fact]
    public async Task ANullContext_IsRefusedAtTheBoundary()
    {
        var rig = Build(revision: 5, verified: 5);

        var act = async () => await rig.Orchestrator.RunAsync(null!, new TestRequest());

        await act.Should().ThrowAsync<ArgumentNullException>();
        rig.Executor.Invocations.Should().Be(0);
    }
}
