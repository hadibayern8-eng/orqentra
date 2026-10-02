using OrqentraApi.Tests.Connectors.EventTypeCoverage;
using System.Net;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using OrqentraApi.Connectors;
using OrqentraApi.Connectors.Dynamics365BusinessCentral;
using OrqentraApi.Connectors.Framework;
using OrqentraApi.Connectors.Framework.Execution;
using OrqentraApi.Connectors.Models;
using OrqentraApi.Secrets;
using static OrqentraApi.Tests.Connectors.Dynamics365BusinessCentral.BusinessCentralDiscoveryFixtures;
using static OrqentraApi.Tests.Connectors.Dynamics365BusinessCentral.BusinessCentralS2Fixtures;

namespace OrqentraApi.Tests.Connectors.Dynamics365BusinessCentral;

/// <summary>
/// Business Central S4 — Discovery END TO END below HTTP: the REAL adapter, the REAL generic operational
/// orchestrator, the REAL eligibility gate and the REAL executor. Only Microsoft, Vault and the two stores
/// are doubled.
///
/// This is where the OPERATIONAL intent is proven. A never-verified connector is exactly what Test
/// Connection must be allowed to test, and exactly what Discovery must be refused — so the same fixture
/// state that passes the verification gate is asserted to block discovery before Vault or Microsoft.
/// </summary>
[Collection(OrqentraApi.Tests.Connectors.WallClockTimingCollection.Name)]
public sealed class BusinessCentralDiscoveryOrchestrationTests
{
    private const string Org = "0bca0000-0000-4000-8000-0000000000a1";
    private const string OtherOrg = "0bca0000-0000-4000-8000-0000000000b2";
    private static readonly Guid Connector = Guid.Parse("0bca0000-0000-4000-8000-000000000001");

    private sealed record Rig(
        BusinessCentralConnectorAdapter Adapter,
        RecordingHttpHandler Http,
        StubConfigurationRepository Store,
        InMemoryConnectorRepository Connectors,
        DiscoveryCountingSecretStore Secrets,
        RecordingDiscoverySnapshotRepository Snapshots)
    {
        public StubConfigurationRepository.Row Row => Store.Rows.Single(r => r.ConnectorId == Connector);
        public ConnectorRecord Record => Connectors.FindAsync(Connector, Org).GetAwaiter().GetResult()!;
    }

    private static CredentialReference Reference()
        => CredentialReference.Create("development", Guid.Parse(Org), Connector);

    private static Rig Build(
        long revision = 1,
        long? verified = 1,
        Guid? pending = null,
        int? schemaVersion = null,
        bool withSecret = true,
        string? credentialRef = null,
        ISecretStore? store = null)
    {
        var connectors = new InMemoryConnectorRepository();
        var seed = BusinessCentralTestData.Record(Org, Connector);
        var record = credentialRef is null
            ? seed
            : new ConnectorRecord
            {
                ConnectorId = seed.ConnectorId,
                OrganizationId = seed.OrganizationId,
                ConnectorType = seed.ConnectorType,
                SourceSystem = seed.SourceSystem,
                AuthMethod = seed.AuthMethod,
                TransportMode = seed.TransportMode,
                PollingIntervalSec = seed.PollingIntervalSec,
                CredentialRef = credentialRef,
                Version = seed.Version,
                Enabled = seed.Enabled,
                CreatedAt = seed.CreatedAt,
                UpdatedAt = seed.UpdatedAt,
            };
        connectors.CreateAsync(record).GetAwaiter().GetResult();

        var configuration = new StubConfigurationRepository { Connectors = connectors };
        configuration.Rows.Add(new StubConfigurationRepository.Row
        {
            ConnectorId = Connector,
            OrganizationId = Org,
            SourceSystem = BusinessCentralSourceIdentity.SourceSystem,
            CredentialRef = record.CredentialRef,
            Revision = revision,
            SchemaVersion = schemaVersion ?? (revision > 0 ? BusinessCentralConfigurationProvider.CurrentSchemaVersion : null),
            VerifiedRevision = verified,
            Pending = pending,
            PendingSince = pending is null ? null : DateTimeOffset.UtcNow,
            Document = revision > 0
                ? BusinessCentralTestData.StoredDocument()
                : OrqentraApi.Connectors.Framework.Configuration.ConnectorConfigurationDocument.Empty,
        });

        var inner = new InMemorySecretStore();
        if (withSecret)
        {
            inner.StoreSecretAsync(Reference(), BusinessCentralConfigurationProvider.Keys.ClientSecret, ClientSecret)
                .GetAwaiter().GetResult();
        }

        var secrets = new DiscoveryCountingSecretStore(inner);
        var http = new RecordingHttpHandler();
        var factory = new BusinessCentralClientFactory(http);
        var snapshots = new RecordingDiscoverySnapshotRepository();

        var executor = new BusinessCentralDiscoveryExecutor(
            store ?? secrets,
            new BusinessCentralTokenClient(factory, BusinessCentralHttpDeadlines.Default, NullLogger<BusinessCentralTokenClient>.Instance),
            new BusinessCentralApiClient(factory, BusinessCentralHttpDeadlines.Default, NullLogger<BusinessCentralApiClient>.Instance),
            snapshots,
            NullLogger<BusinessCentralDiscoveryExecutor>.Instance);

        var eligibility = new ConnectorExecutionEligibilityService<BusinessCentralRuntimeConfiguration>(
            configuration, BusinessCentralTestData.Providers(),
            OrqentraApi.Tests.Secrets.TestVaultConfig.Build(),
            new BusinessCentralRuntimeConfigurationBuilder());

        var orchestrator = new ConnectorOperationOrchestrator<
            BusinessCentralRuntimeConfiguration, BusinessCentralDiscoveryRequest, ConnectorDiscoveryOutcome>(
            eligibility, executor, CoverageTestSupport.Admission());

        return new Rig(
            BusinessCentralTestData.Adapter(discovery: orchestrator),
            http, configuration, connectors, secrets, snapshots);
    }

    private static ConnectorExecutionContext Context(string organizationId = Org)
        => ConnectorExecutionContext.ForOrganization(organizationId, Connector);

    private static void ScriptSuccess(RecordingHttpHandler http,
        (HttpStatusCode Status, string Body)? ledger = null)
        => http.Respond(HttpStatusCode.OK, TokenSuccessBody())
               .Respond(HttpStatusCode.OK, CompanyBody(CompanyId))
               .Respond(HttpStatusCode.OK, OneRowBody())
               .Respond(ledger?.Status ?? HttpStatusCode.OK, ledger?.Body ?? EmptyCollectionBody());

    private static void AssertHealthUntouched(Rig rig)
    {
        rig.Connectors.HealthWriteCount.Should().Be(0, "discovery is not a health writer");
        rig.Record.Health.HealthStatus.Should().Be(ConnectorHealthStatuses.Healthy, "the registration default");
        rig.Record.Health.ConsecutiveFailures.Should().Be(0);
        rig.Record.Health.LastError.Should().BeNull();
        rig.Record.Health.LastSuccessfulSyncAt.Should().BeNull("discovery never advances last_successful_sync_at");
    }

    // ── Admitted: a verified current epoch ────────────────────────────────────

    [Fact]
    public async Task AVerifiedConnector_Discovers_AppendsAtTheAdmittedEpoch_AndWritesNoHealth()
    {
        var rig = Build(revision: 3, verified: 3);
        ScriptSuccess(rig.Http, (HttpStatusCode.Forbidden, ErrorBody()));

        var before = DateTimeOffset.UtcNow;
        var outcome = await rig.Adapter.DiscoverAsync(Context());

        outcome.Operation.Should().Be(ConnectorOperation.Discovery);
        outcome.Status.Should().Be(ConnectorOperationStatus.Succeeded);
        outcome.StartedAt.Should().BeOnOrAfter(before).And.BeOnOrBefore(outcome.CompletedAt);
        outcome.Entities.Select(e => (e.Name, e.Accessible)).Should().Equal(
            ("salesOrders", true), ("itemLedgerEntries", false));

        rig.Secrets.Reads.Should().Be(1);
        rig.Http.CallCount.Should().Be(4);
        rig.Snapshots.Appends.Should().ContainSingle().Which.ConfigurationRevision.Should().Be(3);
        AssertHealthUntouched(rig);

        // Runtime Event-Type H1c: the observational report of the NEXT normal run's coverage reaches the outcome (the
        // required declaration covers both enabled streams), and the wire DTO carries it.
        outcome.EventTypeCoverage!.IsCovered.Should().BeTrue();
        OrqentraApi.Connectors.Dto.ConnectorDiscoveryResponse.From(Connector, BusinessCentralSourceIdentity.SourceSystem, outcome)
            .EventTypeCoverage!.Status.Should().Be("covered");
    }

    // ── Refused by the OPERATIONAL gate: nothing external happens ─────────────

    public static TheoryData<string, long, long?, bool, int?, string?> Blocked => new()
    {
        // The case that proves the intent: Test Connection may test this, Discovery may not act on it.
        { "never verified", 1, null, false, null, null },
        { "unverified update", 2, 1, false, null, null },
        { "pending secret mutation", 1, 1, true, null, null },
        { "unconfigured", 0, null, false, null, null },
        { "schema mismatch", 1, 1, false, BusinessCentralConfigurationProvider.CurrentSchemaVersion + 1, null },
        { "unusable credential reference", 1, 1, false, null, "vault:secret/not/a/canonical/reference" },
    };

    [Theory]
    [MemberData(nameof(Blocked))]
    public async Task AStateRefusal_IsAFailedDiscovery_BeforeVaultMicrosoftOrPersistence(
        string state, long revision, long? verified, bool pending, int? schemaVersion, string? credentialRef)
    {
        var rig = Build(revision, verified, pending ? Guid.NewGuid() : null, schemaVersion, credentialRef: credentialRef);

        var outcome = await rig.Adapter.DiscoverAsync(Context());

        outcome.Status.Should().Be(ConnectorOperationStatus.Failed, "{0} is refused by operational eligibility", state);
        outcome.Message.Should().NotBeNullOrWhiteSpace("the gate's own safe reason is carried");
        outcome.Entities.Should().BeEmpty();
        outcome.EventTypeCoverage.Should().BeNull("{0}: a refused discovery fabricates no coverage report", state);

        rig.Secrets.Reads.Should().Be(0, "{0}: no Vault read for a connector nobody may act on", state);
        rig.Http.CallCount.Should().Be(0, "{0}: no Microsoft call", state);
        rig.Snapshots.Appends.Should().BeEmpty();
        AssertHealthUntouched(rig);
    }

    [Fact]
    public async Task AnotherTenantsConnector_IsNotFound_AndReachesNothing()
    {
        var rig = Build();
        ScriptSuccess(rig.Http);

        var act = () => rig.Adapter.DiscoverAsync(Context(OtherOrg));

        await act.Should().ThrowAsync<KeyNotFoundException>();
        rig.Secrets.Reads.Should().Be(0, "a cross-tenant discovery reads no credential");
        rig.Http.CallCount.Should().Be(0, "and contacts Microsoft zero times");
        rig.Snapshots.Appends.Should().BeEmpty();
    }

    // ── Start-time admission: the captured epoch is what runs and what is recorded ──

    [Fact]
    public async Task AConfigurationChangedDuringDiscovery_KeepsTheCapturedEpoch_AndBlocksTheNextRun()
    {
        var rig = Build(revision: 1, verified: 1);

        rig.Http.Respond(HttpStatusCode.OK, TokenSuccessBody())
                .Respond(HttpStatusCode.OK, CompanyBody(CompanyId))
                .Respond(HttpStatusCode.OK, OneRowBody())
                // The configuration moves to an unverified epoch 2 WHILE the second entity is in flight.
                .RespondAfter(() => rig.Row.Revision = 2, HttpStatusCode.OK, EmptyCollectionBody());

        var outcome = await rig.Adapter.DiscoverAsync(Context());

        outcome.Status.Should().Be(ConnectorOperationStatus.Succeeded,
            "admission happened at the start; a change mid-run does not abort it");
        rig.Snapshots.Appends.Should().ContainSingle().Which.ConfigurationRevision.Should().Be(1,
            "the snapshot records the epoch that was admitted and executed, never the current one");
        rig.Row.VerifiedRevision.Should().Be(1, "discovery certifies nothing");

        var next = await rig.Adapter.DiscoverAsync(Context());

        next.Status.Should().Be(ConnectorOperationStatus.Failed, "epoch 2 is unverified");
        rig.Http.CallCount.Should().Be(4, "the refused run contacted nothing");
        rig.Snapshots.Appends.Should().ContainSingle();
    }

    // ── Global failures and infrastructure: no snapshot, no health ────────────

    [Fact]
    public async Task AGlobalSourceFailure_IsAFailedDiscovery_WithNoSnapshotAndNoHealth()
    {
        var rig = Build();
        rig.Http.Respond(HttpStatusCode.OK, TokenSuccessBody())
                .Respond(HttpStatusCode.ServiceUnavailable, ErrorBody());

        var outcome = await rig.Adapter.DiscoverAsync(Context());

        outcome.Status.Should().Be(ConnectorOperationStatus.Failed);
        outcome.Message.Should().Be(BusinessCentralSourceMessages.BusinessCentralUnavailable);
        rig.Snapshots.Appends.Should().BeEmpty();
        AssertHealthUntouched(rig);
    }

    [Fact]
    public async Task AMissingSecret_IsAFailedDiscovery_AndNotAConfigurationFaultHealthWrite()
    {
        var rig = Build(withSecret: false);

        var outcome = await rig.Adapter.DiscoverAsync(Context());

        outcome.Status.Should().Be(ConnectorOperationStatus.Failed);
        outcome.Message.Should().Be(BusinessCentralSourceMessages.MissingClientSecret);
        rig.Http.CallCount.Should().Be(0);
        AssertHealthUntouched(rig);
    }

    [Fact]
    public async Task AVaultOutage_Propagates_WithNoMicrosoftCallNoSnapshotAndNoHealth()
    {
        var rig = Build(store: new DiscoveryUnavailableSecretStore());

        var act = () => rig.Adapter.DiscoverAsync(Context());

        await act.Should().ThrowAsync<VaultSecretStoreException>();
        rig.Http.CallCount.Should().Be(0);
        rig.Snapshots.Appends.Should().BeEmpty();
        AssertHealthUntouched(rig);
    }

    [Fact]
    public async Task ASnapshotStoreFailure_Propagates_AndIsNeverASourceOrHealthFailure()
    {
        var rig = Build();
        ScriptSuccess(rig.Http);
        rig.Snapshots.FailAppendWith = new InvalidOperationException("simulated database failure");

        var act = () => rig.Adapter.DiscoverAsync(Context());

        await act.Should().ThrowAsync<InvalidOperationException>();
        AssertHealthUntouched(rig);
    }

    [Fact]
    public async Task CallerCancellation_Propagates_WithNoSnapshotAndNoHealth()
    {
        var rig = Build();
        using var caller = new CancellationTokenSource();
        rig.Http.Respond(HttpStatusCode.OK, TokenSuccessBody())
                .Respond(HttpStatusCode.OK, CompanyBody(CompanyId))
                .RespondAfter(() => caller.Cancel(), HttpStatusCode.OK, OneRowBody())
                .Respond(HttpStatusCode.OK, OneRowBody());

        var act = () => rig.Adapter.DiscoverAsync(Context(), caller.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
        rig.Snapshots.Appends.Should().BeEmpty();
        AssertHealthUntouched(rig);
    }

    // ── Everything else stays unsupported ─────────────────────────────────────

    [Fact]
    public async Task BackfillRemainsUnsupported_AndReachesNothing()
    {
        var rig = Build();

        // S5 implements Sync, so only Backfill is still refused by the capability gate.
        await Assert.ThrowsAsync<ConnectorOperationNotSupportedException>(
            () => rig.Adapter.BackfillAsync(Context(), new ConnectorBackfillRequest { Mode = ConnectorBackfillMode.RebuildMissing }));

        rig.Http.CallCount.Should().Be(0);
        rig.Secrets.Reads.Should().Be(0);
        rig.Snapshots.Appends.Should().BeEmpty();
    }
}
