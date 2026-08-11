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
}

public static class VaultAuthMode
{
    public const string EnvironmentToken = "EnvironmentToken";
    public const string AgentSinkFile    = "AgentSinkFile";
}
