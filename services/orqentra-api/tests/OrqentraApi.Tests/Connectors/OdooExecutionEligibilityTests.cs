using OrqentraApi.Connectors.Framework;
using OrqentraApi.Connectors.Framework.Execution;
using OrqentraApi.Connectors;
using System.Reflection;
using FluentAssertions;
using OrqentraApi.Connectors.Framework.Configuration;
using OrqentraApi.Connectors.Odoo;

namespace OrqentraApi.Tests.Connectors;

/// <summary>
/// T17/T21 — WHAT MAY ACTUALLY RUN, IN EVERY OWNERSHIP STATE.
///
/// This is the behavioural replacement for D4's temporary
/// <c>ConnectorGenericExecutionGuardTests</c>. That guard asserted that NO generic execution
/// consumer existed, which was the only available guarantee while no eligibility gate had been
/// built. D5 built the gate, so the guarantee changes shape and gets stronger:
///
///     old:  generic configuration is never consumed by execution
///     new:  generic configuration IS consumed, and only when it is eligible
///
/// OPERATIONAL eligibility is asserted against the GENERIC engine —
/// <c>IConnectorExecutionEligibilityService&lt;OdooRuntimeConfiguration&gt;</c> — which sync,
/// discovery and backfill all reach through the generic operational orchestrator, and which the
/// scheduler reaches by delegating to the shared sync funnel. The old resolver's operational entry
/// point is RETIRED; what remains of it answers only the two legacy questions exercised further down
/// (what an ordinary test should test, and what first activation may certify).
/// </summary>
public sealed class OdooExecutionEligibilityTests
{
    private const string OrgA = "0e100000-0000-4000-8000-00000000000a";
    private static readonly Guid ConnectorId = Guid.Parse("0e100000-0000-4000-8000-000000000001");

    private static readonly Dictionary<string, string> LegacySnapshot = new(StringComparer.Ordinal)
    {
        ["url"] = "https://odoo.example.com",
        ["database"] = "orqentra_db",
        ["username"] = "admin",
        ["api_mode"] = "auto",
    };

    private static (IOdooExecutionConfigurationResolver Resolver, InMemoryConnectorRepository Repo,
        LegacyBackedConfigurationRepository Config) Build(
        long revision, long? verified = null, Guid? pending = null, bool legacySnapshot = false,
        int? schemaVersion = null, string? credentialRef = null)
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

        var (resolver, config) = D5TestWiring.BuildResolver(repo, cfg);
        config.SetColumns(
            ConnectorId, revision,
            schemaVersion: revision > 0
                ? schemaVersion ?? OdooConfigurationProvider.CurrentSchemaVersion
                : null,
            verifiedRevision: verified,
            pending: pending,
            document: revision > 0 ? GenericDocument() : null);

        return (resolver, repo, config);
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

    /// <summary>The operational answer, from the gate that actually decides it.</summary>
    private static Task<ConnectorExecutionResolution<OdooRuntimeConfiguration>> OperationalAsync(
        LegacyBackedConfigurationRepository config)
        => D5TestWiring.OperationalEligibility(config)
            .ResolveOperationalAsync(ConnectorExecutionContext.ForOrganization(OrgA, ConnectorId));

    // ── T17: the operational matrix ───────────────────────────────────────────

    /// <summary>
    /// OPERATIONAL ELIGIBILITY — sync, discovery, backfill, scheduler — in EVERY ownership state,
    /// asserted against the generic engine, which is now the only operational authority.
    ///
    /// THE EXPECTATIONS ARE THE APPROVED SEVEN-STATE MODEL, WRITTEN OUT. This theory used to assert the
    /// retired <c>ResolveOperationalAsync</c>'s own status vocabulary. The same seven rows are now pinned
    /// against the gate's PUBLIC blocked reason and, for the three runnable states, against the STORE
    /// the configuration came from — stronger than "runnable", because running state 4 on the generic
    /// candidate would be exactly the ownership violation the model exists to prevent.
    ///
    /// The two NotVerified rows arrive from opposite directions: state 3 has a working configuration
    /// it may no longer use, state 5 has never had one. Neither may fall back, and state 3 specifically
    /// must not, because the latch proves it already surrendered legacy ownership.
    /// </summary>
    [Theory]
    // state 1 RecoveryRequired: a held marker outranks everything — refused from PostgreSQL alone.
    [InlineData(5L, 5L, true, false, ConnectorExecutionBlockedReason.RecoveryRequired, null)]
    // state 2 GenericActive: verified and current — the ONLY state generic configuration may run.
    [InlineData(5L, 5L, false, false, null, OdooConfigurationScope.Generic)]
    // state 3 GenericUnverifiedUpdate: activated before, changed since. NEVER a fallback.
    [InlineData(6L, 5L, false, false, ConnectorExecutionBlockedReason.NotVerified, null)]
    // state 4 LegacyAdoptionCandidate: adopted, unverified — keeps running on FROZEN legacy.
    [InlineData(1L, null, false, true, null, OdooConfigurationScope.Legacy)]
    // state 5 GenericInitialUnverified: identical columns to state 4, nothing to fall back to.
    [InlineData(1L, null, false, false, ConnectorExecutionBlockedReason.NotVerified, null)]
    // state 6 LegacyManaged: untouched legacy.
    [InlineData(0L, null, false, true, null, OdooConfigurationScope.Legacy)]
    // state 7 UnconfiguredGeneric: nothing anywhere.
    [InlineData(0L, null, false, false, ConnectorExecutionBlockedReason.Unconfigured, null)]
    public async Task OperationalEligibility_FollowsTheSevenStateOwnershipModel(
        long revision, long? verified, bool pending, bool legacySnapshot,
        ConnectorExecutionBlockedReason? expectedReason, OdooConfigurationScope? expectedScope)
    {
        var (_, _, config) = Build(
            revision, verified, pending ? Guid.NewGuid() : null, legacySnapshot);

        var resolution = await OperationalAsync(config);

        resolution.BlockedReason.Should().Be(expectedReason);
        resolution.IsEligible.Should().Be(expectedReason is null);

        if (expectedScope is { } scope)
        {
            resolution.Configuration.Should().NotBeNull();
            resolution.Configuration!.Scope.Should().Be(scope,
                "a runnable connector must run on the store its ownership state selects");
        }
        else
        {
            resolution.Configuration.Should().BeNull(
                "a refused connector must never be handed a configuration to act on");
        }
    }

    /// <summary>
    /// A runnable state resolves against the RIGHT store, which is the whole point of the split.
    /// </summary>
    [Fact]
    public async Task AnActiveGenericConnector_RunsOnTheGenericDocument_NotTheSnapshot()
    {
        var (_, _, config) = Build(revision: 5, verified: 5, legacySnapshot: true);

        var resolution = await OperationalAsync(config);

        resolution.Configuration!.Scope.Should().Be(OdooConfigurationScope.Generic);
        resolution.Configuration.Url.Should().Be("https://generic.example.com",
            "the latch dominates the snapshot, so the retained legacy values must be ignored");
    }

    [Fact]
    public async Task ACandidate_RunsOnTheFrozenSnapshot_NotTheGenericCandidate()
    {
        var (_, _, config) = Build(revision: 1, verified: null, legacySnapshot: true);

        var resolution = await OperationalAsync(config);

        resolution.Configuration!.Scope.Should().Be(OdooConfigurationScope.Legacy);
        resolution.Configuration.Url.Should().Be("https://odoo.example.com",
            "the candidate is frozen: it keeps running on exactly what was working");
    }

    /// <summary>Schema drift blocks execution rather than silently reinterpreting a document.</summary>
    [Fact]
    public async Task AStoredSchemaFromAnotherVersion_BlocksExecution()
    {
        var (_, _, config) = Build(revision: 5, verified: 5, schemaVersion: 99);

        (await OperationalAsync(config)).BlockedReason
            .Should().Be(ConnectorExecutionBlockedReason.SchemaUnsupported);
    }

    /// <summary>A present-but-unusable reference is Invalid, never "unconfigured".</summary>
    [Fact]
    public async Task AnUnusableCredentialReference_IsInvalid_NotUnconfigured()
    {
        var (_, _, config) = Build(revision: 5, verified: 5, credentialRef: "nonsense");

        (await OperationalAsync(config)).BlockedReason
            .Should().Be(ConnectorExecutionBlockedReason.CredentialInvalid,
                "an operator with a corrupt reference must be sent to investigate, not to reconfigure");
    }

    // ── T21: operational vs desired ───────────────────────────────────────────

    /// <summary>
    /// The distinction that stops an Operate-role caller from surrendering legacy ownership.
    ///
    /// In state 4 an ordinary test resolves the FROZEN LEGACY configuration and comes back with
    /// <c>CanVerify = false</c>. So a manager can check that the connector still works, and cannot
    /// activate it by doing so — activation is a separate Manage-gated route resolving a different
    /// thing.
    /// </summary>
    [Fact]
    public async Task InTheCandidateState_AnOrdinaryTestResolvesLegacyAndMayNotVerify()
    {
        var (resolver, _, _) = Build(revision: 1, verified: null, legacySnapshot: true);

        var desired = await resolver.ResolveDesiredAsync(OrgA, ConnectorId);
        desired.Configuration!.Scope.Should().Be(OdooConfigurationScope.Legacy);
        desired.CanVerify.Should().BeFalse(
            "verifying a candidate IS the ownership transition, and that belongs to one route");

        var activation = await resolver.ResolveCandidateForActivationAsync(OrgA, ConnectorId);
        activation.Configuration!.Scope.Should().Be(OdooConfigurationScope.Generic);
        activation.CanVerify.Should().BeTrue("this is the path that may set the latch");
    }

    /// <summary>
    /// State 5 is the mirror image: operationally blocked, yet an ordinary test resolves the
    /// DESIRED generic configuration and may verify it — because there is no legacy ownership to
    /// give up, and the write that created this state was already Manage-gated.
    /// </summary>
    [Fact]
    public async Task InTheInitialUnverifiedState_AnOrdinaryTestResolvesGenericAndMayVerify()
    {
        var (resolver, _, config) = Build(revision: 1, verified: null, legacySnapshot: false);

        (await OperationalAsync(config)).BlockedReason
            .Should().Be(ConnectorExecutionBlockedReason.NotVerified);

        var desired = await resolver.ResolveDesiredAsync(OrgA, ConnectorId);
        desired.Configuration!.Scope.Should().Be(OdooConfigurationScope.Generic);
        desired.CanVerify.Should().BeTrue();
    }

    /// <summary>Activation is refused everywhere except the candidate state.</summary>
    [Theory]
    [InlineData(5L, 5L, false)]     // state 2
    [InlineData(6L, 5L, false)]     // state 3
    [InlineData(1L, null, false)]   // state 5
    [InlineData(0L, null, true)]    // state 6
    [InlineData(0L, null, false)]   // state 7
    public async Task ActivationIsRefused_OutsideTheCandidateState(
        long revision, long? verified, bool legacySnapshot)
    {
        var (resolver, _, _) = Build(revision, verified, null, legacySnapshot);

        (await resolver.ResolveCandidateForActivationAsync(OrgA, ConnectorId)).Status
            .Should().Be(OdooExecutionResolutionStatus.NotCandidate);
    }

    // ── The structural half: nobody can get configuration anywhere else ───────

    /// <summary>
    /// ONLY LEGACY TEST-CONNECTION STILL TAKES THE OLD RESOLVER — for a question the operational gate
    /// deliberately does not answer.
    ///
    /// This used to assert that every Odoo execution service took the resolver, because the resolver
    /// WAS the gate. Discovery, sync and backfill have all moved onto the generic operational
    /// orchestrator and <c>ResolveOperationalAsync</c> no longer exists. What remains is
    /// <c>OdooConnectorService</c>, whose legacy test-connection calls <c>ResolveDesiredAsync</c>: a
    /// connector whose configuration changed after activation is operationally blocked, and a test is
    /// precisely the way out of that state.
    ///
    /// The scheduler still must not resolve configuration itself — it delegates to the shared sync
    /// funnel, and a configuration dependency here would be a second path to execution.
    /// </summary>
    [Fact]
    public void OnlyLegacyTestConnection_StillTakesTheResolver()
    {
        typeof(OdooConnectorService).GetConstructors().Single().GetParameters()
            .Select(p => p.ParameterType)
            .Should().Contain(typeof(IOdooExecutionConfigurationResolver),
                "legacy test-connection resolves the DESIRED configuration through it");

        foreach (var type in new[]
                 {
                     typeof(OdooDiscoveryService),
                     typeof(OdooBackfillService),
                     typeof(OdooSchedulerService),
                     typeof(OdooDiscoveryExecutor),
                     typeof(OdooSyncExecutor),
                     typeof(OdooBackfillExecutor),
                 })
        {
            type.GetConstructors().SelectMany(c => c.GetParameters())
                .Select(p => p.ParameterType)
                .Should().NotContain(typeof(IOdooExecutionConfigurationResolver),
                    $"{type.Name} is operational: its admission belongs to the generic gate alone");
        }

        typeof(OdooSchedulerService).GetConstructors().SelectMany(c => c.GetParameters())
            .Select(p => p.ParameterType)
            .Should().NotContain(typeof(IConnectorConfigurationRepository),
                "the scheduler inherits the gate by delegating; giving it its own would bypass it");
    }

    /// <summary>
    /// No execution service may be HANDED the configuration repository directly — that is the one
    /// dependency from which a private, ungated read could be built.
    ///
    /// THE LAST EXCEPTION IS NOW GONE. OdooConnectorService used to take it for one legitimate
    /// purpose — patching runtime hints — but the same interface also carries
    /// <c>TryMarkConfigurationVerifiedAsync</c>, so the exception quietly handed the live service the
    /// authority to certify its own configuration. It now takes the one-method
    /// <c>IOdooRuntimeHintStore</c> instead, and NO Odoo execution service can reach the verification
    /// CAS. That authority belongs to the generic orchestrator alone.
    /// </summary>
    [Fact]
    public void NoOdooExecutionService_TakesTheConfigurationRepositoryForItsOwnReads()
    {
        // THE EXECUTORS ARE SWEPT TOO. They are where source execution actually lives now, so a
        // sweep that only covered the facades would stop proving anything the moment work moved.
        foreach (var type in new[]
                 {
                     typeof(OdooDiscoveryService),
                     typeof(OdooBackfillService),
                     typeof(OdooConnectorService),
                     typeof(OdooDiscoveryExecutor),
                     typeof(OdooSyncExecutor),
                     typeof(OdooBackfillExecutor),
                 })
        {
            type.GetConstructors().Single().GetParameters()
                .Select(p => p.ParameterType)
                .Should().NotContain(typeof(IConnectorConfigurationRepository),
                    $"{type.Name} must go through the gate, not read columns for itself, and " +
                    "must not hold the interface that carries the verification compare-and-set");
        }

        // Anti-vacuity: the narrow hint capability really is taken — by the SYNC EXECUTOR now, which is
        // where the detection that produces a hint happens. It moved off OdooConnectorService with the
        // rest of sync execution, and the service is correspondingly narrower rather than the guard
        // being weaker.
        typeof(OdooSyncExecutor).GetConstructors().Single().GetParameters()
            .Select(p => p.ParameterType)
            .Should().Contain(typeof(IOdooRuntimeHintStore));

        typeof(OdooConnectorService).GetConstructors().Single().GetParameters()
            .Select(p => p.ParameterType)
            .Should().NotContain(typeof(IOdooRuntimeHintStore),
                "the service no longer detects anything, so it no longer needs to record a detection");
    }
}
