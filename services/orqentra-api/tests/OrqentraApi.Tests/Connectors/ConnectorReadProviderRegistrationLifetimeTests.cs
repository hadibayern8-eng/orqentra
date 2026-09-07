using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using OrqentraApi.Connectors.Framework.Reads;

namespace OrqentraApi.Tests.Connectors;

/// <summary>
/// Phase C+1-B — proves the resolver LIFETIME directly, rather than only via the absence of a
/// crash.
///
/// At this phase there is no concrete <see cref="OrqentraApi.Connectors.Framework.Reads.IConnectorHistoryProvider"/>
/// or <see cref="OrqentraApi.Connectors.Framework.Reads.IConnectorDiscoveryReadProvider"/>
/// registered at all, so <c>ProductionCompositionTests.EveryRegisteredService_ResolvesFromARequestScope</c>
/// cannot yet exercise the captive-dependency failure a wrongly-singleton resolver would eventually
/// cause — there is nothing scoped in the (currently empty) provider set for it to capture. This
/// test asserts the registered <see cref="ServiceLifetime"/> directly, so the corrected lifetime
/// from the C+1 architecture-freeze review is pinned even before a concrete provider exists to make
/// the mistake observable at runtime.
/// </summary>
public sealed class ConnectorReadProviderRegistrationLifetimeTests
{
    [Fact]
    public void HistoryAndDiscoveryReadResolvers_AreRegisteredScoped_NotSingleton()
    {
        var services = new ServiceCollection();
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:Postgres"] =
                    "Host=127.0.0.1;Port=1;Database=orqentra_lifetime_test_never_dialled;" +
                    "Username=orqentra_api;Password=not-used;",
                ["Jwt:PublicKey"] = TestRsaKey.PublicKeyPem,
                ["Jwt:Issuer"] = "orqentra-iam-lifetime-test",
                ["Vault:Address"] = "http://127.0.0.1:1",
                ["Vault:EnvironmentSegment"] = "development",
            })
            .Build();

        services.AddOrqentraApiServices(configuration);

        var historyResolverDescriptor = services.Single(d => d.ServiceType == typeof(IConnectorHistoryProviderResolver));
        var discoveryResolverDescriptor = services.Single(d => d.ServiceType == typeof(IConnectorDiscoveryReadProviderResolver));

        historyResolverDescriptor.Lifetime.Should().Be(ServiceLifetime.Scoped,
            "a history-read provider performs a per-request tenant-scoped database read, so its " +
            "resolver must share IConnectorAdapterResolver's SCOPED lifetime, never " +
            "IConnectorConfigurationProviderResolver's singleton one — a singleton resolver would " +
            "capture a scoped provider's scoped dependencies the moment a real provider is added");

        discoveryResolverDescriptor.Lifetime.Should().Be(ServiceLifetime.Scoped,
            "same reasoning as the history-read resolver above");
    }

    [Fact]
    public void NoConcreteHistoryOrDiscoveryReadProvider_IsRegisteredYet()
    {
        // C+1-B is resolver infrastructure only. Registering a fake/placeholder Odoo provider here
        // merely to make the registry non-empty would misrepresent what has actually shipped —
        // the Odoo implementations belong to C+1-C1/C+1-C2, not this subphase.
        var services = new ServiceCollection();
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:Postgres"] =
                    "Host=127.0.0.1;Port=1;Database=orqentra_lifetime_test_never_dialled;" +
                    "Username=orqentra_api;Password=not-used;",
                ["Jwt:PublicKey"] = TestRsaKey.PublicKeyPem,
                ["Jwt:Issuer"] = "orqentra-iam-lifetime-test",
                ["Vault:Address"] = "http://127.0.0.1:1",
                ["Vault:EnvironmentSegment"] = "development",
            })
            .Build();

        services.AddOrqentraApiServices(configuration);

        services.Should().NotContain(d => d.ServiceType == typeof(IConnectorHistoryProvider));
        services.Should().NotContain(d => d.ServiceType == typeof(IConnectorDiscoveryReadProvider));
    }
}

/// <summary>A real RSA public key, generated once for tests that need a syntactically valid PEM.</summary>
internal static class TestRsaKey
{
    private static readonly System.Security.Cryptography.RSA Rsa =
        System.Security.Cryptography.RSA.Create(2048);

    public static readonly string PublicKeyPem = Rsa.ExportSubjectPublicKeyInfoPem();
}
