using FluentAssertions;
using Microsoft.Extensions.Options;
using OrqentraApi.Secrets;

namespace OrqentraApi.Tests.Secrets;

/// <summary>
/// Phase D3C — compare-and-set fencing, measured against a REAL Vault under the exact restricted
/// runtime policy.
///
/// WHY THESE CANNOT BE DOUBLES
///
/// The recovery design rests entirely on what Vault actually does when two operations are bound to
/// the same version. A double models whatever its author imagined; only the server settles it. Every
/// claim the fencing argument makes is measured here:
///
///   * a correct compare-and-set applies, a stale one is refused and changes nothing
///   * two operations bound to the same version — EXACTLY ONE wins
///   * the loser can never apply afterwards, which is what makes releasing a marker safe
///   * a deleted latest version is still fenceable, and fencing does not resurrect its values
///   * coordination metadata is written in the SAME operation as the secrets, and never surfaces
///
/// No test here waits for anything. Elapsed time is not part of the safety argument.
///
/// Runs only against the disposable Vault harness; the durable local-development Vault is refused
/// outright by <see cref="PersistentVaultGuard"/>. Tokens are never echoed.
/// </summary>
public sealed class VaultFencingHarnessTests
{
    private static VaultSecretStore BuildRealStore()
    {
        PersistentVaultGuard.EnsureNotPersistent(VaultHarnessEnvironment.Address);
        var tokenProvider = new EnvironmentVariableVaultTokenProvider("ORQENTRA_VAULT_TEST_TOKEN");
        var options = Options.Create(new VaultClientOptions
        {
            Address      = VaultHarnessEnvironment.Address!,
            AuthMode     = VaultAuthMode.EnvironmentToken,
            KvMountPoint = "secret",
        });
        return new VaultSecretStore(new VaultSharpClient(options, tokenProvider, new PerCallHttpClientFactory()));
    }

    private static CredentialReference FreshReference() =>
        CredentialReference.Create("development", Guid.NewGuid(), Guid.NewGuid());

    // ── Baseline and CAS ──────────────────────────────────────────────────────

    [RequiresVaultTestServerFact]
    public async Task CompareAndSet_AppliesOnceAndDefinitivelyRefusesTheStaleRepeat()
    {
        var store = BuildRealStore();
        var r = FreshReference();

        var absent = await store.ReadMutationBaselineAsync(r);
        absent.State.Should().Be(ConnectorSecretPathState.NeverExisted);
        absent.Version.Should().Be(0, "a never-existing path binds mutations to create-only cas=0");

        await store.ApplyConditionalSecretChangesAsync(
            r, absent, [SecretFieldChange.Set("secret_a", "v1")], "mutation:first");

        var afterCreate = await store.ReadMutationBaselineAsync(r);
        afterCreate.State.Should().Be(ConnectorSecretPathState.Active);
        afterCreate.Version.Should().Be(1);

        // Replaying against the now-stale baseline is exactly what a delayed request would do.
        var stale = async () => await store.ApplyConditionalSecretChangesAsync(
            r, absent, [SecretFieldChange.Set("secret_a", "v2")], "mutation:replay");

        (await stale.Should().ThrowAsync<SecretMutationException>())
            .Which.IsVersionConflict.Should().BeTrue(
                "a CAS mismatch is DEFINITE evidence that nothing was applied — recovery reads it " +
                "as proof, so it must not be lumped in with an unknown outcome");

        (await store.GetSecretAsync(r, "secret_a")).Should().Be("v1",
            "the refused request must not have changed the value");
    }

    /// <summary>
    /// THE FENCE RACE. Two operations bound to the same version; exactly one wins, and the loser can
    /// never apply. This is the whole correctness argument for recovery.
    /// </summary>
    [RequiresVaultTestServerFact]
    public async Task TwoOperationsBoundToTheSameVersion_ExactlyOneWins_AndTheLoserIsPermanentlyDead()
    {
        var store = BuildRealStore();
        var r = FreshReference();
        await store.ApplyConditionalSecretChangesAsync(
            r, ConnectorSecretMutationBaseline.NeverExisted(),
            [SecretFieldChange.Set("secret_a", "seed")], "mutation:seed");

        var baseline = await store.ReadMutationBaselineAsync(r);

        // A delayed mutation and a recovery fence, both bound to the same version.
        var outcomes = await Task.WhenAll(
            Capture(store.ApplyConditionalSecretChangesAsync(
                r, baseline, [SecretFieldChange.Set("secret_a", "from-mutation")], "mutation:X")),
            Capture(store.FenceAsync(r, baseline, "fence:X")));

        outcomes.Count(o => o is null).Should().Be(1, "exactly one CAS operation may win");
        outcomes.Count(o => o is not null && o.IsVersionConflict).Should().Be(1,
            "and the loser must be told definitively that it applied nothing");

        (await store.ReadMutationBaselineAsync(r)).Version.Should().Be(baseline.Version + 1,
            "one write happened, not two");

        // Whatever lost can never apply now — the version has moved past what it is bound to.
        var late = async () => await store.FenceAsync(r, baseline, "fence:late");
        (await late.Should().ThrowAsync<SecretMutationException>())
            .Which.IsVersionConflict.Should().BeTrue(
                "this is what lets recovery release the marker with no reliance on elapsed time");
    }

    // ── Deleted latest version ────────────────────────────────────────────────

    /// <summary>
    /// A soft-deleted latest version is the case a data-derived baseline gets wrong: DATA reads 404
    /// while metadata still reports the version, so only cas=V is accepted. It must still be
    /// fenceable, and fencing must not resurrect the removed values.
    /// </summary>
    [RequiresVaultTestServerFact]
    public async Task ADeletedLatestVersion_IsStillFenceable_AndDoesNotResurrectValues()
    {
        var rootToken = Environment.GetEnvironmentVariable("ORQENTRA_VAULT_TEST_ROOT_TOKEN");
        if (string.IsNullOrWhiteSpace(rootToken))
            return;   // the delete requires an administrative token the runtime policy denies

        var store = BuildRealStore();
        var r = FreshReference();
        await store.ApplyConditionalSecretChangesAsync(
            r, ConnectorSecretMutationBaseline.NeverExisted(),
            [SecretFieldChange.Set("secret_a", "live")], "mutation:seed");

        var path = $"orqentra/{r.Environment}/organizations/{r.OrganizationId}/connectors/{r.ConnectorId}";
        using var http = new HttpClient { BaseAddress = new Uri(VaultHarnessEnvironment.Address!) };
        http.DefaultRequestHeaders.Add("X-Vault-Token", rootToken);
        (await http.DeleteAsync($"/v1/secret/data/{path}")).IsSuccessStatusCode
            .Should().BeTrue("the fixture needs a genuinely soft-deleted latest version");

        var baseline = await store.ReadMutationBaselineAsync(r);
        baseline.State.Should().Be(ConnectorSecretPathState.SoftDeleted,
            "metadata still reports the version even though a DATA read now returns 404 — which is " +
            "exactly why the baseline is taken from metadata");
        baseline.Version.Should().BeGreaterThan(0);

        await store.FenceAsync(r, baseline, "fence:deleted");

        (await store.GetConfiguredSecretKeysAsync(r)).Should().BeEmpty(
            "the fence writes only coordination metadata, and must not resurrect the deleted secret");
        (await store.ReadMutationBaselineAsync(r)).Version.Should().Be(baseline.Version + 1);
    }

    // ── Coordination metadata ─────────────────────────────────────────────────

    [RequiresVaultTestServerFact]
    public async Task CoordinationMetadata_IsAtomicWithTheSecretsAndInvisibleToCallers()
    {
        var store = BuildRealStore();
        var r = FreshReference();

        await store.ApplyConditionalSecretChangesAsync(
            r, ConnectorSecretMutationBaseline.NeverExisted(),
            [SecretFieldChange.Set("secret_a", "a"), SecretFieldChange.Set("secret_b", "b")],
            "mutation:atomic-check");

        // ONE Vault version for the whole thing: the token needed no second write, which is what
        // removes the window where secrets changed but nothing records which mutation did it.
        (await store.ReadMutationBaselineAsync(r)).Version.Should().Be(1);

        (await store.ReadCoordinationTokenAsync(r)).Should().Be("mutation:atomic-check");

        var keys = await store.GetConfiguredSecretKeysAsync(r);
        keys.Should().BeEquivalentTo(["secret_a", "secret_b"]);
        keys.Should().NotContain(ReservedSecretKeys.CoordinationKey);

        var reserved = async () => await store.GetSecretAsync(r, ReservedSecretKeys.CoordinationKey);
        await reserved.Should().ThrowAsync<ArgumentException>(
            "the ordinary secret API must not reach Orqentra coordination state");
    }

    [RequiresVaultTestServerFact]
    public async Task ClearRemovesOneFieldAndLeavesTheCoordinationTokenIntact()
    {
        var store = BuildRealStore();
        var r = FreshReference();

        await store.ApplyConditionalSecretChangesAsync(
            r, ConnectorSecretMutationBaseline.NeverExisted(),
            [SecretFieldChange.Set("secret_a", "a"), SecretFieldChange.Set("secret_b", "b")],
            "mutation:one");

        var baseline = await store.ReadMutationBaselineAsync(r);
        await store.ApplyConditionalSecretChangesAsync(
            r, baseline, [SecretFieldChange.Clear("secret_a")], "mutation:two");

        (await store.GetConfiguredSecretKeysAsync(r)).Should().BeEquivalentTo(["secret_b"],
            "merge-patch null removes exactly one field");
        (await store.GetSecretAsync(r, "secret_b")).Should().Be("b");
        (await store.ReadCoordinationTokenAsync(r)).Should().Be("mutation:two");
    }

    // ── helpers ───────────────────────────────────────────────────────────────

    private static async Task<SecretMutationException?> Capture(Task t)
    {
        try { await t; return null; }
        catch (SecretMutationException ex) { return ex; }
    }

    /// <summary>
    /// A fresh HttpClient per call. VaultSharp configures the client on first use, so handing back
    /// one a previous VaultClient already used throws.
    /// </summary>
    private sealed class PerCallHttpClientFactory : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new();
    }
}
