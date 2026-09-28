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
                // The real host refuses to start without JWT verification configuration, so it
                // must be supplied even for a test that only inspects the service collection.
                builder.UseSetting("Jwt:PublicKey",
                    ApiWebApplicationFactory.TestPublicKeyPem);
                builder.UseSetting("Jwt:Issuer", ApiWebApplicationFactory.TestIssuer);
        builder.UseSetting("ConnectionStrings:Postgres", ApiWebApplicationFactory.UnusedTestConnectionString);
        // The ingest destination is required configuration with no repository default. It is
        // deliberately unroutable here: this host never dispatches a connector event.
        builder.UseSetting("Connectors:IngestBaseUrl", ApiWebApplicationFactory.UnusedTestIngestBaseUrl);
        ApiWebApplicationFactory.UseTestIamServiceToken(builder);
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
    public void PostgresSecretStore_TypeNoLongerExistsInTheApiAssembly()
    {
        // Phase D deleted the legacy store outright. Asserting on the TYPE NAME (rather than a
        // compile-time reference) is deliberate: it keeps failing if anyone reintroduces it.
        var apiAssembly = typeof(VaultSecretStore).Assembly;

        apiAssembly.GetTypes().Any(t => t.Name == "PostgresSecretStore")
            .Should().BeFalse("the legacy PostgreSQL secret store must not exist in the API assembly");
    }

    [Fact]
    public void NoSecretStoreImplementation_ReadsConnectorSecrets()
    {
        var apiAssembly = typeof(VaultSecretStore).Assembly;

        apiAssembly.GetTypes()
            .Where(t => typeof(ISecretStore).IsAssignableFrom(t) && !t.IsInterface)
            .Should().OnlyContain(t => t == typeof(VaultSecretStore),
                "VaultSecretStore must be the only ISecretStore implementation in the API");
    }

    [Fact]
    public void ISecretStore_HasExactlyOneRegistration_SoResolutionIsUnambiguous()
    {
        var services = CaptureRealHostServices();

        services.Count(d => d.ServiceType == typeof(ISecretStore))
            .Should().Be(1, "a duplicate ISecretStore registration would make the runtime store ambiguous");
    }

    [Fact]
    public void NoAesEncryptorTypeRemainsInTheApiAssembly()
    {
        // The AES crypto now lives only inside the standalone operator migration tool.
        var apiAssembly = typeof(VaultSecretStore).Assembly;
        var names = apiAssembly.GetTypes().Select(t => t.Name).ToList();

        names.Should().NotContain("AesGcmSecretEncryptor");
        names.Should().NotContain("ISecretEncryptor");
        names.Should().NotContain("SecretEncryptionOptions");
    }

    [Fact]
    public void ApiConfiguration_DoesNotBindAnyAesKeyForm()
    {
        // None of the three historically supported forms may be inspected by the API.
        var services = CaptureRealHostServices();

        services.Any(d => d.ServiceType.FullName is not null &&
                          d.ServiceType.FullName.Contains("SecretEncryptionOptions", StringComparison.Ordinal))
            .Should().BeFalse("no AES key configuration may be bound by the API host");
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
