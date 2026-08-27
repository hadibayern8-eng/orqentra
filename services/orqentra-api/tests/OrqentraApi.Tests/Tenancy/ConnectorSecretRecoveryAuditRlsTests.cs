using System.Text.Json;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using OrqentraApi.Connectors.Framework.Configuration;
using OrqentraApi.Connectors.Odoo;

namespace OrqentraApi.Tests.Tenancy;

/// <summary>
/// Phase D3C-C — the recovery audit trail, written to the REAL <c>audit_log</c> as the actual
/// non-superuser, non-BYPASSRLS <c>orqentra_api</c> role.
///
/// TWO THINGS ONLY A REAL DATABASE CAN PROVE
///
/// First, that the write SUCCEEDS at all. <c>audit_log</c> is FORCE RLS with a <c>WITH CHECK</c>
/// predicate and <c>orqentra_api</c> holds INSERT and nothing else, so a writer that forgets to
/// establish the tenant context on its own connection fails with "new row violates row-level
/// security policy" — a failure an in-memory double cannot produce.
///
/// Second, that the trail carries NOTHING secret. The rows are read back through the ADMIN
/// connection, because the runtime role deliberately cannot read what it writes.
///
/// Runs only against the disposable RLS test database; connection strings are never echoed.
/// </summary>
[Collection(RealPostgresCollection.Name)]
public sealed class ConnectorSecretRecoveryAuditRlsTests
{
    private const string OrgA = "ee11ee11-0000-4000-8000-0000000000a1";
    private const string OrgB = "ee22ee22-0000-4000-8000-0000000000b2";
    private static readonly Guid ConnectorA = new("ee33ee33-0000-4000-8000-0000000000a3");
    private static readonly Guid Actor = new("ee44ee44-0000-4000-8000-0000000000a4");

    private const long Epoch = 11;
    private const long VaultBase = 7;
    private const string SecretishValue = "sk-never-audited-0123456789";

    [RequiresBothRlsConnectionsFact]
    public async Task RequestedEvent_IsWrittenUnderTheTenantContextAndCarriesOnlySafeFields()
    {
        await WithFixtureAsync(async writer =>
        {
            var pendingSince = DateTimeOffset.UtcNow.AddMinutes(-42);

            await writer.WriteRequestedAsync(
                OrgA, ConnectorA, Actor.ToString(), "odoo",
                Epoch, pendingSince, "req-audit-1", CancellationToken.None);

            var rows = await ReadAuditAsync(OrgA);
            var row = rows.Should().ContainSingle().Subject;

            row.Action.Should().Be(ConnectorSecretRecoveryAuditWriter.RequestedAction);
            row.ResourceType.Should().Be("connector");
            row.ResourceId.Should().Be(ConnectorA.ToString());
            row.ActorUserId.Should().Be(Actor);
            row.OrganizationId.Should().Be(Guid.Parse(OrgA));

            using var changes = JsonDocument.Parse(row.Changes!);
            changes.RootElement.GetProperty("configuration_revision").GetInt64().Should().Be(Epoch);
            changes.RootElement.GetProperty("source_system").GetString().Should().Be("odoo");
            changes.RootElement.GetProperty("request_id").GetString().Should().Be("req-audit-1");
            changes.RootElement.TryGetProperty("pending_since", out _).Should().BeTrue();

            AssertNoCoordinates(row.Changes!);
        });
    }

    [RequiresBothRlsConnectionsFact]
    public async Task CompletedEvent_RecordsTheOutcomeAndWhetherTheMarkerCleared()
    {
        await WithFixtureAsync(async writer =>
        {
            await writer.WriteCompletedBestEffortAsync(
                OrgA, ConnectorA, Actor.ToString(), Epoch,
                ConnectorSecretRecoveryStatus.MutationFenced.ToString(),
                markerCleared: true, "req-audit-2", CancellationToken.None);

            await writer.WriteCompletedBestEffortAsync(
                OrgA, ConnectorA, Actor.ToString(), Epoch,
                ConnectorSecretRecoveryStatus.VaultOutcomeUnknown.ToString(),
                markerCleared: false, "req-audit-3", CancellationToken.None);

            var rows = await ReadAuditAsync(OrgA);
            rows.Should().HaveCount(2);
            rows.Should().OnlyContain(
                r => r.Action == ConnectorSecretRecoveryAuditWriter.CompletedAction);

            var fenced = rows.Single(r => r.Changes!.Contains("MutationFenced"));
            using (var doc = JsonDocument.Parse(fenced.Changes!))
                doc.RootElement.GetProperty("marker_cleared").GetBoolean().Should().BeTrue();

            var unknown = rows.Single(r => r.Changes!.Contains("VaultOutcomeUnknown"));
            using (var doc = JsonDocument.Parse(unknown.Changes!))
                doc.RootElement.GetProperty("marker_cleared").GetBoolean().Should().BeFalse(
                    "a recovery that left the connector blocked must not read as resolved");

            foreach (var row in rows) AssertNoCoordinates(row.Changes!);
        });
    }

    /// <summary>
    /// The full pair, written by the real service against the real audit table, with a coordination
    /// store that hands back real-looking fencing coordinates. Nothing about them may reach the trail.
    /// </summary>
    [RequiresBothRlsConnectionsFact]
    public async Task AFullRecovery_AuditsRequestThenOutcomeAndLeaksNoCoordinate()
    {
        await WithFixtureAsync(async writer =>
        {
            var config = AppConfig();
            var store = new RecordingRecoveryStore();
            var service = new ConnectorSecretRecoveryService(
                store, new SimpleCoordinationStore { Version = VaultBase },
                writer, config, NullLogger<ConnectorSecretRecoveryService>.Instance);

            var result = await service.RecoverPendingSecretMutationAsync(
                OrgA, ConnectorA, Epoch, new ConnectorRecoveryActor(Actor.ToString(), "req-audit-4"));

            result.Status.Should().Be(ConnectorSecretRecoveryStatus.MutationFenced);

            var rows = (await ReadAuditAsync(OrgA)).OrderBy(r => r.CreatedAt).ToList();
            rows.Select(r => r.Action).Should().Equal(
                ConnectorSecretRecoveryAuditWriter.RequestedAction,
                ConnectorSecretRecoveryAuditWriter.CompletedAction);

            var serialised = string.Join("\n", rows.Select(r => r.Changes));
            AssertNoCoordinates(serialised);
            serialised.Should().NotContain(store.OperationId.ToString());
            serialised.Should().NotContain(SecretishValue);
        });
    }

    /// <summary>
    /// One tenant's recovery audit must never be visible under another's context. The admin
    /// connection reads both, so Org B is a genuine positive control rather than an empty result.
    /// </summary>
    [RequiresBothRlsConnectionsFact]
    public async Task RecoveryAudit_IsTenantIsolated()
    {
        await WithFixtureAsync(async writer =>
        {
            await writer.WriteRequestedAsync(
                OrgA, ConnectorA, Actor.ToString(), "odoo", Epoch,
                DateTimeOffset.UtcNow, "req-a", CancellationToken.None);
            await writer.WriteRequestedAsync(
                OrgB, ConnectorA, Actor.ToString(), "odoo", 4,
                DateTimeOffset.UtcNow, "req-b", CancellationToken.None);

            (await ReadAuditAsync(OrgA)).Should().ContainSingle()
                .Which.Changes.Should().Contain("req-a").And.NotContain("req-b");
            (await ReadAuditAsync(OrgB)).Should().ContainSingle()
                .Which.Changes.Should().Contain("req-b").And.NotContain("req-a");
        });
    }

    /// <summary>
    /// The runtime role holds INSERT on audit_log and nothing else. If it could read the trail, a
    /// compromised API could enumerate — or a future bug could return — its own audit history.
    /// </summary>
    [RequiresBothRlsConnectionsFact]
    public async Task TheRuntimeRole_CannotReadTheTrailItWrites()
    {
        await WithFixtureAsync(async writer =>
        {
            await writer.WriteRequestedAsync(
                OrgA, ConnectorA, Actor.ToString(), "odoo", Epoch,
                DateTimeOffset.UtcNow, "req-denied", CancellationToken.None);

            await using var conn = new NpgsqlConnection(RlsHarnessEnvironment.ApiConnectionString);
            await conn.OpenAsync();

            await using (var ctx = conn.CreateCommand())
            {
                ctx.CommandText = "SELECT set_config('app.current_organization_id', @o, false)";
                ctx.Parameters.AddWithValue("o", OrgA);
                await ctx.ExecuteNonQueryAsync();
            }

            await using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT count(*) FROM audit_log";

            var act = async () => await cmd.ExecuteScalarAsync();
            (await act.Should().ThrowAsync<PostgresException>())
                .Which.SqlState.Should().Be("42501", "insufficient_privilege — INSERT only");
        });
    }

    /// <summary>
    /// A misconfigured connection fails CLOSED with AuditLogWriteException, so a caller that placed
    /// this write before its side effects aborts rather than proceeding unrecorded.
    /// </summary>
    [RequiresBothRlsConnectionsFact]
    public async Task AnUnconfiguredConnection_FailsClosed()
    {
        var writer = new ConnectorSecretRecoveryAuditWriter(
            new ConfigurationBuilder().Build(),
            NullLogger<ConnectorSecretRecoveryAuditWriter>.Instance);

        var act = async () => await writer.WriteRequestedAsync(
            OrgA, ConnectorA, Actor.ToString(), "odoo", Epoch,
            DateTimeOffset.UtcNow, "req-unconfigured", CancellationToken.None);

        await act.Should().ThrowAsync<AuditLogWriteException>();
    }

    /// <summary>
    /// The outcome write is best effort, and that is a deliberate asymmetry: by the time it runs the
    /// Vault fence is established and the marker released, so throwing would report failure for an
    /// operation that succeeded.
    /// </summary>
    [RequiresBothRlsConnectionsFact]
    public async Task TheOutcomeWrite_SwallowsItsOwnFailure()
    {
        var writer = new ConnectorSecretRecoveryAuditWriter(
            new ConfigurationBuilder().Build(),
            NullLogger<ConnectorSecretRecoveryAuditWriter>.Instance);

        var act = async () => await writer.WriteCompletedBestEffortAsync(
            OrgA, ConnectorA, Actor.ToString(), Epoch, "MutationFenced",
            markerCleared: true, "req-besteffort", CancellationToken.None);

        await act.Should().NotThrowAsync(
            "a lost outcome row must never turn a successful recovery into a reported failure");
    }

    // ── Assertions ────────────────────────────────────────────────────────────

    private static void AssertNoCoordinates(string serialisedChanges)
    {
        serialisedChanges.Should().NotContainAny(
            "credential_ref", "vault:", "secret/orqentra", "__orqentra_",
            "base_version", "vault_version", "observed_version",
            "coordination", "operation_id", SecretishValue);
        serialisedChanges.Should().NotContain(VaultBase.ToString() + "\"",
            "a bare Vault version must not appear as an audited value");
    }

    // ── Doubles ───────────────────────────────────────────────────────────────

    private sealed class RecordingRecoveryStore : IConnectorSecretRecoveryStore
    {
        public Guid OperationId { get; } = Guid.NewGuid();

        public Task<IConnectorSecretRecoveryLease> AcquireAsync(
            string organizationId, Guid connectorId, long expectedRevision,
            CancellationToken ct = default)
            => Task.FromResult<IConnectorSecretRecoveryLease>(new Lease(OperationId));

        public Task<IReadOnlyList<ConnectorRecoveryStatusSnapshot>> ListPendingAsync(
            string organizationId, int limit, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<ConnectorRecoveryStatusSnapshot>>([]);

        public Task<ConnectorRecoveryStatusSnapshot?> GetStatusAsync(
            string organizationId, Guid connectorId, CancellationToken ct = default)
            => Task.FromResult<ConnectorRecoveryStatusSnapshot?>(null);

        private sealed class Lease(Guid operationId) : IConnectorSecretRecoveryLease
        {
            public ConnectorRecoveryLeaseStatus Status => ConnectorRecoveryLeaseStatus.Fenceable;
            public Guid ConnectorId => ConnectorA;
            public string SourceSystem => "odoo";
            public long ConfigurationRevision => Epoch;
            public bool IsConfigurationVerified => false;
            public DateTimeOffset? PendingSince => DateTimeOffset.UtcNow.AddMinutes(-5);
            public Guid? PendingOperationId => operationId;
            public long? PendingVaultBaseVersion => VaultBase;
            public string? CredentialRef =>
                $"vault:secret/orqentra/development/organizations/{OrgA}/connectors/{ConnectorA}";

            public Task<ConnectorSecretMutationCompletionOutcome> TryCompletePendingMutationAsync(
                CancellationToken ct = default)
                => Task.FromResult(ConnectorSecretMutationCompletionOutcome.Succeeded(Epoch));

            public Task CommitAsync(CancellationToken ct = default) => Task.CompletedTask;
            public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        }
    }

    private sealed class SimpleCoordinationStore : OrqentraApi.Secrets.IConnectorSecretCoordinationStore
    {
        public long Version { get; set; }

        public Task<OrqentraApi.Secrets.ConnectorSecretMutationBaseline> ReadMutationBaselineAsync(
            OrqentraApi.Secrets.CredentialReference reference, CancellationToken ct = default)
            => Task.FromResult(new OrqentraApi.Secrets.ConnectorSecretMutationBaseline
            {
                State = OrqentraApi.Secrets.ConnectorSecretPathState.Active,
                Version = Version,
            });

        public Task ApplyConditionalSecretChangesAsync(
            OrqentraApi.Secrets.CredentialReference reference,
            OrqentraApi.Secrets.ConnectorSecretMutationBaseline baseline,
            IReadOnlyList<OrqentraApi.Secrets.SecretFieldChange> changes,
            string coordinationToken, CancellationToken ct = default)
            => throw new NotSupportedException("recovery never applies secret changes");

        public Task FenceAsync(
            OrqentraApi.Secrets.CredentialReference reference,
            OrqentraApi.Secrets.ConnectorSecretMutationBaseline baseline,
            string fenceToken, CancellationToken ct = default)
        {
            Version = baseline.Version + 1;
            return Task.CompletedTask;
        }

        public Task<string?> ReadCoordinationTokenAsync(
            OrqentraApi.Secrets.CredentialReference reference, CancellationToken ct = default)
            => Task.FromResult<string?>(null);
    }

    // ── Fixture ───────────────────────────────────────────────────────────────

    private static IConfiguration AppConfig()
        => new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:Postgres"] = RlsHarnessEnvironment.ApiConnectionString,
            ["Vault:EnvironmentSegment"] = "development",
        }).Build();

    private static async Task WithFixtureAsync(Func<ConnectorSecretRecoveryAuditWriter, Task> body)
    {
        var adminCs = RlsHarnessEnvironment.AdminConnectionString!;
        await CleanupAsync(adminCs);
        try
        {
            await body(new ConnectorSecretRecoveryAuditWriter(
                AppConfig(), NullLogger<ConnectorSecretRecoveryAuditWriter>.Instance));
        }
        finally
        {
            await CleanupAsync(adminCs);
        }
    }

    private sealed record AuditRow(
        Guid OrganizationId, Guid? ActorUserId, string Action,
        string ResourceType, string ResourceId, string? Changes, DateTimeOffset CreatedAt);

    /// <summary>Read through the ADMIN connection — the runtime role cannot SELECT audit_log.</summary>
    private static async Task<IReadOnlyList<AuditRow>> ReadAuditAsync(string organizationId)
    {
        await using var conn = new NpgsqlConnection(RlsHarnessEnvironment.AdminConnectionString);
        await conn.OpenAsync();

        await using var cmd = conn.CreateCommand();
        cmd.CommandText = @"
            SELECT organization_id, actor_user_id, action, resource_type, resource_id,
                   changes::text, created_at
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
                reader.GetFieldValue<DateTimeOffset>(6)));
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
