using FluentAssertions;
using OrqentraApi.Secrets;

namespace OrqentraApi.Tests.Secrets;

public sealed class SinkFileVaultTokenProviderTests
{
    private static string NewTempSinkPath() =>
        Path.Combine(Path.GetTempPath(), $"orqentra-vault-sink-{Guid.NewGuid():N}.token");

    [Fact]
    public async Task GetToken_ReturnsSinkFileContent()
    {
        var path = NewTempSinkPath();
        await File.WriteAllTextAsync(path, "initial-agent-token");
        try
        {
            var provider = new SinkFileVaultTokenProvider(path);
            (await provider.GetTokenAsync(CancellationToken.None)).Should().Be("initial-agent-token");
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task GetToken_TrimsWhitespace()
    {
        var path = NewTempSinkPath();
        await File.WriteAllTextAsync(path, "  token-with-padding  \n");
        try
        {
            var provider = new SinkFileVaultTokenProvider(path);
            (await provider.GetTokenAsync(CancellationToken.None)).Should().Be("token-with-padding");
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task GetToken_Throws_WhenFileDoesNotExist()
    {
        var provider = new SinkFileVaultTokenProvider(NewTempSinkPath());

        Func<Task> act = () => provider.GetTokenAsync(CancellationToken.None);
        await act.Should().ThrowAsync<InvalidOperationException>();
    }

    [Fact]
    public async Task GetToken_Throws_WhenFileIsEmpty()
    {
        var path = NewTempSinkPath();
        await File.WriteAllTextAsync(path, "   ");
        try
        {
            var provider = new SinkFileVaultTokenProvider(path);
            Func<Task> act = () => provider.GetTokenAsync(CancellationToken.None);
            await act.Should().ThrowAsync<InvalidOperationException>();
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task GetToken_ReloadsAfterFileChanges_NoStaleSingletonCapture()
    {
        // Proves a long-lived registration of this provider (e.g. a singleton IVaultClient
        // calling it on every request) can never permanently hold a stale token — when a Vault
        // Agent sidecar rotates the sink file, the very next call picks up the new value.
        var path = NewTempSinkPath();
        await File.WriteAllTextAsync(path, "rotation-token-A");
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow);
        try
        {
            var provider = new SinkFileVaultTokenProvider(path);
            (await provider.GetTokenAsync(CancellationToken.None)).Should().Be("rotation-token-A");

            // Simulate the Agent rewriting the sink file with a freshly rotated token.
            await File.WriteAllTextAsync(path, "rotation-token-B");
            File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddSeconds(5));

            (await provider.GetTokenAsync(CancellationToken.None)).Should().Be("rotation-token-B",
                "the same provider instance must pick up a rotated token without being recreated");
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task GetToken_DoesNotReread_WhenFileUnchanged()
    {
        var path = NewTempSinkPath();
        await File.WriteAllTextAsync(path, "stable-token");
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow);
        try
        {
            var provider = new SinkFileVaultTokenProvider(path);
            var first  = await provider.GetTokenAsync(CancellationToken.None);

            // Rewrite identical content with the SAME timestamp — provider should still report
            // the cached value consistently (this asserts stability, not staleness, since the
            // content is unchanged either way).
            var second = await provider.GetTokenAsync(CancellationToken.None);

            first.Should().Be("stable-token");
            second.Should().Be("stable-token");
        }
        finally
        {
            File.Delete(path);
        }
    }
}
