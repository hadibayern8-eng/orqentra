using FluentAssertions;
using OrqentraApi.Secrets;
using OrqentraApi.Tests.Connectors;

namespace OrqentraApi.Tests.Secrets;

/// <summary>
/// Behavioral tests for the ISecretStore contract using InMemorySecretStore. These tests define
/// expected behavior that any implementation (Postgres-backed today, Vault-backed later) must
/// satisfy. Every operation goes through a validated CredentialReference — never a raw
/// organization/connector string — matching the Phase A contract.
/// </summary>
public sealed class InMemorySecretStoreTests
{
    private const string Env      = "development";
    private const string ApiKey   = "api_key";

    private static readonly Guid OrgA   = Guid.Parse("00000000-0000-0000-0000-000000000001");
    private static readonly Guid OrgB   = Guid.Parse("00000000-0000-0000-0000-000000000002");
    private static readonly Guid ConnId = Guid.Parse("aaaaaaaa-0000-0000-0000-000000000001");

    private static CredentialReference RefA() => CredentialReference.Create(Env, OrgA, ConnId);
    private static CredentialReference RefB() => CredentialReference.Create(Env, OrgB, ConnId);

    // ── Store and retrieve ────────────────────────────────────────────────────

    [Fact]
    public async Task StoreAndGet_ReturnsStoredValue()
    {
        var store = new InMemorySecretStore();
        await store.StoreSecretAsync(RefA(), ApiKey, "my-secret");

        var result = await store.GetSecretAsync(RefA(), ApiKey);
        result.Should().Be("my-secret");
    }

    [Fact]
    public async Task Get_ReturnsNull_WhenNotStored()
    {
        var store = new InMemorySecretStore();
        var result = await store.GetSecretAsync(RefA(), ApiKey);
        result.Should().BeNull();
    }

    [Fact]
    public async Task Store_Overwrites_ExistingSecret()
    {
        var store = new InMemorySecretStore();
        await store.StoreSecretAsync(RefA(), ApiKey, "old-key");
        await store.StoreSecretAsync(RefA(), ApiKey, "new-key");

        var result = await store.GetSecretAsync(RefA(), ApiKey);
        result.Should().Be("new-key");
    }

    // ── Has ───────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Has_ReturnsFalse_WhenNotStored()
    {
        var store = new InMemorySecretStore();
        (await store.HasSecretAsync(RefA(), ApiKey)).Should().BeFalse();
    }

    [Fact]
    public async Task Has_ReturnsTrue_AfterStore()
    {
        var store = new InMemorySecretStore();
        await store.StoreSecretAsync(RefA(), ApiKey, "key");
        (await store.HasSecretAsync(RefA(), ApiKey)).Should().BeTrue();
    }

    // ── Clear, via the batch path ─────────────────────────────────────────────
    //
    // There is no field-scoped delete any more: the old one ignored the field name and targeted the
    // whole Vault version, and the runtime policy grants no delete capability regardless. Clearing
    // one field is a merge-patch null.

    [Fact]
    public async Task Clear_RemovesOnlyThatField()
    {
        var store = new InMemorySecretStore();
        await store.StoreSecretAsync(RefA(), ApiKey, "key");
        await store.StoreSecretAsync(RefA(), "other", "keep-me");

        await store.ApplySecretChangesAsync(RefA(), [SecretFieldChange.Clear(ApiKey)]);

        (await store.HasSecretAsync(RefA(), ApiKey)).Should().BeFalse();
        (await store.GetSecretAsync(RefA(), ApiKey)).Should().BeNull();
        (await store.GetSecretAsync(RefA(), "other")).Should().Be("keep-me",
            "clearing one field must never disturb the others at the same reference");
    }

    [Fact]
    public async Task Clear_IsNoOp_WhenSecretDoesNotExist()
    {
        var store = new InMemorySecretStore();
        await store.ApplySecretChangesAsync(RefA(), [SecretFieldChange.Clear(ApiKey)]);
        (await store.HasSecretAsync(RefA(), ApiKey)).Should().BeFalse();
    }

    [Fact]
    public async Task ConfiguredKeys_ReturnsKeyNamesOnly()
    {
        var store = new InMemorySecretStore();
        await store.StoreSecretAsync(RefA(), ApiKey, "super-secret-value");
        await store.StoreSecretAsync(RefA(), "client_secret", "another-secret-value");

        var keys = await store.GetConfiguredSecretKeysAsync(RefA());

        keys.Should().BeEquivalentTo([ApiKey, "client_secret"]);
        // The contract is the point: names travel, values do not.
        keys.Should().NotContain("super-secret-value").And.NotContain("another-secret-value");
    }

    // ── Tenant isolation ──────────────────────────────────────────────────────

    [Fact]
    public async Task Get_ReturnsNull_ForDifferentOrganization()
    {
        var store = new InMemorySecretStore();
        await store.StoreSecretAsync(RefA(), ApiKey, "org-a-key");

        var result = await store.GetSecretAsync(RefB(), ApiKey);
        result.Should().BeNull("different org must not see another org's secret");
    }

    [Fact]
    public async Task Has_ReturnsFalse_ForDifferentOrganization()
    {
        var store = new InMemorySecretStore();
        await store.StoreSecretAsync(RefA(), ApiKey, "org-a-key");

        (await store.HasSecretAsync(RefB(), ApiKey))
            .Should().BeFalse("different org must not see another org's secret");
    }

    [Fact]
    public async Task TwoOrgs_WithSameConnectorId_GetIndependentSecrets()
    {
        var store = new InMemorySecretStore();
        await store.StoreSecretAsync(RefA(), ApiKey, "key-for-org-a");
        await store.StoreSecretAsync(RefB(), ApiKey, "key-for-org-b");

        (await store.GetSecretAsync(RefA(), ApiKey)).Should().Be("key-for-org-a");
        (await store.GetSecretAsync(RefB(), ApiKey)).Should().Be("key-for-org-b");
    }

    // ── Empty api_key update behavior ────────────────────────────────────────

    [Fact]
    public async Task Existing_Secret_Survives_When_New_Value_NotProvided()
    {
        var store = new InMemorySecretStore();
        await store.StoreSecretAsync(RefA(), ApiKey, "original-key");

        // Caller checks: if new value is blank, skip StoreSecret (simulated here).
        var newApiKey = "";
        if (!string.IsNullOrWhiteSpace(newApiKey))
            await store.StoreSecretAsync(RefA(), ApiKey, newApiKey);

        (await store.GetSecretAsync(RefA(), ApiKey)).Should().Be("original-key");
    }
}
