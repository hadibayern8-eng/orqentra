using FluentAssertions;
using OrqentraApi.Secrets;

namespace OrqentraApi.Tests.Secrets;

/// <summary>
/// Unit tests for VaultSecretStore against a fake IVaultClient. No real Vault server involved —
/// these exercise field writes, reads, path isolation, failure propagation, and the denied-delete
/// behavior expected under the Phase A runtime policy.
/// </summary>
public sealed class VaultSecretStoreTests
{
    private const string ApiKey = "api_key";

    private static readonly Guid OrgA       = Guid.Parse("a1a1a1a1-0000-4000-8000-000000000001");
    private static readonly Guid OrgB       = Guid.Parse("b2b2b2b2-0000-4000-8000-000000000002");
    private static readonly Guid ConnectorA = Guid.Parse("c3c3c3c3-0000-4000-8000-000000000003");

    private static CredentialReference RefFor(Guid org, Guid connector) =>
        CredentialReference.Create("development", org, connector);

    // ── Store / read round trip ──────────────────────────────────────────────

    [Fact]
    public async Task StoreThenGet_ReturnsStoredValue()
    {
        var fake  = new FakeVaultClient();
        var store = new VaultSecretStore(fake);
        var reference = RefFor(OrgA, ConnectorA);

        await store.StoreSecretAsync(reference, ApiKey, "super-secret-value");

        (await store.GetSecretAsync(reference, ApiKey)).Should().Be("super-secret-value");
    }

    [Fact]
    public async Task GetSecret_ReturnsNull_WhenNeverStored()
    {
        var fake  = new FakeVaultClient();
        var store = new VaultSecretStore(fake);

        (await store.GetSecretAsync(RefFor(OrgA, ConnectorA), ApiKey)).Should().BeNull();
    }

    [Fact]
    public async Task HasSecret_ReturnsTrue_OnlyAfterStore()
    {
        var fake      = new FakeVaultClient();
        var store     = new VaultSecretStore(fake);
        var reference = RefFor(OrgA, ConnectorA);

        (await store.HasSecretAsync(reference, ApiKey)).Should().BeFalse();
        await store.StoreSecretAsync(reference, ApiKey, "value");
        (await store.HasSecretAsync(reference, ApiKey)).Should().BeTrue();
    }

    [Fact]
    public async Task Store_UsesPatch_NotReadThenOverwrite()
    {
        // Storing a second, different field at the same reference must not require (or be
        // implemented via) a prior client-side read — VaultSecretStore.StoreSecretAsync calls
        // PatchAsync directly. This proves no client-side read-merge-overwrite is happening on
        // the write path itself.
        var fake      = new FakeVaultClient();
        var store     = new VaultSecretStore(fake);
        var reference = RefFor(OrgA, ConnectorA);

        await store.StoreSecretAsync(reference, "field_one", "value-one");
        var readsBeforeSecondStore = fake.ReadCallCount;
        await store.StoreSecretAsync(reference, "field_two", "value-two");

        fake.ReadCallCount.Should().Be(readsBeforeSecondStore,
            "StoreSecretAsync must merge via PatchAsync, never via its own read-then-write");
        fake.PatchCallCount.Should().Be(2);

        (await store.GetSecretAsync(reference, "field_one")).Should().Be("value-one");
        (await store.GetSecretAsync(reference, "field_two")).Should().Be("value-two");
    }

    // ── Path isolation — no cross-org substitution ───────────────────────────

    [Fact]
    public async Task DifferentOrganizations_NeverShareAPath_EvenWithSameConnectorId()
    {
        var fake  = new FakeVaultClient();
        var store = new VaultSecretStore(fake);

        var refA = RefFor(OrgA, ConnectorA);
        var refB = RefFor(OrgB, ConnectorA); // same connector id, different org

        await store.StoreSecretAsync(refA, ApiKey, "org-a-secret");

        (await store.GetSecretAsync(refB, ApiKey)).Should().BeNull(
            "a different organization must never see another organization's secret, " +
            "even when the connector id is identical");
        (await store.HasSecretAsync(refB, ApiKey)).Should().BeFalse();

        // Confirm org A's value is untouched and independently addressable.
        (await store.GetSecretAsync(refA, ApiKey)).Should().Be("org-a-secret");
    }

    [Fact]
    public void TwoReferences_ProduceDistinctVaultPaths()
    {
        var refA = RefFor(OrgA, ConnectorA);
        var refB = RefFor(OrgB, ConnectorA);

        refA.VaultPath.Should().NotBe(refB.VaultPath);
    }

    // ── Vault failure propagation ─────────────────────────────────────────────

    [Fact]
    public async Task GetSecret_PropagatesVaultFailure_AsVaultSecretStoreException()
    {
        var fake  = new FakeVaultClient { ThrowOnNextRead = new VaultSecretStoreException("Vault read failed: simulated outage") };
        var store = new VaultSecretStore(fake);

        Func<Task> act = () => store.GetSecretAsync(RefFor(OrgA, ConnectorA), ApiKey);

        await act.Should().ThrowAsync<VaultSecretStoreException>();
    }

    [Fact]
    public async Task StoreSecret_PropagatesVaultFailure_AsVaultSecretStoreException()
    {
        var fake  = new FakeVaultClient { ThrowOnNextPatch = new VaultSecretStoreException("Vault write failed: simulated outage") };
        var store = new VaultSecretStore(fake);

        Func<Task> act = () => store.StoreSecretAsync(RefFor(OrgA, ConnectorA), ApiKey, "value");

        await act.Should().ThrowAsync<VaultSecretStoreException>();
    }

    [Fact]
    public void VaultSecretStoreException_IsNotConvertibleToAClientOrDegradedResult()
    {
        typeof(VaultSecretStoreException).Should().BeDerivedFrom<Exception>();
        typeof(VaultSecretStoreException).Should().NotBeAssignableTo<KeyNotFoundException>();
        typeof(VaultSecretStoreException).Should().NotBeAssignableTo<ArgumentException>();
        typeof(VaultSecretStoreException).Should().NotBeAssignableTo<InvalidOperationException>();
    }

    // ── No delete capability under the Phase A runtime policy ───────────────

    [Fact]
    public async Task DeleteSecret_IsDeniedSafely_UnderPhaseARuntimePolicy()
    {
        // FakeVaultClient.DenyDelete defaults to true, mirroring the real policy written by
        // infra/docker/vault/bootstrap-dev.ps1 (create/read/update only — no delete).
        var fake  = new FakeVaultClient();
        var store = new VaultSecretStore(fake);
        var reference = RefFor(OrgA, ConnectorA);
        await store.StoreSecretAsync(reference, ApiKey, "value");

        Func<Task> act = () => store.DeleteSecretAsync(reference, ApiKey);

        // Must fail cleanly with a typed exception — never crash, hang, or silently succeed.
        await act.Should().ThrowAsync<VaultSecretStoreException>();

        // The secret must still be present — the denied delete must not have partially applied.
        (await store.HasSecretAsync(reference, ApiKey)).Should().BeTrue();
    }

    // ── No secret value ever appears in a thrown exception message ──────────

    [Fact]
    public async Task FailureExceptionMessages_NeverContainTheSecretValue()
    {
        const string secretValue = "sk-extremely-secret-value-12345";

        var fake  = new FakeVaultClient();
        var store = new VaultSecretStore(fake);
        var reference = RefFor(OrgA, ConnectorA);
        await store.StoreSecretAsync(reference, ApiKey, secretValue);

        fake.ThrowOnNextRead = new VaultSecretStoreException("Vault read failed (HTTP 503): simulated outage");
        Func<Task> readAct = () => store.GetSecretAsync(reference, ApiKey);
        var readException = await readAct.Should().ThrowAsync<VaultSecretStoreException>();
        readException.Which.Message.Should().NotContain(secretValue);

        Func<Task> deleteAct = () => store.DeleteSecretAsync(reference, ApiKey);
        var deleteException = await deleteAct.Should().ThrowAsync<VaultSecretStoreException>();
        deleteException.Which.Message.Should().NotContain(secretValue);
    }

    // ── Legacy references are rejected by the Vault-backed store ────────────

    [Fact]
    public async Task AllOperations_RejectLegacyReference_WithoutTouchingVault()
    {
        var fake  = new FakeVaultClient();
        var store = new VaultSecretStore(fake);
        var legacy = CredentialReference.FromLegacyOdooReference(
            $"vault:secret/orqentra/{OrgA}/connectors/odoo", "development", OrgA, ConnectorA);

        Func<Task> storeAct  = () => store.StoreSecretAsync(legacy, ApiKey, "value");
        Func<Task> getAct    = () => store.GetSecretAsync(legacy, ApiKey);
        Func<Task> hasAct    = () => store.HasSecretAsync(legacy, ApiKey);
        Func<Task> deleteAct = () => store.DeleteSecretAsync(legacy, ApiKey);

        await storeAct.Should().ThrowAsync<VaultSecretStoreException>();
        await getAct.Should().ThrowAsync<VaultSecretStoreException>();
        await hasAct.Should().ThrowAsync<VaultSecretStoreException>();
        await deleteAct.Should().ThrowAsync<VaultSecretStoreException>();

        // The store must reject before issuing any Vault call.
        fake.ReadCallCount.Should().Be(0);
        fake.PatchCallCount.Should().Be(0);
    }
}
