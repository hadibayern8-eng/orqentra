using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Npgsql;
using OrqentraApi.Connectors;

namespace OrqentraApi.Tests.Tenancy;

/// <summary>
/// RUNTIME EVENT-TYPE H1c-F3 — the REAL ownership read against a disposable V042 database, as the restricted
/// <c>orqentra_api</c> role: the fence generation arrives in the SAME statement as the declaration, under the
/// connector's tenant isolation, and a committed declaration narrowing is visible to the NEXT read (the next run) —
/// never to a run already admitted, which holds its frozen value (pinned in EventTypeFencePropagationTests).
/// </summary>
[Collection(RealPostgresCollection.Name)]
public sealed class EventTypeFenceOwnershipReadRlsTests
{
    private const string OrgA = "0f3f0000-0000-4000-8000-0000000000a1";
    private const string OrgB = "0f3f0000-0000-4000-8000-0000000000b2";
    private static readonly Guid ConnectorA = Guid.Parse("0f3f0000-0000-4000-8000-0000000000c1");

    [RequiresBothRlsConnectionsFact]
    public async Task TheOwnershipRead_ReturnsTheGeneration_AndANarrowingIsSeenByTheNextRead_OnlyInTheOwningTenant()
    {
        var admin = RlsHarnessEnvironment.AdminConnectionString!;
        await CleanupAsync(admin);
        try
        {
            await SeedAsync(admin);
            var repository = new PostgresConnectorRepository(new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["ConnectionStrings:Postgres"] = RlsHarnessEnvironment.ApiConnectionString,
                })
                .Build());

            var first = await repository.GetOwnershipRowAsync(OrgA, ConnectorA);
            first.Should().NotBeNull();
            first!.EventTypeFenceGeneration.Should().Be(1, "a newly inserted connector starts at the V042 epoch generation");
            first.EventTypeDefinitionsJson.Should().Contain("sale_order_created", "the declaration rides in the same row");

            // A committed declaration change that removes the only type: V042 advances the generation (1 -> 2).
            await ExecAsync(admin,
                "UPDATE connectors SET event_type_definitions = event_type_definitions - 0 WHERE id = @id", ConnectorA);

            var next = await repository.GetOwnershipRowAsync(OrgA, ConnectorA);
            next!.EventTypeFenceGeneration.Should().Be(2, "the NEXT read - the next run's admission - sees the new generation");

            (await repository.GetOwnershipRowAsync(OrgB, ConnectorA))
                .Should().BeNull("another tenant cannot read the row, so it cannot read its fence either");
        }
        finally
        {
            await CleanupAsync(admin);
        }
    }

    private static async Task SeedAsync(string admin)
    {
        await using var conn = new NpgsqlConnection(admin);
        await conn.OpenAsync();
        foreach (var org in new[] { OrgA, OrgB })
        {
            await using var orgCmd = conn.CreateCommand();
            orgCmd.CommandText = @"
                INSERT INTO organizations (id, name, slug, timezone, region, plan_id)
                SELECT @id, @name, @slug, 'UTC', 'us-east', p.id FROM tenant_plans p ORDER BY p.id LIMIT 1";
            orgCmd.Parameters.AddWithValue("id", Guid.Parse(org));
            orgCmd.Parameters.AddWithValue("name", $"Fence Read Org {org[..8]}{org[^2..]}");
            orgCmd.Parameters.AddWithValue("slug", $"fence-read-{org[^2..]}");
            await orgCmd.ExecuteNonQueryAsync();
        }

        await using var cmd = conn.CreateCommand();
        cmd.CommandText = @"
            INSERT INTO connectors
                (id, organization_id, connector_type, source_system, credential_ref,
                 auth_method, transport_mode, polling_interval_sec, event_type_definitions,
                 ues_mapping, retry_policy, rate_limit_policy, version, enabled)
            VALUES
                (@id, @org, 'erp', 'odoo', @cref,
                 'api_key', 'polling', 300, '[{""event_type"":""sale_order_created"",""default_category"":""commercial"",""default_subcategory"":""sales"",""default_severity"":""info""}]'::jsonb,
                 '{}'::jsonb, '{}'::jsonb, '{}'::jsonb, '17.0', true)";
        cmd.Parameters.AddWithValue("id", ConnectorA);
        cmd.Parameters.AddWithValue("org", Guid.Parse(OrgA));
        cmd.Parameters.AddWithValue("cref", $"vault:secret/orqentra/{OrgA}/connectors/odoo");
        await cmd.ExecuteNonQueryAsync();
    }

    private static async Task ExecAsync(string admin, string sql, Guid id)
    {
        await using var conn = new NpgsqlConnection(admin);
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand(sql, conn);
        cmd.Parameters.AddWithValue("id", id);
        await cmd.ExecuteNonQueryAsync();
    }

    private static async Task CleanupAsync(string admin)
    {
        await using var conn = new NpgsqlConnection(admin);
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand(@"
            DELETE FROM connector_event_type_declaration_generations WHERE organization_id = ANY(@orgs);
            DELETE FROM connectors WHERE organization_id = ANY(@orgs);
            DELETE FROM organizations WHERE id = ANY(@orgs);", conn);
        cmd.Parameters.AddWithValue("orgs", new[] { Guid.Parse(OrgA), Guid.Parse(OrgB) });
        await cmd.ExecuteNonQueryAsync();
    }
}
