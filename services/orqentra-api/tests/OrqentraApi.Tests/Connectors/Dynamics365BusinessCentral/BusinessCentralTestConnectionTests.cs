using System.Net;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using OrqentraApi.Connectors;
using OrqentraApi.Connectors.Dynamics365BusinessCentral;
using OrqentraApi.Connectors.Framework;
using OrqentraApi.Connectors.Framework.Execution;
using OrqentraApi.Connectors.Models;
using OrqentraApi.Secrets;
using static OrqentraApi.Tests.Connectors.Dynamics365BusinessCentral.BusinessCentralS2Fixtures;

namespace OrqentraApi.Tests.Connectors.Dynamics365BusinessCentral;

/// <summary>
/// Business Central S2 — Test Connection END TO END, through the adapter, the REAL generic
/// orchestrator, the REAL eligibility gate, the REAL tester and the REAL verification
/// compare-and-set. Only Microsoft and Vault are doubled.
///
/// This is where the adapter's outcome projection is pinned, because
/// <c>ConnectorTestConnectionOutcome</c>'s factories are internal to the production assembly on
/// purpose: no test can mint "this epoch was tested", so the mapping is proven by producing each real
/// outcome rather than by fabricating one.
/// </summary>
public sealed class BusinessCentralTestConnectionTests
{
    private const string Org = "0bc40000-0000-4000-8000-0000000000a1";
    private static readonly Guid Connector = Guid.Parse("0bc40000-0000-4000-8000-000000000001");

    private sealed class CountingSecrets(InMemorySecretStore inner) : ISecretStore
    {
        public int Reads { get; private set; }

        public Task<string?> GetSecretAsync(CredentialReference r, string n, CancellationToken ct = default)
        {
            Reads++;
            return inner.GetSecretAsync(r, n, ct);
        }

        public Task<bool> HasSecretAsync(CredentialReference r, string n, CancellationToken ct = default)
            => inner.HasSecretAsync(r, n, ct);
        public Task StoreSecretAsync(CredentialReference r, string n, string v, CancellationToken ct = default)
            => inner.StoreSecretAsync(r, n, v, ct);
        public Task ApplySecretChangesAsync(CredentialReference r, IReadOnlyList<SecretFieldChange> c, CancellationToken ct = default)
            => inner.ApplySecretChangesAsync(r, c, ct);
        public Task<IReadOnlySet<string>> GetConfiguredSecretKeysAsync(CredentialReference r, CancellationToken ct = default)
            => inner.GetConfiguredSecretKeysAsync(r, ct);
    }

    private sealed record Rig(
        BusinessCentralConnectorAdapter Adapter,
        RecordingHttpHandler Http,
        StubConfigurationRepository Store,
        InMemoryConnectorRepository Connectors,
        CountingSecrets Secrets,
        TestConnectionWiring.RecordingAudit Audit)
    {
        public StubConfigurationRepository.Row Row => Store.Rows.Single(r => r.ConnectorId == Connector);
        public ConnectorRecord Record => Connectors.FindAsync(Connector, Org).GetAwaiter().GetResult()!;
    }

    private static CredentialReference Reference()
        => CredentialReference.Create("development", Guid.Parse(Org), Connector);

    private static Rig Build(
        long revision = 1,
        long? verified = null,
        Guid? pending = null,
        bool withSecret = true)
    {
        var connectors = new InMemoryConnectorRepository();
        connectors.CreateAsync(BusinessCentralTestData.Record(Org, Connector)).GetAwaiter().GetResult();

        var store = new StubConfigurationRepository { Connectors = connectors };
        store.Rows.Add(new StubConfigurationRepository.Row
        {
            ConnectorId = Connector,
            OrganizationId = Org,
            SourceSystem = BusinessCentralSourceIdentity.SourceSystem,
            CredentialRef = Reference().ToString(),
            Revision = revision,
            SchemaVersion = revision > 0 ? BusinessCentralConfigurationProvider.CurrentSchemaVersion : null,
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
            inner.StoreSecretAsync(
                    Reference(), BusinessCentralConfigurationProvider.Keys.ClientSecret, ClientSecret)
                .GetAwaiter().GetResult();
        }

        var secrets = new CountingSecrets(inner);
        var http = new RecordingHttpHandler();
        var factory = new BusinessCentralClientFactory(http);

        var tester = new BusinessCentralConnectionTester(
            secrets,
            new BusinessCentralTokenClient(factory, BusinessCentralHttpDeadlines.Default, NullLogger<BusinessCentralTokenClient>.Instance),
            new BusinessCentralApiClient(factory, BusinessCentralHttpDeadlines.Default, NullLogger<BusinessCentralApiClient>.Instance),
            connectors,
            NullLogger<BusinessCentralConnectionTester>.Instance);

        var eligibility = new ConnectorExecutionEligibilityService<BusinessCentralRuntimeConfiguration>(
            store, BusinessCentralTestData.Providers(),
            OrqentraApi.Tests.Secrets.TestVaultConfig.Build(),
            new BusinessCentralRuntimeConfigurationBuilder());

        var audit = new TestConnectionWiring.RecordingAudit();

        var orchestrator = new ConnectorTestConnectionOrchestrator<BusinessCentralRuntimeConfiguration>(
            eligibility, tester, store, audit);

        return new Rig(
            BusinessCentralTestData.Adapter(orchestrator), http, store, connectors, secrets, audit);
    }

    private static ConnectorExecutionContext Context(string organizationId = Org)
        => ConnectorExecutionContext.ForOrganization(organizationId, Connector);

    private static void ScriptSuccess(RecordingHttpHandler http)
        => http.Respond(HttpStatusCode.OK, TokenSuccessBody())
               .Respond(HttpStatusCode.OK, CompanyBody(CompanyId));

    // ── Verified: the happy path certifies exactly the tested epoch ───────────

    [Fact]
    public async Task ASuccessfulTest_CertifiesTheTestedEpoch_AndMapsToSucceeded()
    {
        var rig = Build(revision: 1);
        ScriptSuccess(rig.Http);

        var outcome = await rig.Adapter.TestConnectionAsync(Context());

        outcome.Status.Should().Be(ConnectorOperationStatus.Succeeded);
        outcome.Operation.Should().Be(ConnectorOperation.TestConnection);
        outcome.Message.Should().Be(BusinessCentralSourceMessages.Connected);
        outcome.Warnings.Should().BeEmpty();

        rig.Row.VerifiedRevision.Should().Be(1, "the epoch that was tested, never the one that is current");
        rig.Record.Health.HealthStatus.Should().Be(ConnectorHealthStatuses.Healthy);
        rig.Record.Health.ConsecutiveFailures.Should().Be(0);
        rig.Record.Health.LastError.Should().BeNull();
        rig.Record.Health.LastSuccessfulSyncAt.Should().BeNull(
            "a test connection never advances last_successful_sync_at");

        rig.Audit.RequestedCalls.Should().Be(1);
        rig.Audit.CompletedCalls.Should().Be(1);
    }

    [Fact]
    public async Task AnUnverifiedConnector_IsTestable_BecauseThatIsWhatATestIsFor()
    {
        // GenericInitialUnverified: the operational gate would refuse this, the verification intent
        // must not.
        var rig = Build(revision: 1, verified: null);
        ScriptSuccess(rig.Http);

        (await rig.Adapter.TestConnectionAsync(Context())).Status
            .Should().Be(ConnectorOperationStatus.Succeeded);
    }

    [Fact]
    public async Task AnUnverifiedUpdate_IsTestable_AndCertifiesTheNewEpoch()
    {
        // GenericUnverifiedUpdate: revision 2 with revision 1 verified.
        var rig = Build(revision: 2, verified: 1);
        ScriptSuccess(rig.Http);

        var outcome = await rig.Adapter.TestConnectionAsync(Context());

        outcome.Status.Should().Be(ConnectorOperationStatus.Succeeded);
        rig.Row.VerifiedRevision.Should().Be(2);
    }

    // ── The stale race: a genuine source success that certifies nothing ───────

    [Fact]
    public async Task AConfigurationChangedMidTest_IsNotCertified_AndReportsPartiallySucceeded()
    {
        var rig = Build(revision: 1, verified: null);

        rig.Http.Respond(HttpStatusCode.OK, TokenSuccessBody());
        // The row moves to epoch 2 WHILE the probe is in flight — the only deterministic window.
        rig.Http.RespondAfter(
            () => rig.Row.Revision = 2,
            HttpStatusCode.OK,
            CompanyBody(CompanyId));

        var outcome = await rig.Adapter.TestConnectionAsync(Context());

        outcome.Status.Should().Be(ConnectorOperationStatus.PartiallySucceeded,
            "the source answered, but the tested epoch is gone");
        outcome.Warnings.Should().Contain(BusinessCentralSourceMessages.VerificationStaleWarning);

        rig.Row.VerifiedRevision.Should().BeNull(
            "epoch 2 was never tested and must not inherit epoch 1's result");
        rig.Row.Revision.Should().Be(2);

        // HEALTH IS A SOURCE FACT AND SURVIVES THE DISCARDED VERIFICATION.
        rig.Record.Health.HealthStatus.Should().Be(ConnectorHealthStatuses.Healthy);
        rig.Record.Health.ConsecutiveFailures.Should().Be(0);
        rig.Record.Health.LastSuccessfulSyncAt.Should().BeNull();
    }

    [Fact]
    public async Task ASecretMutationClaimedMidTest_IsNotCertified_AndReportsPartiallySucceeded()
    {
        var rig = Build(revision: 1, verified: null);

        rig.Http.Respond(HttpStatusCode.OK, TokenSuccessBody());
        rig.Http.RespondAfter(
            () => rig.Row.Pending = Guid.NewGuid(),
            HttpStatusCode.OK,
            CompanyBody(CompanyId));

        var outcome = await rig.Adapter.TestConnectionAsync(Context());

        outcome.Status.Should().Be(ConnectorOperationStatus.PartiallySucceeded);
        outcome.Warnings.Should().Contain(BusinessCentralSourceMessages.VerificationBlockedWarning);
        rig.Row.VerifiedRevision.Should().BeNull();
    }

    // ── Blocked before any external contact ──────────────────────────────────

    [Fact]
    public async Task APendingSecretMutation_BlocksBeforeVaultAndBeforeMicrosoft()
    {
        var rig = Build(revision: 1, verified: 1, pending: Guid.NewGuid());

        var outcome = await rig.Adapter.TestConnectionAsync(Context());

        outcome.Status.Should().Be(ConnectorOperationStatus.Failed);
        rig.Secrets.Reads.Should().Be(0, "the fence is read from PostgreSQL alone");
        rig.Http.CallCount.Should().Be(0);
        rig.Connectors.HealthWriteCount.Should().Be(0);
        rig.Row.VerifiedRevision.Should().Be(1, "unchanged");

        // The REQUESTED audit still precedes everything, and the outcome is still recorded.
        rig.Audit.RequestedCalls.Should().Be(1);
        rig.Audit.CompletedCalls.Should().Be(1);
        rig.Audit.CompletedFacts.Single().BlockedReason
            .Should().Be(ConnectorExecutionBlockedReason.RecoveryRequired);
    }

    [Fact]
    public async Task AnUnconfiguredConnector_BlocksBeforeVaultAndBeforeMicrosoft()
    {
        var rig = Build(revision: 0);

        var outcome = await rig.Adapter.TestConnectionAsync(Context());

        outcome.Status.Should().Be(ConnectorOperationStatus.Failed);
        rig.Secrets.Reads.Should().Be(0);
        rig.Http.CallCount.Should().Be(0);
        rig.Connectors.HealthWriteCount.Should().Be(0);
    }

    [Fact]
    public async Task AnotherTenantsConnector_IsNotFound_AndReachesNothing()
    {
        var rig = Build(revision: 1);

        var outcome = await rig.Adapter.TestConnectionAsync(
            Context("0bc40000-0000-4000-8000-0000000000b2"));

        outcome.Status.Should().Be(ConnectorOperationStatus.Failed);
        rig.Secrets.Reads.Should().Be(0, "a cross-tenant test must never read a credential");
        rig.Http.CallCount.Should().Be(0, "and must never contact Microsoft");
        rig.Connectors.HealthWriteCount.Should().Be(0);
        rig.Row.VerifiedRevision.Should().BeNull();
    }

    // ── Source failure certifies nothing and erases nothing ──────────────────

    [Fact]
    public async Task AFailedSourceTest_CertifiesNothing_AndPreservesAnEarlierVerification()
    {
        var rig = Build(revision: 1, verified: 1);
        rig.Http.Respond(HttpStatusCode.BadRequest, TokenErrorBody("invalid_client"));

        var outcome = await rig.Adapter.TestConnectionAsync(Context());

        outcome.Status.Should().Be(ConnectorOperationStatus.Failed);
        outcome.Message.Should().Be(BusinessCentralSourceMessages.CredentialsRejected);
        rig.Row.VerifiedRevision.Should().Be(1,
            "a failed test erases nothing: nulling it on a transient failure would be a one-way loss");
        rig.Record.Health.ConsecutiveFailures.Should().Be(1);
    }

    [Fact]
    public async Task AMissingSecret_MarksTheConnectorFailedImmediately_WithoutTouchingTheStreak()
    {
        var rig = Build(revision: 1, withSecret: false);

        var outcome = await rig.Adapter.TestConnectionAsync(Context());

        outcome.Status.Should().Be(ConnectorOperationStatus.Failed);
        rig.Http.CallCount.Should().Be(0);
        rig.Record.Health.HealthStatus.Should().Be(ConnectorHealthStatuses.Failed);
        rig.Record.Health.ConsecutiveFailures.Should().Be(0,
            "consecutive_failures counts SOURCE reachability, and nothing was dialled");
    }

    // ── Every other operation is still unsupported ───────────────────────────

    [Fact]
    public async Task DiscoverySyncAndBackfill_RemainUnsupported()
    {
        var rig = Build();

        await Assert.ThrowsAsync<ConnectorOperationNotSupportedException>(
            () => rig.Adapter.DiscoverAsync(Context()));
        await Assert.ThrowsAsync<ConnectorOperationNotSupportedException>(
            () => rig.Adapter.SyncAsync(Context(), new ConnectorSyncRequest { Trigger = ConnectorSyncTrigger.Manual }));
        await Assert.ThrowsAsync<ConnectorOperationNotSupportedException>(
            () => rig.Adapter.BackfillAsync(Context(), new ConnectorBackfillRequest { Mode = ConnectorBackfillMode.RebuildMissing }));

        rig.Http.CallCount.Should().Be(0);
        rig.Secrets.Reads.Should().Be(0);
    }

    // ── Nothing secret reaches the audit trail ──────────────────────────────

    [Fact]
    public async Task NeitherTheSecretNorTheToken_ReachesTheAuditFactsOrTheOutcome()
    {
        var rig = Build(revision: 1);
        ScriptSuccess(rig.Http);

        var outcome = await rig.Adapter.TestConnectionAsync(Context());

        var rendered = System.Text.Json.JsonSerializer.Serialize(new
        {
            outcome.Message,
            outcome.Warnings,
            outcome.SourceVersion,
            facts = rig.Audit.CompletedFacts,
        });

        rendered.Should().NotContain(ClientSecret).And.NotContain(AccessToken);
        rendered.Should().NotContain("LEAK-CANARY-COMPANY-NAME");
    }
}
