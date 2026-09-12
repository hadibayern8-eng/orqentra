using FluentAssertions;
using OrqentraApi.Connectors.Dynamics365BusinessCentral;
using OrqentraApi.Connectors.Framework.Configuration;
using static OrqentraApi.Tests.Connectors.Dynamics365BusinessCentral.BusinessCentralTestData;
using Keys = OrqentraApi.Connectors.Dynamics365BusinessCentral.BusinessCentralConfigurationProvider.Keys;

namespace OrqentraApi.Tests.Connectors.Dynamics365BusinessCentral;

/// <summary>
/// Business Central S1 — the configuration schema, version 1, and every validation layer it takes
/// part in. Driven through the REAL generic validator, so field-level rules (layer 2) and the
/// provider's semantics (layer 3) are exercised exactly as a configuration write exercises them.
/// </summary>
public sealed class BusinessCentralConfigurationProviderTests
{
    private static readonly BusinessCentralConfigurationProvider Provider = new();

    private static ConnectorSecretFieldInput SetSecret(string value = ClientSecret)
        => ConnectorSecretFieldInput.Set(Keys.ClientSecret, value);

    private static ConnectorConfigurationDocument Validate(
        IReadOnlyDictionary<string, object> values,
        IReadOnlyList<ConnectorSecretFieldInput>? secrets = null,
        ConnectorConfigurationValidationMode mode = ConnectorConfigurationValidationMode.Create)
        => ConnectorConfigurationValidator.Validate(Provider, Document(values), secrets ?? [SetSecret()], mode).Document;

    private static IReadOnlyList<ConnectorConfigurationError> ErrorsOf(
        IReadOnlyDictionary<string, object> values,
        IReadOnlyList<ConnectorSecretFieldInput>? secrets = null,
        ConnectorConfigurationValidationMode mode = ConnectorConfigurationValidationMode.Create)
    {
        var act = () => Validate(values, secrets, mode);
        return act.Should().Throw<ConnectorConfigurationValidationException>().Which.Errors;
    }

    private static Dictionary<string, object> With(string key, object value)
    {
        var values = CreateValues();
        values[key] = value;
        return values;
    }

    // ── Identity and shape ────────────────────────────────────────────────────

    [Fact]
    public void TheProvider_DescribesTheCanonicalIdentity_AtSchemaVersionOne()
    {
        Provider.SourceSystem.Should().Be(BusinessCentralSourceIdentity.SourceSystem);
        Provider.Definition.SourceSystem.Should().Be(BusinessCentralSourceIdentity.SourceSystem);
        Provider.Definition.SchemaVersion.Should().Be(1);
        BusinessCentralConfigurationProvider.CurrentSchemaVersion.Should().Be(1);
    }

    [Fact]
    public void TheSchema_IsExactlyTheEightApprovedFields_InOrder()
    {
        Provider.Definition.Fields.Select(f => f.Key).Should().Equal(
            "entra_tenant_id", "client_id", "environment_name", "company_id",
            "sync_sales_orders", "sync_inventory_ledger_entries", "initial_lookback_days",
            "client_secret");
    }

    [Theory]
    [InlineData(Keys.EntraTenantId, ConnectorConfigurationFieldType.String, true, false, true, false)]
    [InlineData(Keys.ClientId, ConnectorConfigurationFieldType.String, true, false, false, false)]
    [InlineData(Keys.EnvironmentName, ConnectorConfigurationFieldType.String, true, false, true, false)]
    [InlineData(Keys.CompanyId, ConnectorConfigurationFieldType.String, true, false, true, false)]
    [InlineData(Keys.SyncSalesOrders, ConnectorConfigurationFieldType.Boolean, false, false, false, false)]
    [InlineData(Keys.SyncInventoryLedgerEntries, ConnectorConfigurationFieldType.Boolean, false, false, false, false)]
    [InlineData(Keys.InitialLookbackDays, ConnectorConfigurationFieldType.Integer, false, false, false, true)]
    [InlineData(Keys.ClientSecret, ConnectorConfigurationFieldType.String, true, true, false, false)]
    public void EachField_HasTheApprovedContract(
        string key, ConnectorConfigurationFieldType type, bool required, bool secret, bool immutable, bool advanced)
    {
        var field = Provider.Definition.FieldsByKey[key];

        field.Type.Should().Be(type);
        field.Required.Should().Be(required);
        field.Secret.Should().Be(secret);
        field.Immutable.Should().Be(immutable);
        field.Advanced.Should().Be(advanced);
    }

    [Fact]
    public void DefaultsAndBounds_AreTheApprovedOnes()
    {
        var fields = Provider.Definition.FieldsByKey;

        fields[Keys.SyncSalesOrders].Default.Should().Be(ConnectorConfigurationValue.FromBoolean(true));
        fields[Keys.SyncInventoryLedgerEntries].Default.Should().Be(ConnectorConfigurationValue.FromBoolean(true));
        fields[Keys.InitialLookbackDays].Default.Should().Be(ConnectorConfigurationValue.FromInteger(30));
        fields[Keys.InitialLookbackDays].Constraints!.Minimum.Should().Be(1);
        fields[Keys.InitialLookbackDays].Constraints!.Maximum.Should().Be(365);
        fields[Keys.ClientSecret].Default.Should().BeNull("a secret is never defaulted");
        fields[Keys.ClientSecret].Constraints!.MaxLength.Should().Be(1024);
        fields[Keys.EnvironmentName].Constraints!.MinLength.Should().Be(1);
        fields[Keys.EnvironmentName].Constraints!.MaxLength.Should().Be(29);

        foreach (var key in new[] { Keys.EntraTenantId, Keys.ClientId, Keys.CompanyId })
        {
            fields[key].Constraints!.MinLength.Should().Be(36);
            fields[key].Constraints!.MaxLength.Should().Be(36);
            fields[key].Default.Should().BeNull();
        }
    }

    [Fact]
    public void NoUrlShapedField_Exists()
    {
        var fields = Provider.Definition.Fields;

        fields.Should().NotContain(f => f.Type == ConnectorConfigurationFieldType.Uri,
            "every Microsoft host is a future code constant, never operator input");

        foreach (var forbidden in new[] { "url", "uri", "endpoint", "host", "surface", "webhook", "token" })
            fields.Should().NotContain(f => f.Key.Contains(forbidden, StringComparison.OrdinalIgnoreCase));
    }

    // ── Layer 1/2: the generic rules the schema drives ────────────────────────

    [Fact]
    public void AValidCreate_StoresTheIdentifiers_AppliesTheDefaults_AndNeverStoresTheSecret()
    {
        var document = Validate(CreateValues());

        document.Values.Keys.Should().BeEquivalentTo(
            Keys.EntraTenantId, Keys.ClientId, Keys.EnvironmentName, Keys.CompanyId,
            Keys.SyncSalesOrders, Keys.SyncInventoryLedgerEntries, Keys.InitialLookbackDays);
        document.Values[Keys.SyncSalesOrders].BooleanValue.Should().BeTrue();
        document.Values[Keys.SyncInventoryLedgerEntries].BooleanValue.Should().BeTrue();
        document.Values[Keys.InitialLookbackDays].IntegerValue.Should().Be(30);
        document.Values.Should().NotContainKey(Keys.ClientSecret);
    }

    [Theory]
    [InlineData(Keys.EntraTenantId)]
    [InlineData(Keys.ClientId)]
    [InlineData(Keys.EnvironmentName)]
    [InlineData(Keys.CompanyId)]
    public void EachRequiredIdentifier_IsRequired(string key)
    {
        var values = CreateValues();
        values.Remove(key);

        ErrorsOf(values).Should().Contain(e => e.FieldKey == key);
    }

    [Fact]
    public void TheSecret_IsRequiredOnCreate_RetainedOnUpdate_AndCannotBeCleared()
    {
        ErrorsOf(CreateValues(), secrets: []).Should().Contain(e => e.FieldKey == Keys.ClientSecret);

        Validate(CreateValues(), secrets: [], mode: ConnectorConfigurationValidationMode.Update)
            .Should().NotBeNull("omitting the secret on UPDATE means retain it");

        ErrorsOf(CreateValues(), [ConnectorSecretFieldInput.Clear(Keys.ClientSecret)],
                ConnectorConfigurationValidationMode.Update)
            .Should().Contain(e => e.FieldKey == Keys.ClientSecret);
    }

    [Fact]
    public void TheSecret_CannotArriveAsAConfigurationValue()
    {
        ErrorsOf(With(Keys.ClientSecret, ClientSecret))
            .Should().Contain(e => e.FieldKey == Keys.ClientSecret);
    }

    [Fact]
    public void AnApiSurfaceField_IsUnknownAndRejected()
    {
        ErrorsOf(With("api_surface", "business_central"))
            .Should().Contain(e => e.FieldKey == "api_surface");
    }

    // ── Layer 3: Business Central semantics ───────────────────────────────────

    public static TheoryData<string, string> NonCanonicalGuids => new()
    {
        { Keys.EntraTenantId, "0BC10000-0000-4000-8000-00000000E001" },     // uppercase
        { Keys.EntraTenantId, "0bc10000-0000-4000-8000-00000000e00g" },     // non-hex
        { Keys.EntraTenantId, "{0bc10000-0000-4000-8000-00000000e001}" },   // braces (length)
        { Keys.ClientId, "00000000-0000-0000-0000-000000000000" },          // nil
        { Keys.ClientId, "0bc100000-000-4000-8000-00000000c001" },          // misplaced hyphen
        { Keys.ClientId, "0bc10000000040008000000000000c001" },             // no hyphens (length)
        { Keys.CompanyId, " 0bc10000-0000-4000-8000-00000000f001" },        // padded (length)
        { Keys.CompanyId, "0bc10000-0000-4000-8000-00000000f001\n" },       // trailing newline (length)
        { Keys.CompanyId, "0bc10000-0000-4000-8000-00000000F001" },         // one uppercase hex digit
    };

    [Theory]
    [MemberData(nameof(NonCanonicalGuids))]
    public void ANonCanonicalGuid_IsRejectedNotReformatted_AndTheValueIsNeverEchoed(string key, string value)
    {
        var errors = ErrorsOf(With(key, value));

        errors.Should().Contain(e => e.FieldKey == key);
        errors.Should().NotContain(e => e.Message.Contains(value.Trim(), StringComparison.Ordinal),
            "a validation message names the field, never the submitted value");
    }

    [Theory]
    [InlineData("1production")]
    [InlineData("prod.eu")]
    [InlineData("prod eu")]
    [InlineData("prod\n")]
    [InlineData("prod/../x")]
    [InlineData("ürün")]
    [InlineData("Abcdefghijklmnopqrstuvwxyz0123")]   // 30 characters
    [InlineData("")]
    public void AnInvalidEnvironmentName_IsRejected(string environment)
    {
        ErrorsOf(With(Keys.EnvironmentName, environment))
            .Should().Contain(e => e.FieldKey == Keys.EnvironmentName);
    }

    [Theory]
    [InlineData("production")]
    [InlineData("Sandbox_EU-1")]
    [InlineData("x")]
    [InlineData("Abcdefghijklmnopqrstuvwxyz012")]    // 29 characters
    public void AValidEnvironmentName_IsAccepted(string environment)
    {
        Validate(With(Keys.EnvironmentName, environment))
            .Values[Keys.EnvironmentName].StringValue.Should().Be(environment);
    }

    [Fact]
    public void DisablingBothStreams_IsRejected_OnBothKeys()
    {
        var values = CreateValues();
        values[Keys.SyncSalesOrders] = false;
        values[Keys.SyncInventoryLedgerEntries] = false;

        var errors = ErrorsOf(values);

        errors.Should().Contain(e => e.FieldKey == Keys.SyncSalesOrders);
        errors.Should().Contain(e => e.FieldKey == Keys.SyncInventoryLedgerEntries);
    }

    [Theory]
    [InlineData(Keys.SyncSalesOrders)]
    [InlineData(Keys.SyncInventoryLedgerEntries)]
    public void DisablingOneStream_IsFine_BecauseTheOtherDefaultsOn(string key)
    {
        Validate(With(key, false)).Values[key].BooleanValue.Should().BeFalse();
    }

    [Theory]
    [InlineData(0L, false)]
    [InlineData(1L, true)]
    [InlineData(365L, true)]
    [InlineData(366L, false)]
    public void TheLookback_IsBoundedToOneThroughThreeSixtyFiveDays(long days, bool accepted)
    {
        var values = With(Keys.InitialLookbackDays, days);

        if (accepted)
            Validate(values).Values[Keys.InitialLookbackDays].IntegerValue.Should().Be(days);
        else
            ErrorsOf(values).Should().Contain(e => e.FieldKey == Keys.InitialLookbackDays);
    }

    [Theory]
    [InlineData(Keys.SyncSalesOrders, "true")]
    [InlineData(Keys.InitialLookbackDays, "30")]
    public void AValueOfTheWrongKind_IsRejected(string key, string value)
    {
        ErrorsOf(With(key, value)).Should().Contain(e => e.FieldKey == key);
    }

    [Fact]
    public void AnOversizedSecret_IsRejected_WithoutEchoingIt()
    {
        var oversized = new string('s', 1025);

        var errors = ErrorsOf(CreateValues(), [SetSecret(oversized)]);

        errors.Should().Contain(e => e.FieldKey == Keys.ClientSecret);
        errors.Should().NotContain(e => e.Message.Contains(oversized, StringComparison.Ordinal));

        Validate(CreateValues(), [SetSecret(new string('s', 1024))]).Should().NotBeNull();
    }
}
