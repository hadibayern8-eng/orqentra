using System.Text.Json;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using OrqentraApi.Connectors.Dynamics365BusinessCentral;
using OrqentraApi.Connectors.Framework;
using OrqentraApi.Connectors.Framework.Configuration;
using OrqentraApi.Connectors.Framework.Execution;
using OrqentraApi.Connectors.Odoo;
using static OrqentraApi.Tests.Connectors.Dynamics365BusinessCentral.BusinessCentralTestData;
using Keys = OrqentraApi.Connectors.Dynamics365BusinessCentral.BusinessCentralConfigurationProvider.Keys;

namespace OrqentraApi.Tests.Connectors.Dynamics365BusinessCentral;

/// <summary>
/// Business Central S1 — configuration through the REAL generic configuration service.
///
/// The generic service is unchanged except for one thing, and that thing is proven here: the
/// field-level Immutable flag, declared since D1 but never enforced, is now enforced on every UPDATE
/// for every provider. Business Central is its first user; the probe provider pins the generic
/// semantics (absent-to-present and present-to-absent both count, secrets are never compared), and
/// the Odoo case pins that a provider with no immutable fields is unaffected.
/// </summary>
public sealed class BusinessCentralConfigurationServiceTests
{
    private const string Org = "0bc50000-0000-4000-8000-0000000000a1";
    private static readonly Guid BusinessCentral = Guid.Parse("0bc50000-0000-4000-8000-000000000b01");
    private static readonly Guid Odoo = Guid.Parse("0bc50000-0000-4000-8000-000000000d01");
    private static readonly Guid Probe = Guid.Parse("0bc50000-0000-4000-8000-000000000e01");

    private static readonly ConnectorConfigurationActor Actor =
        new("0bc50000-0000-4000-8000-00000000ac70", "bc-s1-configuration");

    private sealed record Rig(
        ConnectorConfigurationService Service,
        StubConfigurationRepository Store,
        StubCoordinationStore Vault,
        StubConfigurationAudit Audit);

    private static Rig Build()
    {
        var connectors = new InMemoryConnectorRepository();
        connectors.CreateAsync(Record(Org, BusinessCentral)).GetAwaiter().GetResult();
        connectors.CreateAsync(Record(Org, Odoo, sourceSystem: "odoo", authMethod: "api_key")).GetAwaiter().GetResult();
        connectors.CreateAsync(Record(Org, Probe, sourceSystem: ImmutableProbeProvider.Identity)).GetAwaiter().GetResult();

        var store = new StubConfigurationRepository { Connectors = connectors };
        foreach (var (id, source) in new[]
                 {
                     (BusinessCentral, BusinessCentralSourceIdentity.SourceSystem),
                     (Odoo, "odoo"),
                     (Probe, ImmutableProbeProvider.Identity),
                 })
        {
            store.Rows.Add(new StubConfigurationRepository.Row
            {
                ConnectorId = id, OrganizationId = Org, SourceSystem = source,
            });
        }

        var vault = new StubCoordinationStore();
        var audit = new StubConfigurationAudit();
        var providers = new ConnectorConfigurationProviderResolver(
        [
            new OdooConfigurationProvider(),
            new BusinessCentralConfigurationProvider(),
            new ImmutableProbeProvider(),
        ]);

        var service = new ConnectorConfigurationService(
            connectors, store, providers, new InMemorySecretStore(), vault, audit,
            OrqentraApi.Tests.Secrets.TestVaultConfig.Build(),
            NullLogger<ConnectorConfigurationService>.Instance);

        return new Rig(service, store, vault, audit);
    }

    private static StubConfigurationRepository.Row RowOf(Rig rig, Guid id)
        => rig.Store.Rows.Single(r => r.ConnectorId == id);

    private static Task<ConnectorConfigurationWriteResult> WriteAsync(
        Rig rig, Guid id, long expectedRevision, JsonElement body)
        => rig.Service.ReplaceConfigurationAsync(Org, id, $"\"cfg-1:{expectedRevision}\"", body, Actor);

    private static async Task<Rig> ConfiguredBusinessCentralAsync()
    {
        var rig = Build();
        var created = await WriteAsync(rig, BusinessCentral, 0, Body(CreateValues()));
        created.Status.Should().Be(ConnectorConfigurationRequestStatus.Success, "the fixture must configure first");
        created.ConfigurationRevision.Should().Be(1);
        return rig;
    }

    // ── First configuration and reads ─────────────────────────────────────────

    [Fact]
    public async Task TheFirstConfiguration_StoresIdentifiersAndDefaults_AndRoutesTheSecretToVaultOnly()
    {
        var rig = await ConfiguredBusinessCentralAsync();
        var row = RowOf(rig, BusinessCentral);

        row.Revision.Should().Be(1);
        row.SchemaVersion.Should().Be(1);
        row.Document.Values.Keys.Should().BeEquivalentTo(
            Keys.EntraTenantId, Keys.ClientId, Keys.EnvironmentName, Keys.CompanyId,
            Keys.SyncSalesOrders, Keys.SyncInventoryLedgerEntries, Keys.InitialLookbackDays);
        row.Document.Values[Keys.InitialLookbackDays].IntegerValue.Should().Be(30);

        rig.Vault.Applies.Should().Be(1, "the secret travelled to the credential store, once");
        ConnectorConfigurationJson.Serialize(row.Document).Should().NotContain(ClientSecret);
        rig.Audit.Serialised.Should().NotContain(s => s.Contains(ClientSecret, StringComparison.Ordinal));
    }

    [Fact]
    public async Task ReadingTheConfiguration_NeverExposesTheSecret()
    {
        var rig = await ConfiguredBusinessCentralAsync();

        var read = await rig.Service.GetConfigurationAsync(Org, BusinessCentral);

        read.Status.Should().Be(ConnectorConfigurationReadStatus.Success);
        read.Snapshot!.State.Configuration.Values.Should().NotContainKey(Keys.ClientSecret);
        read.Secrets.Should().ContainSingle(s => s.Key == Keys.ClientSecret);

        var rendered = JsonSerializer.Serialize(new
        {
            values = read.Snapshot.State.Configuration.Values.ToDictionary(kv => kv.Key, kv => kv.Value.ToString()),
            secrets = read.Secrets,
        });
        rendered.Should().NotContain(ClientSecret);
    }

    [Fact]
    public async Task TheSchemaRead_DescribesTheBusinessCentralContract()
    {
        var rig = Build();

        var schema = await rig.Service.GetSchemaAsync(Org, BusinessCentral);

        schema.Status.Should().Be(ConnectorConfigurationReadStatus.Success);
        schema.Provider.Should().BeOfType<BusinessCentralConfigurationProvider>();
        schema.SourceSystem.Should().Be(BusinessCentralSourceIdentity.SourceSystem);
    }

    // ── Immutable identity ────────────────────────────────────────────────────

    [Theory]
    [InlineData(Keys.EntraTenantId, "0bc10000-0000-4000-8000-00000000e0ff")]
    [InlineData(Keys.EnvironmentName, "sandbox")]
    [InlineData(Keys.CompanyId, OtherCompanyId)]
    public async Task AnImmutableField_CannotChange_AndTheRefusalCostsNothing(string key, string newValue)
    {
        var rig = await ConfiguredBusinessCentralAsync();
        // A VERIFIED connector, so the verification latch has something to lose if a refusal were to
        // write anything at all.
        RowOf(rig, BusinessCentral).VerifiedRevision = 1;
        var writesBefore = rig.Store.CombinedWrites;
        var auditsBefore = rig.Audit.RequestedCount;
        var storedBefore = RowOf(rig, BusinessCentral).Document.Values[key];

        var values = CreateValues();
        values[key] = newValue;
        var result = await WriteAsync(rig, BusinessCentral, 1, Body(values, secretAction: null));

        result.Status.Should().Be(ConnectorConfigurationRequestStatus.ValidationFailed);
        result.Errors.Should().ContainSingle(e => e.FieldKey == key)
            .Which.Message.Should().NotContain(newValue, "the refusal names the field, never either value");

        var row = RowOf(rig, BusinessCentral);
        row.Revision.Should().Be(1, "no epoch is spent on a refused change");
        row.Document.Values[key].Should().Be(storedBefore);
        rig.Store.CombinedWrites.Should().Be(writesBefore);
        rig.Audit.RequestedCount.Should().Be(auditsBefore, "refused before the pre-action audit");
        rig.Vault.Applies.Should().Be(1, "nothing further reached the credential store");
        row.VerifiedRevision.Should().Be(1, "a refused change cannot move the verification latch");
        row.Pending.Should().BeNull("no pending secret-mutation marker is created");
    }

    [Fact]
    public async Task OmittingARequiredImmutableField_IsRefusedAsRequired_NotAsAnImmutabilityChange()
    {
        // Immutability is judged on EFFECTIVE values, so "omitted" is only accepted when the effective
        // value is unchanged — which for a required field with no default it never is. The honest
        // refusal is the required-field rule, and it fires first.
        var rig = await ConfiguredBusinessCentralAsync();

        var values = CreateValues();
        values.Remove(Keys.CompanyId);
        var result = await WriteAsync(rig, BusinessCentral, 1, Body(values, secretAction: null));

        result.Status.Should().Be(ConnectorConfigurationRequestStatus.ValidationFailed);
        result.Errors.Should().ContainSingle(e => e.FieldKey == Keys.CompanyId)
            .Which.Message.Should().Contain("required",
                "a full-replacement PUT carries every required field; immutability never has to rescue " +
                "an omission");
        RowOf(rig, BusinessCentral).Revision.Should().Be(1);
    }

    [Fact]
    public async Task ADefaultBackedImmutableField_MayBeOmitted_BecauseItsEffectiveValueIsUnchanged()
    {
        var rig = Build();
        (await WriteAsync(rig, Probe, 0, ProbeBody("""{"name":"a"}"""))).Status
            .Should().Be(ConnectorConfigurationRequestStatus.Success);
        RowOf(rig, Probe).Document.Values["mode"].StringValue.Should().Be("standard",
            "the server-owned default was materialised by the first write");

        // "mode" omitted again, and "label" genuinely changed so this is not a no-op.
        var result = await WriteAsync(rig, Probe, 1, ProbeBody("""{"name":"a","label":"x"}"""));

        result.Status.Should().Be(ConnectorConfigurationRequestStatus.Success);
        result.ConfigurationRevision.Should().Be(2);
        RowOf(rig, Probe).Document.Values["mode"].StringValue.Should().Be("standard");
    }

    [Fact]
    public async Task ChangingADefaultBackedImmutableField_IsStillRefused()
    {
        var rig = Build();
        (await WriteAsync(rig, Probe, 0, ProbeBody("""{"name":"a"}"""))).Status
            .Should().Be(ConnectorConfigurationRequestStatus.Success);

        var result = await WriteAsync(rig, Probe, 1, ProbeBody("""{"name":"a","mode":"other"}"""));

        result.Status.Should().Be(ConnectorConfigurationRequestStatus.ValidationFailed);
        result.Errors.Should().ContainSingle(e => e.FieldKey == "mode");
    }

    [Fact]
    public async Task RotatingClientId_LeavesTheConnectorOperationallyIneligible_UntilTheNewEpochIsVerified()
    {
        // client_id is deliberately mutable, and S1 has no execution consumer — but the generic gate
        // must already describe the post-rotation state correctly: a rotated app registration cannot
        // run until a test connection certifies the epoch it belongs to.
        var rig = await ConfiguredBusinessCentralAsync();
        RowOf(rig, BusinessCentral).VerifiedRevision = 1;

        var gate = new ConnectorExecutionEligibilityService<BusinessCentralRuntimeConfiguration>(
            rig.Store, Providers(), OrqentraApi.Tests.Secrets.TestVaultConfig.Build(),
            new BusinessCentralRuntimeConfigurationBuilder());
        var context = ConnectorExecutionContext.ForOrganization(Org, BusinessCentral);

        (await gate.ResolveOperationalAsync(context)).IsEligible.Should().BeTrue(
            "a verified epoch is what makes it eligible at all — otherwise this proves nothing");

        var rotated = await WriteAsync(rig, BusinessCentral, 1,
            Body(CreateValues(clientId: RotatedClientId), secretAction: null));
        rotated.ConfigurationRevision.Should().Be(2);

        var afterRotation = await gate.ResolveOperationalAsync(context);
        afterRotation.IsEligible.Should().BeFalse();
        afterRotation.BlockedReason.Should().Be(ConnectorExecutionBlockedReason.NotVerified);

        var forVerification = await gate.ResolveDesiredForVerificationAsync(context);
        forVerification.IsEligible.Should().BeTrue("a fresh test connection is the way back");
        forVerification.ConfigurationRevision.Should().Be(2,
            "a test certifies the NEW epoch, never the one the rotation replaced");
    }

    [Fact]
    public async Task ClientId_IsMutable_AndItsRotationAdvancesTheEpoch()
    {
        var rig = await ConfiguredBusinessCentralAsync();

        var result = await WriteAsync(rig, BusinessCentral, 1,
            Body(CreateValues(clientId: RotatedClientId), secretAction: null));

        result.Status.Should().Be(ConnectorConfigurationRequestStatus.Success);
        result.ConfigurationRevision.Should().Be(2);
        RowOf(rig, BusinessCentral).Document.Values[Keys.ClientId].StringValue.Should().Be(RotatedClientId);
    }

    [Fact]
    public async Task ClientIdAndSecret_RotateTogether_InOneWrite()
    {
        var rig = await ConfiguredBusinessCentralAsync();

        var result = await WriteAsync(rig, BusinessCentral, 1,
            Body(CreateValues(clientId: RotatedClientId), secretAction: "set", secretValue: "bc-s1-rotated-secret-NOT-REAL"));

        result.Status.Should().Be(ConnectorConfigurationRequestStatus.Success);
        result.ConfigurationRevision.Should().Be(2);
        rig.Vault.Applies.Should().Be(2);
    }

    [Fact]
    public async Task TheSecret_MayBeRetainedOrReplaced_ButNeverCleared()
    {
        var rig = await ConfiguredBusinessCentralAsync();

        var values = CreateValues();
        values[Keys.InitialLookbackDays] = 90L;
        (await WriteAsync(rig, BusinessCentral, 1, Body(values, secretAction: "retain")))
            .Status.Should().Be(ConnectorConfigurationRequestStatus.Success);

        var cleared = await WriteAsync(rig, BusinessCentral, 2, Body(values, secretAction: "clear"));
        cleared.Status.Should().Be(ConnectorConfigurationRequestStatus.ValidationFailed);
        cleared.Errors.Should().Contain(e => e.FieldKey == Keys.ClientSecret);
    }

    [Fact]
    public async Task TogglesAndLookback_AreMutable_ButBothStreamsCannotBeDisabled()
    {
        var rig = await ConfiguredBusinessCentralAsync();

        var oneStream = CreateValues();
        oneStream[Keys.SyncSalesOrders] = false;
        oneStream[Keys.InitialLookbackDays] = 7L;
        (await WriteAsync(rig, BusinessCentral, 1, Body(oneStream, secretAction: null)))
            .Status.Should().Be(ConnectorConfigurationRequestStatus.Success);

        var noStream = CreateValues();
        noStream[Keys.SyncSalesOrders] = false;
        noStream[Keys.SyncInventoryLedgerEntries] = false;
        (await WriteAsync(rig, BusinessCentral, 2, Body(noStream, secretAction: null)))
            .Status.Should().Be(ConnectorConfigurationRequestStatus.ValidationFailed);
    }

    [Fact]
    public async Task ResendingTheIdenticalDocument_IsANoOp_ImmutableFieldsIncluded()
    {
        var rig = await ConfiguredBusinessCentralAsync();

        var result = await WriteAsync(rig, BusinessCentral, 1, Body(CreateValues(), secretAction: null));

        result.Status.Should().Be(ConnectorConfigurationRequestStatus.NoOp);
        RowOf(rig, BusinessCentral).Revision.Should().Be(1);
    }

    // ── The generic Immutable semantics, pinned with a probe provider ─────────

    private sealed class ImmutableProbeProvider : IConnectorConfigurationProvider
    {
        public const string Identity = "immutable_probe";

        public string SourceSystem => Identity;

        public ConnectorConfigurationDefinition Definition { get; } = ConnectorConfigurationDefinition.Create(
            Identity, 1,
            [
                new ConnectorConfigurationField
                {
                    Key = "name", Label = "Name", Type = ConnectorConfigurationFieldType.String,
                    Required = true, Immutable = true,
                },
                new ConnectorConfigurationField
                {
                    Key = "note", Label = "Note", Type = ConnectorConfigurationFieldType.String,
                    Immutable = true,
                },
                new ConnectorConfigurationField
                {
                    Key = "label", Label = "Label", Type = ConnectorConfigurationFieldType.String,
                },
                // IMMUTABLE **AND** DEFAULT-BACKED — the pair that decides what an OMITTED immutable
                // field means. The comparison is over EFFECTIVE values, and the validator applies
                // server-owned defaults on every write, so the default re-materialises and omission is
                // not a change. No Business Central field is in this shape (its immutable fields are all
                // required), but the generic rule has to be stated somewhere it cannot drift.
                new ConnectorConfigurationField
                {
                    Key = "mode", Label = "Mode", Type = ConnectorConfigurationFieldType.String,
                    Immutable = true, Default = ConnectorConfigurationValue.FromString("standard"),
                },
                new ConnectorConfigurationField
                {
                    Key = "token", Label = "Token", Type = ConnectorConfigurationFieldType.String,
                    Secret = true, Immutable = true,
                },
            ]);

        public IReadOnlyList<ConnectorConfigurationError> ValidateSemantics(
            ConnectorConfigurationDocument document,
            IReadOnlyList<ConnectorSecretFieldInput> secrets,
            ConnectorConfigurationValidationMode mode) => [];
    }

    private static JsonElement ProbeBody(string values, string secrets = "[]")
        => JsonDocument.Parse($$"""{"schema_version":1,"values":{{values}},"secrets":{{secrets}}}""")
            .RootElement.Clone();

    [Fact]
    public async Task AnImmutableField_CannotBeAddedAfterTheFirstConfiguration()
    {
        var rig = Build();
        (await WriteAsync(rig, Probe, 0, ProbeBody("""{"name":"a"}"""))).Status
            .Should().Be(ConnectorConfigurationRequestStatus.Success);

        var result = await WriteAsync(rig, Probe, 1, ProbeBody("""{"name":"a","note":"added"}"""));

        result.Status.Should().Be(ConnectorConfigurationRequestStatus.ValidationFailed);
        result.Errors.Should().ContainSingle(e => e.FieldKey == "note");
    }

    [Fact]
    public async Task AnImmutableField_CannotBeRemovedAfterTheFirstConfiguration()
    {
        var rig = Build();
        (await WriteAsync(rig, Probe, 0, ProbeBody("""{"name":"a","note":"kept"}"""))).Status
            .Should().Be(ConnectorConfigurationRequestStatus.Success);

        var result = await WriteAsync(rig, Probe, 1, ProbeBody("""{"name":"a"}"""));

        result.Status.Should().Be(ConnectorConfigurationRequestStatus.ValidationFailed);
        result.Errors.Should().ContainSingle(e => e.FieldKey == "note");
    }

    [Fact]
    public async Task MutableFields_StillChange_BesideUnchangedImmutableOnes_AndSecretsAreNeverCompared()
    {
        var rig = Build();
        (await WriteAsync(rig, Probe, 0, ProbeBody("""{"name":"a","note":"n"}"""))).Status
            .Should().Be(ConnectorConfigurationRequestStatus.Success);

        var result = await WriteAsync(rig, Probe, 1, ProbeBody(
            """{"name":"a","note":"n","label":"changed"}""",
            """[{"key":"token","action":"set","value":"probe-token-NOT-REAL"}]"""));

        result.Status.Should().Be(ConnectorConfigurationRequestStatus.Success,
            "an immutable SECRET is not in the document, so the generic check never compares it");
        result.ConfigurationRevision.Should().Be(2);
    }

    // ── Odoo is unaffected ─────────────────────────────────────────────────────

    [Fact]
    public async Task Odoo_DeclaresNoImmutableField_SoItsUpdatesAreUnchanged()
    {
        var rig = Build();
        new OdooConfigurationProvider().Definition.Fields.Should().NotContain(f => f.Immutable);

        (await WriteAsync(rig, Odoo, 0, ProbeBody(
                """{"url":"https://one.example.com","database":"db","username":"user"}""",
                """[{"key":"api_key","action":"set","value":"odoo-key-NOT-REAL"}]""")))
            .Status.Should().Be(ConnectorConfigurationRequestStatus.Success);

        var result = await WriteAsync(rig, Odoo, 1, ProbeBody(
            """{"url":"https://two.example.com","database":"other_db","username":"user"}"""));

        result.Status.Should().Be(ConnectorConfigurationRequestStatus.Success);
        result.ConfigurationRevision.Should().Be(2);
    }
}
