using System.Net;
using System.Text.Json;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using OrqentraApi.Connectors;
using OrqentraApi.Connectors.Dynamics365BusinessCentral;
using OrqentraApi.Connectors.Framework;
using OrqentraApi.Connectors.Framework.Configuration;
using OrqentraApi.Connectors.Framework.Persistence;
using OrqentraApi.Secrets;
using OrqentraApi.Tests.Connectors;
using OrqentraApi.Tests.Connectors.Dynamics365BusinessCentral;
using BcData = OrqentraApi.Tests.Connectors.Dynamics365BusinessCentral.BusinessCentralTestData;
using Fixtures = OrqentraApi.Tests.Connectors.Dynamics365BusinessCentral.BusinessCentralDiscoveryFixtures;
using S2 = OrqentraApi.Tests.Connectors.Dynamics365BusinessCentral.BusinessCentralS2Fixtures;

namespace OrqentraApi.Tests.Tenancy;

/// <summary>
/// Business Central S4 — Discovery against REAL PostgreSQL, as the actual restricted runtime login
/// (orqentra_api: non-superuser, non-BYPASSRLS), through the PRODUCTION HTTP stack.
///
/// PRODUCTION CODE FROM THE ROUTE TO THE ROW: the controllers, the tenant-scoped connector lookup, the
/// adapter resolver, the Business Central adapter, the generic operational orchestrator, the eligibility
/// gate reading the real ownership row, the executor, the V038 snapshot repository, the read provider —
/// and the real connector repository as the health writer, so "discovery writes no health" is measured in
/// the database rather than inferred. Only Microsoft and Vault are doubled. The host's own connection
/// string is the never-dialled placeholder, so nothing not explicitly wired below can reach any database.
/// </summary>
[Collection(RealPostgresCollection.Name)]
public sealed class BusinessCentralDiscoveryRlsTests
{
    private const string OrgX = "0bcc0000-0000-4000-8000-0000000000a1";
    private const string OrgY = "0bcc0000-0000-4000-8000-0000000000b2";

    private static readonly ConnectorConfigurationActor Actor =
        new("0bcc0000-0000-4000-8000-00000000ac70", "bc-s4-rls");

    // ── A. One successful discovery appends exactly one row ───────────────────

    [RequiresBothRlsConnectionsFact]
    public async Task ASuccessfulDiscovery_AppendsExactlyOneRow_ForExactlyThatConnector_AndWritesNoHealth()
    {
        await WithFixtureAsync(async rig =>
        {
            await GenericPersistenceRlsFixture.AssertRestrictedRoleAsync();

            var id = await RegisterConfigureAndVerifyAsync(rig, OrgX);
            var healthBefore = await HealthAsync(id);

            ScriptDiscovery(rig, HttpStatusCode.OK);
            var post = await rig.ClientX.PostAsync($"/v1/connectors/{id}/discovery", null);

            post.StatusCode.Should().Be(HttpStatusCode.OK);
            (await DataOf(post)).GetProperty("status").GetString().Should().Be("succeeded");

            var rows = await SnapshotRowsAsync(id);
            rows.Should().ContainSingle();
            rows[0].OrganizationId.Should().Be(OrgX);
            rows[0].ConfigurationRevision.Should().Be(1);
            rows[0].SourceVersion.Should().BeNull();
            using (var entities = JsonDocument.Parse(rows[0].Entities))
            {
                entities.RootElement.EnumerateArray().Select(e => e.GetProperty("name").GetString())
                    .Should().Equal("salesOrders", "itemLedgerEntries");
            }

            (await SnapshotRowCountForOrgsAsync()).Should().Be(1, "no other connector gained a row");
            rig.Secrets.Reads.Should().Be(1);
            rig.Http.Requests.Count(r => r.Method == HttpMethod.Post).Should().Be(1);
            rig.Http.Requests.Count(r => r.Method == HttpMethod.Get).Should().Be(3);

            (await HealthAsync(id)).Should().Be(healthBefore, "discovery is not a health writer");
        });
    }

    // ── B and C. Cross-tenant: 404 before a credential, a packet or the snapshot store ──

    [RequiresBothRlsConnectionsFact]
    public async Task AnotherTenant_Gets404OnPost_WithZeroVaultZeroMicrosoftZeroRows()
    {
        await WithFixtureAsync(async rig =>
        {
            var id = await RegisterConfigureAndVerifyAsync(rig, OrgX);
            ScriptDiscovery(rig, HttpStatusCode.OK);

            var post = await rig.ClientY.PostAsync($"/v1/connectors/{id}/discovery", null);

            post.StatusCode.Should().Be(HttpStatusCode.NotFound);
            rig.Secrets.Reads.Should().Be(0);
            rig.Http.CallCount.Should().Be(0);
            rig.Snapshots.Appends.Should().Be(0);
            (await SnapshotRowCountForOrgsAsync()).Should().Be(0);
        });
    }

    [RequiresBothRlsConnectionsFact]
    public async Task AnotherTenant_Gets404OnGet_BeforeTheProviderReadsTheSnapshotStore()
    {
        await WithFixtureAsync(async rig =>
        {
            var id = await RegisterConfigureAndVerifyAsync(rig, OrgX);
            ScriptDiscovery(rig, HttpStatusCode.OK);
            (await rig.ClientX.PostAsync($"/v1/connectors/{id}/discovery", null)).StatusCode
                .Should().Be(HttpStatusCode.OK, "the owner has a real snapshot a leak could expose");

            var readsBefore = rig.Snapshots.Reads;
            var get = await rig.ClientY.GetAsync($"/v1/connectors/{id}/discovery");

            get.StatusCode.Should().Be(HttpStatusCode.NotFound);
            var body = await get.Content.ReadAsStringAsync();
            body.Should().NotContain("salesOrders").And.NotContain("discovered_at");
            rig.Snapshots.Reads.Should().Be(readsBefore, "the provider was never reached for another tenant");

            (await rig.ClientX.GetAsync($"/v1/connectors/{id}/discovery")).StatusCode
                .Should().Be(HttpStatusCode.OK, "positive control: the owner reads it");
        });
    }

    // ── D. Two Business Central connectors in one organization ────────────────

    [RequiresBothRlsConnectionsFact]
    public async Task TwoBusinessCentralConnectorsInOneOrganization_EachReadOnlyItsOwnLatestSnapshot()
    {
        await WithFixtureAsync(async rig =>
        {
            var first = await RegisterConfigureAndVerifyAsync(rig, OrgX);
            var second = await RegisterConfigureAndVerifyAsync(rig, OrgX);

            ScriptDiscovery(rig, HttpStatusCode.Forbidden);
            (await rig.ClientX.PostAsync($"/v1/connectors/{first}/discovery", null)).StatusCode.Should().Be(HttpStatusCode.OK);
            ScriptDiscovery(rig, HttpStatusCode.OK);
            (await rig.ClientX.PostAsync($"/v1/connectors/{second}/discovery", null)).StatusCode.Should().Be(HttpStatusCode.OK);

            var readFirst = await DataOf(await rig.ClientX.GetAsync($"/v1/connectors/{first}/discovery"));
            var readSecond = await DataOf(await rig.ClientX.GetAsync($"/v1/connectors/{second}/discovery"));

            readFirst.GetProperty("connector_id").GetGuid().Should().Be(first);
            readSecond.GetProperty("connector_id").GetGuid().Should().Be(second);
            readFirst.GetProperty("entities")[1].GetProperty("accessible").GetBoolean().Should().BeFalse();
            readSecond.GetProperty("entities")[1].GetProperty("accessible").GetBoolean().Should().BeTrue(
                "the second instance's snapshot is its own, never the first instance's");

            (await SnapshotRowsAsync(first)).Should().ContainSingle();
            (await SnapshotRowsAsync(second)).Should().ContainSingle();
        });
    }

    // ── E. A failed global discovery appends nothing ─────────────────────────

    [RequiresBothRlsConnectionsFact]
    public async Task AGlobalFailure_AppendsNoRow_AndWritesNoHealth()
    {
        await WithFixtureAsync(async rig =>
        {
            var id = await RegisterConfigureAndVerifyAsync(rig, OrgX);
            var healthBefore = await HealthAsync(id);

            rig.Http.Respond(HttpStatusCode.OK, S2.TokenSuccessBody())
                    .Respond(HttpStatusCode.OK, S2.CompanyBody(Guid.Parse(BcData.CompanyId)))
                    .Respond(HttpStatusCode.ServiceUnavailable, Fixtures.ErrorBody());

            var post = await rig.ClientX.PostAsync($"/v1/connectors/{id}/discovery", null);

            (await DataOf(post)).GetProperty("status").GetString().Should().Be("failed");
            (await SnapshotRowsAsync(id)).Should().BeEmpty();
            (await HealthAsync(id)).Should().Be(healthBefore,
                "a transient source failure during discovery is not a health observation");
            (await rig.ClientX.GetAsync($"/v1/connectors/{id}/discovery")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        });
    }

    // ── F. A second success appends a second immutable row; GET is the latest ─

    [RequiresBothRlsConnectionsFact]
    public async Task ASecondSuccess_AppendsASecondImmutableRow_AndGetReturnsTheLatest()
    {
        await WithFixtureAsync(async rig =>
        {
            var id = await RegisterConfigureAndVerifyAsync(rig, OrgX);
            var healthBefore = await HealthAsync(id);

            ScriptDiscovery(rig, HttpStatusCode.Forbidden);
            (await rig.ClientX.PostAsync($"/v1/connectors/{id}/discovery", null)).StatusCode.Should().Be(HttpStatusCode.OK);
            var firstRow = (await SnapshotRowsAsync(id)).Single();

            ScriptDiscovery(rig, HttpStatusCode.OK);
            (await rig.ClientX.PostAsync($"/v1/connectors/{id}/discovery", null)).StatusCode.Should().Be(HttpStatusCode.OK);

            var rows = await SnapshotRowsAsync(id);
            rows.Should().HaveCount(2);
            rows.Should().ContainEquivalentOf(firstRow, "the first snapshot is immutable: byte-for-byte unchanged");

            var read = await DataOf(await rig.ClientX.GetAsync($"/v1/connectors/{id}/discovery"));
            read.GetProperty("entities")[1].GetProperty("accessible").GetBoolean()
                .Should().BeTrue("the latest snapshot is served");

            (await HealthAsync(id)).Should().Be(healthBefore, "neither discovery wrote health, including the 403 one");
        });
    }

    // ── G. The admitted revision is what is recorded ─────────────────────────

    [RequiresBothRlsConnectionsFact]
    public async Task TheRowRecordsTheAdmittedRevision_EvenWhenTheConfigurationMovesMidRun()
    {
        await WithFixtureAsync(async rig =>
        {
            var id = await RegisterConfigureAndVerifyAsync(rig, OrgX);

            rig.Http.Respond(HttpStatusCode.OK, S2.TokenSuccessBody())
                    .Respond(HttpStatusCode.OK, S2.CompanyBody(Guid.Parse(BcData.CompanyId)))
                    .Respond(HttpStatusCode.OK, Fixtures.OneRowBody())
                    // Epoch 2 lands through the PRODUCTION configuration service while the ledger is in flight.
                    .RespondAfter(
                        () => rig.Configuration.ReplaceConfigurationAsync(
                                OrgX, id, "\"cfg-1:1\"",
                                BcData.Body(BcData.CreateValues(clientId: BcData.RotatedClientId), secretAction: null),
                                Actor)
                            .GetAwaiter().GetResult()
                            .Status.Should().Be(ConnectorConfigurationRequestStatus.Success),
                        HttpStatusCode.OK, Fixtures.EmptyCollectionBody());

            (await DataOf(await rig.ClientX.PostAsync($"/v1/connectors/{id}/discovery", null)))
                .GetProperty("status").GetString().Should().Be("succeeded");

            (await SnapshotRowsAsync(id)).Single().ConfigurationRevision.Should().Be(1,
                "the snapshot records the epoch that was admitted, never the one that became current");

            var state = (await rig.Repo.GetConfigurationStateAsync(OrgX, id))!;
            state.Revision.Should().Be(2);
            state.VerifiedRevision.Should().Be(1, "discovery certifies nothing");

            var calls = rig.Http.CallCount;
            (await DataOf(await rig.ClientX.PostAsync($"/v1/connectors/{id}/discovery", null)))
                .GetProperty("status").GetString().Should().Be("failed", "epoch 2 is unverified");
            rig.Http.CallCount.Should().Be(calls, "the refused run contacted nothing");
            (await SnapshotRowsAsync(id)).Should().ContainSingle();

            // Verifying epoch 2 admits it, and the next row records exactly 2.
            await rig.Repo.TryMarkConfigurationVerifiedAsync(
                OrgX, id, 2, BusinessCentralConfigurationProvider.CurrentSchemaVersion);
            (await rig.Repo.GetConfigurationStateAsync(OrgX, id))!.VerifiedRevision.Should().Be(2);
            ScriptDiscovery(rig, HttpStatusCode.OK);
            (await rig.ClientX.PostAsync($"/v1/connectors/{id}/discovery", null)).StatusCode.Should().Be(HttpStatusCode.OK);
            (await SnapshotRowsAsync(id)).Select(r => r.ConfigurationRevision).Should().BeEquivalentTo([1L, 2L]);
        });
    }

    // ── H. Append-only under the runtime grants ──────────────────────────────

    [RequiresBothRlsConnectionsFact]
    public async Task TheRuntimeRole_CannotUpdateOrDeleteASnapshot()
    {
        await WithFixtureAsync(async rig =>
        {
            var id = await RegisterConfigureAndVerifyAsync(rig, OrgX);
            ScriptDiscovery(rig, HttpStatusCode.OK);
            (await rig.ClientX.PostAsync($"/v1/connectors/{id}/discovery", null)).StatusCode.Should().Be(HttpStatusCode.OK);

            await using var conn = new NpgsqlConnection(RlsHarnessEnvironment.ApiConnectionString);
            await conn.OpenAsync();
            await using (var context = conn.CreateCommand())
            {
                context.CommandText = $"SET app.current_organization_id = '{Guid.Parse(OrgX)}'";
                await context.ExecuteNonQueryAsync();
            }

            foreach (var statement in new[]
                     {
                         "UPDATE connector_discovery_snapshots SET source_version = 'tampered' WHERE connector_id = @id",
                         "DELETE FROM connector_discovery_snapshots WHERE connector_id = @id",
                     })
            {
                await using var cmd = conn.CreateCommand();
                cmd.CommandText = statement;
                cmd.Parameters.AddWithValue("id", id);
                var act = async () => await cmd.ExecuteNonQueryAsync();
                (await act.Should().ThrowAsync<PostgresException>())
                    .Which.SqlState.Should().Be(PostgresErrorCodes.InsufficientPrivilege);
            }

            (await SnapshotRowsAsync(id)).Should().ContainSingle().Which.SourceVersion.Should().BeNull();
        });
    }

    // ── Health: a snapshot-store failure after source success ─────────────────

    [RequiresBothRlsConnectionsFact]
    public async Task ASnapshotStoreFailureAfterSourceSuccess_Is500_AppendsNothing_AndWritesNoHealth()
    {
        await WithFixtureAsync(async rig =>
        {
            var id = await RegisterConfigureAndVerifyAsync(rig, OrgX);
            var healthBefore = await HealthAsync(id);

            // Simulated at the store boundary with the exception type the real store throws, because a live
            // PostgreSQL outage cannot be induced safely inside a shared disposable database.
            rig.Snapshots.FailAppendWith = new NpgsqlException("simulated database failure");
            ScriptDiscovery(rig, HttpStatusCode.OK);

            var post = await rig.ClientX.PostAsync($"/v1/connectors/{id}/discovery", null);

            post.StatusCode.Should().Be(HttpStatusCode.InternalServerError);
            // ANTI-VACUITY: the 500 must come from the store failure, after a genuine source answer — not
            // from anything earlier in the request.
            rig.Http.Requests.Count(r => r.Method == HttpMethod.Get).Should().Be(3,
                "the company and both entities genuinely answered before persistence failed");
            rig.Snapshots.Appends.Should().Be(1, "the append was attempted exactly once");
            (await SnapshotRowsAsync(id)).Should().BeEmpty();
            (await HealthAsync(id)).Should().Be(healthBefore,
                "a database failure is never recorded as Business Central being unreachable");
        });
    }

    // ── Fixture ───────────────────────────────────────────────────────────────

    private sealed record SnapshotRow(
        Guid SnapshotId, string OrganizationId, long ConfigurationRevision, string? SourceVersion,
        string Entities, DateTimeOffset DiscoveredAt);

    private sealed record Rig(
        PostgresConnectorRepository Repo,
        ConnectorService Registration,
        ConnectorConfigurationService Configuration,
        CountingSnapshotStore Snapshots,
        RecordingHttpHandler Http,
        DiscoveryCountingSecretStore Secrets,
        InMemorySecretStore Vault,
        HttpClient ClientX,
        HttpClient ClientY);

    /// <summary>The production V038 store behind a counter, so "the provider was never reached" is measured.</summary>
    private sealed class CountingSnapshotStore(IConnectorDiscoverySnapshotRepository inner) : IConnectorDiscoverySnapshotRepository
    {
        private int _reads;
        private int _appends;
        public int Reads => _reads;
        public int Appends => _appends;
        public Exception? FailAppendWith { get; set; }

        public Task<Guid> AppendSuccessAsync(
            string organizationId, Guid connectorId, IReadOnlyList<ConnectorDiscoveredEntity> entities,
            string? sourceVersion, long configurationRevision, CancellationToken ct = default)
        {
            Interlocked.Increment(ref _appends);
            if (FailAppendWith is not null) throw FailAppendWith;
            return inner.AppendSuccessAsync(organizationId, connectorId, entities, sourceVersion, configurationRevision, ct);
        }

        public Task<ConnectorPersistedDiscoverySnapshot?> GetLatestAsync(
            string organizationId, Guid connectorId, CancellationToken ct = default)
        {
            Interlocked.Increment(ref _reads);
            return inner.GetLatestAsync(organizationId, connectorId, ct);
        }
    }

    private static void ScriptDiscovery(Rig rig, HttpStatusCode ledgerStatus)
        => rig.Http.Respond(HttpStatusCode.OK, S2.TokenSuccessBody())
                   .Respond(HttpStatusCode.OK, S2.CompanyBody(Guid.Parse(BcData.CompanyId)))
                   .Respond(HttpStatusCode.OK, Fixtures.OneRowBody())
                   .Respond(ledgerStatus, ledgerStatus == HttpStatusCode.OK
                       ? Fixtures.EmptyCollectionBody()
                       : Fixtures.ErrorBody());

    /// <summary>
    /// Register through the production service, configure through the production configuration service,
    /// seed the secret, and certify epoch 1 through the production verification compare-and-set — the
    /// state an operator reaches after a successful Test Connection.
    /// </summary>
    private static async Task<Guid> RegisterConfigureAndVerifyAsync(Rig rig, string organizationId)
    {
        var connector = await rig.Registration.RegisterAsync(organizationId, BcData.Registration());

        (await rig.Configuration.ReplaceConfigurationAsync(
                organizationId, connector.ConnectorId, "\"cfg-1:0\"", BcData.Body(BcData.CreateValues()), Actor))
            .Status.Should().Be(ConnectorConfigurationRequestStatus.Success);

        await rig.Vault.StoreSecretAsync(
            CredentialReference.Create("development", Guid.Parse(organizationId), connector.ConnectorId),
            BusinessCentralConfigurationProvider.Keys.ClientSecret, S2.ClientSecret);

        await rig.Repo.TryMarkConfigurationVerifiedAsync(
            organizationId, connector.ConnectorId, 1, BusinessCentralConfigurationProvider.CurrentSchemaVersion);

        var state = (await rig.Repo.GetConfigurationStateAsync(organizationId, connector.ConnectorId))!;
        state.Revision.Should().Be(1);
        state.VerifiedRevision.Should().Be(1, "the fixture must reach the operationally eligible state");

        return connector.ConnectorId;
    }

    private static async Task<JsonElement> DataOf(HttpResponseMessage response)
    {
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return document.RootElement.GetProperty("data").Clone();
    }

    private static async Task<List<SnapshotRow>> SnapshotRowsAsync(Guid connectorId)
    {
        await using var conn = new NpgsqlConnection(RlsHarnessEnvironment.AdminConnectionString);
        await conn.OpenAsync();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = @"
            SELECT snapshot_id, organization_id, configuration_revision, source_version, entities::text, discovered_at
              FROM connector_discovery_snapshots WHERE connector_id = @id ORDER BY discovered_at, snapshot_id";
        cmd.Parameters.AddWithValue("id", connectorId);

        var rows = new List<SnapshotRow>();
        await using var reader = await cmd.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            rows.Add(new SnapshotRow(
                reader.GetGuid(0), reader.GetGuid(1).ToString(), reader.GetInt64(2),
                reader.IsDBNull(3) ? null : reader.GetString(3), reader.GetString(4),
                reader.GetFieldValue<DateTimeOffset>(5)));
        }

        return rows;
    }

    private static async Task<long> SnapshotRowCountForOrgsAsync()
    {
        await using var conn = new NpgsqlConnection(RlsHarnessEnvironment.AdminConnectionString);
        await conn.OpenAsync();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT count(*) FROM connector_discovery_snapshots WHERE organization_id = ANY(@orgs)";
        cmd.Parameters.AddWithValue("orgs", new[] { Guid.Parse(OrgX), Guid.Parse(OrgY) });
        return (long)(await cmd.ExecuteScalarAsync())!;
    }

    /// <summary>Every health column discovery must never move, as one comparable string.</summary>
    private static async Task<string> HealthAsync(Guid connectorId)
    {
        await using var conn = new NpgsqlConnection(RlsHarnessEnvironment.AdminConnectionString);
        await conn.OpenAsync();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = @"
            SELECT health_status || '|' || consecutive_failures || '|' || coalesce(last_error, '<null>') || '|'
                   || coalesce(last_error_occurred_at::text, '<null>') || '|'
                   || coalesce(last_successful_sync_at::text, '<null>')
              FROM connectors WHERE id = @id";
        cmd.Parameters.AddWithValue("id", connectorId);
        return (string)(await cmd.ExecuteScalarAsync())!;
    }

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
        var secrets = new DiscoveryCountingSecretStore(vault);
        var http = new RecordingHttpHandler();
        var clientFactory = new BusinessCentralClientFactory(http);
        var snapshots = new CountingSnapshotStore(new PostgresConnectorDiscoverySnapshotRepository(config));

        var registration = new ConnectorService(repo, BcData.Adapters(), config, NullLogger<ConnectorService>.Instance, OrqentraApi.Tests.Connectors.EventTypeCoverage.DeclarationReplacementTestWiring.ForPostgres(repo, config));
        var configuration = new ConnectorConfigurationService(
            repo, repo, BcData.Providers(), vault,
            new StubCoordinationStore(), new StubConfigurationAudit(),
            config, NullLogger<ConnectorConfigurationService>.Instance);

        using var factory = new ApiWebApplicationFactory
        {
            TestOverrides = services =>
            {
                // The production PostgreSQL repository behind every connector contract discovery touches —
                // including the health writer, so its absence of writes is observed in the database.
                services.RemoveAll<IConnectorRepository>();
                services.AddSingleton<IConnectorRepository>(repo);
                services.RemoveAll<IConnectorConfigurationRepository>();
                services.AddSingleton<IConnectorConfigurationRepository>(repo);
                services.RemoveAll<IConnectorHealthWriter>();
                services.AddSingleton<IConnectorHealthWriter>(repo);
                services.RemoveAll<IConnectorDiscoverySnapshotRepository>();
                services.AddSingleton<IConnectorDiscoverySnapshotRepository>(snapshots);
                services.RemoveAll<ISecretStore>();
                services.AddSingleton<ISecretStore>(secrets);
                services.RemoveAll<IHttpClientFactory>();
                services.AddSingleton<IHttpClientFactory>(clientFactory);

                // HARNESS, NOT PRODUCTION: the shared factory builds Odoo's test-connection orchestrator
                // over its in-memory connector repository, which this suite replaced with the real one.
                // Odoo is not exercised here, so it gets the never-invoked orchestrator the adapter
                // fixtures already use; the adapter resolver still constructs both real adapters.
                services.RemoveAll<OrqentraApi.Connectors.Framework.Execution.IConnectorTestConnectionOrchestrator<
                    OrqentraApi.Connectors.Odoo.OdooRuntimeConfiguration>>();
                services.AddScoped(_ => TestConnectionWiring.Unused());
            },
        };

        factory.Services.GetRequiredService<IConnectorRepository>().Should().BeSameAs(repo);
        factory.Services.GetRequiredService<IConnectorConfigurationRepository>().Should().BeSameAs(repo);
        factory.Services.GetRequiredService<IConnectorHealthWriter>().Should().BeSameAs(repo);
        factory.Services.GetRequiredService<IConnectorDiscoverySnapshotRepository>().Should().BeSameAs(snapshots);
        factory.Services.GetRequiredService<ISecretStore>().Should().BeSameAs(secrets);
        factory.Services.GetRequiredService<IHttpClientFactory>().Should().BeSameAs(clientFactory);

        var rig = new Rig(
            repo, registration, configuration, snapshots, http, secrets, vault,
            factory.CreateClientForOrg(OrgX), factory.CreateClientForOrg(OrgY));

        try
        {
            await body(rig);
        }
        finally
        {
            await CleanupAsync(adminCs);
        }
    }

    private static async Task SeedOrganizationsAsync(string adminConnectionString)
    {
        await using var conn = new NpgsqlConnection(adminConnectionString);
        await conn.OpenAsync();

        foreach (var org in new[] { OrgX, OrgY })
        {
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = @"
                INSERT INTO organizations (id, name, slug, timezone, region, plan_id)
                SELECT @id, @name, @slug, 'UTC', 'us-east', o.plan_id
                  FROM organizations o
                 LIMIT 1
                ON CONFLICT (id) DO NOTHING";
            cmd.Parameters.AddWithValue("id", Guid.Parse(org));
            cmd.Parameters.AddWithValue("name", $"BC S4 RLS Org {org[^4..]}");
            cmd.Parameters.AddWithValue("slug", $"bc-s4-rls-{org[^4..]}");
            await cmd.ExecuteNonQueryAsync();
        }
    }

    private static async Task CleanupAsync(string adminConnectionString)
    {
        await using var conn = new NpgsqlConnection(adminConnectionString);
        await conn.OpenAsync();

        foreach (var sql in new[]
                 {
                     // Children first: the snapshot's composite foreign key references the connector.
                     "DELETE FROM connector_discovery_snapshots WHERE organization_id = ANY(@orgs)",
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
