using FluentAssertions;
using OrqentraApi.Connectors.Dynamics365BusinessCentral;
using OrqentraApi.Connectors.Framework;
using OrqentraApi.Connectors.Framework.Configuration;
using OrqentraApi.Connectors.Framework.Execution;
using static OrqentraApi.Tests.Connectors.Dynamics365BusinessCentral.BusinessCentralTestData;
using Keys = OrqentraApi.Connectors.Dynamics365BusinessCentral.BusinessCentralConfigurationProvider.Keys;

namespace OrqentraApi.Tests.Connectors.Dynamics365BusinessCentral;

/// <summary>
/// Business Central S1 — the GENERIC eligibility gate closed over Business Central's runtime
/// configuration, and the builder's defence in depth behind it.
///
/// No source-specific eligibility exists: these are the generic ownership states a never-legacy
/// connector can be in, asserted through the one generic service. The builder is reached only when
/// the gate approves, and the builder-defence cases are driven THROUGH the gate — the approved facts
/// cannot be minted anywhere else.
/// </summary>
public sealed class BusinessCentralEligibilityTests
{
    private const string Org = "0bc20000-0000-4000-8000-0000000000a1";
    private static readonly Guid Connector = Guid.Parse("0bc20000-0000-4000-8000-000000000001");

    /// <summary>The real builder, counted, so "never invoked" is provable.</summary>
    private sealed class CountingBuilder
        : IConnectorRuntimeConfigurationBuilder<BusinessCentralRuntimeConfiguration>
    {
        private readonly BusinessCentralRuntimeConfigurationBuilder _inner = new();
        public int Invocations { get; private set; }
        public string SourceSystem => _inner.SourceSystem;

        public ConnectorRuntimeConfigurationBuildResult<BusinessCentralRuntimeConfiguration> Build(
            ApprovedExecutionFacts facts)
        {
            Invocations++;
            return _inner.Build(facts);
        }
    }

    private sealed record Rig(
        IConnectorExecutionEligibilityService<BusinessCentralRuntimeConfiguration> Gate,
        StubConfigurationRepository Store,
        CountingBuilder Builder);

    private static Rig Build(
        long revision,
        long? verified = null,
        Guid? pending = null,
        int? schemaVersion = null,
        ConnectorConfigurationDocument? document = null,
        Dictionary<string, string>? legacySnapshot = null,
        string? credentialRef = null,
        string sourceSystem = BusinessCentralSourceIdentity.SourceSystem)
    {
        var store = new StubConfigurationRepository();
        store.Rows.Add(new StubConfigurationRepository.Row
        {
            ConnectorId = Connector,
            OrganizationId = Org,
            SourceSystem = sourceSystem,
            CredentialRef = credentialRef ?? CanonicalReference(Org, Connector),
            Revision = revision,
            SchemaVersion = schemaVersion
                ?? (revision > 0 ? BusinessCentralConfigurationProvider.CurrentSchemaVersion : null),
            VerifiedRevision = verified,
            Pending = pending,
            PendingSince = pending is null ? null : DateTimeOffset.UtcNow,
            Document = document ?? (revision > 0 ? StoredDocument() : ConnectorConfigurationDocument.Empty),
            LegacySnapshot = legacySnapshot,
        });

        var builder = new CountingBuilder();
        var gate = new ConnectorExecutionEligibilityService<BusinessCentralRuntimeConfiguration>(
            store, Providers(), OrqentraApi.Tests.Secrets.TestVaultConfig.Build(), builder);

        return new Rig(gate, store, builder);
    }

    private static ConnectorExecutionContext Context(string organizationId = Org)
        => ConnectorExecutionContext.ForOrganization(organizationId, Connector);

    private static async Task<ConnectorOwnershipState> OwnershipOf(Rig rig)
        => (await rig.Store.GetOwnershipRowAsync(Org, Connector))!.Ownership;

    // ── The generic states a new connector can occupy ─────────────────────────

    [Fact]
    public async Task UnconfiguredGeneric_IsBlockedAsUnconfigured_ForBothIntents()
    {
        var rig = Build(revision: 0);

        (await OwnershipOf(rig)).Should().Be(ConnectorOwnershipState.UnconfiguredGeneric);

        foreach (var resolution in new[]
                 {
                     await rig.Gate.ResolveOperationalAsync(Context()),
                     await rig.Gate.ResolveDesiredForVerificationAsync(Context()),
                 })
        {
            resolution.Eligibility.Should().Be(ConnectorExecutionEligibility.Blocked);
            resolution.BlockedReason.Should().Be(ConnectorExecutionBlockedReason.Unconfigured);
        }

        rig.Builder.Invocations.Should().Be(0);
    }

    [Fact]
    public async Task GenericInitialUnverified_CannotBeActedOn_ButCanBeTested()
    {
        var rig = Build(revision: 1);

        (await OwnershipOf(rig)).Should().Be(ConnectorOwnershipState.GenericInitialUnverified);

        var operational = await rig.Gate.ResolveOperationalAsync(Context());
        operational.BlockedReason.Should().Be(ConnectorExecutionBlockedReason.NotVerified);
        rig.Builder.Invocations.Should().Be(0, "a blocked connector never reaches the builder");

        var desired = await rig.Gate.ResolveDesiredForVerificationAsync(Context());
        desired.IsEligible.Should().BeTrue();
        desired.CanVerify.Should().BeTrue("there is no fallback, so verifying this epoch is the way forward");
        desired.ConfigurationRevision.Should().Be(1);
        desired.SourceSystem.Should().Be(BusinessCentralSourceIdentity.SourceSystem);
    }

    [Fact]
    public async Task GenericActive_IsEligible_OnlyOnceAVerifiedEpochExists_AndProjectsTheApprovedFacts()
    {
        var rig = Build(revision: 1, verified: 1);

        (await OwnershipOf(rig)).Should().Be(ConnectorOwnershipState.GenericActive);

        var resolution = await rig.Gate.ResolveOperationalAsync(Context());

        resolution.IsEligible.Should().BeTrue();
        var configuration = resolution.Configuration!;
        configuration.OrganizationId.Should().Be(Org);
        configuration.ConnectorId.Should().Be(Connector);
        configuration.EntraTenantId.Should().Be(Guid.Parse(TenantId));
        configuration.ClientId.Should().Be(Guid.Parse(ClientId));
        configuration.CompanyId.Should().Be(Guid.Parse(CompanyId));
        configuration.EnvironmentName.Should().Be(BusinessCentralTestData.Environment);
        configuration.SyncSalesOrders.Should().BeTrue();
        configuration.SyncInventoryLedgerEntries.Should().BeTrue();
        configuration.InitialLookbackDays.Should().Be(30);
        configuration.CredentialReference.ToString().Should().Be(CanonicalReference(Org, Connector));
        configuration.ConfigurationRevision.Should().Be(1);
        configuration.EntraTenantId.ToString("D").Should().Be(TenantId, "a canonical GUID round-trips exactly");
    }

    [Fact]
    public async Task GenericUnverifiedUpdate_IsBlockedOperationally_UntilTheNewEpochIsVerified()
    {
        var rig = Build(revision: 2, verified: 1);

        (await OwnershipOf(rig)).Should().Be(ConnectorOwnershipState.GenericUnverifiedUpdate);

        (await rig.Gate.ResolveOperationalAsync(Context())).BlockedReason
            .Should().Be(ConnectorExecutionBlockedReason.NotVerified);

        var desired = await rig.Gate.ResolveDesiredForVerificationAsync(Context());
        desired.IsEligible.Should().BeTrue();
        desired.ConfigurationRevision.Should().Be(2, "the test certifies the NEW epoch, never the old one");
    }

    [Fact]
    public async Task RecoveryRequired_BlocksBothIntents_BeforeTheBuilder()
    {
        var rig = Build(revision: 2, verified: 1, pending: Guid.NewGuid());

        (await OwnershipOf(rig)).Should().Be(ConnectorOwnershipState.RecoveryRequired);

        (await rig.Gate.ResolveOperationalAsync(Context())).BlockedReason
            .Should().Be(ConnectorExecutionBlockedReason.RecoveryRequired);
        (await rig.Gate.ResolveDesiredForVerificationAsync(Context())).BlockedReason
            .Should().Be(ConnectorExecutionBlockedReason.RecoveryRequired);
        rig.Builder.Invocations.Should().Be(0);
    }

    [Fact]
    public async Task AForeignSchemaVersion_IsBlocked()
    {
        var rig = Build(revision: 1, verified: 1, schemaVersion: 2);

        (await rig.Gate.ResolveOperationalAsync(Context())).BlockedReason
            .Should().Be(ConnectorExecutionBlockedReason.SchemaUnsupported);
        rig.Builder.Invocations.Should().Be(0);
    }

    [Fact]
    public async Task ACredentialReferenceForAnotherConnector_IsBlockedBeforeTheBuilder()
    {
        var rig = Build(revision: 1, verified: 1,
            credentialRef: CanonicalReference(Org, Guid.Parse("0bc20000-0000-4000-8000-0000000000ff")));

        (await rig.Gate.ResolveOperationalAsync(Context())).BlockedReason
            .Should().Be(ConnectorExecutionBlockedReason.CredentialInvalid);
        rig.Builder.Invocations.Should().Be(0);
    }

    [Fact]
    public async Task AnotherTenantsConnector_IsNotFound()
    {
        var rig = Build(revision: 1, verified: 1);

        (await rig.Gate.ResolveOperationalAsync(Context("0bc20000-0000-4000-8000-0000000000b2")))
            .Eligibility.Should().Be(ConnectorExecutionEligibility.NotFound);
    }

    [Fact]
    public async Task ABusinessCentralGate_NeverRunsAgainstAnotherSourcesRow()
    {
        // Exact ordinal pairing: a builder for dynamics365_business_central used on an odoo row — or
        // on a case variant of its own identity — is a composition fault, and throws.
        foreach (var source in new[] { "odoo", "Dynamics365_Business_Central" })
        {
            var rig = Build(revision: 1, verified: 1, sourceSystem: source);

            var act = () => rig.Gate.ResolveOperationalAsync(Context());

            await act.Should().ThrowAsync<InvalidOperationException>();
            rig.Builder.Invocations.Should().Be(0);
        }
    }

    // ── No legacy fallback ────────────────────────────────────────────────────

    [Fact]
    public async Task ALegacySnapshotOnABusinessCentralRow_IsNeverInterpreted_TheBuilderFailsClosed()
    {
        // Registration refuses the reserved key, so this row cannot arise through the application.
        // If it ever did, the generic layer would hand the builder a fallback — and Business Central
        // has none to interpret.
        var rig = Build(revision: 0, legacySnapshot: new Dictionary<string, string> { ["url"] = "x" });

        var resolution = await rig.Gate.ResolveOperationalAsync(Context());

        resolution.IsEligible.Should().BeFalse();
        resolution.BlockedReason.Should().Be(ConnectorExecutionBlockedReason.CredentialInvalid);
        resolution.Reason.Should().Contain("no source-managed configuration fallback");
    }

    // ── Builder defence in depth, driven through the gate ─────────────────────

    public static TheoryData<string, object?> MalformedStoredValues => new()
    {
        { Keys.EntraTenantId, "0BC10000-0000-4000-8000-00000000E001" },     // uppercase
        { Keys.EntraTenantId, "{0bc10000-0000-4000-8000-00000000e001}" },   // braces
        { Keys.ClientId, "00000000-0000-0000-0000-000000000000" },          // nil GUID
        { Keys.ClientId, "0bc10000-0000-4000-8000-00000000c00g" },          // non-hex
        { Keys.CompanyId, "0bc100000000400080000000000000f001" },           // no hyphens
        { Keys.CompanyId, null },                                           // absent
        { Keys.EnvironmentName, "1production" },                            // must start with a letter
        { Keys.EnvironmentName, "production\n" },                           // trailing newline
        { Keys.EnvironmentName, "prod/../other" },                          // path characters
        { Keys.InitialLookbackDays, 0L },
        { Keys.InitialLookbackDays, 366L },
        { Keys.InitialLookbackDays, "30" },                                 // wrong kind
        { Keys.SyncSalesOrders, "true" },                                   // wrong kind
        { Keys.SyncInventoryLedgerEntries, null },                          // absent
    };

    [Theory]
    [MemberData(nameof(MalformedStoredValues))]
    public async Task AStoredDocumentThatBypassedValidation_IsRefusedByTheBuilder(string key, object? value)
    {
        var values = StoredValues();
        if (value is null) values.Remove(key);
        else values[key] = value;

        var rig = Build(revision: 1, verified: 1, document: Document(values));

        var resolution = await rig.Gate.ResolveOperationalAsync(Context());

        rig.Builder.Invocations.Should().Be(1, "the gate approved, so the builder was reached — and refused");
        resolution.IsEligible.Should().BeFalse();
        resolution.BlockedReason.Should().Be(ConnectorExecutionBlockedReason.CredentialInvalid);
        resolution.Reason.Should().Contain(key);
        if (value is string text)
            resolution.Reason.Should().NotContain(text, "a refusal names the field, never its value");
    }

    [Fact]
    public async Task AStoredDocumentEnablingNoStream_IsRefusedByTheBuilder()
    {
        var values = StoredValues();
        values[Keys.SyncSalesOrders] = false;
        values[Keys.SyncInventoryLedgerEntries] = false;

        var rig = Build(revision: 1, verified: 1, document: Document(values));

        var resolution = await rig.Gate.ResolveOperationalAsync(Context());

        resolution.IsEligible.Should().BeFalse();
        resolution.Reason.Should().Contain("no Business Central sync stream");
    }

    [Fact]
    public async Task ASingleEnabledStream_IsEnough()
    {
        var values = StoredValues();
        values[Keys.SyncSalesOrders] = false;

        var rig = Build(revision: 1, verified: 1, document: Document(values));

        var resolution = await rig.Gate.ResolveOperationalAsync(Context());

        resolution.IsEligible.Should().BeTrue();
        resolution.Configuration!.SyncSalesOrders.Should().BeFalse();
        resolution.Configuration.SyncInventoryLedgerEntries.Should().BeTrue();
    }
}
