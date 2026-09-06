using FluentAssertions;
using OrqentraApi.Connectors.Framework.Configuration;
using OrqentraApi.Connectors.Odoo;

namespace OrqentraApi.Tests.Connectors;

/// <summary>
/// Phase D1 — the validation pipeline and the Odoo schema that is its first real consumer.
///
/// The layer separation is the point: shape and constraint problems must be catchable WITHOUT
/// contacting the external system, so a typo is distinguishable from an outage and a configuration
/// can be checked before credentials exist. Layer 4 (test-connection) is a separate operation and
/// is never invoked here.
/// </summary>
public sealed class ConnectorConfigurationValidationTests
{
    private static readonly OdooConfigurationProvider Odoo = new();

    private static ConnectorConfigurationDocument Doc(
        params (string Key, ConnectorConfigurationValue Value)[] values)
        => ConnectorConfigurationDocument.Create(
            values.Select(v => new KeyValuePair<string, ConnectorConfigurationValue>(v.Key, v.Value)));

    private static (string, ConnectorConfigurationValue) Str(string k, string v)
        => (k, ConnectorConfigurationValue.FromString(v));

    private static ConnectorConfigurationDocument ValidOdooDocument() => Doc(
        Str(OdooConfigurationProvider.Keys.Url, "https://odoo.example.com"),
        Str(OdooConfigurationProvider.Keys.Database, "orqentra_db"),
        Str(OdooConfigurationProvider.Keys.Username, "admin"));

    private static IReadOnlyList<ConnectorSecretFieldInput> WithApiKey() =>
        [ConnectorSecretFieldInput.Set(OdooConfigurationProvider.Keys.ApiKey, "not-a-real-key")];

    private static ConnectorConfigurationValidationResult ValidateCreate(
        ConnectorConfigurationDocument doc, IReadOnlyList<ConnectorSecretFieldInput>? secrets = null)
        => ConnectorConfigurationValidator.Validate(
            Odoo, doc, secrets ?? WithApiKey(), ConnectorConfigurationValidationMode.Create);

    // ── Happy path + server-owned defaults ────────────────────────────────────────────────────

    [Fact]
    public void AValidOdooConfiguration_PassesAndReceivesServerOwnedDefaults()
    {
        var result = ValidateCreate(ValidOdooDocument());

        // api_mode was not supplied; the server applies the default so every caller — dashboard,
        // script, internal — gets identical behaviour.
        result.Document.TryGetValue(OdooConfigurationProvider.Keys.ApiMode, out var mode).Should().BeTrue();
        mode!.StringValue.Should().Be(OdooApiMode.Auto);

        // Secrets never enter the non-secret document.
        result.Document.Values.Should().NotContainKey(OdooConfigurationProvider.Keys.ApiKey);
    }

    // ── Layer 1: unknown fields are REJECTED, not ignored ─────────────────────────────────────

    [Fact]
    public void AnUnknownField_IsRejected()
    {
        var doc = Doc(
            Str(OdooConfigurationProvider.Keys.Url, "https://odoo.example.com"),
            Str(OdooConfigurationProvider.Keys.Database, "orqentra_db"),
            Str(OdooConfigurationProvider.Keys.Username, "admin"),
            Str("databse", "typo"));   // a plausible typo, not a wild key

        var act = () => ValidateCreate(doc);

        // Silently ignoring this would store nothing under "database" while the caller believed the
        // value had been saved.
        act.Should().Throw<ConnectorConfigurationValidationException>()
            .Which.Errors.Should().Contain(e => e.FieldKey == "databse");
    }

    [Fact]
    public void ASecretSuppliedAsANonSecretValue_IsRejected()
    {
        var doc = Doc(
            Str(OdooConfigurationProvider.Keys.Url, "https://odoo.example.com"),
            Str(OdooConfigurationProvider.Keys.Database, "orqentra_db"),
            Str(OdooConfigurationProvider.Keys.Username, "admin"),
            Str(OdooConfigurationProvider.Keys.ApiKey, "leaked-through-the-wrong-channel"));

        var act = () => ValidateCreate(doc);

        // The document is the path whose values get persisted to PostgreSQL and returned on read;
        // a credential must never travel it.
        act.Should().Throw<ConnectorConfigurationValidationException>()
            .Which.Errors.Should().Contain(e =>
                e.FieldKey == OdooConfigurationProvider.Keys.ApiKey && e.Message.Contains("secret"));
    }

    [Fact]
    public void ANonSecretSuppliedAsSecretInput_IsRejected()
    {
        var act = () => ValidateCreate(ValidOdooDocument(),
            [ConnectorSecretFieldInput.Set(OdooConfigurationProvider.Keys.ApiKey, "k"),
             ConnectorSecretFieldInput.Set(OdooConfigurationProvider.Keys.Database, "db")]);

        act.Should().Throw<ConnectorConfigurationValidationException>()
            .Which.Errors.Should().Contain(e => e.FieldKey == OdooConfigurationProvider.Keys.Database);
    }

    // ── Layer 2: types, constraints, enums ────────────────────────────────────────────────────

    [Fact]
    public void AWrongValueKind_IsRejected()
    {
        var doc = Doc(
            (OdooConfigurationProvider.Keys.Url, ConnectorConfigurationValue.FromInteger(42)),
            Str(OdooConfigurationProvider.Keys.Database, "orqentra_db"),
            Str(OdooConfigurationProvider.Keys.Username, "admin"));

        var act = () => ValidateCreate(doc);
        act.Should().Throw<ConnectorConfigurationValidationException>()
            .Which.Errors.Should().Contain(e => e.FieldKey == OdooConfigurationProvider.Keys.Url);
    }

    [Theory]
    [InlineData("not-a-uri")]
    [InlineData("/relative/only")]
    [InlineData("ftp://odoo.example.com")]   // scheme outside the allowed set
    public void AnInvalidUri_IsRejected(string url)
    {
        var doc = Doc(
            Str(OdooConfigurationProvider.Keys.Url, url),
            Str(OdooConfigurationProvider.Keys.Database, "orqentra_db"),
            Str(OdooConfigurationProvider.Keys.Username, "admin"));

        var act = () => ValidateCreate(doc);
        act.Should().Throw<ConnectorConfigurationValidationException>()
            .Which.Errors.Should().Contain(e => e.FieldKey == OdooConfigurationProvider.Keys.Url);
    }

    [Fact]
    public void AnInvalidEnumValue_IsRejected_AndTheErrorNamesOnlyThePermittedValues()
    {
        var doc = Doc(
            Str(OdooConfigurationProvider.Keys.Url, "https://odoo.example.com"),
            Str(OdooConfigurationProvider.Keys.Database, "orqentra_db"),
            Str(OdooConfigurationProvider.Keys.Username, "admin"),
            Str(OdooConfigurationProvider.Keys.ApiMode, "telepathy"));

        var ex = Assert.Throws<ConnectorConfigurationValidationException>(() => ValidateCreate(doc));
        var error = ex.Errors.Single(e => e.FieldKey == OdooConfigurationProvider.Keys.ApiMode);

        error.Message.Should().Contain(OdooApiMode.XmlRpc);
        // Caller data is not echoed back.
        error.Message.Should().NotContain("telepathy");
    }

    [Fact]
    public void EveryProblem_IsReportedAtOnce()
    {
        var doc = Doc(
            Str(OdooConfigurationProvider.Keys.Url, "not-a-uri"),
            Str(OdooConfigurationProvider.Keys.ApiMode, "nonsense"),
            Str("unknown_field", "x"));

        var ex = Assert.Throws<ConnectorConfigurationValidationException>(() => ValidateCreate(doc));

        // url invalid + api_mode invalid + unknown field + database missing + username missing.
        ex.Errors.Should().HaveCountGreaterThanOrEqualTo(4,
            "a caller fixing a form should see every problem, not one per round trip");
    }

    // ── Required fields: create vs update ─────────────────────────────────────────────────────

    [Fact]
    public void AMissingRequiredNonSecretField_IsRejectedInBothModes()
    {
        var doc = Doc(
            Str(OdooConfigurationProvider.Keys.Url, "https://odoo.example.com"),
            Str(OdooConfigurationProvider.Keys.Username, "admin"));

        foreach (var mode in new[]
                 {
                     ConnectorConfigurationValidationMode.Create,
                     ConnectorConfigurationValidationMode.Update,
                 })
        {
            var act = () => ConnectorConfigurationValidator.Validate(Odoo, doc, WithApiKey(), mode);
            act.Should().Throw<ConnectorConfigurationValidationException>()
                .Which.Errors.Should().Contain(e => e.FieldKey == OdooConfigurationProvider.Keys.Database);
        }
    }

    [Fact]
    public void ARequiredSecret_MustBeSuppliedOnCreate()
    {
        var act = () => ValidateCreate(ValidOdooDocument(), []);

        act.Should().Throw<ConnectorConfigurationValidationException>()
            .Which.Errors.Should().Contain(e => e.FieldKey == OdooConfigurationProvider.Keys.ApiKey);
    }

    [Fact]
    public void ARequiredSecret_MayBeOmittedOnUpdate_MeaningRetain()
    {
        // The behaviour that makes "required" usable: editing a URL must not force the caller to
        // re-send a credential it may not even hold.
        var result = ConnectorConfigurationValidator.Validate(
            Odoo, ValidOdooDocument(), [], ConnectorConfigurationValidationMode.Update);

        result.Document.Values.Should().ContainKey(OdooConfigurationProvider.Keys.Url);
    }

    [Fact]
    public void ARequiredSecret_CannotBeCleared()
    {
        var act = () => ConnectorConfigurationValidator.Validate(
            Odoo, ValidOdooDocument(),
            [ConnectorSecretFieldInput.Clear(OdooConfigurationProvider.Keys.ApiKey)],
            ConnectorConfigurationValidationMode.Update);

        // Clearing it would leave a connector that looks configured and cannot authenticate.
        act.Should().Throw<ConnectorConfigurationValidationException>()
            .Which.Errors.Should().Contain(e => e.Message.Contains("cannot be cleared"));
    }

    [Fact]
    public void AnEmptySecretValue_IsRejectedRatherThanTreatedAsAClear()
    {
        var act = () => ConnectorSecretFieldInput.Set(OdooConfigurationProvider.Keys.ApiKey, "   ");

        // A blanked form field must not silently delete a working credential.
        act.Should().Throw<ConnectorConfigurationValidationException>();
    }

    [Fact]
    public void ADuplicateSecretInput_IsRejected()
    {
        var act = () => ValidateCreate(ValidOdooDocument(),
        [
            ConnectorSecretFieldInput.Set(OdooConfigurationProvider.Keys.ApiKey, "one"),
            ConnectorSecretFieldInput.Set(OdooConfigurationProvider.Keys.ApiKey, "two"),
        ]);

        act.Should().Throw<ConnectorConfigurationValidationException>();
    }

    // ── Layer 3: adapter semantics, and only after shape is sound ─────────────────────────────

    [Theory]
    // Condition A — canonicalization. OdooUrlNormalizer strips a trailing slash and the four Odoo
    // UI suffixes, so these are what it repairs and this rule now refuses.
    [InlineData("https://x/")]
    [InlineData("https://x/web")]
    [InlineData("https://x/web/login")]
    [InlineData("https://x/web/database/selector")]
    [InlineData("https://x/web/database/manager")]
    // Condition B — ANY other path segment. These survive Normalize UNCHANGED, so condition A alone
    // accepts them. That is precisely the gap that made an earlier D5-B draft strictly weaker than
    // the rule it replaced: a path-bearing base URL produces a malformed /xmlrpc/2/common endpoint.
    [InlineData("https://x/some/path")]
    [InlineData("https://x/a/b")]
    // Neither can appear in a base URL the client appends an RPC path to.
    [InlineData("https://x?foo=bar")]
    [InlineData("https://x#fragment")]
    public void OnlyAnInstanceRootUrl_IsAccepted(string url)
    {
        var doc = Doc(
            Str(OdooConfigurationProvider.Keys.Url, url),
            Str(OdooConfigurationProvider.Keys.Database, "orqentra_db"),
            Str(OdooConfigurationProvider.Keys.Username, "admin"));

        var errors = ((Action)(() => ValidateCreate(doc)))
            .Should().Throw<ConnectorConfigurationValidationException>().Which.Errors;

        errors.Should().Contain(e => e.FieldKey == OdooConfigurationProvider.Keys.Url);

        // The submitted value must never be echoed back — a configuration value has no business in
        // an error body, a log line or an audit row.
        errors.Should().NotContain(e => e.Message.Contains(url, StringComparison.Ordinal),
            "the refusal names the field and the shape, never the value");
    }

    [Fact]
    public void ACanonicalInstanceRoot_IsAccepted()
    {
        var doc = Doc(
            Str(OdooConfigurationProvider.Keys.Url, "https://x"),
            Str(OdooConfigurationProvider.Keys.Database, "orqentra_db"),
            Str(OdooConfigurationProvider.Keys.Username, "admin"));

        ((Action)(() => ValidateCreate(doc))).Should().NotThrow();
    }

    [Fact]
    public void AdapterSemantics_CatchWhatTheSchemaCannot()
    {
        var doc = Doc(
            Str(OdooConfigurationProvider.Keys.Url, "https://odoo.example.com/some/path"),
            Str(OdooConfigurationProvider.Keys.Database, "orqentra_db"),
            Str(OdooConfigurationProvider.Keys.Username, "admin"));

        // A syntactically perfect URI that Odoo still cannot use as a base.
        //
        // Asserted on the RULE rather than on a phrase: which field was refused, and that the
        // refusal does not echo the submitted value back. Pinning prose made this test fail for a
        // wording change while a genuinely WEAKENED rule went unnoticed — which is exactly what
        // happened when the arbitrary-path check was briefly reduced to a canonicalization
        // comparison that "https://odoo.example.com/some/path" survives unchanged.
        var act = () => ValidateCreate(doc);
        var errors = act.Should().Throw<ConnectorConfigurationValidationException>()
            .Which.Errors;

        errors.Should().Contain(e => e.FieldKey == OdooConfigurationProvider.Keys.Url,
            "an arbitrary path segment makes the appended /xmlrpc/2/common endpoint malformed");
        errors.Should().NotContain(e => e.Message.Contains("odoo.example.com"),
            "a configuration value must never be echoed into an error body");
    }

    [Fact]
    public void ValidationNeverContactsTheExternalSystem()
    {
        // Layer 4 is a separate operation. Validation of an unreachable host still succeeds — proof
        // that a configuration can be checked before anything is live.
        var doc = Doc(
            Str(OdooConfigurationProvider.Keys.Url, "https://definitely-not-resolvable.invalid"),
            Str(OdooConfigurationProvider.Keys.Database, "orqentra_db"),
            Str(OdooConfigurationProvider.Keys.Username, "admin"));

        var result = ValidateCreate(doc);
        result.Document.Values.Should().ContainKey(OdooConfigurationProvider.Keys.Url);
    }

    [Fact]
    public void NoValidationMessage_EverContainsAFieldValue()
    {
        var doc = Doc(
            Str(OdooConfigurationProvider.Keys.Url, "https://tenant-private-host.example.com/path"),
            Str(OdooConfigurationProvider.Keys.Database, "tenant-private-db-name"),
            Str(OdooConfigurationProvider.Keys.Username, "tenant-private-user"),
            Str(OdooConfigurationProvider.Keys.ApiMode, "tenant-private-mode"));

        var ex = Assert.Throws<ConnectorConfigurationValidationException>(() => ValidateCreate(doc));
        var text = ex.Message + string.Join(" ", ex.Errors.Select(e => e.Message));

        // Errors are logged and returned; they must name keys, never values.
        text.Should().NotContain("tenant-private-host");
        text.Should().NotContain("tenant-private-db-name");
        text.Should().NotContain("tenant-private-user");
        text.Should().NotContain("tenant-private-mode");
    }

    // ── The Odoo schema matches audited reality ───────────────────────────────────────────────

    [Fact]
    public void OdooSchema_ContainsExactlyTheAuditedUserConfigurationFields()
    {
        Odoo.Definition.Fields.Select(f => f.Key).Should().BeEquivalentTo(
            "url", "database", "username", "api_key", "api_mode", "timezone", "date_format");

        Odoo.Definition.SourceSystem.Should().Be("odoo");
        Odoo.Definition.SchemaVersion.Should().Be(1);
    }

    [Theory]
    [InlineData("detected_api_mode")]
    [InlineData("detected_odoo_version")]
    public void OdooSchema_ExcludesDiscoveredRuntimeState(string discoveredKey)
    {
        // These live in the same _odoo_config bag today, but they are written BY the system, not
        // supplied by an operator. Including them would recreate inside the new framework exactly
        // the configuration/runtime-state conflation the audit identified.
        Odoo.Definition.FieldsByKey.Should().NotContainKey(discoveredKey);
        Odoo.Definition.Fields.Should().NotContain(f =>
            f.Key.StartsWith("detected", StringComparison.Ordinal));
    }

    [Fact]
    public void OdooSchema_ClassifiesSecrecyCorrectly()
    {
        Odoo.Definition.FieldsByKey[OdooConfigurationProvider.Keys.ApiKey].Secret.Should().BeTrue();

        foreach (var key in new[] { "url", "database", "username", "api_mode", "timezone", "date_format" })
            Odoo.Definition.FieldsByKey[key].Secret.Should().BeFalse($"'{key}' is not credential material");
    }

    [Fact]
    public void OdooSchema_UsesTheRealEnumValuesFromProductionCode()
    {
        Odoo.Definition.FieldsByKey[OdooConfigurationProvider.Keys.ApiMode].AllowedValues
            .Should().BeEquivalentTo(
                OdooApiMode.Auto, OdooApiMode.XmlRpc, OdooApiMode.Json2, OdooApiMode.LegacyJsonRpc);

        Odoo.Definition.FieldsByKey[OdooConfigurationProvider.Keys.DateFormat].AllowedValues
            .Should().BeEquivalentTo("DMY", "MDY");
    }

    [Fact]
    public void OdooSchema_MarksOnlyTheGenuinelyRequiredFields()
    {
        foreach (var key in new[] { "url", "database", "username", "api_key" })
            Odoo.Definition.FieldsByKey[key].Required.Should().BeTrue($"'{key}' is required today");

        foreach (var key in new[] { "api_mode", "timezone", "date_format" })
            Odoo.Definition.FieldsByKey[key].Required.Should().BeFalse($"'{key}' is optional today");
    }
}
