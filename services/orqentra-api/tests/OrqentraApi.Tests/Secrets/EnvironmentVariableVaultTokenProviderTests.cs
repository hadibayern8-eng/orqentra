using FluentAssertions;
using OrqentraApi.Secrets;

namespace OrqentraApi.Tests.Secrets;

public sealed class EnvironmentVariableVaultTokenProviderTests
{
    private const string VarName = "ORQENTRA_TEST_VAULT_TOKEN_PROBE";

    [Fact]
    public async Task GetToken_ReturnsCurrentEnvironmentVariableValue()
    {
        Environment.SetEnvironmentVariable(VarName, "token-one");
        try
        {
            var provider = new EnvironmentVariableVaultTokenProvider(VarName);
            (await provider.GetTokenAsync(CancellationToken.None)).Should().Be("token-one");
        }
        finally
        {
            Environment.SetEnvironmentVariable(VarName, null);
        }
    }

    [Fact]
    public async Task GetToken_Throws_WhenVariableNotSet()
    {
        Environment.SetEnvironmentVariable(VarName, null);
        var provider = new EnvironmentVariableVaultTokenProvider(VarName);

        Func<Task> act = () => provider.GetTokenAsync(CancellationToken.None);
        await act.Should().ThrowAsync<InvalidOperationException>();
    }

    [Fact]
    public async Task GetToken_ReflectsChange_BetweenCalls_NoCaching()
    {
        // Proves a long-lived registration of this provider can never capture a stale token —
        // it never caches, it re-reads the environment on every single call.
        try
        {
            Environment.SetEnvironmentVariable(VarName, "token-one");
            var provider = new EnvironmentVariableVaultTokenProvider(VarName);
            (await provider.GetTokenAsync(CancellationToken.None)).Should().Be("token-one");

            Environment.SetEnvironmentVariable(VarName, "token-two");
            (await provider.GetTokenAsync(CancellationToken.None)).Should().Be("token-two",
                "the same provider instance must reflect the rotated token on the very next call");
        }
        finally
        {
            Environment.SetEnvironmentVariable(VarName, null);
        }
    }
}
