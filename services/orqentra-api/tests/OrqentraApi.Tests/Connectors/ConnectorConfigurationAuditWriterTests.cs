using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using OrqentraApi.Connectors.Framework.Configuration;
using OrqentraApi.Connectors.Odoo;

namespace OrqentraApi.Tests.Connectors;

/// <summary>
/// The ASYMMETRY between the two configuration audit writes, proven without a database.
///
/// Both write to the same table through the same code. What differs is what happens when that
/// write fails, and the difference is the entire design:
///
///   REQUESTED  fails closed. It runs BEFORE any side effect, so aborting costs nothing and no
///              configuration write can ever run unrecorded.
///   COMPLETED  never throws. It runs AFTER the epoch may have advanced and after the credential
///              store may hold new material. There is no rollback, so reporting failure would push
///              a client to REPLAY a credential change that already applied — on the strength of an
///              audit-database problem.
///
/// A missing outcome row is a gap in the trail. A false failure is a second credential write. These
/// tests pin which one the code chooses.
///
/// No database is required: an absent connection string is a genuine failure of exactly the kind
/// each path must handle, and it reaches the same code as an unreachable server.
/// </summary>
public sealed class ConnectorConfigurationAuditWriterTests
{
    private const string OrgA = "d4a10000-0000-4000-8000-000000000001";
    private static readonly Guid ConnectorA = new("d4c10000-0000-4000-8000-000000000001");

    private static readonly ConnectorConfigurationActor Actor =
        new("00000000-0000-4000-8000-0000000000a1", "request-1");

    /// <summary>A writer whose PostgreSQL connection is not configured at all.</summary>
    private static ConnectorConfigurationAuditWriter UnusableWriter()
        => new(new ConfigurationBuilder().Build(),
               NullLogger<ConnectorConfigurationAuditWriter>.Instance);

    /// <summary>A writer pointed at a syntactically valid address that is never listening.</summary>
    private static ConnectorConfigurationAuditWriter UnreachableWriter()
        => new(new ConfigurationBuilder()
                   .AddInMemoryCollection(new Dictionary<string, string?>
                   {
                       ["ConnectionStrings:Postgres"] =
                           "Host=127.0.0.1;Port=1;Database=never_dialled;Username=orqentra_api;" +
                           "Password=not-used;Timeout=1;",
                   })
                   .Build(),
               NullLogger<ConnectorConfigurationAuditWriter>.Instance);

    // ── Requested: FAIL CLOSED ────────────────────────────────────────────────

    [Fact]
    public async Task TheRequestedAudit_ThrowsWhenPostgresIsNotConfigured()
    {
        var act = async () => await UnusableWriter().WriteRequestedAsync(
            OrgA, ConnectorA, Actor, OdooConnectorAdapter.OdooSourceSystem, 5, 1, ["endpoint"],
            [new ConnectorSecretAuditOperation("api_key", "set")], CancellationToken.None);

        await act.Should().ThrowAsync<AuditLogWriteException>(
            "a configuration write that cannot be recorded must not happen");
    }

    [Fact]
    public async Task TheRequestedAudit_ThrowsWhenPostgresIsUnreachable()
    {
        var act = async () => await UnreachableWriter().WriteRequestedAsync(
            OrgA, ConnectorA, Actor, OdooConnectorAdapter.OdooSourceSystem, 5, 1, [], [],
            CancellationToken.None);

        await act.Should().ThrowAsync<AuditLogWriteException>();
    }

    [Fact]
    public async Task TheRequestedAudit_ThrowsWhenTheOrganizationIdIsNotAUuid()
    {
        var act = async () => await UnreachableWriter().WriteRequestedAsync(
            "not-a-uuid", ConnectorA, Actor, "odoo", 5, 1, [], [], CancellationToken.None);

        await act.Should().ThrowAsync<AuditLogWriteException>(
            "an unattributable audit row is not a record of who authorised anything");
    }

    // ── Completed: BEST EFFORT ────────────────────────────────────────────────

    [Fact]
    public async Task TheCompletedAudit_DoesNotThrowWhenPostgresIsNotConfigured()
    {
        var act = async () => await UnusableWriter().WriteCompletedBestEffortAsync(
            OrgA, ConnectorA, Actor, 5, 6, "Success", true, "applied", true, CancellationToken.None);

        await act.Should().NotThrowAsync(
            "by this point the epoch has advanced and the credential store may hold new material; " +
            "there is no rollback, so a failure here must never become the caller's answer");
    }

    [Fact]
    public async Task TheCompletedAudit_DoesNotThrowWhenPostgresIsUnreachable()
    {
        var act = async () => await UnreachableWriter().WriteCompletedBestEffortAsync(
            OrgA, ConnectorA, Actor, 5, 6, "SecretOutcomeUnknown", true, "unknown", false,
            CancellationToken.None);

        await act.Should().NotThrowAsync();
    }

    [Fact]
    public async Task TheCompletedAudit_DoesNotThrowWhenTheOrganizationIdIsNotAUuid()
    {
        var act = async () => await UnreachableWriter().WriteCompletedBestEffortAsync(
            "not-a-uuid", ConnectorA, Actor, 5, 6, "Success", true, "applied", true,
            CancellationToken.None);

        await act.Should().NotThrowAsync();
    }

    // ── The two actions are distinct and stable ───────────────────────────────

    [Fact]
    public void TheTwoActions_AreDistinctAndNamedForWhatTheyRecord()
    {
        ConnectorConfigurationAuditWriter.RequestedAction
            .Should().Be("connector_configuration_write_requested");
        ConnectorConfigurationAuditWriter.CompletedAction
            .Should().Be("connector_configuration_write_completed");

        ConnectorConfigurationAuditWriter.RequestedAction
            .Should().NotBe(ConnectorConfigurationAuditWriter.CompletedAction,
                "one action name for both would make an attempted write and a settled one " +
                "indistinguishable in the trail");
    }
}
