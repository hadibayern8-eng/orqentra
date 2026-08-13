using FluentAssertions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using OrqentraApi.Secrets;

namespace OrqentraApi.Tests.Migration;

/// <summary>
/// Guards the Phase B invariant: the runtime <see cref="ISecretStore"/> is still
/// <see cref="PostgresSecretStore"/>. <see cref="VaultSecretStore"/> is built and registered as
/// itself, but is NOT the runtime secret store until the (separate, later) Phase C DI cutover.
///
/// Inspects the real API host's service collection (not the in-memory test double factory).
/// </summary>
public sealed class RuntimeSecretStoreRegistrationTests
{
    [Fact]
    public void RuntimeISecretStore_IsPostgresSecretStore_NotVault()
    {
        ServiceDescriptor? secretStoreDescriptor = null;
        var vaultBoundAsSecretStore = false;
        var vaultRegisteredAsItself = false;

        using var factory = new WebApplicationFactory<Program>()
            .WithWebHostBuilder(builder =>
            {
                builder.UseEnvironment("Development");
                builder.ConfigureServices(services =>
                {
                    secretStoreDescriptor =
                        services.LastOrDefault(d => d.ServiceType == typeof(ISecretStore));
                    vaultBoundAsSecretStore = services.Any(d =>
                        d.ServiceType == typeof(ISecretStore) &&
                        d.ImplementationType == typeof(VaultSecretStore));
                    vaultRegisteredAsItself =
                        services.Any(d => d.ServiceType == typeof(VaultSecretStore));
                });
            });

        _ = factory.Services; // trigger host build so the ConfigureServices callback runs

        secretStoreDescriptor.Should().NotBeNull();
        secretStoreDescriptor!.ImplementationType.Should().Be(
            typeof(PostgresSecretStore),
            "the runtime ISecretStore must remain PostgresSecretStore throughout Phase B");
        vaultBoundAsSecretStore.Should().BeFalse(
            "VaultSecretStore must NOT be bound as the runtime ISecretStore in Phase B");
        vaultRegisteredAsItself.Should().BeTrue(
            "VaultSecretStore is registered as itself (built and testable, not yet cut over)");
    }
}
