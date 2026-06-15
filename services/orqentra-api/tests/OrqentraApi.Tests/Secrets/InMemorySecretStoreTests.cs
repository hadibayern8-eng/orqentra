using FluentAssertions;
using OrqentraApi.Tests.Connectors;

namespace OrqentraApi.Tests.Secrets;

/// <summary>
/// Behavioral tests for ISecretStore contract using InMemorySecretStore.
/// These tests define expected behavior that any implementation must satisfy.
/// </summary>
public sealed class InMemorySecretStoreTests
{
    private const string OrgA      = "00000000-0000-0000-0000-000000000001";
    private const string OrgB      = "00000000-0000-0000-0000-000000000002";
    private const string ConnId    = "aaaaaaaa-0000-0000-0000-000000000001";
    private const string ConnId2   = "bbbbbbbb-0000-0000-0000-000000000001";
    private const string ApiKey    = "api_key";

    // ── Store and retrieve ────────────────────────────────────────────────────

    [Fact]
    public async Task StoreAndGet_ReturnsStoredValue()
    {
        var store = new InMemorySecretStore();
        await store.StoreSecretAsync(OrgA, ConnId, ApiKey, "my-secret");

        var result = await store.GetSecretAsync(OrgA, ConnId, ApiKey);
        result.Should().Be("my-secret");
    }

    [Fact]
    public async Task Get_ReturnsNull_WhenNotStored()
    {
        var store = new InMemorySecretStore();
        var result = await store.GetSecretAsync(OrgA, ConnId, ApiKey);
        result.Should().BeNull();
    }

    [Fact]
    public async Task Store_Overwrites_ExistingSecret()
    {
        var store = new InMemorySecretStore();
        await store.StoreSecretAsync(OrgA, ConnId, ApiKey, "old-key");
        await store.StoreSecretAsync(OrgA, ConnId, ApiKey, "new-key");

        var result = await store.GetSecretAsync(OrgA, ConnId, ApiKey);
        result.Should().Be("new-key");
    }

    // ── Has ───────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Has_ReturnsFalse_WhenNotStored()
    {
        var store = new InMemorySecretStore();
        (await store.HasSecretAsync(OrgA, ConnId, ApiKey)).Should().BeFalse();
    }

    [Fact]
    public async Task Has_ReturnsTrue_AfterStore()
    {
        var store = new InMemorySecretStore();
        await store.StoreSecretAsync(OrgA, ConnId, ApiKey, "key");
        (await store.HasSecretAsync(OrgA, ConnId, ApiKey)).Should().BeTrue();
    }

    // ── Delete ────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Delete_RemovesSecret()
    {
        var store = new InMemorySecretStore();
        await store.StoreSecretAsync(OrgA, ConnId, ApiKey, "key");
        await store.DeleteSecretAsync(OrgA, ConnId, ApiKey);

        (await store.HasSecretAsync(OrgA, ConnId, ApiKey)).Should().BeFalse();
        (await store.GetSecretAsync(OrgA, ConnId, ApiKey)).Should().BeNull();
    }

    [Fact]
    public async Task Delete_IsNoOp_WhenSecretDoesNotExist()
    {
        var store = new InMemorySecretStore();
        // Should not throw.
        await store.DeleteSecretAsync(OrgA, ConnId, ApiKey);
    }

    // ── Tenant isolation ──────────────────────────────────────────────────────

    [Fact]
    public async Task Get_ReturnsNull_ForDifferentOrganization()
    {
        var store = new InMemorySecretStore();
        await store.StoreSecretAsync(OrgA, ConnId, ApiKey, "org-a-key");

        var result = await store.GetSecretAsync(OrgB, ConnId, ApiKey);
        result.Should().BeNull("different org must not see another org's secret");
    }

    [Fact]
    public async Task Has_ReturnsFalse_ForDifferentOrganization()
    {
        var store = new InMemorySecretStore();
        await store.StoreSecretAsync(OrgA, ConnId, ApiKey, "org-a-key");

        (await store.HasSecretAsync(OrgB, ConnId, ApiKey))
            .Should().BeFalse("different org must not see another org's secret");
    }

    [Fact]
    public async Task TwoOrgs_WithSameConnectorId_GetIndependentSecrets()
    {
        var store = new InMemorySecretStore();
        await store.StoreSecretAsync(OrgA, ConnId, ApiKey, "key-for-org-a");
        await store.StoreSecretAsync(OrgB, ConnId, ApiKey, "key-for-org-b");

        (await store.GetSecretAsync(OrgA, ConnId, ApiKey)).Should().Be("key-for-org-a");
        (await store.GetSecretAsync(OrgB, ConnId, ApiKey)).Should().Be("key-for-org-b");
    }

    // ── Empty api_key update behavior ────────────────────────────────────────

    [Fact]
    public async Task Existing_Secret_Survives_When_New_Value_NotProvided()
    {
        var store = new InMemorySecretStore();
        await store.StoreSecretAsync(OrgA, ConnId, ApiKey, "original-key");

        // Caller checks: if new value is blank, skip StoreSecret (simulated here).
        var newApiKey = "";
        if (!string.IsNullOrWhiteSpace(newApiKey))
            await store.StoreSecretAsync(OrgA, ConnId, ApiKey, newApiKey);

        (await store.GetSecretAsync(OrgA, ConnId, ApiKey)).Should().Be("original-key");
    }
}
