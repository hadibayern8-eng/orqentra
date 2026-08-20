using FluentAssertions;
using OrqentraApi.Connectors.Framework.Configuration;
using OrqentraApi.Connectors.Odoo;

namespace OrqentraApi.Tests.Connectors;

/// <summary>
/// Phase D1 — proof the schema model is not Odoo-shaped.
///
/// The risk with a "generic" model whose only consumer is Odoo is false genericity: a framework that
/// happens to fit one connector and quietly encodes its assumptions. These TEST-ONLY providers have
/// deliberately different shapes — different field sets, different types, one with no secret at all
/// — and none of them is a production connector. Nothing here ships; they exist to make the
/// framework prove it can describe systems it was not designed around.
/// </summary>
public sealed class ConnectorConfigurationMultiShapeTests
{
    /// <summary>An industrial-style shape: endpoint, namespace, security mode, no scalar secret.</summary>
    private sealed class TestIndustrialProvider : IConnectorConfigurationProvider
    {
        public string SourceSystem => "test-industrial";

        public ConnectorConfigurationDefinition Definition { get; } =
            ConnectorConfigurationDefinition.Create("test-industrial", 1,
            [
                new ConnectorConfigurationField
                {
                    Key = "endpoint", Label = "Endpoint",
                    Type = ConnectorConfigurationFieldType.Uri, Required = true,
                },
                new ConnectorConfigurationField
                {
                    Key = "namespace", Label = "Namespace Index",
                    Type = ConnectorConfigurationFieldType.Integer, Required = true,
                    Constraints = new ConnectorConfigurationConstraints { Minimum = 0, Maximum = 65535 },
                },
                new ConnectorConfigurationField
                {
                    Key = "security_mode", Label = "Security Mode",
                    Type = ConnectorConfigurationFieldType.Enum, Required = true,
                    AllowedValues = ["none", "sign", "sign_and_encrypt"],
                },
                new ConnectorConfigurationField
                {
                    Key = "poll_interval", Label = "Poll Interval",
                    Type = ConnectorConfigurationFieldType.Duration, Required = false,
                    Default = ConnectorConfigurationValue.FromInteger(30),
                    Constraints = new ConnectorConfigurationConstraints { Minimum = 1, Maximum = 3600 },
                },
            ]);

        public IReadOnlyList<ConnectorConfigurationError> ValidateSemantics(
            ConnectorConfigurationDocument document,
            IReadOnlyList<ConnectorSecretFieldInput> secrets,
            ConnectorConfigurationValidationMode mode) => [];
    }

    /// <summary>A collaboration-style shape: a workspace plus a token, and a boolean.</summary>
    private sealed class TestCollaborationProvider : IConnectorConfigurationProvider
    {
        public string SourceSystem => "test-collaboration";

        public ConnectorConfigurationDefinition Definition { get; } =
            ConnectorConfigurationDefinition.Create("test-collaboration", 1,
            [
                new ConnectorConfigurationField
                {
                    Key = "workspace", Label = "Workspace",
                    Type = ConnectorConfigurationFieldType.String, Required = true,
                },
                new ConnectorConfigurationField
                {
                    Key = "access_token", Label = "Access Token",
                    Type = ConnectorConfigurationFieldType.String, Required = true, Secret = true,
                },
                new ConnectorConfigurationField
                {
                    Key = "include_threads", Label = "Include Threads",
                    Type = ConnectorConfigurationFieldType.Boolean, Required = false,
                    Default = ConnectorConfigurationValue.FromBoolean(true),
                },
            ]);

        public IReadOnlyList<ConnectorConfigurationError> ValidateSemantics(
            ConnectorConfigurationDocument document,
            IReadOnlyList<ConnectorSecretFieldInput> secrets,
            ConnectorConfigurationValidationMode mode) => [];
    }

    private static IConnectorConfigurationProviderResolver Resolver()
        => new ConnectorConfigurationProviderResolver(
            [new OdooConfigurationProvider(), new TestIndustrialProvider(), new TestCollaborationProvider()]);

    // ── Different schemas coexist with no shared field set ────────────────────────────────────

    [Fact]
    public void ThreeDifferentShapes_CoexistWithNoUniversalFieldSet()
    {
        var resolver = Resolver();

        var odooKeys = resolver.Resolve("odoo").Definition.Fields.Select(f => f.Key).ToHashSet();
        var industrialKeys = resolver.Resolve("test-industrial").Definition.Fields.Select(f => f.Key).ToHashSet();
        var collabKeys = resolver.Resolve("test-collaboration").Definition.Fields.Select(f => f.Key).ToHashSet();

        // The decisive assertion: NO field is common to all three. A universal configure DTO would
        // have had to contain the union of all of them.
        odooKeys.Intersect(industrialKeys).Intersect(collabKeys).Should().BeEmpty(
            "generic means a shared lifecycle and security model, not a shared field set");

        odooKeys.Should().NotBeEquivalentTo(industrialKeys);
        industrialKeys.Should().NotBeEquivalentTo(collabKeys);
    }

    [Fact]
    public void EachShapeValidatesAgainstItsOwnSchemaOnly()
    {
        var resolver = Resolver();
        var industrial = resolver.Resolve("test-industrial");

        // An Odoo-shaped document is meaningless to the industrial provider — proof there is no
        // hidden Odoo bias in the framework's validation.
        var odooShaped = ConnectorConfigurationDocument.Create(
        [
            new("url", ConnectorConfigurationValue.FromString("https://odoo.example.com")),
            new("database", ConnectorConfigurationValue.FromString("db")),
        ]);

        var act = () => ConnectorConfigurationValidator.Validate(
            industrial, odooShaped, [], ConnectorConfigurationValidationMode.Create);

        var ex = Assert.Throws<ConnectorConfigurationValidationException>(act);
        ex.Errors.Should().Contain(e => e.FieldKey == "url");
        ex.Errors.Should().Contain(e => e.FieldKey == "database");
    }

    [Fact]
    public void AShapeWithNoSecret_ValidatesWithoutAnySecretInput()
    {
        var industrial = new TestIndustrialProvider();

        var doc = ConnectorConfigurationDocument.Create(
        [
            new("endpoint", ConnectorConfigurationValue.FromString("opc.tcp://plant.example.com:4840")),
            new("namespace", ConnectorConfigurationValue.FromInteger(2)),
            new("security_mode", ConnectorConfigurationValue.FromString("sign_and_encrypt")),
        ]);

        var result = ConnectorConfigurationValidator.Validate(
            industrial, doc, [], ConnectorConfigurationValidationMode.Create);

        // Non-string defaults work too.
        result.Document.TryGetValue("poll_interval", out var interval).Should().BeTrue();
        interval!.IntegerValue.Should().Be(30);
    }

    [Fact]
    public void NonStringTypesAreValidatedProperly()
    {
        var industrial = new TestIndustrialProvider();

        var doc = ConnectorConfigurationDocument.Create(
        [
            new("endpoint", ConnectorConfigurationValue.FromString("opc.tcp://plant.example.com:4840")),
            new("namespace", ConnectorConfigurationValue.FromInteger(99999)),   // above Maximum
            new("security_mode", ConnectorConfigurationValue.FromString("sign")),
        ]);

        var act = () => ConnectorConfigurationValidator.Validate(
            industrial, doc, [], ConnectorConfigurationValidationMode.Create);

        act.Should().Throw<ConnectorConfigurationValidationException>()
            .Which.Errors.Should().Contain(e => e.FieldKey == "namespace");
    }

    // ── Resolver behaviour mirrors the Phase B identity rule ──────────────────────────────────

    [Fact]
    public void ProviderResolution_UsesExactOrdinalIdentity()
    {
        var resolver = Resolver();

        resolver.Supports("odoo").Should().BeTrue();
        resolver.RegisteredIdentities.Should().BeEquivalentTo(
            "odoo", "test-industrial", "test-collaboration");

        foreach (var variant in new[] { "Odoo", "ODOO", "odoo ", " odoo", "unknown" })
        {
            resolver.Supports(variant).Should().BeFalse($"'{variant}' is not the canonical identity");
            resolver.TryResolve(variant, out var p).Should().BeFalse();
            p.Should().BeNull();
        }
    }

    [Fact]
    public void AnUnregisteredSourceSystem_FailsExplicitly_AndNeverFallsBack()
    {
        var resolver = Resolver();

        var act = () => resolver.Resolve("test-nonexistent");

        // Never silently returns another adapter's schema.
        act.Should().Throw<UnsupportedConnectorConfigurationException>()
            .Which.SourceSystem.Should().Be("test-nonexistent");
    }

    [Fact]
    public void DuplicateProviderIdentities_FailDeterministically()
    {
        var act = () => new ConnectorConfigurationProviderResolver(
            [new OdooConfigurationProvider(), new OdooConfigurationProvider()]);

        act.Should().Throw<ConnectorConfigurationDefinitionException>()
            .WithMessage("*claim source system 'odoo'*");
    }

    [Fact]
    public void AProviderWhoseIdentityDisagreesWithItsDefinition_IsRejected()
    {
        var act = () => new ConnectorConfigurationProviderResolver([new MismatchedProvider()]);

        // Otherwise it would resolve under one name while describing another.
        act.Should().Throw<ConnectorConfigurationDefinitionException>()
            .WithMessage("*but its definition describes*");
    }

    [Fact]
    public void AnAdapterMayHaveNoConfigurationProviderAtAll()
    {
        // Only Odoo registered; an adapter without a provider is a legitimate state, not an error.
        var resolver = new ConnectorConfigurationProviderResolver([new OdooConfigurationProvider()]);

        resolver.Supports("test-industrial").Should().BeFalse();
        resolver.TryResolve("test-industrial", out var provider).Should().BeFalse();
        provider.Should().BeNull();

        // Absence of a provider IS the signal — which is why no Configure capability flag exists.
        resolver.RegisteredIdentities.Should().BeEquivalentTo("odoo");
    }

    private sealed class MismatchedProvider : IConnectorConfigurationProvider
    {
        public string SourceSystem => "declared-identity";

        public ConnectorConfigurationDefinition Definition { get; } =
            ConnectorConfigurationDefinition.Create("a-different-identity", 1,
            [
                new ConnectorConfigurationField
                {
                    Key = "x", Label = "X", Type = ConnectorConfigurationFieldType.String,
                },
            ]);

        public IReadOnlyList<ConnectorConfigurationError> ValidateSemantics(
            ConnectorConfigurationDocument document,
            IReadOnlyList<ConnectorSecretFieldInput> secrets,
            ConnectorConfigurationValidationMode mode) => [];
    }
}
