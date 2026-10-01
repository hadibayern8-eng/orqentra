using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Npgsql;
using NpgsqlTypes;
using OrqentraApi.Connectors;
using OrqentraApi.Connectors.Framework;
using OrqentraApi.Connectors.Framework.Execution;
using OrqentraApi.Connectors.Odoo;

namespace OrqentraApi.Tests.Tenancy;

/// <summary>
/// THE SLICE-B EVIDENCE GATE: the LIVE HTTP route, end to end, against real PostgreSQL as the
/// actual restricted <c>orqentra_api</c> role.
///
/// WHY THE AUDIT-WRITER RLS TESTS WERE NOT ENOUGH. Those exercise
/// <c>ConnectorTestConnectionAuditWriter</c> directly. They prove the INSERT works under FORCE RLS
/// with an INSERT-only grant — necessary, and not sufficient. They say nothing about whether an
/// authenticated request actually reaches the production orchestrator, whether the production
/// PostgreSQL configuration repository resolves the row the route addressed, or whether the exact
/// tested epoch reaches the real compare-and-set. Only the whole path proves that.
///
/// WHAT IS REAL HERE: the HTTP pipeline, JWT authentication and the Operate policy, tenant
/// resolution, <c>PostgresConnectorRepository</c> for BOTH the connector lookup and the
/// configuration/ownership row, the generic eligibility service, the generic orchestrator, the
/// verification compare-and-set, and the audit writer — all against the disposable
/// <c>orqentra_rls_test</c> database.
///
/// WHAT IS FAKED: exactly one seam, <see cref="IConnectorConnectionTester{TConfiguration}"/>. That
/// is the external Odoo/Vault boundary, and faking it is what makes the test deterministic without
/// touching the persistence path under proof. Nothing else is substituted — see
/// <see cref="TheHost_ResolvesTheProductionOrchestratorAndPostgresRepositories"/>, which asserts
/// that positively rather than trusting the absence of an override.
/// </summary>
[Collection(RealPostgresCollection.Name)]
public sealed class TestConnectionVerificationLiveRlsTests
{
    private const string OrgA = "fa11fa11-0000-4000-8000-0000000000a1";
    private const string OrgB = "fa22fa22-0000-4000-8000-0000000000b2";
    private static readonly Guid ConnectorA1 = new("fa33fa33-0000-4000-8000-0000000000a3");
    private static readonly Guid ConnectorA2 = new("fa44fa44-0000-4000-8000-0000000000a4");
    private static readonly Guid ConnectorB1 = new("fa55fa55-0000-4000-8000-0000000000b5");

    private const int Schema = OdooConfigurationProvider.CurrentSchemaVersion;

    // ── A. same-tenant exact verification through the LIVE route ──────────────

    /// <summary>
    /// THE PROOF THE WHOLE SLICE EXISTS FOR. A connector that has never been verified is tested
    /// through the real route, and the EXACT epoch that was tested — not "whatever is current" —
    /// becomes <c>verified_configuration_revision</c> in real PostgreSQL.
    /// </summary>
    [RequiresBothRlsConnectionsFact]
    public async Task ASuccessfulLiveTest_VerifiesTheExactTestedEpoch()
    {
        await WithFixtureAsync(async factory =>
        {
            // GenericInitialUnverified: adopted at epoch 7, nothing ever verified.
            await SeedConnectorAsync(OrgA, ConnectorA1, revision: 7, verified: null);

            var client = factory.CreateClientForOrg(OrgA);
            var response = await client.PostAsync(
                $"/v1/connectors/{ConnectorA1}/test-connection", null);

            response.StatusCode.Should().Be(HttpStatusCode.OK);
            (await StatusOfAsync(response)).Should().Be("succeeded");

            factory.Tester.Invocations.Should().Be(1, "the source really was contacted");

            // THE DATABASE, read back through the admin connection.
            var state = await ReadConfigurationStateAsync(ConnectorA1);
            state.Revision.Should().Be(7);
            state.Verified.Should().Be(7, "the exact epoch that was tested, and only that one");
        });
    }

    [RequiresBothRlsConnectionsFact]
    public async Task AnUnverifiedUpdate_IsVerifiedThroughTheLiveRoute()
    {
        await WithFixtureAsync(async factory =>
        {
            // GenericUnverifiedUpdate: activated at 5, configuration since edited to 6.
            await SeedConnectorAsync(OrgA, ConnectorA1, revision: 6, verified: 5);

            var client = factory.CreateClientForOrg(OrgA);
            var response = await client.PostAsync(
                $"/v1/connectors/{ConnectorA1}/test-connection", null);

            response.StatusCode.Should().Be(HttpStatusCode.OK);
            (await StatusOfAsync(response)).Should().Be("succeeded");

            (await ReadConfigurationStateAsync(ConnectorA1)).Verified.Should().Be(6);
        });
    }

    // ── B. same organization, two connectors ──────────────────────────────────

    [RequiresBothRlsConnectionsFact]
    public async Task TestingOneConnector_DoesNotVerifyItsSiblingInTheSameOrganization()
    {
        await WithFixtureAsync(async factory =>
        {
            await SeedConnectorAsync(OrgA, ConnectorA1, revision: 7, verified: null);
            await SeedConnectorAsync(OrgA, ConnectorA2, revision: 7, verified: null);

            var client = factory.CreateClientForOrg(OrgA);
            var response = await client.PostAsync(
                $"/v1/connectors/{ConnectorA1}/test-connection", null);

            response.StatusCode.Should().Be(HttpStatusCode.OK);

            (await ReadConfigurationStateAsync(ConnectorA1)).Verified.Should().Be(7);
            (await ReadConfigurationStateAsync(ConnectorA2)).Verified.Should().BeNull(
                "two instances in one tenant must never certify each other");
        });
    }

    // ── C. cross-tenant ───────────────────────────────────────────────────────

    /// <summary>
    /// A connector id belonging to another tenant is indistinguishable from one that does not
    /// exist, and NOTHING runs afterwards: no source contact, no verification, and no audit row
    /// pretending the caller legitimately addressed that resource.
    /// </summary>
    [RequiresBothRlsConnectionsFact]
    public async Task ACrossTenantConnectorId_Is404_AndTouchesNothing()
    {
        await WithFixtureAsync(async factory =>
        {
            await SeedConnectorAsync(OrgB, ConnectorB1, revision: 7, verified: null);

            var client = factory.CreateClientForOrg(OrgA);   // authenticated as the WRONG tenant
            var response = await client.PostAsync(
                $"/v1/connectors/{ConnectorB1}/test-connection", null);

            response.StatusCode.Should().Be(HttpStatusCode.NotFound);

            factory.Tester.Invocations.Should().Be(0, "nothing may be contacted for another tenant");
            (await ReadConfigurationStateAsync(ConnectorB1)).Verified.Should().BeNull();

            (await ReadAuditAsync(OrgA)).Should().BeEmpty(
                "a refused request must not leave a trail implying the resource was legitimate");
            (await ReadAuditAsync(OrgB)).Should().BeEmpty();
        });
    }

    // ── D. the mandatory audit pair, written by the LIVE request ──────────────

    [RequiresBothRlsConnectionsFact]
    public async Task ASuccessfulLiveTest_WritesBothAuditEventsWithSafeContent()
    {
        await WithFixtureAsync(async factory =>
        {
            await SeedConnectorAsync(OrgA, ConnectorA1, revision: 7, verified: null);

            var client = factory.CreateClientForOrg(OrgA);
            await client.PostAsync($"/v1/connectors/{ConnectorA1}/test-connection", null);

            var rows = await ReadAuditAsync(OrgA);
            rows.Select(r => r.Action).Should().Equal(
                ConnectorTestConnectionAuditWriter.RequestedAction,
                ConnectorTestConnectionAuditWriter.CompletedAction);

            rows.Should().OnlyContain(r => r.ResourceType == "connector");
            rows.Should().OnlyContain(r => r.ResourceId == ConnectorA1.ToString());

            var completed = rows.Single(r => r.Action == ConnectorTestConnectionAuditWriter.CompletedAction);
            using var changes = JsonDocument.Parse(completed.Changes!);
            changes.RootElement.GetProperty("source_test").GetString().Should().Be("succeeded");
            changes.RootElement.GetProperty("verification").GetString().Should().Be("applied_or_confirmed");
            changes.RootElement.GetProperty("tested_configuration_revision").GetInt64().Should().Be(7);
            changes.RootElement.GetProperty("tested_schema_version").GetInt32().Should().Be(Schema);

            // ── secret safety, over the WHOLE live trail ──────────────────────
            var serialised = string.Join("\n", rows.Select(r => r.Changes));
            foreach (var forbidden in new[]
                     {
                         "vault:", "secret/", "credential", "api_key", "password",
                         "generic.example.com", "url", "database", "username",
                         "operation_id", "base_version", "token", "Connected using",
                     })
            {
                serialised.Should().NotContainEquivalentOf(forbidden,
                    "the live audit trail carries bounded machine-readable facts only");
            }
        });
    }

    /// <summary>
    /// A TestServer request has no socket peer, so the live route records a truthful NULL rather
    /// than inventing an address — and the row still lands, which is the property that matters. A
    /// NON-null binding is proved separately by <c>ConnectorTestConnectionAuditRlsTests</c>, which
    /// drives the production writer with explicit trusted provenance. No production code was bent
    /// to force a socket address into the test host.
    /// </summary>
    [RequiresBothRlsConnectionsFact]
    public async Task TheLiveRoute_PersistsATruthfulNullAddress_WhenThereIsNoSocketPeer()
    {
        await WithFixtureAsync(async factory =>
        {
            await SeedConnectorAsync(OrgA, ConnectorA1, revision: 7, verified: null);

            var client = factory.CreateClientForOrg(OrgA);
            await client.PostAsync($"/v1/connectors/{ConnectorA1}/test-connection", null);

            var rows = await ReadAuditAsync(OrgA);
            rows.Should().HaveCount(2);
            rows.Should().OnlyContain(r => r.IpAddress == null);

            // The request id DID travel, so provenance is genuinely wired end to end.
            using var changes = JsonDocument.Parse(rows[0].Changes!);
            changes.RootElement.GetProperty("request_id").GetString()
                .Should().NotBeNullOrWhiteSpace();
        });
    }

    // ── E. runtime role posture, proved not assumed ───────────────────────────

    /// <summary>
    /// The API's own connection must be the restricted role. Asserted from the database's answer,
    /// never from the shape of a connection string.
    /// </summary>
    [RequiresRlsTestDatabaseFact]
    public async Task TheApiSessionIsTheRestrictedRole_NonSuperuserAndNotBypassRls()
    {
        await using var conn = new NpgsqlConnection(RlsHarnessEnvironment.ApiConnectionString);
        await conn.OpenAsync();

        await using var cmd = conn.CreateCommand();
        cmd.CommandText = @"
            SELECT session_user, current_user, r.rolsuper, r.rolbypassrls
              FROM pg_roles r WHERE r.rolname = current_user";

        await using var reader = await cmd.ExecuteReaderAsync();
        (await reader.ReadAsync()).Should().BeTrue();

        reader.GetString(0).Should().Be("orqentra_api", "a direct login, never SET ROLE");
        reader.GetString(1).Should().Be("orqentra_api");
        reader.GetBoolean(2).Should().BeFalse("the runtime role must not be superuser");
        reader.GetBoolean(3).Should().BeFalse("the runtime role must be subject to RLS");
    }

    /// <summary>
    /// audit_log is INSERT-only for this role. The writes above already proved INSERT works; this
    /// proves the privilege is not quietly broader, which is what would let a future RETURNING slip
    /// in unnoticed.
    /// </summary>
    [RequiresRlsTestDatabaseFact]
    public async Task TheRuntimeRole_CannotSelectTheAuditTrailItWrites()
    {
        await using var conn = new NpgsqlConnection(RlsHarnessEnvironment.ApiConnectionString);
        await conn.OpenAsync();

        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT count(*) FROM audit_log";

        var act = async () => await cmd.ExecuteScalarAsync();
        (await act.Should().ThrowAsync<PostgresException>())
            .Which.SqlState.Should().Be("42501", "insufficient_privilege — SELECT is not granted");
    }

    // ── F/§9. the host really is the production graph ─────────────────────────

    /// <summary>
    /// POSITIVE COMPOSITION PROOF, not an absence of overrides. The shared API test host
    /// deliberately substitutes an in-memory orchestrator so the ordinary suite needs no database;
    /// this gate must not inherit it, and "we did not add the override" is not evidence.
    /// </summary>
    [RequiresBothRlsConnectionsFact]
    public async Task TheHost_ResolvesTheProductionOrchestratorAndPostgresRepositories()
    {
        await WithFixtureAsync(factory =>
        {
            using var scope = factory.Services.CreateScope();
            var sp = scope.ServiceProvider;

            sp.GetRequiredService<IConnectorTestConnectionOrchestrator<OdooRuntimeConfiguration>>()
                .Should().BeOfType<ConnectorTestConnectionOrchestrator<OdooRuntimeConfiguration>>();

            sp.GetRequiredService<IConnectorConfigurationRepository>()
                .Should().BeOfType<PostgresConnectorRepository>();

            sp.GetRequiredService<IConnectorRepository>()
                .Should().BeOfType<PostgresConnectorRepository>();

            sp.GetRequiredService<IConnectorTestConnectionAudit>()
                .Should().BeOfType<ConnectorTestConnectionAuditWriter>();

            // The ONE permitted substitution.
            sp.GetRequiredService<IConnectorConnectionTester<OdooRuntimeConfiguration>>()
                .Should().BeOfType<LiveRlsFakeTester>();

            return Task.CompletedTask;
        });
    }

    // ── H. exact-epoch staleness, through the live route ──────────────────────

    /// <summary>
    /// THE RACE, PROVED ON THE LIVE PATH AND IN THE REAL DATABASE.
    ///
    /// The eligibility read captured epoch 7 before the network call. While the source test is held
    /// open, the configuration advances to 8 through real PostgreSQL. The request completes, the
    /// compare-and-set is offered the CAPTURED 7, the database refuses it — and epoch 8, which
    /// nobody tested, is not certified.
    ///
    /// The SQL-level race is already proved by <c>ConnectorConfigurationCasRlsTests</c> and
    /// <c>ConnectorSecretMutationCasRlsTests</c>. What this adds is that the LIVE orchestration
    /// hands that SQL the right epoch, which no lower-level test can show.
    /// </summary>
    [RequiresBothRlsConnectionsFact]
    public async Task AConfigurationChangeDuringTheLiveTest_LeavesTheNewerEpochUncertified()
    {
        await WithFixtureAsync(async factory =>
        {
            await SeedConnectorAsync(OrgA, ConnectorA1, revision: 7, verified: null);
            factory.Tester.Gate();

            var client = factory.CreateClientForOrg(OrgA);
            var request = client.PostAsync($"/v1/connectors/{ConnectorA1}/test-connection", null);

            await factory.Tester.Entered.Task;
            await AdvanceRevisionAsync(ConnectorA1, toRevision: 8);
            factory.Tester.Release();

            var response = await request;

            response.StatusCode.Should().Be(HttpStatusCode.OK);
            (await StatusOfAsync(response)).Should().Be("partially_succeeded",
                "the source answered, but nothing could be certified");

            var state = await ReadConfigurationStateAsync(ConnectorA1);
            state.Revision.Should().Be(8);
            state.Verified.Should().BeNull("epoch 8 was never tested and must not inherit the result");

            var completed = (await ReadAuditAsync(OrgA))
                .Single(r => r.Action == ConnectorTestConnectionAuditWriter.CompletedAction);
            using var changes = JsonDocument.Parse(completed.Changes!);
            changes.RootElement.GetProperty("verification").GetString().Should().Be("blocked_stale");
            changes.RootElement.GetProperty("tested_configuration_revision").GetInt64().Should().Be(7,
                "the trail records the epoch that was actually tested");
        });
    }

    // ── fixture ───────────────────────────────────────────────────────────────

    /// <summary>
    /// The production API graph pointed at the disposable database. Only the external source seam
    /// is replaced; no repository, orchestrator, eligibility service or audit writer is faked.
    /// </summary>
    private sealed class LiveRlsFactory : WebApplicationFactory<Program>
    {
        public LiveRlsFakeTester Tester { get; } = new();

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseSetting("Jwt:PublicKey", ApiWebApplicationFactory.TestPublicKeyPem);
            builder.UseSetting("Jwt:Issuer", ApiWebApplicationFactory.TestIssuer);

            // THE REAL DISPOSABLE DATABASE, as the restricted runtime role.
            builder.UseSetting("ConnectionStrings:Postgres", RlsHarnessEnvironment.ApiConnectionString!);
            // The ingest destination is required configuration with no repository default. It is
            // deliberately unroutable here: this host never dispatches a connector event.
            builder.UseSetting("Connectors:IngestBaseUrl", ApiWebApplicationFactory.UnusedTestIngestBaseUrl);
            ApiWebApplicationFactory.UseTestIamServiceToken(builder);
            builder.UseSetting("Vault:EnvironmentSegment", "development");
        }

        protected override IHost CreateHost(IHostBuilder builder)
        {
            builder.ConfigureServices(services =>
            {
                // THE ONLY SUBSTITUTION: the external Odoo/Vault boundary.
                services.RemoveAll<IConnectorConnectionTester<OdooRuntimeConfiguration>>();
                services.AddSingleton<IConnectorConnectionTester<OdooRuntimeConfiguration>>(Tester);

                // Same native-librdkafka reason as the shared factory: every extra host builds an
                // AdminClient, and past ~100 hosts the process dies in native memory mid-run.
                foreach (var descriptor in services
                             .Where(d => d.ServiceType == typeof(IHostedService)
                                      && d.ImplementationType is not null
                                      && (d.ImplementationType.Name == "KafkaTelemetryWarmup"
                                       || d.ImplementationType == typeof(OdooSchedulerService)))
                             .ToList())
                {
                    services.Remove(descriptor);
                }
            });

            return base.CreateHost(builder);
        }
    }

    /// <summary>Answers without a network, and can be held open to drive a deterministic race.</summary>
    private sealed class LiveRlsFakeTester : IConnectorConnectionTester<OdooRuntimeConfiguration>
    {
        private TaskCompletionSource _release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Entered { get; private set; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        private bool _gated;
        public int Invocations { get; private set; }

        public string SourceSystem => OdooConnectorAdapter.OdooSourceSystem;

        public void Gate() => _gated = true;
        public void Release() => _release.TrySetResult();

        public void Reset()
        {
            _gated = false;
            Invocations = 0;
            _release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            Entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        }

        public async Task<ConnectorConnectionTestResult> TestAsync(
            ConnectorExecutionContext context, OdooRuntimeConfiguration configuration,
            CancellationToken ct = default)
        {
            Invocations++;
            Entered.TrySetResult();
            if (_gated) await _release.Task;

            return ConnectorConnectionTestResult.Success("Connected using XML-RPC", "17.0");
        }
    }

    private static async Task WithFixtureAsync(Func<LiveRlsFactory, Task> body)
    {
        await CleanupAsync();
        var factory = new LiveRlsFactory();
        try
        {
            factory.Tester.Reset();
            await body(factory);
        }
        finally
        {
            factory.Dispose();
            await CleanupAsync();
        }
    }

    private static async Task<string?> StatusOfAsync(HttpResponseMessage response)
    {
        var payload = await response.Content.ReadFromJsonAsync<JsonElement>();
        return payload.GetProperty("data").GetProperty("status").GetString();
    }

    private sealed record ConfigurationState(long Revision, int? SchemaVersion, long? Verified);

    private static async Task<ConfigurationState> ReadConfigurationStateAsync(Guid connectorId)
    {
        await using var conn = new NpgsqlConnection(RlsHarnessEnvironment.AdminConnectionString);
        await conn.OpenAsync();

        await using var cmd = conn.CreateCommand();
        cmd.CommandText = @"
            SELECT configuration_revision, configuration_schema_version, verified_configuration_revision
              FROM connectors WHERE id = @id";
        cmd.Parameters.AddWithValue("id", connectorId);

        await using var reader = await cmd.ExecuteReaderAsync();
        (await reader.ReadAsync()).Should().BeTrue("the seeded connector must exist");

        return new ConfigurationState(
            reader.GetInt64(0),
            reader.IsDBNull(1) ? null : reader.GetInt32(1),
            reader.IsDBNull(2) ? null : reader.GetInt64(2));
    }

    private sealed record AuditRow(
        string Action, string ResourceType, string ResourceId, string? Changes, string? IpAddress);

    private static async Task<IReadOnlyList<AuditRow>> ReadAuditAsync(string organizationId)
    {
        await using var conn = new NpgsqlConnection(RlsHarnessEnvironment.AdminConnectionString);
        await conn.OpenAsync();

        await using var cmd = conn.CreateCommand();
        cmd.CommandText = @"
            SELECT action, resource_type, resource_id, changes::text, ip_address
              FROM audit_log WHERE organization_id = @org ORDER BY created_at ASC, action DESC";
        cmd.Parameters.AddWithValue("org", Guid.Parse(organizationId));

        var rows = new List<AuditRow>();
        await using var reader = await cmd.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            rows.Add(new AuditRow(
                reader.GetString(0), reader.GetString(1), reader.GetString(2),
                reader.IsDBNull(3) ? null : reader.GetString(3),
                reader.IsDBNull(4) ? null : reader.GetString(4)));
        }

        return rows;
    }

    private static async Task SeedConnectorAsync(
        string organizationId, Guid connectorId, long revision, long? verified)
    {
        await using var conn = new NpgsqlConnection(RlsHarnessEnvironment.AdminConnectionString);
        await conn.OpenAsync();

        // organizations.id is a foreign key target, so the tenant must exist first. The plan is
        // borrowed from any existing row rather than invented, so no fixture depends on a
        // particular seeded plan id.
        await using (var orgCmd = conn.CreateCommand())
        {
            orgCmd.CommandText = @"
                INSERT INTO organizations (id, name, slug, timezone, region, plan_id)
                SELECT @id, @name, @slug, 'UTC', 'us-east', o.plan_id
                  FROM organizations o
                 LIMIT 1
                ON CONFLICT (id) DO NOTHING";
            orgCmd.Parameters.AddWithValue("id", Guid.Parse(organizationId));
            orgCmd.Parameters.AddWithValue("name", $"Slice B Fixture Org {organizationId[..8]}");
            orgCmd.Parameters.AddWithValue("slug", $"sliceb-fixture-{organizationId[..8]}");
            await orgCmd.ExecuteNonQueryAsync();
        }

        await using var cmd = conn.CreateCommand();
        cmd.CommandText = @"
            INSERT INTO connectors
                (id, organization_id, connector_type, source_system, credential_ref,
                 auth_method, transport_mode, polling_interval_sec, event_type_definitions,
                 ues_mapping, retry_policy, rate_limit_policy, version, enabled,
                 configuration, configuration_schema_version, configuration_revision,
                 verified_configuration_revision)
            VALUES
                (@id, @org, 'erp', 'odoo', @cref,
                 'api_key', 'polling', 300, '[{""event_type"":""sale_order_created"",""default_category"":""commercial"",""default_subcategory"":""sales"",""default_severity"":""info""}]'::jsonb,
                 '{}'::jsonb, '{}'::jsonb, '{}'::jsonb, '17.0', true,
                 @configuration::jsonb, @schema, @revision, @verified)";

        cmd.Parameters.AddWithValue("id", connectorId);
        cmd.Parameters.AddWithValue("org", Guid.Parse(organizationId));
        // A REFERENCE, never a credential value — and this is a disposable test database.
        cmd.Parameters.AddWithValue("cref",
            $"vault:secret/orqentra/development/organizations/{organizationId}/connectors/{connectorId}");
        cmd.Parameters.AddWithValue("configuration",
            """{"url":"https://generic.example.com","database":"generic_db","username":"generic_user","api_mode":"auto"}""");
        cmd.Parameters.AddWithValue("schema", Schema);
        cmd.Parameters.AddWithValue("revision", revision);
        cmd.Parameters.Add(new NpgsqlParameter("verified", NpgsqlDbType.Bigint)
        {
            Value = (object?)verified ?? DBNull.Value,
        });

        await cmd.ExecuteNonQueryAsync();
    }

    /// <summary>Moves the epoch on through the real table, exactly as a concurrent write would.</summary>
    private static async Task AdvanceRevisionAsync(Guid connectorId, long toRevision)
    {
        await using var conn = new NpgsqlConnection(RlsHarnessEnvironment.AdminConnectionString);
        await conn.OpenAsync();

        await using var cmd = conn.CreateCommand();
        cmd.CommandText =
            "UPDATE connectors SET configuration_revision = @rev WHERE id = @id";
        cmd.Parameters.AddWithValue("rev", toRevision);
        cmd.Parameters.AddWithValue("id", connectorId);
        await cmd.ExecuteNonQueryAsync();
    }

    private static async Task CleanupAsync()
    {
        await using var conn = new NpgsqlConnection(RlsHarnessEnvironment.AdminConnectionString);
        await conn.OpenAsync();

        await using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = "DELETE FROM connector_event_type_declaration_generations WHERE connector_id = ANY(@ids); DELETE FROM connectors WHERE id = ANY(@ids)";
            cmd.Parameters.AddWithValue("ids", new[] { ConnectorA1, ConnectorA2, ConnectorB1 });
            await cmd.ExecuteNonQueryAsync();
        }

        await using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = "DELETE FROM audit_log WHERE organization_id = ANY(@orgs)";
            cmd.Parameters.AddWithValue("orgs", new[] { Guid.Parse(OrgA), Guid.Parse(OrgB) });
            await cmd.ExecuteNonQueryAsync();
        }
    }
}
