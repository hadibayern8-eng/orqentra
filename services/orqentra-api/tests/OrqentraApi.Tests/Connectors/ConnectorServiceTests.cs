using System.ComponentModel.DataAnnotations;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using OrqentraApi.Connectors;
using OrqentraApi.Connectors.Dto;
using OrqentraApi.Connectors.Framework;
using OrqentraApi.Connectors.Models;
using OrqentraApi.Connectors.Odoo;

namespace OrqentraApi.Tests.Connectors;

/// <summary>
/// Integration-style service tests using InMemoryConnectorRepository.
/// No HTTP server, no database — exercises ConnectorService + storage abstraction together.
/// </summary>
public sealed class ConnectorServiceTests
{
    // REAL UUIDs since D5-B. Registration now derives the canonical credential reference from the
    // organization and connector ids, so an organization id has to be what production always has —
    // a UUID. The old "org-aaaa…" placeholders were only viable while nothing parsed them, and RLS
    // has required a UUID at the database boundary since V034.
    private const string OrgA = "0a000000-0000-4000-8000-00000000000a";
    private const string OrgB = "0b000000-0000-4000-8000-00000000000b";

    private static ConnectorService BuildService(out InMemoryConnectorRepository repo)
    {
        repo = new InMemoryConnectorRepository();
        return new ConnectorService(repo, BuildResolver(), OrqentraApi.Tests.Secrets.TestVaultConfig.Build(), NullLogger<ConnectorService>.Instance, new OrqentraApi.Tests.Connectors.EventTypeCoverage.InMemoryConnectorDeclarationReplacement(repo));
    }

    /// <summary>
    /// The REAL resolver holding the REAL OdooConnectorAdapter, so registration validation is
    /// exercised against the genuine "odoo" identity rather than a stub that could disagree with
    /// it. Only the adapter's downstream Odoo services are doubles — nothing on the identity path.
    /// </summary>
    private static IConnectorAdapterResolver BuildResolver()
        => new ConnectorAdapterResolver([
            new OdooConnectorAdapter(
                new RecordingOdooConnectorService(),
                new RecordingOdooDiscoveryService(),
                new RecordingOdooBackfillService(),
                TestConnectionWiring.Unused()),
        ]);

    // ── Register ──────────────────────────────────────────────────────────────

    [Fact]
    public async Task Register_StoresConnector_WithCorrectOrg()
    {
        var svc = BuildService(out var repo);
        var record = await svc.RegisterAsync(OrgA, ConnectorTestData.ValidPollingRequest());

        record.OrganizationId.Should().Be(OrgA);
        record.ConnectorId.Should().NotBe(Guid.Empty);
        repo.Count.Should().Be(1);
    }

    [Fact]
    public async Task Register_SetsEnabledTrue_ByDefault()
    {
        var svc = BuildService(out _);
        var record = await svc.RegisterAsync(OrgA, ConnectorTestData.ValidPollingRequest());
        record.Enabled.Should().BeTrue();
    }

    [Fact]
    public async Task Register_SetsHealthStatus_ToHealthy()
    {
        var svc = BuildService(out _);
        var record = await svc.RegisterAsync(OrgA, ConnectorTestData.ValidPollingRequest());
        record.Health.HealthStatus.Should().Be("healthy");
    }

    [Fact]
    public async Task Register_Refuses_ARawSecretInTheCredentialRefField()
    {
        // SUPERSEDES Register_Throws_WhenCredentialRefIsNotVaultPath.
        //
        // The old rule was a PREFIX check, which was strictly weaker than it looked: it would have
        // accepted "vault:secret/orqentra/anything", including a path belonging to another tenant's
        // connector. Refusing the field outright subsumes it — and the case that actually matters,
        // an operator pasting a raw API key into the wrong box, is still refused.
        var svc = BuildService(out _);

        await svc.Invoking(s => s.RegisterAsync(
                OrgA, ConnectorTestData.WithCredentialRef("raw-api-key-12345")))
            .Should().ThrowAsync<ValidationException>()
            .WithMessage("*credential_ref*");
    }

    [Fact]
    public async Task Register_Throws_WhenPollingModeHasNoInterval()
    {
        var svc = BuildService(out _);
        var req = ConnectorTestData.WithNoPollingInterval();

        await svc.Invoking(s => s.RegisterAsync(OrgA, req))
            .Should().ThrowAsync<ValidationException>()
            .WithMessage("*polling_interval_sec*");
    }

    [Fact]
    public async Task Register_Throws_WhenEventTypeDefinitionsIsEmpty()
    {
        var svc = BuildService(out _);
        var req = ConnectorTestData.WithEmptyEventTypeDefinitions();

        await svc.Invoking(s => s.RegisterAsync(OrgA, req))
            .Should().ThrowAsync<ValidationException>()
            .WithMessage("*event_type_definitions*");
    }

    // ── credential_ref security ───────────────────────────────────────────────

    [Fact]
    public async Task Register_DerivesTheCredentialRef_FromTheConnectorsOwnIdentity()
    {
        // SUPERSEDES Register_StoresCredentialRef_Internally, whose premise was that the record
        // echoes what the caller sent. It now stores what the SERVER derived, which is what finally
        // makes "credential_ref is immutable" true from birth rather than from first configuration.
        var svc = BuildService(out _);
        var record = await svc.RegisterAsync(OrgA, ConnectorTestData.ValidPollingRequest());

        // A pure function of three immutable values: environment, organization, connector.
        record.CredentialRef.Should().Be(
            $"vault:secret/orqentra/development/organizations/{OrgA}/connectors/{record.ConnectorId}");
    }

    [Fact]
    public async Task Register_Refuses_ACallerSuppliedCredentialRef()
    {
        var svc = BuildService(out _);

        var act = async () => await svc.RegisterAsync(
            OrgA, ConnectorTestData.WithCredentialRef(
                $"vault:secret/orqentra/development/organizations/{OrgA}/connectors/{Guid.NewGuid()}"));

        // Refused even when the SHAPE is canonical: the connector id inside it cannot be the one
        // registration is about to mint, so accepting it would point the connector at another
        // connector's secret path.
        await act.Should().ThrowAsync<ValidationException>();
    }

    [Fact]
    public async Task ConnectorResponse_DoesNotExposeCredentialRef()
    {
        var svc = BuildService(out _);
        var record = await svc.RegisterAsync(OrgA, ConnectorTestData.ValidPollingRequest());
        var response = ConnectorResponse.From(record);

        response.Should().NotBeNull();
        // ConnectorResponse has no CredentialRef property by design — verified at compile time.
        // credentials_configured was REMOVED in D5-B. It meant "a credential_ref string exists",
        // and since registration now DERIVES that reference it would have been permanently true.
        // The authoritative credential state is GET /v1/connectors/{id}/configuration -
        // secrets_status plus secrets[].configured - which asks Vault once, for one connector.
        // The server-derived reference is canonical and belongs to THIS connector — the property
        // that replaces the old boolean, and a stronger one: it asserts the value, not its presence.
        record.CredentialRef.Should().Be(
            $"vault:secret/orqentra/development/organizations/{OrgA}/connectors/{record.ConnectorId}");
    }

    // ── GetById ───────────────────────────────────────────────────────────────

    [Fact]
    public async Task GetById_ReturnsRecord_ForOwningOrg()
    {
        var svc = BuildService(out _);
        var created = await svc.RegisterAsync(OrgA, ConnectorTestData.ValidPollingRequest());

        var found = await svc.GetByIdAsync(created.ConnectorId, OrgA);
        found.Should().NotBeNull();
        found!.ConnectorId.Should().Be(created.ConnectorId);
    }

    [Fact]
    public async Task GetById_ReturnsNull_ForWrongOrg()
    {
        var svc = BuildService(out _);
        var created = await svc.RegisterAsync(OrgA, ConnectorTestData.ValidPollingRequest());

        var found = await svc.GetByIdAsync(created.ConnectorId, OrgB);
        found.Should().BeNull("cross-org access must return null to prevent existence leakage");
    }

    [Fact]
    public async Task GetById_ReturnsNull_ForUnknownConnector()
    {
        var svc = BuildService(out _);
        var found = await svc.GetByIdAsync(Guid.NewGuid(), OrgA);
        found.Should().BeNull();
    }

    // ── List ──────────────────────────────────────────────────────────────────

    [Fact]
    public async Task List_ReturnsOnlyOrgConnectors()
    {
        var svc = BuildService(out _);
        // Two connectors for org A, one for org B. This test is about ORGANIZATION filtering, so
        // all three use the registered "odoo" identity; it previously used a second "sap" source
        // purely for variety, which registration now rejects because no sap adapter exists. Using
        // two valid connectors keeps the org-filtering assertion (count == 2) exactly as strong.
        await svc.RegisterAsync(OrgA, ConnectorTestData.ValidPollingRequest("odoo"));
        await svc.RegisterAsync(OrgA, ConnectorTestData.ValidPollingRequest("odoo"));
        await svc.RegisterAsync(OrgB, ConnectorTestData.ValidPollingRequest("odoo"));

        var listA = await svc.ListAsync(OrgA);
        listA.Should().HaveCount(2);
        listA.Should().AllSatisfy(r => r.OrganizationId.Should().Be(OrgA));
    }

    [Fact]
    public async Task List_ReturnsEmpty_ForOrgWithNoConnectors()
    {
        var svc = BuildService(out _);
        var list = await svc.ListAsync(OrgA);
        list.Should().BeEmpty();
    }

    // ── Update ────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Update_AppliesFieldChanges()
    {
        var svc = BuildService(out _);
        var created = await svc.RegisterAsync(OrgA, ConnectorTestData.ValidPollingRequest());

        var updated = await svc.UpdateAsync(created.ConnectorId, OrgA,
            new UpdateConnectorRequest { Version = "2.0.0" });

        updated.Version.Should().Be("2.0.0");
        updated.SourceSystem.Should().Be(created.SourceSystem, "unset fields are preserved");
    }

    /// <summary>
    /// credential_ref is IMMUTABLE after registration — this test previously asserted the opposite.
    ///
    /// The reference is a pure function of three immutable values (environment, organization_id,
    /// connector_id), so no other value is ever legitimate for a given connector. It is also load
    /// bearing for secret-mutation recovery: a pending mutation is fenced against a specific Vault
    /// path, and a reference edited underneath it would send recovery to the wrong document.
    /// </summary>
    [Fact]
    public async Task Update_RejectsADifferentCredentialRef()
    {
        var svc = BuildService(out _);
        var created = await svc.RegisterAsync(OrgA, ConnectorTestData.ValidPollingRequest());
        const string otherRef = "vault:secret/orqentra/test-org/connectors/odoo-prod";

        await svc.Invoking(s => s.UpdateAsync(created.ConnectorId, OrgA,
                new UpdateConnectorRequest { CredentialRef = otherRef }))
            .Should().ThrowAsync<ValidationException>()
            .WithMessage("*immutable*");

        // Rejected LOUDLY, not silently ignored: a caller that believed it repointed a credential
        // must find out. And the stored value is untouched.
        var after = await svc.GetByIdAsync(created.ConnectorId, OrgA);
        after!.CredentialRef.Should().Be(created.CredentialRef);
    }

    [Fact]
    public async Task Update_AcceptsTheSameCredentialRefUnchanged()
    {
        // An ordinary read-modify-write PUT echoes the connector back. That must not be rejected.
        var svc = BuildService(out _);
        var created = await svc.RegisterAsync(OrgA, ConnectorTestData.ValidPollingRequest());

        var updated = await svc.UpdateAsync(created.ConnectorId, OrgA,
            new UpdateConnectorRequest { CredentialRef = created.CredentialRef });

        updated.CredentialRef.Should().Be(created.CredentialRef);
    }

    [Fact]
    public async Task Update_Throws_WhenCredentialRefIsNotVaultPath()
    {
        var svc = BuildService(out _);
        var created = await svc.RegisterAsync(OrgA, ConnectorTestData.ValidPollingRequest());

        await svc.Invoking(s => s.UpdateAsync(created.ConnectorId, OrgA,
                new UpdateConnectorRequest { CredentialRef = "raw-secret" }))
            .Should().ThrowAsync<ValidationException>();
    }

    [Fact]
    public async Task Update_Throws_WhenCallerIsWrongOrg()
    {
        var svc = BuildService(out _);
        var created = await svc.RegisterAsync(OrgA, ConnectorTestData.ValidPollingRequest());

        await svc.Invoking(s => s.UpdateAsync(created.ConnectorId, OrgB,
                new UpdateConnectorRequest { Version = "2.0.0" }))
            .Should().ThrowAsync<KeyNotFoundException>();
    }

    // ── Enable / Disable ──────────────────────────────────────────────────────

    [Fact]
    public async Task Enable_SetsEnabledTrueAndHealthStatusHealthy()
    {
        var svc = BuildService(out _);
        var created = await svc.RegisterAsync(OrgA, ConnectorTestData.ValidPollingRequest());
        await svc.DisableAsync(created.ConnectorId, OrgA);

        var enabled = await svc.EnableAsync(created.ConnectorId, OrgA);
        enabled.Enabled.Should().BeTrue();
        enabled.Health.HealthStatus.Should().Be("healthy");
    }

    [Fact]
    public async Task Disable_SetsEnabledFalseAndHealthStatusDisabled()
    {
        var svc = BuildService(out _);
        var created = await svc.RegisterAsync(OrgA, ConnectorTestData.ValidPollingRequest());

        var disabled = await svc.DisableAsync(created.ConnectorId, OrgA);
        disabled.Enabled.Should().BeFalse();
        disabled.Health.HealthStatus.Should().Be("disabled");
    }

    [Fact]
    public async Task Enable_Throws_WhenCallerIsWrongOrg()
    {
        var svc = BuildService(out _);
        var created = await svc.RegisterAsync(OrgA, ConnectorTestData.ValidPollingRequest());

        await svc.Invoking(s => s.EnableAsync(created.ConnectorId, OrgB))
            .Should().ThrowAsync<KeyNotFoundException>();
    }

    // ── GetHealth ─────────────────────────────────────────────────────────────

    [Fact]
    public async Task GetHealth_ReturnsHealthForOwningOrg()
    {
        var svc = BuildService(out _);
        var created = await svc.RegisterAsync(OrgA, ConnectorTestData.ValidPollingRequest());

        var health = await svc.GetHealthAsync(created.ConnectorId, OrgA);
        health.Should().NotBeNull();
        health.HealthStatus.Should().Be("healthy");
    }

    [Fact]
    public async Task GetHealth_Throws_WhenCallerIsWrongOrg()
    {
        var svc = BuildService(out _);
        var created = await svc.RegisterAsync(OrgA, ConnectorTestData.ValidPollingRequest());

        await svc.Invoking(s => s.GetHealthAsync(created.ConnectorId, OrgB))
            .Should().ThrowAsync<KeyNotFoundException>();
    }

    // ── GetLogs ───────────────────────────────────────────────────────────────

    [Fact]
    public async Task GetLogs_ReturnsEmpty_ForOwnedConnector()
    {
        var svc = BuildService(out _);
        var created = await svc.RegisterAsync(OrgA, ConnectorTestData.ValidPollingRequest());

        var logs = await svc.GetLogsAsync(created.ConnectorId, OrgA);
        logs.Should().BeEmpty("connector_sync_logs table not yet implemented");
    }

    [Fact]
    public async Task GetLogs_Throws_WhenCallerIsWrongOrg()
    {
        var svc = BuildService(out _);
        var created = await svc.RegisterAsync(OrgA, ConnectorTestData.ValidPollingRequest());

        await svc.Invoking(s => s.GetLogsAsync(created.ConnectorId, OrgB))
            .Should().ThrowAsync<KeyNotFoundException>();
    }

    // ── TestConnection ────────────────────────────────────────────────────────

    [Fact]
    public async Task TestConnection_ReturnsPlaceholderResult_ForOwningOrg()
    {
        var svc = BuildService(out _);
        var created = await svc.RegisterAsync(OrgA, ConnectorTestData.ValidPollingRequest());

        var result = await svc.TestConnectionAsync(created.ConnectorId, OrgA);
        result.Success.Should().BeFalse("test connection is a placeholder");
        result.Message.Should().NotBeNullOrEmpty();
    }

    [Fact]
    public async Task TestConnection_Throws_WhenCallerIsWrongOrg()
    {
        var svc = BuildService(out _);
        var created = await svc.RegisterAsync(OrgA, ConnectorTestData.ValidPollingRequest());

        await svc.Invoking(s => s.TestConnectionAsync(created.ConnectorId, OrgB))
            .Should().ThrowAsync<KeyNotFoundException>();
    }
}
