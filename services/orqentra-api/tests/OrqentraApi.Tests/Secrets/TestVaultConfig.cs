using Microsoft.Extensions.Configuration;

namespace OrqentraApi.Tests.Secrets;

/// <summary>
/// Shared in-memory configuration for tests that construct the real Odoo service classes
/// directly. Supplies Vault:EnvironmentSegment so CredentialReference resolution succeeds —
/// without this, every Configure/TestConnection/Sync/Discovery/Backfill call site would fail
/// fast exactly as it does when genuinely misconfigured.
/// </summary>
public static class TestVaultConfig
{
    public static IConfiguration Build(string environmentSegment = "development") =>
        new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Vault:EnvironmentSegment"] = environmentSegment,
            })
            .Build();
}
