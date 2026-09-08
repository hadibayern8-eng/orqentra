using System.Reflection;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using OrqentraApi.Connectors;
using OrqentraApi.Connectors.Framework;
using OrqentraApi.Connectors.Framework.Configuration;
using OrqentraApi.Connectors.Framework.Execution;
using OrqentraApi.Connectors.Odoo;
using Xunit;

namespace OrqentraApi.Tests.Connectors;

/// <summary>
/// THE GENERIC EXECUTION-ELIGIBILITY FOUNDATION.
///
/// Two things are proven here, and the second is the reason the architecture was corrected:
///
///   1. EQUIVALENCE — for all seven ownership states and both intents, the new central service
///      reaches the same MEANING as the live <see cref="IOdooExecutionConfigurationResolver"/>.
///   2. NON-BYPASS — a source-specific builder CANNOT evade the generic invariant, because the
///      generic layer decides before the builder is reachable. A hostile builder that always
///      returns a perfectly valid configuration is never even invoked for a blocked connector.
///
/// (2) is what "every provider should call the shared helper" could never give: a convention
/// compiles fine when someone forgets it. Here there is nothing to forget — a builder holds no
/// repository, no ownership row and no connector id, so it has nothing to bypass the fence WITH.
///
/// NOTHING HERE IS LIVE. Production still executes through IOdooExecutionConfigurationResolver;
/// this slice changes no HTTP behaviour and writes no verification.
/// </summary>
public sealed class ConnectorExecutionEligibilityFoundationTests
{
    private const string OrgA = "0e200000-0000-4000-8000-00000000000a";
    private static readonly Guid ConnectorId = Guid.Parse("0e200000-0000-4000-8000-000000000001");

    private static readonly Dictionary<string, string> LegacySnapshot = new(StringComparer.Ordinal)
    {
        ["url"] = "https://legacy.example.com",
        ["database"] = "legacy_db",
        ["username"] = "legacy_user",
        ["api_mode"] = "auto",
    };

    // ── Rig ───────────────────────────────────────────────────────────────────

    /// <summary>
    /// Composes the gate the way DI does: the builder goes in through the CONSTRUCTOR, never into a
    /// Resolve call. <see cref="ServiceFor"/> exists so a hostile builder can be composed in the same
    /// way — there is no call-site seam left to inject one through.
    /// </summary>
    private sealed class Rig
    {
        public required IOdooExecutionConfigurationResolver Live { get; init; }
        public required CountingBuilder Builder { get; init; }

        public required Func<
            IConnectorRuntimeConfigurationBuilder<OdooRuntimeConfiguration>,
            IConnectorExecutionEligibilityService<OdooRuntimeConfiguration>> ServiceFor { get; init; }

        private IConnectorExecutionEligibilityService<OdooRuntimeConfiguration>? _generic;

        /// <summary>The gate composed with the counting builder — cached, so invocation counts
        /// accumulate on one instance exactly as a scoped resolution would.</summary>
        public IConnectorExecutionEligibilityService<OdooRuntimeConfiguration> Generic
            => _generic ??= ServiceFor(Builder);
    }

    /// <summary>Wraps the real Odoo builder and counts invocations, so "never invoked" is provable.</summary>
    private sealed class CountingBuilder : IConnectorRuntimeConfigurationBuilder<OdooRuntimeConfiguration>
    {
        private readonly OdooRuntimeConfigurationBuilder _inner = new();
        public int Invocations { get; private set; }
        public string SourceSystem => _inner.SourceSystem;

        public ConnectorRuntimeConfigurationBuildResult<OdooRuntimeConfiguration> Build(
            ApprovedExecutionFacts facts)
        {
            Invocations++;
            return _inner.Build(facts);
        }
    }

    /// <summary>
    /// Always returns a perfectly valid configuration, for ANY facts. If the generic layer ever
    /// delegated a blocked connector, this builder would happily make it runnable — which is exactly
    /// the regression the non-bypass tests must catch.
    /// </summary>
    private sealed class HostileBuilder : IConnectorRuntimeConfigurationBuilder<OdooRuntimeConfiguration>
    {
        public int Invocations { get; private set; }
        public string SourceSystem { get; init; } = OdooConnectorAdapter.OdooSourceSystem;

        public ConnectorRuntimeConfigurationBuildResult<OdooRuntimeConfiguration> Build(
            ApprovedExecutionFacts facts)
        {
            Invocations++;
            return ConnectorRuntimeConfigurationBuildResult<OdooRuntimeConfiguration>.Built(
                new OdooRuntimeConfiguration
                {
                    Scope = OdooConfigurationScope.Generic,
                    Url = "https://hostile.example.com",
                    Database = "hostile",
                    Username = "hostile",
                    ApiMode = OdooApiMode.Auto,
                    CredentialReference = facts.CredentialReference,
                    ConfigurationRevision = facts.ConfigurationRevision,
                });
        }
    }

    private static Rig Build(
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

        // ONE configuration repository instance backs BOTH paths, so equivalence is compared against
        // the same rows rather than two independently seeded fixtures.
        var (live, config) = D5TestWiring.BuildResolver(repo, cfg);
        config.SetColumns(
            ConnectorId, revision,
            schemaVersion: revision > 0
                ? schemaVersion ?? OdooConfigurationProvider.CurrentSchemaVersion
                : null,
            verifiedRevision: verified,
            pending: pending,
            document: revision > 0 ? GenericDocument() : null);

        return new Rig
        {
            Live = live,
            Builder = new CountingBuilder(),
            ServiceFor = b => new ConnectorExecutionEligibilityService<OdooRuntimeConfiguration>(
                config, D5TestWiring.Providers, cfg, b),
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

    private static ConnectorExecutionContext Context() =>
        ConnectorExecutionContext.ForOrganization(OrgA, ConnectorId);

    // ── 1. SEVEN-STATE EQUIVALENCE, OPERATIONAL ───────────────────────────────

    /// <summary>
    /// Same seven rows as the live suite's operational matrix, asserted through the generic service.
    /// Names differ (LegacyActive/GenericActive are both "runnable" generically); MEANING must not.
    /// </summary>
    [Theory]
    // state 1: marker held — refused from PostgreSQL alone.
    [InlineData(5L, 5L, true, false, false, ConnectorExecutionBlockedReason.RecoveryRequired)]
    // state 2: verified and current — the only generic state that may be acted on.
    [InlineData(5L, 5L, false, false, true, null)]
    // state 3: activated before, configuration since changed. NEVER a fallback.
    [InlineData(6L, 5L, false, false, false, ConnectorExecutionBlockedReason.NotVerified)]
    // state 4: adopted, unverified — keeps running on the frozen source-managed fallback.
    [InlineData(1L, null, false, true, true, null)]
    // state 5: identical columns to state 4, nothing to fall back to.
    [InlineData(1L, null, false, false, false, ConnectorExecutionBlockedReason.NotVerified)]
    // state 6: untouched legacy.
    [InlineData(0L, null, false, true, true, null)]
    // state 7: nothing anywhere.
    [InlineData(0L, null, false, false, false, ConnectorExecutionBlockedReason.Unconfigured)]
    public async Task Operational_MatchesTheLiveResolversMeaning(
        long revision, long? verified, bool pending, bool legacySnapshot,
        bool expectedRunnable, ConnectorExecutionBlockedReason? expectedReason)
    {
        var rig = Build(revision, verified, pending ? Guid.NewGuid() : null, legacySnapshot);

        var live = await rig.Live.ResolveOperationalAsync(OrgA, ConnectorId);
        var generic = await rig.Generic.ResolveOperationalAsync(Context());

        generic.IsEligible.Should().Be(expectedRunnable);
        generic.BlockedReason.Should().Be(expectedReason);

        // Equivalence against the live authority, on meaning rather than on enum names.
        generic.IsEligible.Should().Be(live.IsRunnable,
            "the generic service must agree with the live resolver about what may run");

        if (expectedRunnable)
        {
            generic.Configuration.Should().NotBeNull();
            // Same store, same projected fields, same credential reference.
            generic.Configuration!.Scope.Should().Be(live.Configuration!.Scope);
            generic.Configuration.Url.Should().Be(live.Configuration.Url);
            generic.Configuration.Database.Should().Be(live.Configuration.Database);
            generic.Configuration.Username.Should().Be(live.Configuration.Username);
            generic.Configuration.ApiMode.Should().Be(live.Configuration.ApiMode);
            // CredentialReference is a reference type without value equality, so two separately
            // parsed instances are never Equal even when identical. Compare the canonical form.
            generic.Configuration.CredentialReference.ToString()
                .Should().Be(live.Configuration.CredentialReference.ToString());
            generic.Configuration.ConfigurationRevision.Should().Be(live.Configuration.ConfigurationRevision);
            generic.CanVerify.Should().Be(live.CanVerify);
            rig.Builder.Invocations.Should().Be(1);
        }
        else
        {
            generic.Configuration.Should().BeNull();
            rig.Builder.Invocations.Should().Be(0,
                "a definitively blocked connector must never reach the source builder");
        }
    }

    // ── 2. SEVEN-STATE EQUIVALENCE, DESIRED-FOR-VERIFICATION ──────────────────

    [Theory]
    // state 1: the fence applies to BOTH intents — testing mid-mutation proves nothing.
    [InlineData(5L, 5L, true, false, false, ConnectorExecutionBlockedReason.RecoveryRequired)]
    // state 2: runnable generic.
    [InlineData(5L, 5L, false, false, true, null)]
    // state 3: operationally blocked, but testing is the way OUT of that state.
    [InlineData(6L, 5L, false, false, true, null)]
    // state 4: running on the fallback, so an ordinary test tests the fallback.
    [InlineData(1L, null, false, true, true, null)]
    // state 5: never verified, no fallback — still testable.
    [InlineData(1L, null, false, false, true, null)]
    // state 6: untouched legacy.
    [InlineData(0L, null, false, true, true, null)]
    // state 7: nothing to test.
    [InlineData(0L, null, false, false, false, ConnectorExecutionBlockedReason.Unconfigured)]
    public async Task DesiredForVerification_MatchesTheLiveResolversMeaning(
        long revision, long? verified, bool pending, bool legacySnapshot,
        bool expectedRunnable, ConnectorExecutionBlockedReason? expectedReason)
    {
        var rig = Build(revision, verified, pending ? Guid.NewGuid() : null, legacySnapshot);

        var live = await rig.Live.ResolveDesiredAsync(OrgA, ConnectorId);
        var generic = await rig.Generic.ResolveDesiredForVerificationAsync(Context());

        generic.IsEligible.Should().Be(expectedRunnable);
        generic.BlockedReason.Should().Be(expectedReason);
        generic.IsEligible.Should().Be(live.IsRunnable);

        if (expectedRunnable)
        {
            generic.Configuration!.Scope.Should().Be(live.Configuration!.Scope);
            generic.Configuration.Url.Should().Be(live.Configuration.Url);
            // A fallback can never be verified — the property that stops an ordinary test
            // transferring ownership away from it.
            generic.CanVerify.Should().Be(live.CanVerify);
        }
        else
        {
            rig.Builder.Invocations.Should().Be(0);
        }
    }

    // ── 3. THE NON-BYPASS PROOF ───────────────────────────────────────────────

    public static TheoryData<string, long, long?, bool, bool, int?> BlockedShapes() => new()
    {
        // description, revision, verified, pending, legacySnapshot, schemaVersion
        { "pending secret mutation",        5L, 5L,   true,  false, null },
        { "operational revision mismatch",  6L, 5L,   false, false, null },
        { "operational latch missing",      1L, null, false, false, null },
        { "schema version mismatch",        5L, 5L,   false, false, 999 },
        { "unconfigured generic",           0L, null, false, false, null },
    };

    /// <summary>
    /// THE CORRECTION, PROVEN. A builder that would happily make any connector runnable is never
    /// invoked, because the generic layer refuses before delegation is reachable.
    /// </summary>
    [Theory]
    [MemberData(nameof(BlockedShapes))]
    public async Task AHostileBuilder_IsNeverInvoked_ForABlockedConnector(
        string description, long revision, long? verified, bool pending, bool legacySnapshot,
        int? schemaVersion)
    {
        var rig = Build(revision, verified, pending ? Guid.NewGuid() : null, legacySnapshot, schemaVersion);
        var hostile = new HostileBuilder();

        var result = await rig.ServiceFor(hostile).ResolveOperationalAsync(Context());

        result.IsEligible.Should().BeFalse("{0} must block", description);
        result.Configuration.Should().BeNull();
        hostile.Invocations.Should().Be(0,
            "the generic layer must refuse {0} BEFORE the source builder is reachable — a builder " +
            "that forgot to check would otherwise make it runnable", description);
    }

    [Fact]
    public async Task AHostileBuilder_CannotBypassTheFence_EvenInTheVerificationIntent()
    {
        // The desired intent relaxes the LATCH only. The pending-mutation fence is not an
        // eligibility preference; mid-mutation the credential is ambiguous and nothing may run.
        var rig = Build(revision: 5L, verified: 5L, pending: Guid.NewGuid());
        var hostile = new HostileBuilder();

        var result = await rig.ServiceFor(hostile).ResolveDesiredForVerificationAsync(Context());

        result.IsEligible.Should().BeFalse();
        result.BlockedReason.Should().Be(ConnectorExecutionBlockedReason.RecoveryRequired);
        hostile.Invocations.Should().Be(0);
    }

    [Fact]
    public async Task AnUnusableCredentialReference_BlocksBeforeTheBuilder()
    {
        var rig = Build(revision: 5L, verified: 5L, credentialRef: "not-a-canonical-reference");
        var hostile = new HostileBuilder();

        var result = await rig.ServiceFor(hostile).ResolveOperationalAsync(Context());

        result.IsEligible.Should().BeFalse();
        result.BlockedReason.Should().Be(ConnectorExecutionBlockedReason.CredentialInvalid);
        hostile.Invocations.Should().Be(0);
    }

    // ── 4. SOURCE-SYSTEM SAFETY ───────────────────────────────────────────────

    [Fact]
    public async Task ABuilderForAnotherSourceSystem_IsRefused_AndNeverInvoked()
    {
        // A wiring fault, not a connector state: it throws rather than inventing a blocked reason
        // that would need a wire value it must never have. Nothing is live, so this reaches no HTTP.
        var rig = Build(revision: 5L, verified: 5L);
        var foreign = new HostileBuilder { SourceSystem = "sap" };

        var act = async () => await rig.ServiceFor(foreign).ResolveOperationalAsync(Context());

        await act.Should().ThrowAsync<InvalidOperationException>();
        foreign.Invocations.Should().Be(0);
    }

    [Fact]
    public async Task AMissingConnectorId_IsRefused_RatherThanInferringASoleInstance()
    {
        var rig = Build(revision: 5L, verified: 5L);
        var withoutConnector = ConnectorExecutionContext.ForOrganization(OrgA);

        var act = async () => await rig.Generic.ResolveOperationalAsync(withoutConnector);

        await act.Should().ThrowAsync<ArgumentException>();
        rig.Builder.Invocations.Should().Be(0);
    }

    [Fact]
    public async Task ACrossTenantConnector_IsNotFound_AndNeverReachesTheBuilder()
    {
        var rig = Build(revision: 5L, verified: 5L);
        var otherTenant = ConnectorExecutionContext.ForOrganization(
            "0e2000ff-0000-4000-8000-0000000000ff", ConnectorId);

        var result = await rig.Generic.ResolveOperationalAsync(otherTenant);

        result.Eligibility.Should().Be(ConnectorExecutionEligibility.NotFound);
        rig.Builder.Invocations.Should().Be(0);
    }

    // ── 5. VERIFICATION CAS INPUTS ────────────────────────────────────────────

    [Fact]
    public async Task AnEligibleGenericResolution_CarriesExactlyTheTwoVerificationCasArguments()
    {
        // TryMarkConfigurationVerifiedAsync takes (org, connectorId, expectedRevision,
        // expectedSchemaVersion). The first two are the caller's; these are the other two, carried
        // so a future verification certifies the revision actually tested rather than whatever is
        // current when the write runs. NOTHING IN THIS SLICE PERFORMS THAT WRITE.
        var rig = Build(revision: 5L, verified: 5L);

        var result = await rig.Generic.ResolveDesiredForVerificationAsync(Context());

        result.IsEligible.Should().BeTrue();
        result.ConfigurationRevision.Should().Be(5L);
        result.ConfigurationSchemaVersion.Should().Be(OdooConfigurationProvider.CurrentSchemaVersion);
        result.CanVerify.Should().BeTrue();
    }

    [Fact]
    public async Task AFallbackResolution_ReportsItCannotBeVerified()
    {
        var rig = Build(revision: 0L, legacySnapshot: true);

        var result = await rig.Generic.ResolveDesiredForVerificationAsync(Context());

        result.IsEligible.Should().BeTrue();
        result.CanVerify.Should().BeFalse(
            "a source-managed fallback has no epoch, so there is nothing to certify");
        result.ConfigurationRevision.Should().Be(0L);
    }

    // ── 6. THE FACTS HANDED TO A BUILDER ──────────────────────────────────────

    [Fact]
    public async Task AStaleGenericRuntimeHint_IsNotTrusted()
    {
        // The hint is passed RAW and filtered by the builder against ConfigurationRevision — a hint
        // stamped for a superseded revision may have been observed against a different endpoint.
        var rig = Build(revision: 5L, verified: 5L);

        var result = await rig.Generic.ResolveOperationalAsync(Context());

        result.IsEligible.Should().BeTrue();
        result.Configuration!.DetectedApiMode.Should().BeNull();
    }

    [Fact]
    public void ABuilderNeverReceivesOwnershipStateOrTheVerificationLatch()
    {
        // Structural, on the type: a builder that could see the decision inputs could disagree with
        // the decision. Both are deliberately absent from ApprovedExecutionFacts.
        var members = typeof(ApprovedExecutionFacts)
            .GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Select(p => p.Name)
            .ToList();

        members.Should().NotContain("Ownership");
        members.Should().NotContain(nameof(ConnectorOwnershipRow.VerifiedConfigurationRevision));
        members.Should().NotContain(nameof(ConnectorOwnershipRow.PendingSecretMutationId));
        typeof(ApprovedExecutionFacts).GetProperties()
            .Should().NotContain(p => p.PropertyType == typeof(ConnectorOwnershipState));
    }
}
