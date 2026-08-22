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

    // ── Field clear is a merge-patch, not a delete ──────────────────────────
    //
    // The runtime policy grants no delete capability, and the old field-scoped delete ignored the
    // field name and targeted the whole version anyway. Clearing one field is a null merge-patch.

    [Fact]
    public async Task Clear_RemovesOnlyThatField_AndNeedsNoDeleteCapability()
    {
        var fake  = new FakeVaultClient();
        var store = new VaultSecretStore(fake);
        var reference = RefFor(OrgA, ConnectorA);
        await store.StoreSecretAsync(reference, ApiKey, "value");
        await store.StoreSecretAsync(reference, "client_secret", "keep-me");

        await store.ApplySecretChangesAsync(reference, [SecretFieldChange.Clear(ApiKey)]);

        (await store.HasSecretAsync(reference, ApiKey)).Should().BeFalse();
        (await store.GetSecretAsync(reference, "client_secret")).Should().Be("keep-me",
            "clearing one field must leave every other field at the path untouched");
    }

    [Fact]
    public void ISecretStore_HasNoDeleteOperationAtAll()
    {
        // A field-scoped delete cannot be reintroduced by accident: the interface has no such
        // member, and no Vault privilege exists to back one.
        typeof(OrqentraApi.Secrets.ISecretStore).GetMethods()
            .Select(m => m.Name)
            .Should().NotContain(n => n.Contains("Delete", StringComparison.OrdinalIgnoreCase));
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

        fake.ThrowOnNextPatch = new SecretMutationException(
            SecretMutationFailureKind.OutcomeUnknown, "Vault secret mutation outcome is unknown (TaskCanceledException).");
        Func<Task> mutateAct = () => store.ApplySecretChangesAsync(
            reference, [SecretFieldChange.Set(ApiKey, secretValue)]);
        var mutateException = await mutateAct.Should().ThrowAsync<SecretMutationException>();
        mutateException.Which.Message.Should().NotContain(secretValue);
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
        Func<Task> mutateAct = () => store.ApplySecretChangesAsync(legacy, [SecretFieldChange.Set(ApiKey, "value")]);
        Func<Task> keysAct   = () => store.GetConfiguredSecretKeysAsync(legacy);

        await storeAct.Should().ThrowAsync<VaultSecretStoreException>();
        await getAct.Should().ThrowAsync<VaultSecretStoreException>();
        await hasAct.Should().ThrowAsync<VaultSecretStoreException>();
        await mutateAct.Should().ThrowAsync<VaultSecretStoreException>();
        await keysAct.Should().ThrowAsync<VaultSecretStoreException>();

        // The store must reject before issuing any Vault call.
        fake.ReadCallCount.Should().Be(0);
        fake.PatchCallCount.Should().Be(0);
    }
}
