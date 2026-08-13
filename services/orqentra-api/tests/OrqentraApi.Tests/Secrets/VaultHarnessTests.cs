using FluentAssertions;
using Microsoft.Extensions.Options;
using OrqentraApi.Secrets;

namespace OrqentraApi.Tests.Secrets;

/// <summary>
/// Real-Vault harness for the Phase A abstraction. Connects to an actual disposable Vault server
/// (never the application's own dev-mode container in an automated/shared way — point this at a
/// throwaway instance) using the real <see cref="VaultSharpClient"/> and <see cref="VaultSecretStore"/>.
///
/// Skipped entirely unless ORQENTRA_VAULT_TEST_ADDR and ORQENTRA_VAULT_TEST_TOKEN are set. The
/// token is expected to be issued under a restrictive orqentra-api-* policy (create/read/update
/// only, no delete) — exactly as infra/docker/vault/bootstrap-dev.ps1 provisions it — so the
/// delete-denial test below proves real Vault enforcement, not just the fake's default.
/// </summary>
public sealed class VaultHarnessTests
{
    private static VaultSecretStore BuildRealStore()
    {
        // Defense in depth: refuse if pointed at the durable local-development Vault.
        PersistentVaultGuard.EnsureNotPersistent(VaultHarnessEnvironment.Address);
        var tokenProvider = new EnvironmentVariableVaultTokenProvider("ORQENTRA_VAULT_TEST_TOKEN");
        var options = Options.Create(new VaultClientOptions
        {
            Address      = VaultHarnessEnvironment.Address!,
            AuthMode     = VaultAuthMode.EnvironmentToken,
            KvMountPoint = "secret",
        });
        var vaultClient = new VaultSharpClient(options, tokenProvider, new SingleHttpClientFactory());
        return new VaultSecretStore(vaultClient);
    }

    [RequiresVaultTestServerFact]
    public async Task StoreAndGet_RoundTrips_AgainstRealVault()
    {
        var store = BuildRealStore();
        var reference = CredentialReference.Create(
            "development", Guid.NewGuid(), Guid.NewGuid());

        await store.StoreSecretAsync(reference, "api_key", "harness-test-value");

        (await store.GetSecretAsync(reference, "api_key")).Should().Be("harness-test-value");
        (await store.HasSecretAsync(reference, "api_key")).Should().BeTrue();
    }

    [RequiresVaultTestServerFact]
    public async Task DifferentReferences_AreIsolated_AgainstRealVault()
    {
        var store = BuildRealStore();
        var refA  = CredentialReference.Create("development", Guid.NewGuid(), Guid.NewGuid());
        var refB  = CredentialReference.Create("development", Guid.NewGuid(), Guid.NewGuid());

        await store.StoreSecretAsync(refA, "api_key", "value-for-a");

        (await store.GetSecretAsync(refB, "api_key")).Should().BeNull();
    }

    [RequiresVaultTestServerFact]
    public async Task DeleteSecret_IsDeniedByRealVaultPolicy()
    {
        var store = BuildRealStore();
        var reference = CredentialReference.Create("development", Guid.NewGuid(), Guid.NewGuid());
        await store.StoreSecretAsync(reference, "api_key", "value");

        Func<Task> act = () => store.DeleteSecretAsync(reference, "api_key");

        await act.Should().ThrowAsync<VaultSecretStoreException>(
            "the test token's policy must grant no delete capability, mirroring the Phase A runtime policy");

        (await store.HasSecretAsync(reference, "api_key")).Should().BeTrue(
            "a denied delete must not have partially applied");
    }

    // Mirrors a real IHttpClientFactory: a fresh HttpClient per call. VaultSharp configures the
    // client (BaseAddress etc.) on first use, so handing back a client a prior VaultClient already
    // used would throw "This instance has already started one or more requests."
    private sealed class SingleHttpClientFactory : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new();
    }
}
