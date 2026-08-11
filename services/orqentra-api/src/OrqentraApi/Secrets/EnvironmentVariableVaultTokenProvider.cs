namespace OrqentraApi.Secrets;

/// <summary>
/// Local-development Vault token source. Reads the least-privilege application token from an
/// environment variable on every call — never the Vault root token, never a value written to
/// source or config files. The environment variable is read fresh each time (no caching), so
/// rotating it (e.g. re-running the bootstrap script) takes effect on the next call without
/// restarting the process.
/// </summary>
public sealed class EnvironmentVariableVaultTokenProvider(string variableName) : IVaultTokenProvider
{
    public Task<string> GetTokenAsync(CancellationToken ct)
    {
        var token = Environment.GetEnvironmentVariable(variableName);
        if (string.IsNullOrWhiteSpace(token))
            throw new InvalidOperationException(
                $"Environment variable '{variableName}' is not set. " +
                "Run the Vault dev bootstrap script and export the issued application token.");

        return Task.FromResult(token);
    }
}
