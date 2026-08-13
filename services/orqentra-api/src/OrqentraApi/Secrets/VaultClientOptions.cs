namespace OrqentraApi.Secrets;

/// <summary>
/// Configuration for <see cref="VaultSharpClient"/>, bound from the <c>Vault</c> configuration
/// section. <see cref="AuthMode"/> selects how the current token is obtained — never a static
/// token baked into configuration.
/// </summary>
public sealed class VaultClientOptions
{
    /// <summary>Vault server address, e.g. http://localhost:8200 in local development.</summary>
    public string Address { get; set; } = "";

    /// <summary><see cref="VaultAuthMode.EnvironmentToken"/> or <see cref="VaultAuthMode.AgentSinkFile"/>.</summary>
    public string AuthMode { get; set; } = "";

    /// <summary>Environment variable name read by <see cref="EnvironmentVariableVaultTokenProvider"/>.</summary>
    public string EnvironmentTokenVariable { get; set; } = "ORQENTRA_VAULT_APP_TOKEN";

    /// <summary>File path read by <see cref="SinkFileVaultTokenProvider"/> in AgentSinkFile mode.</summary>
    public string AgentSinkFilePath { get; set; } = "";

    /// <summary>KV v2 mount point. Defaults to "secret".</summary>
    public string KvMountPoint { get; set; } = "secret";

    /// <summary>
    /// Bounded per-request timeout for Vault HTTP calls, in seconds. Overridable through normal
    /// configuration (for example the <c>Vault__RequestTimeoutSeconds</c> environment variable).
    ///
    /// This is the ONLY bound on an in-flight Vault request: VaultSharp 1.17.x exposes no
    /// cancellation-aware overloads for the KV v2 read/patch/write operations, so a caller's
    /// CancellationToken cannot abort a request already issued to Vault. Without this timeout an
    /// unreachable or sealed Vault would stall the calling request for HttpClient's 100-second
    /// default. Not a secret — never contains credential material.
    /// </summary>
    public int RequestTimeoutSeconds { get; set; } = DefaultRequestTimeoutSeconds;

    /// <summary>Conservative default for a Vault deployed close to the API (same host/cluster).</summary>
    public const int DefaultRequestTimeoutSeconds = 10;

    /// <summary>Lower bound — a sub-second timeout would fail healthy requests.</summary>
    public const int MinRequestTimeoutSeconds = 1;

    /// <summary>Upper bound — anything longer defeats the purpose of failing fast.</summary>
    public const int MaxRequestTimeoutSeconds = 120;

    /// <summary>
    /// Returns the validated request timeout. Throws <see cref="InvalidOperationException"/> when
    /// the configured value is zero, negative, or outside the approved range, so a misconfiguration
    /// fails fast at startup rather than silently disabling the bound.
    /// </summary>
    public TimeSpan ResolveRequestTimeout()
    {
        if (RequestTimeoutSeconds < MinRequestTimeoutSeconds ||
            RequestTimeoutSeconds > MaxRequestTimeoutSeconds)
        {
            throw new InvalidOperationException(
                $"Vault:RequestTimeoutSeconds must be between {MinRequestTimeoutSeconds} and " +
                $"{MaxRequestTimeoutSeconds} seconds (configured: {RequestTimeoutSeconds}).");
        }

        return TimeSpan.FromSeconds(RequestTimeoutSeconds);
    }
}

public static class VaultAuthMode
{
    public const string EnvironmentToken = "EnvironmentToken";
    public const string AgentSinkFile    = "AgentSinkFile";
}
