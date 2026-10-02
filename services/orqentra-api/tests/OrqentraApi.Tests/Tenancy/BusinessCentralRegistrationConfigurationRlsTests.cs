using System.ComponentModel.DataAnnotations;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using OrqentraApi.Connectors;
using OrqentraApi.Connectors.Dynamics365BusinessCentral;
using OrqentraApi.Connectors.Framework.Configuration;
using OrqentraApi.Tests.Connectors;
using BcData = OrqentraApi.Tests.Connectors.Dynamics365BusinessCentral.BusinessCentralTestData;
using Keys = OrqentraApi.Connectors.Dynamics365BusinessCentral.BusinessCentralConfigurationProvider.Keys;

namespace OrqentraApi.Tests.Tenancy;

/// <summary>
/// Business Central S1 — registration and configuration against REAL PostgreSQL, as the actual
/// restricted runtime login (orqentra_api: non-superuser, non-BYPASSRLS).
///
/// The scenario is the multi-connector tenancy one: organization X owns Odoo A, Business Central A and
/// Business Central B; organization Y owns Business Central C. Every row is written by the PRODUCTION
/// registration service and the PRODUCTION configuration service over the PRODUCTION repository — the
/// admin connection only seeds and removes the two organizations. The credential store is the
/// repository-established double, because what is proven here is the PostgreSQL half: document
/// persistence, epochs, tenancy and the secret-reference boundary.
///
/// Every isolation claim sits beside a positive control that the same operation succeeds for the
/// owner, so an empty table or a broken query cannot satisfy it.
/// </summary>
[Collection(RealPostgresCollection.Name)]
public sealed class BusinessCentralRegistrationConfigurationRlsTests
{
    private const string OrgX = "0bc40000-0000-4000-8000-0000000000a1";
    private const string OrgY = "0bc40000-0000-4000-8000-0000000000b2";

    private static readonly ConnectorConfigurationActor Actor =
        new("0bc40000-0000-4000-8000-00000000ac70", "bc-s1-rls");

    [RequiresRlsTestDatabaseFact]
    public async Task TheHarnessLogin_IsTheRestrictedRuntimeRole()
    {
        await using var conn = new NpgsqlConnection(RlsHarnessEnvironment.ApiConnectionString);
        await conn.OpenAsync();

        await using var cmd = conn.CreateCommand();
        cmd.CommandText = @"
            SELECT session_user, current_user, r.rolsuper, r.rolbypassrls
              FROM pg_roles r
             WHERE r.rolname = session_user";

        await using var reader = await cmd.ExecuteReaderAsync();
        (await reader.ReadAsync()).Should().BeTrue();

        reader.GetString(0).Should().Be("orqentra_api", "the harness must LOG IN as the runtime role");
        reader.GetString(1).Should().Be("orqentra_api");
        reader.GetBoolean(2).Should().BeFalse("rolsuper");
        reader.GetBoolean(3).Should().BeFalse("rolbypassrls");
    }

    [RequiresBothRlsConnectionsFact]
    public async Task OdooAndTwoBusinessCentralInstances_AreRegisteredAndConfiguredInIsolation()
    {
        await WithFixtureAsync(async (repo, registration, configuration) =>
        {
            // ── Registration, through the production service, as orqentra_api ──
            var odooA = await registration.RegisterAsync(OrgX, ConnectorTestData.ValidPollingRequest("odoo"));
            var bcA = await registration.RegisterAsync(OrgX, BcData.Registration());
            var bcB = await registration.RegisterAsync(OrgX, BcData.Registration());
            var bcC = await registration.RegisterAsync(OrgY, BcData.Registration());

            // An inconsistent registration is refused before it reaches the database.
            await Assert.ThrowsAsync<ValidationException>(() =>
                registration.RegisterAsync(OrgX, BcData.Registration(authMethod: "api_key")));

            (await repo.ListByOrgAsync(OrgX)).Select(c => c.ConnectorId)
                .Should().BeEquivalentTo([odooA.ConnectorId, bcA.ConnectorId, bcB.ConnectorId]);
            (await repo.ListByOrgAsync(OrgY)).Select(c => c.ConnectorId)
                .Should().Equal(bcC.ConnectorId);

            // Persisted metadata is the truthful S1 metadata, and every instance has its own reference.
            var storedA = (await repo.FindAsync(bcA.ConnectorId, OrgX))!;
            storedA.SourceSystem.Should().Be(BusinessCentralSourceIdentity.SourceSystem);
            storedA.AuthMethod.Should().Be("oauth2");
            storedA.TransportMode.Should().Be("polling");
            storedA.BackfillSupported.Should().BeFalse();
            storedA.IncrementalSyncSupported.Should().BeFalse();
            storedA.CredentialRef.Should().Be(BcData.CanonicalReference(OrgX, bcA.ConnectorId));
            (await repo.FindAsync(bcB.ConnectorId, OrgX))!.CredentialRef.Should().NotBe(storedA.CredentialRef);

            // Registration visibility is tenant-scoped.
            (await repo.FindAsync(bcA.ConnectorId, OrgY)).Should().BeNull();
            (await repo.FindAsync(bcC.ConnectorId, OrgX)).Should().BeNull();

            // ── Configuration, through the production service ──
            (await WriteAsync(configuration, OrgX, bcA.ConnectorId, 0, BcData.Body(BcData.CreateValues())))
                .Status.Should().Be(ConnectorConfigurationRequestStatus.Success);
            (await WriteAsync(configuration, OrgX, bcB.ConnectorId, 0,
                    BcData.Body(BcData.CreateValues(environment: "sandbox", companyId: BcData.OtherCompanyId))))
                .Status.Should().Be(ConnectorConfigurationRequestStatus.Success);
            (await WriteAsync(configuration, OrgY, bcC.ConnectorId, 0, BcData.Body(BcData.CreateValues())))
                .Status.Should().Be(ConnectorConfigurationRequestStatus.Success);

            // The secret never reaches PostgreSQL — with a positive control that the raw read works.
            var rawA = await ReadConfigurationColumnAsync(OrgX, bcA.ConnectorId);
            rawA.Should().Contain(BcData.TenantId, "positive control: the column really was read");
            rawA.Should().NotContain(BcData.ClientSecret);
            rawA.Should().NotContain(Keys.ClientSecret);

            // ── Cross-tenant: indistinguishable from missing, and nothing moves ──
            (await configuration.GetSchemaAsync(OrgY, bcA.ConnectorId)).Status
                .Should().Be(ConnectorConfigurationReadStatus.NotFound);
            (await configuration.GetConfigurationAsync(OrgY, bcA.ConnectorId)).Status
                .Should().Be(ConnectorConfigurationReadStatus.NotFound);
            (await WriteAsync(configuration, OrgY, bcA.ConnectorId, 1,
                    BcData.Body(BcData.CreateValues(clientId: BcData.RotatedClientId), secretAction: null)))
                .Status.Should().Be(ConnectorConfigurationRequestStatus.NotFound);

            (await configuration.GetConfigurationAsync(OrgX, bcC.ConnectorId)).Status
                .Should().Be(ConnectorConfigurationReadStatus.NotFound);
            (await WriteAsync(configuration, OrgX, bcC.ConnectorId, 1,
                    BcData.Body(BcData.CreateValues(clientId: BcData.RotatedClientId), secretAction: null)))
                .Status.Should().Be(ConnectorConfigurationRequestStatus.NotFound);

            await Assert.ThrowsAsync<KeyNotFoundException>(() => registration.UpdateAsync(
                bcA.ConnectorId, OrgY, new OrqentraApi.Connectors.Dto.UpdateConnectorRequest { Version = "9" }));
            (await repo.FindAsync(bcA.ConnectorId, OrgX))!.Version.Should().Be("1");

            // ── Immutable identity stays immutable ──
            var immutable = await WriteAsync(configuration, OrgX, bcA.ConnectorId, 1,
                BcData.Body(BcData.CreateValues(environment: "sandbox"), secretAction: null));
            immutable.Status.Should().Be(ConnectorConfigurationRequestStatus.ValidationFailed);
            immutable.Errors.Should().Contain(e => e.FieldKey == Keys.EnvironmentName);
            (await repo.GetConfigurationStateAsync(OrgX, bcA.ConnectorId))!.Revision.Should().Be(1);

            // ── client_id rotation moves ONLY the target connector ──
            var rotated = await WriteAsync(configuration, OrgX, bcA.ConnectorId, 1,
                BcData.Body(BcData.CreateValues(clientId: BcData.RotatedClientId), secretAction: null));
            rotated.Status.Should().Be(ConnectorConfigurationRequestStatus.Success);
            rotated.ConfigurationRevision.Should().Be(2);

            var stateA = (await repo.GetConfigurationStateAsync(OrgX, bcA.ConnectorId))!;
            stateA.Revision.Should().Be(2);
            stateA.Configuration.Values[Keys.ClientId].StringValue.Should().Be(BcData.RotatedClientId);

            var stateB = (await repo.GetConfigurationStateAsync(OrgX, bcB.ConnectorId))!;
            stateB.Revision.Should().Be(1, "a sibling connector in the same organization is untouched");
            stateB.Configuration.Values[Keys.ClientId].StringValue.Should().Be(BcData.ClientId);
            stateB.Configuration.Values[Keys.EnvironmentName].StringValue.Should().Be("sandbox");

            (await repo.GetConfigurationStateAsync(OrgY, bcC.ConnectorId))!.Revision.Should().Be(1);
            (await repo.GetConfigurationStateAsync(OrgX, odooA.ConnectorId))!.Revision.Should().Be(0,
                "the Odoo instance beside them was never configured and is never touched");
        });
    }

    // ── Fixture ───────────────────────────────────────────────────────────────

    private static Task<ConnectorConfigurationWriteResult> WriteAsync(
        ConnectorConfigurationService service, string organizationId, Guid connectorId,
        long expectedRevision, System.Text.Json.JsonElement body)
        => service.ReplaceConfigurationAsync(
            organizationId, connectorId, $"\"cfg-1:{expectedRevision}\"", body, Actor);

    private static async Task WithFixtureAsync(
        Func<PostgresConnectorRepository, ConnectorService, ConnectorConfigurationService, Task> body)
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
        var registration = new ConnectorService(
            repo, BcData.Adapters(), config, NullLogger<ConnectorService>.Instance, OrqentraApi.Tests.Connectors.EventTypeCoverage.DeclarationReplacementTestWiring.ForPostgres(repo, config));
        var configuration = new ConnectorConfigurationService(
            repo, repo, BcData.Providers(),
            new InMemorySecretStore(), new StubCoordinationStore(), new StubConfigurationAudit(),
            config, NullLogger<ConnectorConfigurationService>.Instance);

        try
        {
            await body(repo, registration, configuration);
        }
        finally
        {
            await CleanupAsync(adminCs);
        }
    }

    private static async Task<string> ReadConfigurationColumnAsync(string organizationId, Guid connectorId)
    {
        await using var conn = new NpgsqlConnection(RlsHarnessEnvironment.ApiConnectionString);
        await conn.OpenAsync();

        await using (var set = conn.CreateCommand())
        {
            set.CommandText = "SELECT set_config('app.current_organization_id', @o, false)";
            set.Parameters.AddWithValue("o", organizationId);
            await set.ExecuteNonQueryAsync();
        }

        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT configuration::text FROM connectors WHERE id = @id AND organization_id = @org";
        cmd.Parameters.AddWithValue("id", connectorId);
        cmd.Parameters.AddWithValue("org", Guid.Parse(organizationId));
        return (string)(await cmd.ExecuteScalarAsync())!;
    }

    /// <summary>connectors.organization_id has a real FK, so both tenants must exist first.</summary>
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
            cmd.Parameters.AddWithValue("name", $"BC S1 Fixture Org {org[^4..]}");
            cmd.Parameters.AddWithValue("slug", $"bc-s1-fixture-{org[^4..]}");
            await cmd.ExecuteNonQueryAsync();
        }
    }

    /// <summary>Connectors first — the FK points that way. Registered ids are random, so by organization.</summary>
    private static async Task CleanupAsync(string adminConnectionString)
    {
        await using var conn = new NpgsqlConnection(adminConnectionString);
        await conn.OpenAsync();

        var orgs = new[] { Guid.Parse(OrgX), Guid.Parse(OrgY) };

        await using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = "DELETE FROM connector_event_type_declaration_generations WHERE organization_id = ANY(@orgs); DELETE FROM connectors WHERE organization_id = ANY(@orgs)";
            cmd.Parameters.AddWithValue("orgs", orgs);
            await cmd.ExecuteNonQueryAsync();
        }

        await using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = "DELETE FROM organizations WHERE id = ANY(@orgs)";
            cmd.Parameters.AddWithValue("orgs", orgs);
            await cmd.ExecuteNonQueryAsync();
        }
    }
}
