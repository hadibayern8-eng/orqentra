namespace OrqentraTools.ConnectorSecretMigration.Legacy;

public sealed class SecretEncryptionOptions
{
    /// <summary>
    /// Base64-encoded 32-byte (AES-256) encryption key.
    /// Set via ORQENTRA_SECRET_ENCRYPTION_KEY environment variable or Secrets:EncryptionKey config.
    /// Required in production. A clearly-marked local dev fallback is used in Development
    /// when this is not configured (with a startup warning).
    /// Generate a production key: openssl rand -base64 32
    /// </summary>
    public string? EncryptionKey { get; set; }
}
