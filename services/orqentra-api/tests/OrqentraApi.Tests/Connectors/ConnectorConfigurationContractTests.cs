using System.Reflection;
using FluentAssertions;
using OrqentraApi.Connectors.Framework.Configuration;
using OrqentraApi.Connectors.Odoo;

namespace OrqentraApi.Tests.Connectors;

/// <summary>
/// Phase D1 — structural guarantees of the configuration contracts.
///
/// These protect properties a behavioural test cannot: that a definition never becomes a tenant
/// resource, that no read contract can carry a secret value, and that describing a schema needs
/// neither Vault nor a database. Each is a property a future change could quietly violate while
/// every functional test still passed.
/// </summary>
public sealed class ConnectorConfigurationContractTests
{
    private static IEnumerable<Type> ConfigurationTypes =>
        typeof(IConnectorConfigurationProvider).Assembly
            .GetTypes()
            .Where(t => t.Namespace == "OrqentraApi.Connectors.Framework.Configuration" && t.IsPublic);

    // ── Definitions describe a TYPE, never a tenant resource ──────────────────────────────────

    [Theory]
    [InlineData("OrganizationId")]
    [InlineData("ConnectorId")]
    [InlineData("CredentialRef")]
    [InlineData("CurrentValues")]
    [InlineData("HealthStatus")]
    [InlineData("Enabled")]
    public void ConfigurationDefinitionTypes_CarryNoTenantOrInstanceState(string forbidden)
    {
        var definitionTypes = new[]
        {
            typeof(ConnectorConfigurationDefinition),
            typeof(ConnectorConfigurationField),
            typeof(ConnectorConfigurationConstraints),
        };

        var offenders = definitionTypes
            .SelectMany(t => t.GetProperties(BindingFlags.Public | BindingFlags.Instance)
                .Where(p => p.Name.Contains(forbidden, StringComparison.OrdinalIgnoreCase))
                .Select(p => $"{t.Name}.{p.Name}"))
            .ToList();

        offenders.Should().BeEmpty(
            "a configuration definition describes a connector TYPE — one object shared by every " +
            "tenant and every connector instance — so tenant state on it would be shared across tenants");
    }

    [Fact]
    public void TheProviderContract_ExposesNoTenantIdentity()
    {
        var members = typeof(IConnectorConfigurationProvider)
            .GetMembers(BindingFlags.Public | BindingFlags.Instance)
            .Select(m => m.Name)
            .ToList();

        members.Should().NotContain(n => n.Contains("Organization", StringComparison.OrdinalIgnoreCase));
        members.Should().NotContain(n => n.Contains("ConnectorId", StringComparison.OrdinalIgnoreCase));
        members.Should().NotContain(n => n.Contains("Credential", StringComparison.OrdinalIgnoreCase));
    }

    // ── Secret safety ─────────────────────────────────────────────────────────────────────────

    [Fact]
    public void SecretReadState_HasNoValueProperty_AndCannotEverGainOne()
    {
        var properties = typeof(ConnectorSecretFieldState)
            .GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Select(p => p.Name)
            .ToList();

        // Exactly these two. A caller learns THAT a credential exists, never what it is.
        properties.Should().BeEquivalentTo("Key", "Configured");
        properties.Should().NotContain(n => n.Contains("Value", StringComparison.OrdinalIgnoreCase));
        properties.Should().NotContain(n => n.Contains("Secret", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void SecretValue_ExistsOnlyOnTheWriteContract()
    {
        // Write side may carry a new credential inward...
        typeof(ConnectorSecretFieldInput).GetProperty("Value").Should().NotBeNull();

        // ...but no read-shaped configuration type may.
        var readTypes = new[]
        {
            typeof(ConnectorSecretFieldState),
            typeof(ConnectorConfigurationDefinition),
            typeof(ConnectorConfigurationField),
        };

        foreach (var type in readTypes)
        {
            type.GetProperties(BindingFlags.Public | BindingFlags.Instance)
                .Should().NotContain(p => p.Name == "Value",
                    $"{type.Name} is read-facing and must not carry a secret value");
        }
    }

    [Fact]
    public void SecretFieldInput_NeverRendersItsValue()
    {
        var input = ConnectorSecretFieldInput.Set("api_key", "super-secret-not-a-real-key");

        // An accidental string interpolation into a log line must not leak the credential.
        input.ToString().Should().NotContain("super-secret-not-a-real-key");
        input.ToString().Should().Contain("api_key").And.Contain("Set");
    }

    [Fact]
    public void ADefinitionCannotDeclareAPlaintextSecretDefault()
    {
        var act = () => ConnectorConfigurationDefinition.Create("test", 1,
        [
            new ConnectorConfigurationField
            {
                Key = "token",
                Label = "Token",
                Type = ConnectorConfigurationFieldType.String,
                Secret = true,
                Default = ConnectorConfigurationValue.FromString("a-plaintext-credential"),
            },
        ]);

        // Definitions are public metadata; a secret default would be a credential inside it.
        act.Should().Throw<ConnectorConfigurationDefinitionException>()
            .WithMessage("*secret*default*");
    }

    // ── Describing a schema requires no infrastructure ────────────────────────────────────────

    [Fact]
    public void SchemaDiscovery_NeedsNoVaultNoDatabaseAndNoHttp()
    {
        // The Odoo provider is constructed with NOTHING. If describing a schema ever needed a
        // secret store or a repository, this would not compile.
        var provider = new OdooConfigurationProvider();

        provider.Definition.Should().NotBeNull();
        provider.Definition.Fields.Should().NotBeEmpty();

        var constructorDependencies = typeof(OdooConfigurationProvider)
            .GetConstructors()
            .SelectMany(c => c.GetParameters())
            .Select(p => p.ParameterType.Name)
            .ToList();

        constructorDependencies.Should().BeEmpty(
            "answering \"what does this adapter need configured?\" is a question with no tenant, " +
            "no credential and no database in it");
    }

    [Fact]
    public void ConfigurationFrameworkSurface_ReferencesNoSecretStoreOrRepository()
    {
        var forbidden = new[] { "ISecretStore", "IConnectorRepository", "ConnectorRecord", "IVaultClient" };
        var offenders = new List<string>();

        foreach (var type in ConfigurationTypes)
        {
            var referenced = type
                .GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly)
                .SelectMany(m => m.GetParameters().Select(p => p.ParameterType).Append(m.ReturnType))
                .Concat(type.GetProperties(BindingFlags.Public | BindingFlags.Instance).Select(p => p.PropertyType));

            offenders.AddRange(referenced
                .Where(rt => forbidden.Contains(rt.Name))
                .Select(rt => $"{type.Name} -> {rt.Name}"));
        }

        offenders.Should().BeEmpty(
            "the configuration framework describes and validates; it does not read tenant state");
    }

    // ── Definitions are immutable and safely shareable ────────────────────────────────────────

    [Fact]
    public void ADefinitionCannotBeMutatedByOneCallerAndAffectAnother()
    {
        var provider = new OdooConfigurationProvider();

        var first = provider.Definition;
        var second = provider.Definition;

        // Same shared instance (singleton metadata)...
        first.Should().BeSameAs(second);

        // ...therefore its collections must be read-only, or one caller could rewrite the schema
        // every other tenant sees.
        var act = () => ((IList<ConnectorConfigurationField>)first.Fields).Add(
            new ConnectorConfigurationField
            {
                Key = "injected", Label = "Injected", Type = ConnectorConfigurationFieldType.String,
            });

        act.Should().Throw<NotSupportedException>();

        var dictAct = () => ((IDictionary<string, ConnectorConfigurationField>)first.FieldsByKey)
            .Remove(OdooConfigurationProvider.Keys.Url);
        dictAct.Should().Throw<NotSupportedException>();

        provider.Definition.Fields.Should().HaveCount(second.Fields.Count);
    }

    // ── Definition self-validation ────────────────────────────────────────────────────────────

    [Fact]
    public void DuplicateFieldKeys_FailDeterministically()
    {
        var act = () => ConnectorConfigurationDefinition.Create("test", 1,
        [
            new ConnectorConfigurationField { Key = "a", Label = "A", Type = ConnectorConfigurationFieldType.String },
            new ConnectorConfigurationField { Key = "a", Label = "A again", Type = ConnectorConfigurationFieldType.String },
        ]);

        act.Should().Throw<ConnectorConfigurationDefinitionException>().WithMessage("*Duplicate*'a'*");
    }

    [Fact]
    public void AnEnumFieldWithoutAllowedValues_IsRejected()
    {
        var act = () => ConnectorConfigurationDefinition.Create("test", 1,
        [
            new ConnectorConfigurationField { Key = "mode", Label = "Mode", Type = ConnectorConfigurationFieldType.Enum },
        ]);

        act.Should().Throw<ConnectorConfigurationDefinitionException>()
            .WithMessage("*no allowed values*");
    }

    [Fact]
    public void AllowedValuesOnANonEnumField_AreRejected()
    {
        var act = () => ConnectorConfigurationDefinition.Create("test", 1,
        [
            new ConnectorConfigurationField
            {
                Key = "name", Label = "Name", Type = ConnectorConfigurationFieldType.String,
                AllowedValues = ["a", "b"],
            },
        ]);

        act.Should().Throw<ConnectorConfigurationDefinitionException>();
    }

    [Fact]
    public void AnEmptyFieldKey_IsRejectedRatherThanNormalized()
    {
        var act = () => ConnectorConfigurationDefinition.Create("test", 1,
        [
            new ConnectorConfigurationField { Key = "  ", Label = "Blank", Type = ConnectorConfigurationFieldType.String },
        ]);

        act.Should().Throw<ConnectorConfigurationDefinitionException>()
            .WithMessage("*empty key*");
    }

    // ── No Configure capability was introduced ────────────────────────────────────────────────

    [Fact]
    public void NoConfigureCapabilityFlagExists()
    {
        // Presence of a provider IS the signal that an adapter has configurable fields. A capability
        // flag would be a second truth source able to contradict it.
        Enum.GetNames<OrqentraApi.Connectors.Framework.ConnectorCapabilities>()
            .Should().NotContain(n => n.Contains("Config", StringComparison.OrdinalIgnoreCase));
    }
}
