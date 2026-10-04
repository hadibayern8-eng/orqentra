using System.Text.RegularExpressions;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using OrqentraApi.Connectors.Dynamics365BusinessCentral;
using OrqentraApi.Connectors.Framework;

namespace OrqentraApi.Tests.Connectors;

/// <summary>
/// AC-0 — structural guards for the registration catalog: it derives from the adapter registry and descriptors (no
/// controller list, no event-type strings, no normalization, no dynamic loading), and registration validation never
/// reads the catalog-only profile — so the catalog cannot change what <c>POST</c> / <c>PUT</c> accept.
/// </summary>
public sealed class ConnectorTypeCatalogStructureTests(ApiWebApplicationFactory factory) : IClassFixture<ApiWebApplicationFactory>
{
    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, "migrations", "postgresql")))
            dir = dir.Parent;
        dir.Should().NotBeNull();
        return dir!.FullName;
    }

    private static string Source(params string[] relative)
        => File.ReadAllText(Path.Combine([RepoRoot(), "services", "orqentra-api", "src", "OrqentraApi", .. relative]));

    private static readonly string[] CatalogPath =
    [
        Path.Combine("Controllers", "ConnectorTypesController.cs"),
        Path.Combine("Connectors", "ConnectorTypeCatalog.cs"),
        Path.Combine("Connectors", "Dto", "ConnectorTypeResponse.cs"),
    ];

    [Fact]
    public void TheCatalogPath_NamesNoAdapter_AndNoEventType()
    {
        foreach (var file in CatalogPath)
        {
            var text = Source(file);
            text.Should().NotContain("\"odoo\"", file).And.NotContain("dynamics365", file).And.NotContain("\"sap\"", file);
            Regex.IsMatch(text, "\"[a-z]+(_[a-z]+)+_(created|confirmed|cancelled|upserted|snapshot|changed)\"")
                .Should().BeFalse($"{file} must not carry event-type identifiers");
        }
    }

    [Fact]
    public void TheCatalogPath_NeverNormalizesOrLoadsBySourceSystem()
    {
        foreach (var file in CatalogPath)
        {
            var text = Source(file);
            text.Should().NotContainAny([".ToLower", ".ToUpper", ".Trim(", "Type.GetType", "Assembly.Load", "Activator.CreateInstance"], file);
        }
    }

    [Fact]
    public void RegistrationValidation_NeverReadsTheCatalogProfile()
    {
        Source("Connectors", "ConnectorService.cs").Should().NotContain("RegistrationProfile",
            "POST / PUT acceptance stays the descriptor's alone; the profile only says what to offer");
    }

    [Fact]
    public void OdooDescriptorAcceptance_IsUnchanged_ByTheProfile()
    {
        var descriptor = OdooDescriptor();
        descriptor.SupportedAuthMethods.Should().BeNull("unconstrained, exactly as before AC-0");
        descriptor.SupportedTransportModes.Should().BeNull("unconstrained, exactly as before AC-0");
        descriptor.RegistrationProfile!.AuthMethods.Should().Equal("api_key");
        descriptor.RegistrationProfile.TransportModes.Should().Equal("polling");
    }

    [Fact]
    public void EveryProductionProfile_IsConsistentWithItsDescriptor()
    {
        foreach (var descriptor in new[] { OdooDescriptor(), BusinessCentralDescriptor() })
        {
            descriptor.RegistrationProfile.Should().NotBeNull(descriptor.SourceSystem);
            descriptor.RegistrationProfile!.AssertConsistentWith(descriptor);
        }
    }

    [Fact]
    public void AnInconsistentProfile_IsRefused()
    {
        var bc = BusinessCentralDescriptor();
        var bad = bc.RegistrationProfile! with { AuthMethods = ["api_key"] };
        FluentActions.Invoking(() => bad.AssertConsistentWith(bc)).Should().Throw<ConnectorAdapterRegistrationException>();
        var missing = bc.RegistrationProfile! with { InitialEventTypes = new HashSet<string> { BusinessCentralEventTypes.Required.First() } };
        FluentActions.Invoking(() => missing.AssertConsistentWith(bc)).Should().Throw<ConnectorAdapterRegistrationException>();
    }

    private ConnectorAdapterDescriptor OdooDescriptor() => Descriptor("odoo");

    private ConnectorAdapterDescriptor BusinessCentralDescriptor() => Descriptor("dynamics365_business_central");

    /// <summary>The REAL adapter's descriptor, resolved through the production adapter registry of the test host.</summary>
    private ConnectorAdapterDescriptor Descriptor(string sourceSystem)
    {
        using var scope = factory.Services.CreateScope();
        var resolver = scope.ServiceProvider.GetRequiredService<IConnectorAdapterResolver>();
        resolver.TryResolve(sourceSystem, out var adapter).Should().BeTrue(sourceSystem);
        return adapter!.Descriptor;
    }
}
