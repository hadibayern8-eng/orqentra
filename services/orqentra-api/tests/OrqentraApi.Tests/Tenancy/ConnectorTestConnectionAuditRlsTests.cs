using System.Text.Json;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using OrqentraApi.Connectors.Framework;
using OrqentraApi.Connectors.Framework.Execution;

namespace OrqentraApi.Tests.Tenancy;

/// <summary>
/// The generic Test Connection audit trail, written to the REAL <c>audit_log</c> as the actual
/// non-superuser, non-BYPASSRLS <c>orqentra_api</c> role.
///
/// WHY THIS SLICE NEEDED REAL POSTGRESQL EVEN THOUGH IT ADDED NO SQL. The verification CAS was
/// already proven; what is NEW is that an authenticated HTTP request can now reach it, and that it
/// is now accompanied by two <c>audit_log</c> INSERTs under a grant of INSERT and nothing else.
/// That is precisely the shape of the defect <c>docs/09_TESTING_RULES.md</c> cites: IAM's audit
/// writer emitted <c>INSERT … RETURNING</c>, RETURNING requires SELECT, every write failed the
/// moment least-privilege went live, and a catch() swallowed it. A mock cannot model a privilege
/// boundary, so only a real role can prove this writer does not repeat it.
///
/// THREE THINGS ONLY A REAL DATABASE PROVES HERE
///   1. the INSERT succeeds at all under FORCE RLS with a WITH CHECK predicate, which requires the
///      writer to establish the tenant context on its OWN connection;
///   2. <c>ip_address</c> is genuinely populated — the column every existing orqentra-api writer
///      omits, contrary to docs/08_SECURITY_RULES.md;
///   3. no SELECT is needed, which is why the rows are read back through the ADMIN connection.
///
/// Runs only against the disposable RLS test database; connection strings are never echoed.
/// </summary>
[Collection(RealPostgresCollection.Name)]
public sealed class ConnectorTestConnectionAuditRlsTests
{
    private const string OrgA = "ef11ef11-0000-4000-8000-0000000000a1";
    private const string OrgB = "ef22ef22-0000-4000-8000-0000000000b2";
    private static readonly Guid ConnectorA = new("ef33ef33-0000-4000-8000-0000000000a3");
    private static readonly Guid Actor = new("ef44ef44-0000-4000-8000-0000000000a4");

    private const string PeerIp = "203.0.113.42";
    private const string RequestId = "req-testconn-1";

    [RequiresBothRlsConnectionsFact]
    public async Task RequestedEvent_IsWrittenUnderTenantContext_AndCarriesTheClientAddress()
    {
        await WithWriterAsync(async writer =>
        {
            await writer.WriteRequestedAsync(Context(PeerIp), CancellationToken.None);

            var row = (await ReadAuditAsync(OrgA)).Should().ContainSingle().Subject;

            row.Action.Should().Be(ConnectorTestConnectionAuditWriter.RequestedAction);
            row.ResourceType.Should().Be("connector");
            row.ResourceId.Should().Be(ConnectorA.ToString());
            row.ActorUserId.Should().Be(Actor);
            row.OrganizationId.Should().Be(Guid.Parse(OrgA));

            // THE COLUMN docs/08 REQUIRES, actually populated.
            row.IpAddress.Should().Be(PeerIp);

            using var changes = JsonDocument.Parse(row.Changes!);
            changes.RootElement.GetProperty("request_id").GetString().Should().Be(RequestId);
        });
    }

    [RequiresBothRlsConnectionsFact]
    public async Task CompletedEvent_RecordsTheOutcomeAndTheExactTestedEpoch()
    {
        await WithWriterAsync(async writer =>
        {
            await writer.WriteCompletedBestEffortAsync(
                Context(PeerIp),
                new ConnectorTestConnectionAuditFacts(
                    ConnectorTestConnectionStatus.Verified, null, 7L, 1),
                CancellationToken.None);

            var row = (await ReadAuditAsync(OrgA)).Should().ContainSingle().Subject;
            row.Action.Should().Be(ConnectorTestConnectionAuditWriter.CompletedAction);
            row.IpAddress.Should().Be(PeerIp);

            using var changes = JsonDocument.Parse(row.Changes!);
            changes.RootElement.GetProperty("source_test").GetString().Should().Be("succeeded");
            changes.RootElement.GetProperty("verification").GetString()
                .Should().Be("applied_or_confirmed");
            changes.RootElement.GetProperty("tested_configuration_revision").GetInt64().Should().Be(7L);
            changes.RootElement.GetProperty("tested_schema_version").GetInt32().Should().Be(1);
        });
    }

    /// <summary>
    /// A discarded verification must be recorded as discarded. A trail that reported every
    /// successful source test as a certification would be worse than none.
    /// </summary>
    [RequiresBothRlsConnectionsFact]
    public async Task AStaleVerification_IsRecordedAsBlocked_NotAsApplied()
    {
        await WithWriterAsync(async writer =>
        {
            await writer.WriteCompletedBestEffortAsync(
                Context(PeerIp),
                new ConnectorTestConnectionAuditFacts(
                    ConnectorTestConnectionStatus.VerificationStale, null, 7L, 1),
                CancellationToken.None);

            var row = (await ReadAuditAsync(OrgA)).Should().ContainSingle().Subject;
            using var changes = JsonDocument.Parse(row.Changes!);

            changes.RootElement.GetProperty("source_test").GetString().Should().Be("succeeded");
            changes.RootElement.GetProperty("verification").GetString().Should().Be("blocked_stale");
        });
    }

    /// <summary>
    /// NULL IS A TRUTHFUL RECORD, AND THE INSERT MUST STILL SUCCEED. There is no socket peer for an
    /// in-process caller, and a sentinel like "unknown" would be unqueryable as an address and
    /// indistinguishable from a real one.
    /// </summary>
    [RequiresBothRlsConnectionsFact]
    public async Task WithNoSocketPeer_TheRowStillLandsWithANullAddress()
    {
        await WithWriterAsync(async writer =>
        {
            await writer.WriteRequestedAsync(Context(ipAddress: null), CancellationToken.None);

            var row = (await ReadAuditAsync(OrgA)).Should().ContainSingle().Subject;
            row.IpAddress.Should().BeNull();
        });
    }

    /// <summary>
    /// The writer establishes tenant context per connection, so two organizations' trails stay
    /// separate under a FORCE-RLS table the runtime role cannot read back.
    /// </summary>
    [RequiresBothRlsConnectionsFact]
    public async Task TwoTenants_WriteIntoTheirOwnTrails()
    {
        await WithWriterAsync(async writer =>
        {
            await writer.WriteRequestedAsync(Context(PeerIp), CancellationToken.None);
            await writer.WriteRequestedAsync(
                Context(PeerIp, organizationId: OrgB), CancellationToken.None);

            (await ReadAuditAsync(OrgA)).Should().ContainSingle()
                .Which.OrganizationId.Should().Be(Guid.Parse(OrgA));
            (await ReadAuditAsync(OrgB)).Should().ContainSingle()
                .Which.OrganizationId.Should().Be(Guid.Parse(OrgB));
        });
    }

    /// <summary>
    /// Nothing sensitive may reach the trail. The facts type carries only closed enumerations and
    /// numbers, so there is no free text to sanitise — this asserts that property end to end.
    /// </summary>
    [RequiresBothRlsConnectionsFact]
    public async Task TheTrailCarriesNoConfigurationValueCredentialOrVaultCoordinate()
    {
        await WithWriterAsync(async writer =>
        {
            await writer.WriteRequestedAsync(Context(PeerIp), CancellationToken.None);
            await writer.WriteCompletedBestEffortAsync(
                Context(PeerIp),
                new ConnectorTestConnectionAuditFacts(
                    ConnectorTestConnectionStatus.VerificationBlockedByMutation, null, 9L, 1),
                CancellationToken.None);

            var serialised = string.Join("\n", (await ReadAuditAsync(OrgA)).Select(r => r.Changes));

            foreach (var forbidden in new[]
                     {
                         "vault:", "secret/", "credential", "api_key", "password",
                         "url", "database", "username", "operation_id", "base_version",
                     })
            {
                serialised.Should().NotContainEquivalentOf(forbidden,
                    "the audit trail must carry bounded machine-readable facts only");
            }
        });
    }

    // ── fixture ───────────────────────────────────────────────────────────────

    private static ConnectorExecutionContext Context(
        string? ipAddress, string organizationId = OrgA)
        => ConnectorExecutionContext.ForOrganization(
            organizationId,
            connectorId: ConnectorA,
            actorUserId: Actor.ToString(),
            provenance: new ConnectorRequestProvenance(RequestId, ipAddress));

    private static IConfiguration AppConfig()
        => new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:Postgres"] = RlsHarnessEnvironment.ApiConnectionString,
            ["Vault:EnvironmentSegment"] = "development",
        }).Build();

    private static async Task WithWriterAsync(Func<ConnectorTestConnectionAuditWriter, Task> body)
    {
        var adminCs = RlsHarnessEnvironment.AdminConnectionString!;
        await CleanupAsync(adminCs);
        try
        {
            await body(new ConnectorTestConnectionAuditWriter(
                AppConfig(), NullLogger<ConnectorTestConnectionAuditWriter>.Instance));
        }
        finally
        {
            await CleanupAsync(adminCs);
        }
    }

    private sealed record AuditRow(
        Guid OrganizationId, Guid? ActorUserId, string Action,
        string ResourceType, string ResourceId, string? Changes, string? IpAddress);

    /// <summary>Read through the ADMIN connection — the runtime role cannot SELECT audit_log.</summary>
    private static async Task<IReadOnlyList<AuditRow>> ReadAuditAsync(string organizationId)
    {
        await using var conn = new NpgsqlConnection(RlsHarnessEnvironment.AdminConnectionString);
        await conn.OpenAsync();

        await using var cmd = conn.CreateCommand();
        cmd.CommandText = @"
            SELECT organization_id, actor_user_id, action, resource_type, resource_id,
                   changes::text, ip_address
              FROM audit_log
             WHERE organization_id = @org
             ORDER BY created_at ASC, action ASC";
        cmd.Parameters.AddWithValue("org", Guid.Parse(organizationId));

        var rows = new List<AuditRow>();
        await using var reader = await cmd.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            rows.Add(new AuditRow(
                reader.GetGuid(0),
                reader.IsDBNull(1) ? null : reader.GetGuid(1),
                reader.GetString(2),
                reader.GetString(3),
                reader.GetString(4),
                reader.IsDBNull(5) ? null : reader.GetString(5),
                reader.IsDBNull(6) ? null : reader.GetString(6)));
        }

        return rows;
    }

    private static async Task CleanupAsync(string adminConnectionString)
    {
        await using var conn = new NpgsqlConnection(adminConnectionString);
        await conn.OpenAsync();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "DELETE FROM audit_log WHERE organization_id = ANY(@orgs)";
        cmd.Parameters.AddWithValue("orgs", new[] { Guid.Parse(OrgA), Guid.Parse(OrgB) });
        await cmd.ExecuteNonQueryAsync();
    }
}
