using FluentAssertions;
using OrqentraApi.Connectors;
using OrqentraApi.Connectors.Framework;
using OrqentraApi.Connectors.Framework.Configuration;
using OrqentraApi.Connectors.Framework.Execution;
using OrqentraApi.Connectors.Odoo;
using Xunit;

namespace OrqentraApi.Tests.Connectors;

/// <summary>
/// THE GENERIC TEST-CONNECTION VERIFICATION FLOW.
///
/// Two properties are proven here, and the second is the reason the design looks the way it does:
///
///   1. VERIFICATION HAPPENS WITHOUT THE SOURCE ASKING FOR IT. A tester implements a network check
///      and nothing else; certifying the tested epoch is the orchestrator's job, so connector #2
///      cannot forget to do it.
///   2. A LATE CHANGE IS CAUGHT BY THE WRITE, NOT BY THE GATE. The eligibility read happened before
///      the network call and cannot see anything that happened during it. Every race below therefore
///      ends at the compare-and-set, which is the only thing that sees the row as it actually is.
///
/// THE CORRECTION THAT MATTERS MOST is <see cref="AMarkerThatArrivesDuringTheTest_IsCaughtByTheCas"/>.
/// It would be easy — and wrong — to write a test asserting the gate blocks a marker that appears
/// after resolution. It cannot: that would need a second read, and a second read only moves the race.
///
/// DETERMINISTIC THROUGHOUT. Every race is driven by a TaskCompletionSource the test releases
/// explicitly. There are no sleeps and no timing assertions.
/// </summary>
public sealed class ConnectorTestConnectionOrchestratorTests
{
    private const string OrgA = "0e300000-0000-4000-8000-00000000000a";
    private const string OrgB = "0e3000ff-0000-4000-8000-0000000000ff";
    private static readonly Guid ConnectorId = Guid.Parse("0e300000-0000-4000-8000-000000000001");
    private static int Schema => OdooConfigurationProvider.CurrentSchemaVersion;

    private static readonly Dictionary<string, string> LegacySnapshot = new(StringComparer.Ordinal)
    {
        ["url"] = "https://legacy.example.com",
        ["database"] = "legacy_db",
        ["username"] = "legacy_user",
        ["api_mode"] = "auto",
    };

    // ── Doubles ───────────────────────────────────────────────────────────────

    /// <summary>
    /// A tester that can be held inside its network call, so a test can change the row underneath it
    /// exactly as a concurrent request would — deterministically, with no sleep.
    /// </summary>
    private sealed class GatedTester : IConnectorConnectionTester<OdooRuntimeConfiguration>
    {
        private readonly TaskCompletionSource _release =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        /// <summary>Completes once the tester is INSIDE the call — the deterministic race window.</summary>
        public TaskCompletionSource Entered { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public int Invocations { get; private set; }
        public OdooRuntimeConfiguration? Received { get; private set; }

        public bool Gated { get; init; }
        public bool Succeeds { get; init; } = true;
        public string SourceSystem { get; init; } = OdooConnectorAdapter.OdooSourceSystem;

        /// <summary>Models a source client that honours the request token.</summary>
        public bool ThrowsOnCancel { get; init; }

        /// <summary>Models an unexpected source-side fault.</summary>
        public Exception? Throws { get; init; }

        public async Task<ConnectorConnectionTestResult> TestAsync(
            ConnectorExecutionContext context, OdooRuntimeConfiguration configuration,
            CancellationToken ct = default)
        {
            Invocations++;
            Received = configuration;
            Entered.TrySetResult();
            if (Gated) await _release.Task;

            if (Throws is not null) throw Throws;
            if (ThrowsOnCancel) ct.ThrowIfCancellationRequested();

            return Succeeds
                ? ConnectorConnectionTestResult.Success("connected", "17.0")
                : ConnectorConnectionTestResult.Failure("could not authenticate");
        }

        public void Release() => _release.TrySetResult();
    }

    /// <summary>
    /// Forwards everything to the real in-memory repository, but counts verification writes and
    /// captures their arguments — so "exactly one CAS, with the epoch that was tested" is provable
    /// rather than inferred from the resulting state.
    /// </summary>
    private sealed class CountingConfigurationRepository(LegacyBackedConfigurationRepository inner)
        : IConnectorConfigurationRepository
    {
        public int VerificationCalls { get; private set; }
        public List<(string Org, Guid Connector, long Revision, int Schema)> VerificationArgs { get; } = [];

        /// <summary>Forces the next verification outcome. Used ONLY to exercise the orchestrator's
        /// mapping of a NotFound write, which an in-memory row cannot otherwise produce.</summary>
        public ConnectorVerificationWriteOutcome? ForcedVerification { get; set; }

        public Task<ConnectorVerificationWriteOutcome> TryMarkConfigurationVerifiedAsync(
            string organizationId, Guid connectorId, long expectedRevision, int expectedSchemaVersion,
            CancellationToken ct = default)
        {
            VerificationCalls++;
            VerificationArgs.Add((organizationId, connectorId, expectedRevision, expectedSchemaVersion));

            return ForcedVerification is { } forced
                ? Task.FromResult(forced)
                : inner.TryMarkConfigurationVerifiedAsync(
                    organizationId, connectorId, expectedRevision, expectedSchemaVersion, ct);
        }

        public Task<ConnectorOwnershipRow?> GetOwnershipRowAsync(
            string organizationId, Guid connectorId, CancellationToken ct = default)
            => inner.GetOwnershipRowAsync(organizationId, connectorId, ct);

        public Task<ConnectorConfigurationState?> GetConfigurationStateAsync(
            string organizationId, Guid connectorId, CancellationToken ct = default)
            => inner.GetConfigurationStateAsync(organizationId, connectorId, ct);

        public Task<ConnectorConfigurationSnapshot?> GetConfigurationSnapshotAsync(
            string organizationId, Guid connectorId, CancellationToken ct = default)
            => inner.GetConfigurationSnapshotAsync(organizationId, connectorId, ct);

        public Task<ConnectorConfigurationWriteOutcome> TryReplaceConfigurationAsync(
            string organizationId, Guid connectorId, long expectedRevision, int schemaVersion,
            ConnectorConfigurationDocument document, CancellationToken ct = default)
            => inner.TryReplaceConfigurationAsync(
                organizationId, connectorId, expectedRevision, schemaVersion, document, ct);

        public Task<ConnectorConfigurationWriteOutcome> TryReplaceConfigurationAndBeginSecretMutationAsync(
            string organizationId, Guid connectorId, long expectedRevision, int schemaVersion,
            ConnectorConfigurationDocument document, Guid? secretMutationOperationId,
            long? vaultBaseVersion, CancellationToken ct = default)
            => inner.TryReplaceConfigurationAndBeginSecretMutationAsync(
                organizationId, connectorId, expectedRevision, schemaVersion, document,
                secretMutationOperationId, vaultBaseVersion, ct);

        public Task<ConnectorConfigurationWriteOutcome> TryBeginSecretMutationAsync(
            string organizationId, Guid connectorId, long expectedRevision, int expectedSchemaVersion,
            Guid operationId, long vaultBaseVersion, CancellationToken ct = default)
            => inner.TryBeginSecretMutationAsync(
                organizationId, connectorId, expectedRevision, expectedSchemaVersion,
                operationId, vaultBaseVersion, ct);

        public Task<ConnectorSecretMutationCompletionOutcome> TryCompleteSecretMutationAsync(
            string organizationId, Guid connectorId, long mutationRevision, Guid operationId,
            CancellationToken ct = default)
            => inner.TryCompleteSecretMutationAsync(
                organizationId, connectorId, mutationRevision, operationId, ct);

        public Task<ConnectorSecretMutationState?> GetSecretMutationStateAsync(
            string organizationId, Guid connectorId, CancellationToken ct = default)
            => inner.GetSecretMutationStateAsync(organizationId, connectorId, ct);

        public Task<bool> TryPatchGenericRuntimeHintAsync(
            string organizationId, Guid connectorId, long testedRevision,
            IReadOnlyDictionary<string, string> hint, CancellationToken ct = default)
            => inner.TryPatchGenericRuntimeHintAsync(
                organizationId, connectorId, testedRevision, hint, ct);

        public Task<bool> TryPatchLegacyRuntimeHintAsync(
            string organizationId, Guid connectorId,
            IReadOnlyDictionary<string, string> hint, CancellationToken ct = default)
            => inner.TryPatchLegacyRuntimeHintAsync(organizationId, connectorId, hint, ct);
    }

    private sealed record Rig(
        IConnectorTestConnectionOrchestrator<OdooRuntimeConfiguration> Orchestrator,
        IConnectorExecutionEligibilityService<OdooRuntimeConfiguration> Eligibility,
        CountingConfigurationRepository Cas,
        LegacyBackedConfigurationRepository Columns,
        GatedTester Tester,
        TestConnectionWiring.RecordingAudit Audit);

    private static Rig Build(
        long revision, long? verified = null, Guid? pending = null, bool legacySnapshot = false,
        int? schemaVersion = null, string? credentialRef = null, GatedTester? tester = null,
        TestConnectionWiring.RecordingAudit? audit = null)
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

        var (_, columns) = D5TestWiring.BuildResolver(repo, cfg);
        columns.SetColumns(
            ConnectorId, revision,
            schemaVersion: revision > 0 ? schemaVersion ?? Schema : null,
            verifiedRevision: verified,
            pending: pending,
            document: revision > 0 ? GenericDocument() : null);

        var cas = new CountingConfigurationRepository(columns);
        var eligibility = new ConnectorExecutionEligibilityService<OdooRuntimeConfiguration>(
            cas, D5TestWiring.Providers, cfg, new OdooRuntimeConfigurationBuilder());

        var t = tester ?? new GatedTester();
        var a = audit ?? new TestConnectionWiring.RecordingAudit();
        return new Rig(
            new ConnectorTestConnectionOrchestrator<OdooRuntimeConfiguration>(eligibility, t, cas, a),
            eligibility, cas, columns, t, a);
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

    private static ConnectorExecutionContext Context(string org = OrgA) =>
        ConnectorExecutionContext.ForOrganization(org, ConnectorId);

    // ── 1. THE HAPPY PATH, AND THE EXACT EPOCH ────────────────────────────────

    [Fact]
    public async Task ASuccessfulTest_VerifiesExactlyTheEpochItTested()
    {
        var rig = Build(revision: 5L, verified: null);   // GenericInitialUnverified

        var outcome = await rig.Orchestrator.TestAsync(Context());

        outcome.Status.Should().Be(ConnectorTestConnectionStatus.Verified);
        outcome.VerificationApplied.Should().BeTrue();
        outcome.VerifiedRevision.Should().Be(5L);
        outcome.TestedRevision.Should().Be(5L);

        rig.Cas.VerificationCalls.Should().Be(1, "exactly one compare-and-set, ever");
        rig.Cas.VerificationArgs.Single().Should().Be((OrgA, ConnectorId, 5L, Schema));

        // The blocker this workstream exists to close: an unverified connector became operational.
        var row = await rig.Columns.GetOwnershipRowAsync(OrgA, ConnectorId);
        row!.VerifiedConfigurationRevision.Should().Be(5L);
        row.IsOperationallyEligible(Schema).Should().BeTrue();
    }

    [Fact]
    public async Task AnUnverifiedUpdate_IsVerifiedByAnOrdinaryTest()
    {
        // Activated at 5, configuration since edited to 6: operationally blocked, and testing is the
        // way out. Before this slice there was no way out at all.
        var rig = Build(revision: 6L, verified: 5L);

        var outcome = await rig.Orchestrator.TestAsync(Context());

        outcome.Status.Should().Be(ConnectorTestConnectionStatus.Verified);
        rig.Cas.VerificationArgs.Single().Revision.Should().Be(6L);
    }

    [Fact]
    public async Task TwoSuccessfulTestsOfTheSameRevision_AreIdempotent()
    {
        var rig = Build(revision: 5L, verified: null);

        (await rig.Orchestrator.TestAsync(Context())).Status
            .Should().Be(ConnectorTestConnectionStatus.Verified);
        (await rig.Orchestrator.TestAsync(Context())).Status
            .Should().Be(ConnectorTestConnectionStatus.Verified);

        rig.Cas.VerificationCalls.Should().Be(2, "one CAS per test, never more");
        (await rig.Columns.GetOwnershipRowAsync(OrgA, ConnectorId))!
            .VerifiedConfigurationRevision.Should().Be(5L);
    }

    // ── 2. NO TEST, NO CAS ────────────────────────────────────────────────────

    public static TheoryData<string, long, long?, bool, bool, int?, string?> BlockedShapes() => new()
    {
        // description, revision, verified, pending, legacySnapshot, schemaVersion, credentialRef
        { "pending secret mutation before resolution", 5L, 5L,   true,  false, null, null },
        { "schema version mismatch",                   5L, 5L,   false, false, 999,  null },
        { "unconfigured generic",                      0L, null, false, false, null, null },
        { "unusable credential reference",             5L, 5L,   false, false, null, "not-canonical" },
    };

    /// <summary>
    /// MARKER TIMING (A): the marker exists BEFORE the eligibility read, so the gate sees it and
    /// refuses. No credential is resolved and no external call is made.
    /// </summary>
    [Theory]
    [MemberData(nameof(BlockedShapes))]
    public async Task ABlockedConnector_NeverReachesTheTesterOrTheCas(
        string description, long revision, long? verified, bool pending, bool legacySnapshot,
        int? schemaVersion, string? credentialRef)
    {
        var rig = Build(revision, verified, pending ? Guid.NewGuid() : null, legacySnapshot,
            schemaVersion, credentialRef);

        var outcome = await rig.Orchestrator.TestAsync(Context());

        outcome.Status.Should().Be(ConnectorTestConnectionStatus.EligibilityBlocked, "{0}", description);
        outcome.SourceTestSucceeded.Should().BeFalse();
        rig.Tester.Invocations.Should().Be(0, "{0} must be refused before any network call", description);
        rig.Cas.VerificationCalls.Should().Be(0);
    }

    [Fact]
    public async Task ACrossTenantConnector_IsRefusedBeforeTheTester()
    {
        var rig = Build(revision: 5L, verified: 5L);

        var outcome = await rig.Orchestrator.TestAsync(Context(OrgB));

        outcome.Status.Should().Be(ConnectorTestConnectionStatus.EligibilityBlocked);
        rig.Tester.Invocations.Should().Be(0);
        rig.Cas.VerificationCalls.Should().Be(0);
    }

    [Fact]
    public async Task AFailedSourceTest_CertifiesNothingAndErasesNothing()
    {
        var rig = Build(revision: 6L, verified: 5L, tester: new GatedTester { Succeeds = false });

        var outcome = await rig.Orchestrator.TestAsync(Context());

        outcome.Status.Should().Be(ConnectorTestConnectionStatus.SourceTestFailed);
        rig.Tester.Invocations.Should().Be(1);
        rig.Cas.VerificationCalls.Should().Be(0, "a failed test must never reach the CAS");

        // The older verification is history, not something a transient network failure may destroy.
        (await rig.Columns.GetOwnershipRowAsync(OrgA, ConnectorId))!
            .VerifiedConfigurationRevision.Should().Be(5L);
    }

    // ── 3. LEGACY OWNERSHIP IS NOT TRANSFERABLE BY PRESSING TEST ──────────────

    [Theory]
    [InlineData(0L, "LegacyManaged")]
    [InlineData(1L, "LegacyAdoptionCandidate")]
    public async Task ASourceManagedFallback_IsTestedButNeverVerified(long revision, string state)
    {
        var rig = Build(revision, verified: null, legacySnapshot: true);

        var outcome = await rig.Orchestrator.TestAsync(Context());

        outcome.Status.Should().Be(ConnectorTestConnectionStatus.SucceededWithoutVerification,
            "{0} runs on its fallback, which has no epoch to certify", state);
        rig.Tester.Invocations.Should().Be(1, "the test itself is legitimate");
        rig.Cas.VerificationCalls.Should().Be(0,
            "ordinary Test Connection must not become a second legacy adoption route");

        var row = await rig.Columns.GetOwnershipRowAsync(OrgA, ConnectorId);
        row!.VerifiedConfigurationRevision.Should().BeNull("the latch must stay unset");
        row.IsLegacyExecutionPermitted.Should().BeTrue("legacy still owns execution");
    }

    // ── 4. THE RACES. ALL RESOLVED AT THE WRITE, NOT AT THE GATE ──────────────

    /// <summary>
    /// MARKER TIMING (B) — THE CORRECTED CASE.
    ///
    /// The eligibility read completed with no marker. A secret mutation then claims one WHILE the
    /// network call is in flight. The gate cannot know this and does not look again; the CAS refuses.
    /// </summary>
    [Fact]
    public async Task AMarkerThatArrivesDuringTheTest_IsCaughtByTheCas()
    {
        var rig = Build(revision: 5L, verified: null, tester: new GatedTester { Gated = true });

        var run = rig.Orchestrator.TestAsync(Context());
        await rig.Tester.Entered.Task;                       // deterministically inside the test

        rig.Columns.SetColumns(ConnectorId, 5L, Schema, verifiedRevision: null, pending: Guid.NewGuid());
        rig.Tester.Release();

        var outcome = await run;

        rig.Tester.Invocations.Should().Be(1, "the tester DID run — the gate could not have known");
        outcome.SourceTestSucceeded.Should().BeTrue();
        outcome.Status.Should().Be(ConnectorTestConnectionStatus.VerificationBlockedByMutation);
        outcome.VerificationApplied.Should().BeFalse();
        rig.Cas.VerificationCalls.Should().Be(1, "exactly one attempt, and no retry");

        (await rig.Columns.GetOwnershipRowAsync(OrgA, ConnectorId))!
            .VerifiedConfigurationRevision.Should().BeNull(
                "a secret in flux must never be certified by a test that started before it");
    }

    /// <summary>
    /// (C) The configuration changed under a slow test. Revision 7 was tested; revision 8 was not,
    /// and must not inherit the result.
    /// </summary>
    [Fact]
    public async Task AConfigurationChangeDuringTheTest_DiscardsTheResult()
    {
        var rig = Build(revision: 7L, verified: null, tester: new GatedTester { Gated = true });

        var run = rig.Orchestrator.TestAsync(Context());
        await rig.Tester.Entered.Task;

        rig.Columns.SetColumns(ConnectorId, 8L, Schema, verifiedRevision: null);
        rig.Tester.Release();

        var outcome = await run;

        outcome.Status.Should().Be(ConnectorTestConnectionStatus.VerificationStale);
        outcome.TestedRevision.Should().Be(7L, "the outcome reports what was actually tested");
        rig.Cas.VerificationCalls.Should().Be(1);
        rig.Cas.VerificationArgs.Single().Revision.Should().Be(7L,
            "the CAS was called with the CAPTURED epoch, never with the current one");

        var row = await rig.Columns.GetOwnershipRowAsync(OrgA, ConnectorId);
        row!.VerifiedConfigurationRevision.Should().NotBe(8L, "revision 8 was never tested");
        row.VerifiedConfigurationRevision.Should().BeNull();
    }

    /// <summary>
    /// (D) A secret mutation both STARTS and COMPLETES while the test runs. The marker is gone by the
    /// time the CAS executes, so the marker predicate would pass — and the epoch check still refuses,
    /// because the mutation published a new one. This is what stops the OLD secret certifying the NEW
    /// epoch.
    /// </summary>
    [Fact]
    public async Task ACompletedSecretMutation_LeavesTheTestedEpochStale()
    {
        var rig = Build(revision: 10L, verified: null, tester: new GatedTester { Gated = true });

        var run = rig.Orchestrator.TestAsync(Context());
        await rig.Tester.Entered.Task;

        // begin: epoch advances AND the marker is claimed, atomically in production
        rig.Columns.SetColumns(ConnectorId, 11L, Schema, verifiedRevision: null, pending: Guid.NewGuid());
        // complete: the marker clears, the new epoch stays
        rig.Columns.SetColumns(ConnectorId, 11L, Schema, verifiedRevision: null, pending: null);

        rig.Tester.Release();
        var outcome = await run;

        outcome.Status.Should().Be(ConnectorTestConnectionStatus.VerificationStale);
        rig.Cas.VerificationCalls.Should().Be(1);
        (await rig.Columns.GetOwnershipRowAsync(OrgA, ConnectorId))!
            .VerifiedConfigurationRevision.Should().BeNull(
                "epoch 11 has a different secret and was never tested");
    }

    [Fact]
    public async Task AVanishedConnector_IsReportedWithoutRetry()
    {
        var rig = Build(revision: 5L, verified: null);
        rig.Cas.ForcedVerification = ConnectorVerificationWriteOutcome.NotFound();

        var outcome = await rig.Orchestrator.TestAsync(Context());

        outcome.Status.Should().Be(ConnectorTestConnectionStatus.VerificationConnectorMissing);
        outcome.SourceTestSucceeded.Should().BeTrue();
        outcome.VerificationApplied.Should().BeFalse();
        rig.Cas.VerificationCalls.Should().Be(1, "no retry on any rejection");
    }

    // ── 5. THE TESTER MUST MATCH THE ROW'S ADAPTER ────────────────────────────

    /// <summary>
    /// A MISWIRED TESTER NEVER RUNS.
    ///
    /// The tester arrives by construction, so a mismatch means DI resolved the wrong closed generic
    /// for this connector — a composition fault, not a connector state. Without this check
    /// <c>SourceSystem</c> on the tester contract would be decorative metadata, and a registration
    /// naming the wrong adapter would authenticate one source's connector against another source's
    /// client, then certify the epoch on the strength of it.
    ///
    /// The identity compared is the PERSISTED one, carried on the resolution from the single
    /// ownership row — not re-read, and not inferred from TConfiguration, which a miswired
    /// registration would get wrong the same way.
    /// </summary>
    [Fact]
    public async Task ATesterForAnotherSourceSystem_IsRefused_AndNeverInvoked()
    {
        var foreign = new GatedTester { SourceSystem = "sap" };
        var rig = Build(revision: 5L, verified: null, tester: foreign);

        var act = async () => await rig.Orchestrator.TestAsync(Context());

        await act.Should().ThrowAsync<InvalidOperationException>();
        foreign.Invocations.Should().Be(0, "a mismatched tester must never reach the source");
        rig.Cas.VerificationCalls.Should().Be(0, "and must never certify anything");

        (await rig.Columns.GetOwnershipRowAsync(OrgA, ConnectorId))!
            .VerifiedConfigurationRevision.Should().BeNull();
    }

    [Fact]
    public async Task AnEligibleResolution_CarriesThePersistedSourceSystem()
    {
        // Anti-vacuity for the check above: if the resolution stopped carrying the identity, the
        // ordinal comparison would compare against null and the guard would still "pass" a matching
        // tester only by accident.
        var rig = Build(revision: 5L, verified: null);

        await rig.Orchestrator.TestAsync(Context());

        var resolution = await rig.Eligibility.ResolveDesiredForVerificationAsync(Context());
        resolution.IsEligible.Should().BeTrue();
        resolution.SourceSystem.Should().Be(OdooConnectorAdapter.OdooSourceSystem);
    }

    // ── 6. THE CANDIDATE IS CAPTURED BEFORE THE NETWORK CALL ──────────────────

    /// <summary>
    /// The configuration handed to the tester and the epoch handed to the CAS come from the SAME
    /// resolution. If the orchestrator ever re-read after the test, these would disagree the moment
    /// anything changed — which is exactly what this arranges.
    /// </summary>
    [Fact]
    public async Task TheTestedConfigurationAndTheCertifiedEpoch_ComeFromOneResolution()
    {
        var rig = Build(revision: 7L, verified: null, tester: new GatedTester { Gated = true });

        var run = rig.Orchestrator.TestAsync(Context());
        await rig.Tester.Entered.Task;

        rig.Columns.SetColumns(ConnectorId, 8L, Schema, verifiedRevision: null);
        rig.Tester.Release();
        await run;

        rig.Tester.Received!.ConfigurationRevision.Should().Be(7L);
        rig.Cas.VerificationArgs.Single().Revision.Should().Be(7L,
            "the epoch certified must be the epoch tested, not whatever the row says afterwards");
    }

    // ── 7. THE MANDATORY AUDIT PAIR ───────────────────────────────────────────

    /// <summary>
    /// FAIL-CLOSED, AND BEFORE EVERYTHING. If the requested audit cannot be written, the operation
    /// must not happen at all: no eligibility resolution, no Vault, no network, no verification.
    /// That is affordable precisely because nothing has happened yet.
    /// </summary>
    [Fact]
    public async Task AFailedRequestedAudit_AbortsBeforeAnySideEffect()
    {
        var audit = new TestConnectionWiring.RecordingAudit { FailRequested = true };
        var rig = Build(revision: 5L, verified: null, audit: audit);

        var act = async () => await rig.Orchestrator.TestAsync(Context());

        await act.Should().ThrowAsync<AuditLogWriteException>();

        rig.Tester.Invocations.Should().Be(0, "no source may be contacted without a durable record");
        rig.Cas.VerificationCalls.Should().Be(0, "and nothing may be certified");
        audit.CompletedCalls.Should().Be(0, "there is no outcome to complete");

        (await rig.Columns.GetOwnershipRowAsync(OrgA, ConnectorId))!
            .VerifiedConfigurationRevision.Should().BeNull();
    }

    /// <summary>
    /// The completion audit is attempted for EVERY terminal outcome once the request record exists —
    /// including the unglamorous ones. Without that, a routine failure is indistinguishable in the
    /// trail from an operation that crashed mid-flight, and only the second needs an operator.
    /// </summary>
    [Theory]
    // revision, verified, legacySnapshot, expected status, expected audit verification wording
    [InlineData(5L, null, false, ConnectorTestConnectionStatus.Verified)]
    [InlineData(0L, null, false, ConnectorTestConnectionStatus.EligibilityBlocked)]
    [InlineData(0L, null, true, ConnectorTestConnectionStatus.SucceededWithoutVerification)]
    public async Task EveryTerminalOutcome_WritesBothAuditEvents(
        long revision, long? verified, bool legacySnapshot, ConnectorTestConnectionStatus expected)
    {
        var audit = new TestConnectionWiring.RecordingAudit();
        var rig = Build(revision, verified, legacySnapshot: legacySnapshot, audit: audit);

        var outcome = await rig.Orchestrator.TestAsync(Context());

        outcome.Status.Should().Be(expected);
        audit.RequestedCalls.Should().Be(1);
        audit.CompletedCalls.Should().Be(1);
        audit.CompletedFacts.Single().Status.Should().Be(expected);
    }

    [Fact]
    public async Task AFailedSourceTest_StillWritesTheCompletionAudit()
    {
        var audit = new TestConnectionWiring.RecordingAudit();
        var rig = Build(revision: 5L, verified: null, audit: audit,
            tester: new GatedTester { Succeeds = false });

        var outcome = await rig.Orchestrator.TestAsync(Context());

        outcome.Status.Should().Be(ConnectorTestConnectionStatus.SourceTestFailed);
        audit.CompletedCalls.Should().Be(1);
        audit.CompletedFacts.Single().TestedConfigurationRevision.Should().BeNull(
            "nothing was certifiable, so no epoch is claimed");
    }

    /// <summary>
    /// The audit carries ONLY the epoch that was genuinely a candidate. A source-managed fallback
    /// has no epoch, so the trail must not imply one.
    /// </summary>
    [Fact]
    public async Task TheCompletionAudit_CarriesTheTestedEpochOnlyWhenOneExisted()
    {
        var audit = new TestConnectionWiring.RecordingAudit();
        var rig = Build(revision: 7L, verified: null, audit: audit);

        await rig.Orchestrator.TestAsync(Context());

        var facts = audit.CompletedFacts.Single();
        facts.TestedConfigurationRevision.Should().Be(7L);
        facts.TestedSchemaVersion.Should().Be(Schema);

        var legacy = new TestConnectionWiring.RecordingAudit();
        var legacyRig = Build(revision: 0L, legacySnapshot: true, audit: legacy);
        await legacyRig.Orchestrator.TestAsync(Context());

        legacy.CompletedFacts.Single().TestedConfigurationRevision.Should().BeNull();
        legacy.CompletedFacts.Single().TestedSchemaVersion.Should().BeNull();
    }

    [Fact]
    public async Task TheRequestedAudit_ReceivesTheRequestProvenance()
    {
        var audit = new TestConnectionWiring.RecordingAudit();
        var rig = Build(revision: 5L, verified: null, audit: audit);

        var context = ConnectorExecutionContext.ForOrganization(
            OrgA, ConnectorId, actorUserId: "user-1",
            provenance: new ConnectorRequestProvenance("req-42", "203.0.113.7"));

        await rig.Orchestrator.TestAsync(context);

        var provenance = audit.RequestedProvenance.Single();
        provenance.RequestId.Should().Be("req-42");
        provenance.IpAddress.Should().Be("203.0.113.7");
    }

    // ── 8. CANCELLATION MUST NOT SUPPRESS THE TRAIL ───────────────────────────

    /// <summary>
    /// THE CASE THAT MATTERS MOST, AND THE ONE A NAIVE IMPLEMENTATION GETS WRONG.
    ///
    /// A client disconnects DURING the external call — after a credential was spent and possibly
    /// after an epoch was certified. Passing the request token to the completion audit would
    /// silently suppress the record in exactly that situation. The completion attempt therefore uses
    /// a token independent of the request, while the ORIGINAL cancellation still controls what the
    /// caller sees.
    /// </summary>
    [Fact]
    public async Task RequestCancellationDuringTheTest_StillGetsACompletionAuditAttempt()
    {
        var audit = new TestConnectionWiring.RecordingAudit();
        var rig = Build(revision: 5L, verified: null, audit: audit,
            tester: new GatedTester { Gated = true, ThrowsOnCancel = true });

        using var cts = new CancellationTokenSource();
        var run = rig.Orchestrator.TestAsync(Context(), cts.Token);

        await rig.Tester.Entered.Task;
        cts.Cancel();              // the client goes away mid-test
        rig.Tester.Release();

        // The ORIGINAL cancellation is what the caller sees. Audit did not replace it.
        await FluentActions.Awaiting(() => run).Should().ThrowAsync<OperationCanceledException>();

        audit.RequestedCalls.Should().Be(1);
        audit.CompletedCalls.Should().Be(1, "a disconnected client must not erase the trail");

        audit.CompletedTokens.Single().IsCancellationRequested.Should().BeFalse(
            "the completion attempt must be independent of the request token, or it would be " +
            "suppressed in precisely the case where the record matters most");

        audit.CompletedFacts.Single().Status.Should().BeNull(
            "no outcome was produced, and the trail says so rather than guessing");
    }

    [Fact]
    public async Task AnUnexpectedTesterFault_StillWritesCompletionAndRethrowsUnchanged()
    {
        var audit = new TestConnectionWiring.RecordingAudit();
        var rig = Build(revision: 5L, verified: null, audit: audit,
            tester: new GatedTester { Throws = new InvalidTimeZoneException("source exploded") });

        var act = async () => await rig.Orchestrator.TestAsync(Context());

        // The ORIGINAL exception type and message survive; audit changed nothing.
        (await act.Should().ThrowAsync<InvalidTimeZoneException>())
            .WithMessage("source exploded");

        audit.CompletedCalls.Should().Be(1);
        rig.Cas.VerificationCalls.Should().Be(0);
    }
}
