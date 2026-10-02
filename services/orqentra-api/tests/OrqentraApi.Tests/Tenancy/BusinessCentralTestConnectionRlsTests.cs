using System.Net;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using OrqentraApi.Connectors;
using OrqentraApi.Connectors.Dynamics365BusinessCentral;
using OrqentraApi.Connectors.Framework;
using OrqentraApi.Connectors.Framework.Configuration;
using OrqentraApi.Connectors.Framework.Execution;
using OrqentraApi.Tests.Connectors;
using OrqentraApi.Tests.Connectors.Dynamics365BusinessCentral;
using BcData = OrqentraApi.Tests.Connectors.Dynamics365BusinessCentral.BusinessCentralTestData;
using S2 = OrqentraApi.Tests.Connectors.Dynamics365BusinessCentral.BusinessCentralS2Fixtures;

namespace OrqentraApi.Tests.Tenancy;

/// <summary>
/// Business Central S2 — Test Connection and the VERIFICATION COMPARE-AND-SET against REAL
/// PostgreSQL, as the actual restricted runtime login (orqentra_api: non-superuser, non-BYPASSRLS).
///
/// EVERYTHING BELOW THE VENDOR IS PRODUCTION CODE: the production adapter, the production generic
/// orchestrator, the production eligibility gate, the production tester, the production repository and
/// its real verification compare-and-set, and the production audit writer inserting into
/// <c>audit_log</c> under INSERT-only privilege. Only Microsoft and Vault are doubled — Microsoft
/// because CI must never call it, Vault because the PostgreSQL half is what this suite proves.
///
/// The stale-verification race is reproduced deterministically by moving the configuration to a new
/// epoch from INSIDE the mocked company response, which is the only window between the tested epoch
/// being captured and the compare-and-set running.
/// </summary>
[Collection(RealPostgresCollection.Name)]
public sealed class BusinessCentralTestConnectionRlsTests
{
    private const string OrgX = "0bc60000-0000-4000-8000-0000000000a1";
    private const string OrgY = "0bc60000-0000-4000-8000-0000000000b2";

    private static readonly ConnectorConfigurationActor Actor =
        new("0bc60000-0000-4000-8000-00000000ac70", "bc-s2-rls");

    // ── A. Success certifies exactly the tested epoch, for exactly one tenant ──

    [RequiresBothRlsConnectionsFact]
    public async Task ASuccessfulTestConnection_CertifiesTheTestedEpoch_AndLeavesTheOtherTenantUntouched()
    {
        await WithFixtureAsync(async rig =>
        {
            var bcA = await rig.Registration.RegisterAsync(OrgX, BcData.Registration());
            var bcB = await rig.Registration.RegisterAsync(OrgY, BcData.Registration());

            await ConfigureAsync(rig, OrgX, bcA.ConnectorId);
            await ConfigureAsync(rig, OrgY, bcB.ConnectorId);
            SeedSecret(rig, OrgX, bcA.ConnectorId);
            SeedSecret(rig, OrgY, bcB.ConnectorId);

            var revisionBefore = (await rig.Repo.GetConfigurationStateAsync(OrgX, bcA.ConnectorId))!.Revision;
            revisionBefore.Should().Be(1);

            rig.Http.Respond(HttpStatusCode.OK, S2.TokenSuccessBody())
                    .Respond(HttpStatusCode.OK, S2.CompanyBody(Guid.Parse(BcData.CompanyId)));

            var outcome = await rig.Adapter.TestConnectionAsync(Context(OrgX, bcA.ConnectorId));

            outcome.Status.Should().Be(ConnectorOperationStatus.Succeeded);

            // THE CAS CERTIFIED THE EXACT TESTED EPOCH.
            var stateA = (await rig.Repo.GetConfigurationStateAsync(OrgX, bcA.ConnectorId))!;
            stateA.Revision.Should().Be(1);
            stateA.VerifiedRevision.Should().Be(1);

            // Health is a source observation, and only a reachability one.
            var recordA = (await rig.Repo.FindAsync(bcA.ConnectorId, OrgX))!;
            recordA.Health.HealthStatus.Should().Be(ConnectorHealthStatuses.Healthy);
            recordA.Health.ConsecutiveFailures.Should().Be(0);
            recordA.Health.LastError.Should().BeNull();
            recordA.Health.LastSuccessfulSyncAt.Should().BeNull(
                "a test connection must never advance last_successful_sync_at");

            // The other tenant's connector is byte-for-byte where it was.
            var stateB = (await rig.Repo.GetConfigurationStateAsync(OrgY, bcB.ConnectorId))!;
            stateB.Revision.Should().Be(1);
            stateB.VerifiedRevision.Should().BeNull("organization Y tested nothing");
            (await rig.Repo.FindAsync(bcB.ConnectorId, OrgY))!.Health.HealthStatus
                .Should().Be(ConnectorHealthStatuses.Healthy, "its registration default, unchanged");
        });
    }

    // ── B. Cross-tenant: 404 before a credential or a packet ──────────────────

    [RequiresBothRlsConnectionsFact]
    public async Task AnotherTenantCannotTestThisConnector_AndReachesNeitherVaultNorMicrosoft()
    {
        await WithFixtureAsync(async rig =>
        {
            var bcA = await rig.Registration.RegisterAsync(OrgX, BcData.Registration());
            await ConfigureAsync(rig, OrgX, bcA.ConnectorId);
            SeedSecret(rig, OrgX, bcA.ConnectorId);

            // Organization Y names organization X's connector id.
            var outcome = await rig.Adapter.TestConnectionAsync(Context(OrgY, bcA.ConnectorId));

            outcome.Status.Should().Be(ConnectorOperationStatus.Failed);

            rig.Secrets.Reads.Should().Be(0, "a cross-tenant test must read no credential");
            rig.Http.CallCount.Should().Be(0, "and must contact Microsoft zero times");

            var state = (await rig.Repo.GetConfigurationStateAsync(OrgX, bcA.ConnectorId))!;
            state.VerifiedRevision.Should().BeNull("nothing was certified for the real owner either");
            (await rig.Repo.FindAsync(bcA.ConnectorId, OrgX))!.Health.ConsecutiveFailures
                .Should().Be(0, "the victim's health is untouched");
        });
    }

    // ── C. The stale race: a genuine source success that certifies nothing ────

    [RequiresBothRlsConnectionsFact]
    public async Task AConfigurationChangedMidTest_DoesNotCertifyTheNewEpoch()
    {
        await WithFixtureAsync(async rig =>
        {
            var bcA = await rig.Registration.RegisterAsync(OrgX, BcData.Registration());
            await ConfigureAsync(rig, OrgX, bcA.ConnectorId);
            SeedSecret(rig, OrgX, bcA.ConnectorId);

            rig.Http.Respond(HttpStatusCode.OK, S2.TokenSuccessBody());

            // INSIDE the company response — after the epoch was captured, before the CAS runs — the
            // configuration legitimately moves to epoch 2 through the PRODUCTION service.
            rig.Http.RespondAfter(
                () => rig.Configuration.ReplaceConfigurationAsync(
                        OrgX, bcA.ConnectorId, "\"cfg-1:1\"",
                        BcData.Body(BcData.CreateValues(clientId: BcData.RotatedClientId), secretAction: null),
                        Actor)
                    .GetAwaiter().GetResult()
                    .Status.Should().Be(ConnectorConfigurationRequestStatus.Success),
                HttpStatusCode.OK,
                S2.CompanyBody(Guid.Parse(BcData.CompanyId)));

            var outcome = await rig.Adapter.TestConnectionAsync(Context(OrgX, bcA.ConnectorId));

            outcome.Status.Should().Be(ConnectorOperationStatus.PartiallySucceeded,
                "the source answered, but the epoch that was tested is no longer current");
            outcome.Warnings.Should().Contain(BusinessCentralSourceMessages.VerificationStaleWarning);

            var state = (await rig.Repo.GetConfigurationStateAsync(OrgX, bcA.ConnectorId))!;
            state.Revision.Should().Be(2, "the concurrent configuration write landed");
            state.VerifiedRevision.Should().BeNull(
                "epoch 2 was never source-tested and must not inherit epoch 1's result");

            // HEALTH RECORDS THE REAL SOURCE INTERACTION, independently of the discarded verification.
            var record = (await rig.Repo.FindAsync(bcA.ConnectorId, OrgX))!;
            record.Health.HealthStatus.Should().Be(ConnectorHealthStatuses.Healthy);
            record.Health.ConsecutiveFailures.Should().Be(0);
            record.Health.LastSuccessfulSyncAt.Should().BeNull();
        });
    }

    // ── D. A pending secret mutation outranks everything ─────────────────────

    [RequiresBothRlsConnectionsFact]
    public async Task APendingSecretMutation_BlocksBeforeVaultAndBeforeMicrosoft()
    {
        await WithFixtureAsync(async rig =>
        {
            var bcA = await rig.Registration.RegisterAsync(OrgX, BcData.Registration());
            await ConfigureAsync(rig, OrgX, bcA.ConnectorId);
            SeedSecret(rig, OrgX, bcA.ConnectorId);

            await ClaimPendingMarkerAsync(bcA.ConnectorId);

            var outcome = await rig.Adapter.TestConnectionAsync(Context(OrgX, bcA.ConnectorId));

            outcome.Status.Should().Be(ConnectorOperationStatus.Failed);
            rig.Secrets.Reads.Should().Be(0, "the fence is decided from PostgreSQL alone");
            rig.Http.CallCount.Should().Be(0);

            var state = (await rig.Repo.GetConfigurationStateAsync(OrgX, bcA.ConnectorId))!;
            state.VerifiedRevision.Should().BeNull("a mid-mutation credential certifies nothing");
            (await rig.Repo.FindAsync(bcA.ConnectorId, OrgX))!.Health.ConsecutiveFailures
                .Should().Be(0, "no health observation is written for a state refusal");
        });
    }

    // ── Fixture ───────────────────────────────────────────────────────────────

    private sealed record Rig(
        PostgresConnectorRepository Repo,
        ConnectorService Registration,
        ConnectorConfigurationService Configuration,
        BusinessCentralConnectorAdapter Adapter,
        RecordingHttpHandler Http,
        CountingSecretStore Secrets,
        InMemorySecretStore Vault);

    /// <summary>Counts reads so "zero credential reads" is measurable rather than inferred.</summary>
    private sealed class CountingSecretStore(InMemorySecretStore inner) : OrqentraApi.Secrets.ISecretStore
    {
        public int Reads { get; private set; }

        public Task<string?> GetSecretAsync(
            OrqentraApi.Secrets.CredentialReference r, string n, CancellationToken ct = default)
        {
            Reads++;
            return inner.GetSecretAsync(r, n, ct);
        }

        public Task<bool> HasSecretAsync(
            OrqentraApi.Secrets.CredentialReference r, string n, CancellationToken ct = default)
            => inner.HasSecretAsync(r, n, ct);
        public Task StoreSecretAsync(
            OrqentraApi.Secrets.CredentialReference r, string n, string v, CancellationToken ct = default)
            => inner.StoreSecretAsync(r, n, v, ct);
        public Task ApplySecretChangesAsync(
            OrqentraApi.Secrets.CredentialReference r,
            IReadOnlyList<OrqentraApi.Secrets.SecretFieldChange> c, CancellationToken ct = default)
            => inner.ApplySecretChangesAsync(r, c, ct);
        public Task<IReadOnlySet<string>> GetConfiguredSecretKeysAsync(
            OrqentraApi.Secrets.CredentialReference r, CancellationToken ct = default)
            => inner.GetConfiguredSecretKeysAsync(r, ct);
    }

    private static ConnectorExecutionContext Context(string organizationId, Guid connectorId)
        => ConnectorExecutionContext.ForOrganization(organizationId, connectorId);

    private static Task ConfigureAsync(Rig rig, string organizationId, Guid connectorId)
        => rig.Configuration
            .ReplaceConfigurationAsync(
                organizationId, connectorId, "\"cfg-1:0\"", BcData.Body(BcData.CreateValues()), Actor)
            .ContinueWith(t =>
                t.Result.Status.Should().Be(ConnectorConfigurationRequestStatus.Success,
                    "the fixture must configure before it can test"));

    private static void SeedSecret(Rig rig, string organizationId, Guid connectorId)
        => rig.Vault.StoreSecretAsync(
                OrqentraApi.Secrets.CredentialReference.Create(
                    "development", Guid.Parse(organizationId), connectorId),
                BusinessCentralConfigurationProvider.Keys.ClientSecret,
                S2.ClientSecret)
            .GetAwaiter().GetResult();

    private static async Task WithFixtureAsync(Func<Rig, Task> body)
    {
        var adminCs = RlsHarnessEnvironment.AdminConnectionString!;
        var apiCs = RlsHarnessEnvironment.ApiConnectionString!;

        await CleanupAsync(adminCs);
        await SeedOrganizationsAsync(adminCs);

        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:Postgres"] = apiCs,
                ["Vault:EnvironmentSegment"] = "development",
            })
            .Build();

        var repo = new PostgresConnectorRepository(config);
        var vault = new InMemorySecretStore();
        var secrets = new CountingSecretStore(vault);
        var http = new RecordingHttpHandler();
        var factory = new BusinessCentralClientFactory(http);

        var registration = new ConnectorService(
            repo, BcData.Adapters(), config, NullLogger<ConnectorService>.Instance, OrqentraApi.Tests.Connectors.EventTypeCoverage.DeclarationReplacementTestWiring.ForPostgres(repo, config));

        var configuration = new ConnectorConfigurationService(
            repo, repo, BcData.Providers(), vault,
            new StubCoordinationStore(), new StubConfigurationAudit(),
            config, NullLogger<ConnectorConfigurationService>.Instance);

        var tester = new BusinessCentralConnectionTester(
            secrets,
            new BusinessCentralTokenClient(factory, BusinessCentralHttpDeadlines.Default, NullLogger<BusinessCentralTokenClient>.Instance),
            new BusinessCentralApiClient(factory, BusinessCentralHttpDeadlines.Default, NullLogger<BusinessCentralApiClient>.Instance),
            repo,
            NullLogger<BusinessCentralConnectionTester>.Instance);

        var eligibility = new ConnectorExecutionEligibilityService<BusinessCentralRuntimeConfiguration>(
            repo, BcData.Providers(), config, new BusinessCentralRuntimeConfigurationBuilder());

        // THE REAL AUDIT WRITER, inserting into audit_log under INSERT-only privilege.
        var audit = new ConnectorTestConnectionAuditWriter(
            config, NullLogger<ConnectorTestConnectionAuditWriter>.Instance);

        var orchestrator = new ConnectorTestConnectionOrchestrator<BusinessCentralRuntimeConfiguration>(
            eligibility, tester, repo, audit);

        var rig = new Rig(
            repo, registration, configuration, BcData.Adapter(orchestrator), http, secrets, vault);

        try
        {
            await body(rig);
        }
        finally
        {
            await CleanupAsync(adminCs);
        }
    }

    /// <summary>Claims the pending secret-mutation marker directly, as a fixture action.</summary>
    private static async Task ClaimPendingMarkerAsync(Guid connectorId)
    {
        await using var conn = new NpgsqlConnection(RlsHarnessEnvironment.AdminConnectionString);
        await conn.OpenAsync();

        await using var cmd = conn.CreateCommand();
        cmd.CommandText = @"
            UPDATE connectors
               SET pending_secret_mutation_id = gen_random_uuid(),
                   pending_secret_mutation_started_at = now()
             WHERE id = @id";
        cmd.Parameters.AddWithValue("id", connectorId);
        (await cmd.ExecuteNonQueryAsync()).Should().Be(1);
    }

    private static async Task SeedOrganizationsAsync(string adminConnectionString)
    {
        await using var conn = new NpgsqlConnection(adminConnectionString);
        await conn.OpenAsync();

        foreach (var org in new[] { OrgX, OrgY })
        {
            await using var cmd = conn.CreateCommand();
            // plan_id is NOT NULL and FK-constrained, so it is borrowed from an existing row rather
            // than invented — the same approach the S1 suite uses.
            cmd.CommandText = @"
                INSERT INTO organizations (id, name, slug, timezone, region, plan_id)
                SELECT @id, @name, @slug, 'UTC', 'us-east', o.plan_id
                  FROM organizations o
                 LIMIT 1
                ON CONFLICT (id) DO NOTHING";
            cmd.Parameters.AddWithValue("id", Guid.Parse(org));
            cmd.Parameters.AddWithValue("name", $"BC S2 RLS Org {org[^4..]}");
            cmd.Parameters.AddWithValue("slug", $"bc-s2-rls-{org[^4..]}");
            await cmd.ExecuteNonQueryAsync();
        }
    }

    private static async Task CleanupAsync(string adminConnectionString)
    {
        await using var conn = new NpgsqlConnection(adminConnectionString);
        await conn.OpenAsync();

        foreach (var sql in new[]
                 {
                     "DELETE FROM audit_log WHERE organization_id = ANY(@orgs)",
                     "DELETE FROM connector_event_type_declaration_generations WHERE organization_id = ANY(@orgs); DELETE FROM connectors WHERE organization_id = ANY(@orgs)",
                     "DELETE FROM organizations WHERE id = ANY(@orgs)",
                 })
        {
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = sql;
            cmd.Parameters.AddWithValue("orgs", new[] { Guid.Parse(OrgX), Guid.Parse(OrgY) });
            await cmd.ExecuteNonQueryAsync();
        }
    }
}
