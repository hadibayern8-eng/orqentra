using OrqentraApi.Connectors.Framework.Execution;
using OrqentraApi.Connectors.Models;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using OrqentraApi.Connectors;
using OrqentraApi.Connectors.Dto;
using OrqentraApi.Connectors.Framework;
using OrqentraApi.Connectors.Framework.Configuration;
using OrqentraApi.Connectors.Odoo;
using OrqentraApi.Secrets;

namespace OrqentraApi.Tests.Connectors;

/// <summary>
/// T5/T19 — THE NEW-CONNECTOR LIFECYCLE, WALKED END TO END, WITH NO LEGACY WRITER ANYWHERE.
///
/// The other suites assert states in isolation. This one walks the path a connector registered
/// after D5 actually takes, and asserts at EVERY step that the legacy snapshot is still absent —
/// because the failure this guards against is not a wrong answer at one step, it is
/// <c>_odoo_config</c> quietly appearing somewhere along the way and flipping the connector's
/// ownership from generic to legacy.
///
/// The HTTP halves that this walk deliberately does not repeat are proven next door:
///   registration contract       ConnectorServiceTests / ConnectorCredentialSafetyTests (T13)
///   legacy routes return 410    OdooEndpointTests.Configure_IsRetired / GetConfig_IsRetired
/// </summary>
public sealed class OdooGenericLifecycleTests
{
    private const string OrgA = "0f500000-0000-4000-8000-00000000000a";

    private sealed record Rig(
        ConnectorService Connectors,
        LegacyBackedConfigurationRepository Config,
        InMemoryConnectorRepository Repo,
        IOdooExecutionConfigurationResolver Resolver,
        InMemorySecretStore Secrets);

    private static Rig Build()
    {
        var repo = new InMemoryConnectorRepository();
        var cfg = OrqentraApi.Tests.Secrets.TestVaultConfig.Build();
        var (resolver, config) = D5TestWiring.BuildResolver(repo, cfg);

        var adapters = new ConnectorAdapterResolver(
            [new OdooConnectorAdapter(null!, null!, null!, null!)]);

        return new Rig(
            new ConnectorService(repo, adapters, cfg, NullLogger<ConnectorService>.Instance, new OrqentraApi.Tests.Connectors.EventTypeCoverage.InMemoryConnectorDeclarationReplacement(repo)),
            config, repo, resolver, new InMemorySecretStore());
    }

    /// <summary>What may run, from the generic gate — the only operational authority now.</summary>
    private static Task<ConnectorExecutionResolution<OdooRuntimeConfiguration>> OperationalAsync(
        Rig rig, Guid connectorId)
        => D5TestWiring.OperationalEligibility(rig.Config)
            .ResolveOperationalAsync(ConnectorExecutionContext.ForOrganization(OrgA, connectorId));

    private static RegisterConnectorRequest OdooRegistration() => new()
    {
        ConnectorType = "erp",
        SourceSystem = OdooConnectorAdapter.OdooSourceSystem,
        AuthMethod = "api_key",
        TransportMode = "polling",
        PollingIntervalSec = 300,
        Version = "17.0",
        EventTypeDefinitions =
        [
            new EventTypeDefinition
            {
                EventType = "sale_order_created",
                DefaultCategory = "financial",
                DefaultSubcategory = "order_created",
                DefaultSeverity = "info",
            },
        ],
    };

    private static ConnectorConfigurationDocument GenericDocument(string url = "https://new.example.com")
        => ConnectorConfigurationDocument.Create(
        [
            new(OdooConfigurationProvider.Keys.Url, ConnectorConfigurationValue.FromString(url)),
            new(OdooConfigurationProvider.Keys.Database, ConnectorConfigurationValue.FromString("new_db")),
            new(OdooConfigurationProvider.Keys.Username, ConnectorConfigurationValue.FromString("new_user")),
            new(OdooConfigurationProvider.Keys.ApiMode, ConnectorConfigurationValue.FromString(OdooApiMode.Auto)),
        ]);

    /// <summary>
    /// T19 — the whole walk. Every assertion about <c>_odoo_config</c> is repeated at each step on
    /// purpose: the point is that it never appears, not that it is absent at the end.
    /// </summary>
    [Fact]
    public async Task ANewOdooConnector_ReachesGenericActive_WithoutEverTouchingLegacy()
    {
        var rig = Build();

        // ── 1. REGISTER. The credential reference is derived from the connector's own identity;
        //       registration makes no Vault call at all, because it creates a PATH, not a secret.
        var record = await rig.Connectors.RegisterAsync(OrgA, OdooRegistration());

        record.CredentialRef.Should().Be(
            $"vault:secret/orqentra/development/organizations/{OrgA}/connectors/{record.ConnectorId}",
            "the server derives it; a caller could not, since the id is minted here");
        record.UesMapping.Should().NotContainKey(ReservedConnectorMetadataKeys.OdooConfig,
            "AssertNoReservedMetadataKeys refuses it at the boundary, so a new connector has none");

        var state1 = (await rig.Config.GetOwnershipRowAsync(OrgA, record.ConnectorId))!;
        state1.Ownership.Should().Be(ConnectorOwnershipState.UnconfiguredGeneric,
            "revision 0 with NO snapshot is state 7 - never legacy, and freely writable");

        // Nothing is eligible to run yet, and the reason is specific.
        var blocked1 = await OperationalAsync(rig, record.ConnectorId);
        blocked1.BlockedReason.Should().Be(ConnectorExecutionBlockedReason.Unconfigured);
        blocked1.IsEligible.Should().BeFalse();

        // ── 2. FIRST GENERIC WRITE, with the required secret. Epoch 0 -> 1.
        var write = await rig.Config.TryReplaceConfigurationAndBeginSecretMutationAsync(
            OrgA, record.ConnectorId, 0, OdooConfigurationProvider.CurrentSchemaVersion,
            GenericDocument(), null, null);
        write.IsSuccess.Should().BeTrue();
        write.NewRevision.Should().Be(1);

        var reference = CredentialReference.Create(
            "development", Guid.Parse(OrgA), record.ConnectorId);
        await rig.Secrets.StoreSecretAsync(reference, "api_key", "new-connector-key");

        var state2 = (await rig.Config.GetOwnershipRowAsync(OrgA, record.ConnectorId))!;
        state2.Ownership.Should().Be(ConnectorOwnershipState.GenericInitialUnverified,
            "revision > 0, latch NULL, NO snapshot - state 5, not a legacy adoption candidate");
        state2.VerifiedConfigurationRevision.Should().BeNull();
        state2.HasLegacySnapshot.Should().BeFalse("still no legacy configuration anywhere");

        // ── 3. STATE 5: operationally blocked, and with NO fallback — that is the whole
        //       difference between it and a candidate holding identical columns.
        var blocked2 = await OperationalAsync(rig, record.ConnectorId);
        blocked2.BlockedReason.Should().Be(ConnectorExecutionBlockedReason.NotVerified);
        blocked2.IsEligible.Should().BeFalse("there is nothing to fall back to");
        OdooBlockedReason.From(blocked2.BlockedReason).Should().Be(OdooBlockedReason.NotVerified);

        // But an ordinary test resolves the DESIRED configuration and MAY verify it: no legacy
        // ownership is being surrendered, and the write that created this state was already
        // Manage-gated.
        var desired = await rig.Resolver.ResolveDesiredAsync(OrgA, record.ConnectorId);
        desired.Configuration!.Scope.Should().Be(OdooConfigurationScope.Generic);
        desired.Configuration.Url.Should().Be("https://new.example.com");
        desired.CanVerify.Should().BeTrue();

        // ── 4. VERIFY the exact current epoch. This is the only thing that unblocks execution.
        var verified = await rig.Config.TryMarkConfigurationVerifiedAsync(
            OrgA, record.ConnectorId, 1, OdooConfigurationProvider.CurrentSchemaVersion);
        verified.Status.Should().Be(ConnectorVerificationWriteStatus.Success);

        var state3 = (await rig.Config.GetOwnershipRowAsync(OrgA, record.ConnectorId))!;
        state3.Ownership.Should().Be(ConnectorOwnershipState.GenericActive);
        state3.IsOperationallyEligible(OdooConfigurationProvider.CurrentSchemaVersion)
            .Should().BeTrue();

        // ── 5. EXECUTION now runs on the GENERIC document.
        var running = await OperationalAsync(rig, record.ConnectorId);
        running.IsEligible.Should().BeTrue();
        running.Configuration!.Scope.Should().Be(OdooConfigurationScope.Generic);
        running.Configuration.Url.Should().Be("https://new.example.com");
        running.Configuration.CredentialReference.ToString().Should().Be(record.CredentialRef);

        // ── 6. AND IT NEVER BECAME LEGACY.
        (await rig.Repo.FindAsync(record.ConnectorId, OrgA))!.UesMapping
            .Should().NotContainKey(ReservedConnectorMetadataKeys.OdooConfig,
                "no step in this walk may create the legacy snapshot; if one did, the connector "
                + "would silently be reclassified as legacy-managed");
    }

    /// <summary>
    /// T5 — a state-5 connector stays EDITABLE while it is blocked, which is the second half of the
    /// state-4/state-5 distinction. A frozen candidate refuses these same writes.
    /// </summary>
    [Fact]
    public async Task AGenericInitialUnverifiedConnector_IsStillFreelyEditable()
    {
        var rig = Build();
        var record = await rig.Connectors.RegisterAsync(OrgA, OdooRegistration());

        await rig.Config.TryReplaceConfigurationAndBeginSecretMutationAsync(
            OrgA, record.ConnectorId, 0, OdooConfigurationProvider.CurrentSchemaVersion,
            GenericDocument(), null, null);

        (await rig.Config.GetOwnershipRowAsync(OrgA, record.ConnectorId))!.Ownership
            .Should().Be(ConnectorOwnershipState.GenericInitialUnverified);

        // A further non-secret edit is accepted — no frozen legacy state to protect.
        var edit = await rig.Config.TryReplaceConfigurationAndBeginSecretMutationAsync(
            OrgA, record.ConnectorId, 1, OdooConfigurationProvider.CurrentSchemaVersion,
            GenericDocument("https://edited.example.com"), null, null);
        edit.IsSuccess.Should().BeTrue("state 5 is editable; only a CANDIDATE is frozen");
        edit.NewRevision.Should().Be(2);

        // And so is a secret mutation.
        var op = Guid.NewGuid();
        var secret = await rig.Config.TryBeginSecretMutationAsync(
            OrgA, record.ConnectorId, 2, OdooConfigurationProvider.CurrentSchemaVersion, op, 0);
        secret.IsSuccess.Should().BeTrue();
        await rig.Config.TryCompleteSecretMutationAsync(OrgA, record.ConnectorId, 3, op);

        var final = (await rig.Config.GetOwnershipRowAsync(OrgA, record.ConnectorId))!;
        final.Ownership.Should().Be(ConnectorOwnershipState.GenericInitialUnverified,
            "still unverified, still blocked, and still not a legacy candidate");
        final.HasLegacySnapshot.Should().BeFalse();
    }

    /// <summary>
    /// T5 — after activation, a further edit takes the connector to state 3: blocked again, and
    /// NEVER back to legacy. The latch is what makes that irreversible.
    /// </summary>
    [Fact]
    public async Task APostActivationEdit_BlocksExecution_AndCannotRevertToLegacy()
    {
        var rig = Build();
        var record = await rig.Connectors.RegisterAsync(OrgA, OdooRegistration());
        const int Schema = OdooConfigurationProvider.CurrentSchemaVersion;

        await rig.Config.TryReplaceConfigurationAndBeginSecretMutationAsync(
            OrgA, record.ConnectorId, 0, Schema, GenericDocument(), null, null);
        await rig.Config.TryMarkConfigurationVerifiedAsync(OrgA, record.ConnectorId, 1, Schema);

        await rig.Config.TryReplaceConfigurationAndBeginSecretMutationAsync(
            OrgA, record.ConnectorId, 1, Schema, GenericDocument("https://changed.example.com"),
            null, null);

        var row = (await rig.Config.GetOwnershipRowAsync(OrgA, record.ConnectorId))!;
        row.Ownership.Should().Be(ConnectorOwnershipState.GenericUnverifiedUpdate);
        row.VerifiedConfigurationRevision.Should().Be(1, "verification went stale by derivation");

        var blocked = await OperationalAsync(rig, record.ConnectorId);
        blocked.BlockedReason.Should().Be(ConnectorExecutionBlockedReason.NotVerified);
        blocked.IsEligible.Should().BeFalse();
        row.IsLegacyExecutionPermitted.Should().BeFalse(
            "the latch is set, so no amount of staleness brings legacy ownership back");
    }
}
