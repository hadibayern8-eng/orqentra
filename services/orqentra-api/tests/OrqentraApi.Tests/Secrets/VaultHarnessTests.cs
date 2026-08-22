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

    /// <summary>
    /// THE FIELD-CLEAR PROOF, against a real Vault server under the restricted runtime policy.
    ///
    /// D3A reasoned from documented KV v2 semantics that a merge-patch null removes one field. That
    /// was the single load-bearing assumption in the design that had not been measured, and it
    /// matters because the runtime policy grants NO delete capability — if this did not work, there
    /// would be no way to clear a secret field at all without broadening Vault privileges.
    /// </summary>
    [RequiresVaultTestServerFact]
    public async Task ClearingOneField_RemovesOnlyThatField_WithNoDeleteCapability()
    {
        var store = BuildRealStore();
        var reference = CredentialReference.Create("development", Guid.NewGuid(), Guid.NewGuid());

        await store.StoreSecretAsync(reference, "secret_a", "value-a");
        await store.StoreSecretAsync(reference, "secret_b", "value-b");

        (await store.GetConfiguredSecretKeysAsync(reference))
            .Should().BeEquivalentTo(["secret_a", "secret_b"], "the fixture must exist first");

        await store.ApplySecretChangesAsync(reference, [SecretFieldChange.Clear("secret_a")]);

        var remaining = await store.GetConfiguredSecretKeysAsync(reference);
        remaining.Should().BeEquivalentTo(["secret_b"],
            "a merge-patch null removes exactly one key");
        (await store.GetSecretAsync(reference, "secret_a")).Should().BeNull();
        (await store.GetSecretAsync(reference, "secret_b")).Should().Be("value-b",
            "the sibling field must be byte-identical afterwards");
    }

    /// <summary>
    /// One request, one Vault patch: Sets and Clears applied together, atomically.
    /// </summary>
    [RequiresVaultTestServerFact]
    public async Task BatchSetAndClear_AppliesAsOneAtomicPatch()
    {
        var store = BuildRealStore();
        var reference = CredentialReference.Create("development", Guid.NewGuid(), Guid.NewGuid());

        await store.StoreSecretAsync(reference, "secret_a", "old-a");
        await store.StoreSecretAsync(reference, "optional_c", "to-be-cleared");

        await store.ApplySecretChangesAsync(reference,
        [
            SecretFieldChange.Set("secret_a", "new-a"),
            SecretFieldChange.Set("secret_b", "new-b"),
            SecretFieldChange.Clear("optional_c"),
        ]);

        (await store.GetConfiguredSecretKeysAsync(reference))
            .Should().BeEquivalentTo(["secret_a", "secret_b"]);
        (await store.GetSecretAsync(reference, "secret_a")).Should().Be("new-a");
        (await store.GetSecretAsync(reference, "secret_b")).Should().Be("new-b");
    }

    /// <summary>
    /// A clear-only batch against a path that holds nothing must NOT create a document of nulls —
    /// the field is already absent, which is the requested end state.
    /// </summary>
    [RequiresVaultTestServerFact]
    public async Task ClearOnlyBatch_OnAnAbsentPath_WritesNothing()
    {
        var store = BuildRealStore();
        var reference = CredentialReference.Create("development", Guid.NewGuid(), Guid.NewGuid());

        await store.ApplySecretChangesAsync(reference, [SecretFieldChange.Clear("never_existed")]);

        (await store.GetConfiguredSecretKeysAsync(reference)).Should().BeEmpty(
            "clearing an absent field is already satisfied; persisting a null would invent a field");
    }

    /// <summary>
    /// The runtime policy must still grant no delete capability. Proven directly against Vault
    /// rather than inferred from the policy file, and asserted here so a future policy change that
    /// quietly added delete would fail this suite.
    /// </summary>
    [RequiresVaultTestServerFact]
    public async Task RuntimePolicy_StillGrantsNoDeleteCapability()
    {
        var store = BuildRealStore();
        var reference = CredentialReference.Create("development", Guid.NewGuid(), Guid.NewGuid());
        await store.StoreSecretAsync(reference, "api_key", "value");

        // IVaultClient no longer exposes delete at all, so this reaches for the capability the only
        // way left: asking Vault's HTTP API directly with the same restricted token.
        using var http = new HttpClient { BaseAddress = new Uri(VaultHarnessEnvironment.Address!) };
        http.DefaultRequestHeaders.Add("X-Vault-Token",
            Environment.GetEnvironmentVariable("ORQENTRA_VAULT_TEST_TOKEN"));

        var response = await http.DeleteAsync($"/v1/secret/data/{reference.VaultPath}");

        response.IsSuccessStatusCode.Should().BeFalse(
            "the runtime token's policy must grant no delete capability");
        ((int)response.StatusCode).Should().Be(403,
            "a missing capability is a permission denial, not a not-found");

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
