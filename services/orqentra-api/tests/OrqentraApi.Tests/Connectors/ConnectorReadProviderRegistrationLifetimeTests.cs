using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using OrqentraApi.Connectors.Framework.Reads;

namespace OrqentraApi.Tests.Connectors;

/// <summary>
/// Phase C+1-B introduced this suite to prove the resolver LIFETIME directly, rather than only via
/// the absence of a crash — at that phase there was no concrete
/// <see cref="OrqentraApi.Connectors.Framework.Reads.IConnectorHistoryProvider"/> or
/// <see cref="OrqentraApi.Connectors.Framework.Reads.IConnectorDiscoveryReadProvider"/> registered
/// at all, so <c>ProductionCompositionTests.EveryRegisteredService_ResolvesFromARequestScope</c>
/// could not yet exercise the captive-dependency failure a wrongly-singleton resolver would
/// eventually cause. Phase C+1-C1 added the first concrete provider (Odoo history, scoped); Phase
/// C+1-C2 adds the second (Odoo discovery read, scoped) — this suite continues to pin both the
/// resolver lifetime and each concrete provider's lifetime as every new registration lands.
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
    public void TheHistoryAndDiscoveryReadProviders_AreExactlyTheApprovedSet_AllScoped()
    {
        // C+1-C1 added the first concrete provider (Odoo history), scoped. C+1-C2 added the second (Odoo
        // discovery read), also scoped. Business Central S4 adds the third: its discovery read.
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

        var historyProviderDescriptors = services
            .Where(d => d.ServiceType == typeof(IConnectorHistoryProvider))
            .ToList();

        historyProviderDescriptors.Select(d => d.ImplementationType).Should().BeEquivalentTo(
            new[]
            {
                typeof(OrqentraApi.Connectors.Odoo.OdooConnectorHistoryProvider),
                typeof(OrqentraApi.Connectors.Dynamics365BusinessCentral.BusinessCentralConnectorHistoryProvider),
            },
            "one history provider per source system whose runs are persisted, never a duplicate");

        historyProviderDescriptors.Should().OnlyContain(d => d.Lifetime == ServiceLifetime.Scoped,
            "a history provider delegates to a scoped repository, so it must never be singleton");

        var discoveryProviderDescriptors = services
            .Where(d => d.ServiceType == typeof(IConnectorDiscoveryReadProvider))
            .ToList();

        discoveryProviderDescriptors.Select(d => d.ImplementationType).Should().BeEquivalentTo(
            new[]
            {
                typeof(OrqentraApi.Connectors.Odoo.OdooDiscoveryReadProvider),
                typeof(OrqentraApi.Connectors.Dynamics365BusinessCentral.BusinessCentralDiscoveryReadProvider),
            },
            "one discovery-read provider per source system that supports discovery reads, never a duplicate");

        discoveryProviderDescriptors.Should().OnlyContain(d => d.Lifetime == ServiceLifetime.Scoped,
            "a discovery-read provider delegates to a scoped repository, so it must never be singleton");
    }
}

/// <summary>A real RSA public key, generated once for tests that need a syntactically valid PEM.</summary>
internal static class TestRsaKey
{
    private static readonly System.Security.Cryptography.RSA Rsa =
        System.Security.Cryptography.RSA.Create(2048);

    public static readonly string PublicKeyPem = Rsa.ExportSubjectPublicKeyInfoPem();
}
