using FluentAssertions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using OrqentraApi.Secrets;

namespace OrqentraApi.Tests.Migration;

/// <summary>
/// Guards the Phase C invariant (inverted from the Phase B guard): the runtime
/// <see cref="ISecretStore"/> is now <see cref="VaultSecretStore"/>.
///
/// <see cref="PostgresSecretStore"/> is retained as a CONCRETE registration only — the one-time
/// migration utility and Phase D legacy verification still need it — but it must never be the
/// runtime <see cref="ISecretStore"/> again, and there must be no fallback from Vault to it.
///
/// Inspects the real API host's service collection (not the in-memory test double factory).
/// </summary>
public sealed class RuntimeSecretStoreRegistrationTests
{
    private static List<ServiceDescriptor> CaptureRealHostServices()
    {
        List<ServiceDescriptor> captured = [];

        using var factory = new WebApplicationFactory<Program>()
            .WithWebHostBuilder(builder =>
            {
                builder.UseEnvironment("Development");
                builder.ConfigureServices(services => captured = [.. services]);
            });

        _ = factory.Services; // trigger host build so the ConfigureServices callback runs
        return captured;
    }

    [Fact]
    public void RuntimeISecretStore_IsVaultSecretStore_NotPostgres()
    {
        var services = CaptureRealHostServices();

        var secretStoreDescriptor = services.LastOrDefault(d => d.ServiceType == typeof(ISecretStore));

        secretStoreDescriptor.Should().NotBeNull();
        secretStoreDescriptor!.ImplementationType.Should().Be(
            typeof(VaultSecretStore),
            "the runtime ISecretStore must be the Vault-backed store after the Phase C cutover");
    }

    [Fact]
    public void PostgresSecretStore_IsNotBoundAsRuntimeISecretStore()
    {
        var services = CaptureRealHostServices();

        services.Any(d =>
                d.ServiceType == typeof(ISecretStore) &&
                d.ImplementationType == typeof(PostgresSecretStore))
            .Should().BeFalse(
                "PostgresSecretStore must never be resolvable as the runtime ISecretStore after Phase C — " +
                "there is no fallback from Vault to the legacy store");
    }

    [Fact]
    public void ISecretStore_HasExactlyOneRegistration_SoResolutionIsUnambiguous()
    {
        var services = CaptureRealHostServices();

        services.Count(d => d.ServiceType == typeof(ISecretStore))
            .Should().Be(1, "a duplicate ISecretStore registration would make the runtime store ambiguous");
    }

    [Fact]
    public void PostgresSecretStore_IsStillRegisteredAsConcreteType_ForMigrationAndPhaseD()
    {
        var services = CaptureRealHostServices();

        services.Any(d => d.ServiceType == typeof(PostgresSecretStore))
            .Should().BeTrue(
                "the legacy store is retained as a concrete registration for migration tooling and " +
                "Phase D verification — Phase C only removes it from the runtime ISecretStore binding");
    }

    [Fact]
    public void VaultDependencies_AreRegistered_SoTheRuntimeStoreCanResolve()
    {
        var services = CaptureRealHostServices();

        services.Any(d => d.ServiceType == typeof(IVaultClient))
            .Should().BeTrue("VaultSecretStore depends on IVaultClient");
        services.Any(d => d.ServiceType == typeof(IVaultTokenProvider))
            .Should().BeTrue("the Vault client obtains its token through IVaultTokenProvider");
        services.Any(d => d.ServiceType == typeof(VaultSecretStore))
            .Should().BeTrue("VaultSecretStore is also resolvable as its concrete type");
    }
}
