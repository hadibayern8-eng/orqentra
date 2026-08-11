namespace OrqentraApi.Secrets;

/// <summary>
/// Production-preparation Vault token source: reads the current token from a local file
/// rendered and rotated by a Vault Agent sidecar's auto-auth sink. The application never
/// performs its own Vault login and never holds a static token.
///
/// Caches the token only until the sink file's last-write time changes, so a rotated token
/// (Agent renewing or re-authenticating) is picked up on the next call without restarting the
/// process and without re-reading the file on every single call.
/// </summary>
public sealed class SinkFileVaultTokenProvider(string sinkFilePath) : IVaultTokenProvider
{
    private readonly object _lock = new();
    private string? _cachedToken;
    private DateTime _cachedWriteTimeUtc;

    public Task<string> GetTokenAsync(CancellationToken ct)
    {
        if (!File.Exists(sinkFilePath))
            throw new InvalidOperationException(
                $"Vault Agent sink file '{sinkFilePath}' does not exist. " +
                "The Agent sidecar must write a token there before the API can call Vault.");

        var writeTimeUtc = File.GetLastWriteTimeUtc(sinkFilePath);

        lock (_lock)
        {
            if (_cachedToken is null || writeTimeUtc != _cachedWriteTimeUtc)
            {
                var content = File.ReadAllText(sinkFilePath).Trim();
                if (string.IsNullOrWhiteSpace(content))
                    throw new InvalidOperationException(
                        $"Vault Agent sink file '{sinkFilePath}' is empty.");

                _cachedToken        = content;
                _cachedWriteTimeUtc = writeTimeUtc;
            }

            return Task.FromResult(_cachedToken);
        }
    }
}
