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
using OrqentraApi.Connectors.Framework.Dispatch;
using OrqentraApi.Connectors.Framework.Persistence;
using OrqentraApi.Secrets;
using OrqentraApi.Tests.Connectors;
using OrqentraApi.Tests.Connectors.Dynamics365BusinessCentral;
using BcData = OrqentraApi.Tests.Connectors.Dynamics365BusinessCentral.BusinessCentralTestData;
using Sync = OrqentraApi.Tests.Connectors.Dynamics365BusinessCentral.BusinessCentralSyncFixtures;
using S2 = OrqentraApi.Tests.Connectors.Dynamics365BusinessCentral.BusinessCentralS2Fixtures;

namespace OrqentraApi.Tests.Tenancy;

/// <summary>
/// Business Central S5 — manual incremental Sync against REAL PostgreSQL, as the actual restricted
/// runtime login (orqentra_api: non-superuser, non-BYPASSRLS), through the PRODUCTION HTTP stack.
///
/// PRODUCTION CODE FROM THE ROUTE TO THE ROW: the controllers, the tenant-scoped lookup, the adapter,
/// the generic operational orchestrator, the eligibility gate reading the real ownership row, the sync
/// executor, the V038 run/claim/checkpoint repository and the history provider — plus the real connector
/// repository as the health writer, so health is MEASURED in the database rather than inferred. Only
/// Microsoft and the ingest boundary are doubled: a test must never publish to a real pipeline.
///
/// What only a real database can prove, and this suite therefore proves here: that the claim upsert and
/// the checkpoint compare-and-set produce exactly one winner under genuine concurrency, that a terminal
/// claim is never reacquired, and that the runtime role can do all of it without DELETE.
/// </summary>
[Collection(RealPostgresCollection.Name)]
public sealed class BusinessCentralSyncRlsTests
{
    private const string OrgX = "0bce0000-0000-4000-8000-0000000000a1";
    private const string OrgY = "0bce0000-0000-4000-8000-0000000000b2";

    private static readonly ConnectorConfigurationActor Actor =
        new("0bce0000-0000-4000-8000-00000000ac70", "bc-s5-rls");

    // ── A. One successful sync: run, claims, checkpoint, health ───────────────

    [RequiresBothRlsConnectionsFact]
    public async Task ASuccessfulSync_PersistsOneRun_TwoTerminalClaims_TwoCheckpoints_AndOneCleanSyncHealth()
    {
        await WithFixtureAsync(async rig =>
        {
            await GenericPersistenceRlsFixture.AssertRestrictedRoleAsync();

            var id = await RegisterConfigureAndVerifyAsync(rig, OrgX);
            ScriptSync(rig);

            var post = await rig.ClientX.PostAsync($"/v1/connectors/{id}/sync", null);

            post.StatusCode.Should().Be(HttpStatusCode.OK);
            (await DataOf(post)).GetProperty("status").GetString().Should().Be("succeeded");

            var runs = await RunsAsync(id);
            runs.Should().ContainSingle();
            runs[0].Status.Should().Be("success");
            runs[0].Trigger.Should().Be("manual");
            runs[0].ConfigurationRevision.Should().Be(1, "the run records the admitted epoch");
            runs[0].RecordsFetched.Should().Be(2);
            runs[0].EventsDispatched.Should().Be(2);
            runs[0].FailedRecords.Should().Be(0);
            runs[0].FinishedAt.Should().NotBeNull();

            var claims = await ClaimsAsync(id);
            claims.Should().HaveCount(2);
            claims.Should().OnlyContain(c => c.Status == "dispatched");
            claims.Should().OnlyContain(c => c.Key.Length == 64);

            var checkpoints = await CheckpointsAsync(id);
            checkpoints.Select(c => c.StreamKey).Should().BeEquivalentTo(["sales_orders", "item_ledger_entries"]);
            checkpoints.Should().OnlyContain(c => c.TieBreakerKey == null,
                "Business Central documents no usable ordering at equal timestamps");
            checkpoints.Should().OnlyContain(c => c.Version == 1);

            (await HealthAsync(id)).LastSuccessfulSyncAt.Should().NotBeNull("a clean sync advances freshness");
        });
    }

    // ── B. Cross-tenant ───────────────────────────────────────────────────────

    [RequiresBothRlsConnectionsFact]
    public async Task AnotherTenant_Gets404_WithZeroVaultZeroMicrosoftZeroIngestAndZeroRows()
    {
        await WithFixtureAsync(async rig =>
        {
            var id = await RegisterConfigureAndVerifyAsync(rig, OrgX);
            ScriptSync(rig);

            (await rig.ClientY.PostAsync($"/v1/connectors/{id}/sync", null)).StatusCode
                .Should().Be(HttpStatusCode.NotFound);
            (await rig.ClientY.GetAsync($"/v1/connectors/{id}/sync-history")).StatusCode
                .Should().Be(HttpStatusCode.NotFound);

            rig.Secrets.Reads.Should().Be(0);
            rig.Http.CallCount.Should().Be(0);
            rig.Ingest.Events.Should().BeEmpty();
            (await RunsAsync(id)).Should().BeEmpty();
        });
    }

    [RequiresBothRlsConnectionsFact]
    public async Task TwoConnectorsInOneOrganization_KeepSeparateRunsClaimsAndCheckpoints()
    {
        await WithFixtureAsync(async rig =>
        {
            var first = await RegisterConfigureAndVerifyAsync(rig, OrgX);
            var second = await RegisterConfigureAndVerifyAsync(rig, OrgX);

            ScriptSync(rig);
            (await rig.ClientX.PostAsync($"/v1/connectors/{first}/sync", null)).StatusCode
                .Should().Be(HttpStatusCode.OK);

            (await RunsAsync(first)).Should().ContainSingle();
            (await RunsAsync(second)).Should().BeEmpty("RLS separates tenants; the connector id separates instances");
            (await CheckpointsAsync(second)).Should().BeEmpty();
            (await ClaimsAsync(second)).Should().BeEmpty();
        });
    }

    // ── C. Incremental resume and idempotency across runs ─────────────────────

    [RequiresBothRlsConnectionsFact]
    public async Task ASecondSyncOfTheSameVersions_DispatchesNothingNew_AndReportsThemAsDuplicates()
    {
        await WithFixtureAsync(async rig =>
        {
            var id = await RegisterConfigureAndVerifyAsync(rig, OrgX);

            ScriptSync(rig);
            (await rig.ClientX.PostAsync($"/v1/connectors/{id}/sync", null)).StatusCode
                .Should().Be(HttpStatusCode.OK);

            ScriptSync(rig);
            var second = await rig.ClientX.PostAsync($"/v1/connectors/{id}/sync", null);

            var data = await DataOf(second);
            data.GetProperty("status").GetString().Should().Be("succeeded");
            data.GetProperty("duplicates_skipped").GetInt32().Should().Be(2,
                "the same source versions were already dispatched, so the claims are terminal");
            data.GetProperty("events_published").GetInt32().Should().Be(0);

            rig.Ingest.Events.Should().HaveCount(2, "the ingest boundary saw each version exactly once");
            (await ClaimsAsync(id)).Should().HaveCount(2, "a repeat re-reads claims, it does not create new ones");
            (await RunsAsync(id)).Should().HaveCount(2);
        });
    }

    [RequiresBothRlsConnectionsFact]
    public async Task ASyncFindingNoRows_MovesNoCheckpoint_AndIsStillACleanSuccess()
    {
        await WithFixtureAsync(async rig =>
        {
            var id = await RegisterConfigureAndVerifyAsync(rig, OrgX);
            rig.Http.Respond(HttpStatusCode.OK, S2.TokenSuccessBody())
                    .Respond(HttpStatusCode.OK, Sync.EmptyBody())
                    .Respond(HttpStatusCode.OK, Sync.EmptyBody());

            var post = await rig.ClientX.PostAsync($"/v1/connectors/{id}/sync", null);

            (await DataOf(post)).GetProperty("status").GetString().Should().Be("succeeded");
            (await CheckpointsAsync(id)).Should().BeEmpty(
                "a wall clock cannot attest to source completeness, so an empty scan manufactures no watermark");
            (await HealthAsync(id)).LastSuccessfulSyncAt.Should().NotBeNull();
        });
    }

    // ── D. Real concurrency ───────────────────────────────────────────────────

    [RequiresBothRlsConnectionsFact]
    public async Task TwoConcurrentFirstSyncs_DispatchEachSourceVersionExactlyOnce()
    {
        await WithFixtureAsync(async rig =>
        {
            var id = await RegisterConfigureAndVerifyAsync(rig, OrgX);

            // Both runs see the same single record; the claim upsert decides which one owns it. The
            // answers are scripted BY REQUEST SHAPE rather than by order: two concurrent runs interleave,
            // and a FIFO queue would hand one run the other's page.
            rig.Http.Always(request => AnswerFor(request, Sync.SalesOrderBody()));

            var first = rig.ClientX.PostAsync($"/v1/connectors/{id}/sync", null);
            var second = rig.ClientX.PostAsync($"/v1/connectors/{id}/sync", null);
            var responses = await Task.WhenAll(first, second);

            responses.Should().OnlyContain(r => r.StatusCode == HttpStatusCode.OK);

            rig.Ingest.Events.Count(e => e.SourceRaw.StartsWith("salesOrders/", StringComparison.Ordinal))
                .Should().Be(1, "exactly one run may own a source version's dispatch");

            var claims = await ClaimsAsync(id);
            claims.Count(c => c.Status == "dispatched").Should().Be(1);
            (await RunsAsync(id)).Should().HaveCount(2, "both runs are recorded truthfully");

            var checkpoints = await CheckpointsAsync(id);
            checkpoints.Where(c => c.StreamKey == "sales_orders").Should().HaveCountLessThanOrEqualTo(1);
            checkpoints.Where(c => c.StreamKey == "sales_orders").Should().OnlyContain(c => c.Version == 1,
                "a checkpoint advance is a compare-and-set, so a concurrent pair cannot both apply");
        });
    }

    [RequiresBothRlsConnectionsFact]
    public async Task TwoConcurrentZeroRowSyncs_CreateNoCheckpointAtAll()
    {
        await WithFixtureAsync(async rig =>
        {
            var id = await RegisterConfigureAndVerifyAsync(rig, OrgX);

            rig.Http.Always(request => AnswerFor(request, Sync.EmptyBody()));

            await Task.WhenAll(
                rig.ClientX.PostAsync($"/v1/connectors/{id}/sync", null),
                rig.ClientX.PostAsync($"/v1/connectors/{id}/sync", null));

            (await CheckpointsAsync(id)).Should().BeEmpty("neither run observed a row, so neither may invent one");
        });
    }

    // ── E. Terminal claims and role posture ───────────────────────────────────

    [RequiresBothRlsConnectionsFact]
    public async Task APermanentlyRejectedVersion_StaysTerminal_AndKeepsTheRunOffCleanSuccess()
    {
        await WithFixtureAsync(async rig =>
        {
            var id = await RegisterConfigureAndVerifyAsync(rig, OrgX);
            rig.Ingest.Respond(ConnectorDispatchResult.PermanentRejected());
            ScriptSync(rig);

            var first = await rig.ClientX.PostAsync($"/v1/connectors/{id}/sync", null);
            (await DataOf(first)).GetProperty("status").GetString().Should().Be("partially_succeeded");

            var claims = await ClaimsAsync(id);
            claims.Should().Contain(c => c.Status == "failed" && c.FailureClass == "permanent");

            // A later run observes the same version and must neither redispatch nor call it clean.
            var dispatchedBefore = rig.Ingest.Events.Count;
            ScriptSync(rig);
            var second = await rig.ClientX.PostAsync($"/v1/connectors/{id}/sync", null);

            var data = await DataOf(second);
            data.GetProperty("status").GetString().Should().Be("partially_succeeded");
            data.GetProperty("failed_records").GetInt32().Should().BeGreaterThan(0);
            rig.Ingest.Events.Count(e => e.SourceRaw.StartsWith("salesOrders/", StringComparison.Ordinal))
                .Should().Be(dispatchedBefore - rig.Ingest.Events.Count(
                    e => e.SourceRaw.StartsWith("itemLedgerEntries/", StringComparison.Ordinal)),
                    "a permanently rejected version is never sent again");

            (await HealthAsync(id)).LastSuccessfulSyncAt.Should().BeNull(
                "a run carrying a permanent rejection is not a clean sync");
        });
    }

    [RequiresBothRlsConnectionsFact]
    public async Task TheRuntimeRole_CannotDeleteARunAClaimOrACheckpoint()
    {
        await WithFixtureAsync(async rig =>
        {
            var id = await RegisterConfigureAndVerifyAsync(rig, OrgX);
            ScriptSync(rig);
            (await rig.ClientX.PostAsync($"/v1/connectors/{id}/sync", null)).StatusCode.Should().Be(HttpStatusCode.OK);

            await using var conn = new NpgsqlConnection(RlsHarnessEnvironment.ApiConnectionString);
            await conn.OpenAsync();
            await using (var ctx = conn.CreateCommand())
            {
                ctx.CommandText = $"SET app.current_organization_id = '{OrgX}'";
                await ctx.ExecuteNonQueryAsync();
            }

            foreach (var table in new[]
                     { "connector_sync_runs", "connector_dispatch_claims", "connector_sync_checkpoints" })
            {
                await using var cmd = conn.CreateCommand();
                cmd.CommandText = $"DELETE FROM {table}";
                var act = async () => await cmd.ExecuteNonQueryAsync();
                await act.Should().ThrowAsync<PostgresException>($"the runtime role holds no DELETE on {table}");
            }
        });
    }

    // ── F. History through the production route ───────────────────────────────

    [RequiresBothRlsConnectionsFact]
    public async Task SyncHistory_ReturnsThePersistedRun_ForTheOwnerOnly()
    {
        await WithFixtureAsync(async rig =>
        {
            var id = await RegisterConfigureAndVerifyAsync(rig, OrgX);
            ScriptSync(rig);
            await rig.ClientX.PostAsync($"/v1/connectors/{id}/sync", null);

            var history = await rig.ClientX.GetAsync($"/v1/connectors/{id}/sync-history");

            history.StatusCode.Should().Be(HttpStatusCode.OK);
            using var document = JsonDocument.Parse(await history.Content.ReadAsStringAsync());
            var runs = document.RootElement.GetProperty("data");
            runs.GetArrayLength().Should().Be(1);
            runs[0].GetProperty("mode").GetString().Should().Be("real");
            runs[0].GetProperty("status").GetString().Should().Be("success");
            runs[0].GetProperty("trigger").GetString().Should().Be("manual");
            runs[0].TryGetProperty("configuration_revision", out _).Should().BeFalse();

            (await rig.ClientY.GetAsync($"/v1/connectors/{id}/sync-history")).StatusCode
                .Should().Be(HttpStatusCode.NotFound);
        });
    }

    // ── Fixture ───────────────────────────────────────────────────────────────

    private sealed record Rig(
        PostgresConnectorRepository Repo,
        ConnectorService Registration,
        ConnectorConfigurationService Configuration,
        RecordingHttpHandler Http,
        DiscoveryCountingSecretStore Secrets,
        InMemorySecretStore Vault,
        RecordingRawEventDispatcher Ingest,
        HttpClient ClientX,
        HttpClient ClientY);

    /// <summary>Answers by request SHAPE: the token POST, the sales page, then anything else empty.</summary>
    private static HttpResponseMessage AnswerFor(HttpRequestMessage request, string salesBody)
    {
        var body = request.Method == HttpMethod.Post
            ? S2.TokenSuccessBody()
            : request.RequestUri!.AbsolutePath.EndsWith("salesOrders", StringComparison.Ordinal)
                ? salesBody
                : Sync.EmptyBody();

        return new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(body, System.Text.Encoding.UTF8, "application/json"),
        };
    }

    private static void ScriptSync(Rig rig)
        => rig.Http.Respond(HttpStatusCode.OK, S2.TokenSuccessBody())
                   .Respond(HttpStatusCode.OK, Sync.SalesOrderBody())
                   .Respond(HttpStatusCode.OK, Sync.LedgerBody());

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
                ["Connectors:IngestBaseUrl"] = "http://ingest.invalid:3001",
            })
            .Build();

        var repo = new PostgresConnectorRepository(config);
        var vault = new InMemorySecretStore();
        var secrets = new DiscoveryCountingSecretStore(vault);
        var http = new RecordingHttpHandler();
        var clientFactory = new BusinessCentralClientFactory(http);
        var syncState = new PostgresConnectorSyncStateRepository(config);
        var ingest = new RecordingRawEventDispatcher();

        var registration = new ConnectorService(repo, BcData.Adapters(), config, NullLogger<ConnectorService>.Instance, OrqentraApi.Tests.Connectors.EventTypeCoverage.DeclarationReplacementTestWiring.ForPostgres(repo, config));
        var configuration = new ConnectorConfigurationService(
            repo, repo, BcData.Providers(), vault,
            new StubCoordinationStore(), new StubConfigurationAudit(),
            config, NullLogger<ConnectorConfigurationService>.Instance);

        using var factory = new ApiWebApplicationFactory
        {
            TestOverrides = services =>
            {
                services.RemoveAll<IConnectorRepository>();
                services.AddSingleton<IConnectorRepository>(repo);
                services.RemoveAll<IConnectorConfigurationRepository>();
                services.AddSingleton<IConnectorConfigurationRepository>(repo);
                // The REAL health writer, so "a clean sync advances freshness" is read from the row.
                services.RemoveAll<IConnectorHealthWriter>();
                services.AddSingleton<IConnectorHealthWriter>(repo);
                // The REAL V038 run/claim/checkpoint store: this suite exists to exercise it.
                services.RemoveAll<IConnectorSyncStateRepository>();
                services.AddSingleton<IConnectorSyncStateRepository>(syncState);
                services.RemoveAll<ISecretStore>();
                services.AddSingleton<ISecretStore>(secrets);
                services.RemoveAll<IHttpClientFactory>();
                services.AddSingleton<IHttpClientFactory>(clientFactory);
                // Doubled deliberately: a test must never publish into a real pipeline.
                services.RemoveAll<IConnectorRawEventDispatcher>();
                services.AddSingleton<IConnectorRawEventDispatcher>(ingest);

                // HARNESS, NOT PRODUCTION: the shared factory builds Odoo's test-connection orchestrator
                // over its in-memory connector repository, which this suite replaced with the real one.
                services.RemoveAll<OrqentraApi.Connectors.Framework.Execution.IConnectorTestConnectionOrchestrator<
                    OrqentraApi.Connectors.Odoo.OdooRuntimeConfiguration>>();
                services.AddScoped(_ => TestConnectionWiring.Unused());
            },
        };

        factory.Services.GetRequiredService<IConnectorRepository>().Should().BeSameAs(repo);
        factory.Services.GetRequiredService<IConnectorHealthWriter>().Should().BeSameAs(repo);
        factory.Services.GetRequiredService<IConnectorSyncStateRepository>().Should().BeSameAs(syncState);
        factory.Services.GetRequiredService<ISecretStore>().Should().BeSameAs(secrets);
        factory.Services.GetRequiredService<IHttpClientFactory>().Should().BeSameAs(clientFactory);
        factory.Services.GetRequiredService<IConnectorRawEventDispatcher>().Should().BeSameAs(ingest);

        var rig = new Rig(
            repo, registration, configuration, http, secrets, vault, ingest,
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
        state.VerifiedRevision.Should().Be(1, "the fixture must reach the operationally eligible state");

        return connector.ConnectorId;
    }

    private static async Task<JsonElement> DataOf(HttpResponseMessage response)
    {
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return document.RootElement.GetProperty("data").Clone();
    }

    // ── Admin-side observation ────────────────────────────────────────────────

    private sealed record RunRow(
        string Status, string Trigger, long ConfigurationRevision,
        int RecordsFetched, int EventsDispatched, int FailedRecords, DateTimeOffset? FinishedAt);

    private sealed record ClaimRow(string Key, string Status, string? FailureClass);

    private sealed record CheckpointRow(string StreamKey, DateTimeOffset WatermarkAt, string? TieBreakerKey, long Version);

    private sealed record HealthRow(string HealthStatus, int ConsecutiveFailures, DateTimeOffset? LastSuccessfulSyncAt);

    private static async Task<List<RunRow>> RunsAsync(Guid connectorId)
    {
        var rows = new List<RunRow>();
        await using var conn = await AdminAsync();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = @"
            SELECT status, trigger, configuration_revision, records_fetched, events_dispatched,
                   failed_records, finished_at
              FROM connector_sync_runs WHERE connector_id = @id ORDER BY started_at";
        cmd.Parameters.AddWithValue("id", connectorId);
        await using var reader = await cmd.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            rows.Add(new RunRow(
                reader.GetString(0), reader.GetString(1), reader.GetInt64(2),
                reader.GetInt32(3), reader.GetInt32(4), reader.GetInt32(5),
                reader.IsDBNull(6) ? null : reader.GetFieldValue<DateTimeOffset>(6)));
        }

        return rows;
    }

    private static async Task<List<ClaimRow>> ClaimsAsync(Guid connectorId)
    {
        var rows = new List<ClaimRow>();
        await using var conn = await AdminAsync();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = @"
            SELECT idempotency_key, status, failure_class
              FROM connector_dispatch_claims WHERE connector_id = @id ORDER BY claimed_at";
        cmd.Parameters.AddWithValue("id", connectorId);
        await using var reader = await cmd.ExecuteReaderAsync();
        while (await reader.ReadAsync())
            rows.Add(new ClaimRow(reader.GetString(0), reader.GetString(1), reader.IsDBNull(2) ? null : reader.GetString(2)));

        return rows;
    }

    private static async Task<List<CheckpointRow>> CheckpointsAsync(Guid connectorId)
    {
        var rows = new List<CheckpointRow>();
        await using var conn = await AdminAsync();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = @"
            SELECT stream_key, watermark_at, tie_breaker_key, version
              FROM connector_sync_checkpoints WHERE connector_id = @id ORDER BY stream_key";
        cmd.Parameters.AddWithValue("id", connectorId);
        await using var reader = await cmd.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            rows.Add(new CheckpointRow(
                reader.GetString(0), reader.GetFieldValue<DateTimeOffset>(1),
                reader.IsDBNull(2) ? null : reader.GetString(2), reader.GetInt64(3)));
        }

        return rows;
    }

    private static async Task<HealthRow> HealthAsync(Guid connectorId)
    {
        await using var conn = await AdminAsync();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText =
            "SELECT health_status, consecutive_failures, last_successful_sync_at FROM connectors WHERE id = @id";
        cmd.Parameters.AddWithValue("id", connectorId);
        await using var reader = await cmd.ExecuteReaderAsync();
        await reader.ReadAsync();
        return new HealthRow(
            reader.GetString(0), reader.GetInt32(1),
            reader.IsDBNull(2) ? null : reader.GetFieldValue<DateTimeOffset>(2));
    }

    private static async Task<NpgsqlConnection> AdminAsync()
    {
        var conn = new NpgsqlConnection(RlsHarnessEnvironment.AdminConnectionString);
        await conn.OpenAsync();
        return conn;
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
            cmd.Parameters.AddWithValue("name", $"BC S5 RLS Org {org[^4..]}");
            cmd.Parameters.AddWithValue("slug", $"bc-s5-rls-{org[^4..]}");
            await cmd.ExecuteNonQueryAsync();
        }
    }

    private static async Task CleanupAsync(string adminConnectionString)
    {
        await using var conn = new NpgsqlConnection(adminConnectionString);
        await conn.OpenAsync();

        foreach (var sql in new[]
                 {
                     // Children first: claims and checkpoints reference runs, runs reference connectors.
                     "DELETE FROM connector_dispatch_claims WHERE organization_id = ANY(@orgs)",
                     "DELETE FROM connector_sync_checkpoints WHERE organization_id = ANY(@orgs)",
                     "DELETE FROM connector_sync_runs WHERE organization_id = ANY(@orgs)",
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
