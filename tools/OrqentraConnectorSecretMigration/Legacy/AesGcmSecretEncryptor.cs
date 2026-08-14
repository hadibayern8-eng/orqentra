using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Options;

using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace OrqentraTools.ConnectorSecretMigration.Legacy;

/// <summary>
/// AES-256-GCM secret encryptor.
///
/// Wire format: "v1:{base64(nonce[12] || ciphertext || tag[16])}"
///   - 12-byte random nonce per operation (standard AES-GCM)
///   - 16-byte authentication tag
///   - Prefix "v1:" enables future re-keying without breaking stored values
///
/// Key source (in order of priority):
///   1. Secrets:EncryptionKey (config/env: ORQENTRA__SECRETS__ENCRYPTIONKEY)
///   2. ORQENTRA_SECRET_ENCRYPTION_KEY environment variable
///
/// Startup fails with a clear error if no key is configured, in every environment including
/// local Development — there is no fallback key. This store is legacy (Phase A/B); it remains
/// active only until the Vault-backed store is verified and connector_secrets is removed.
/// </summary>
public sealed class AesGcmSecretEncryptor : ISecretEncryptor
{
    private const int NonceSize = 12;
    private const int TagSize   = 16;
    private const string Prefix = "v1:";

    private readonly byte[] _key;

    public AesGcmSecretEncryptor(
        IOptions<SecretEncryptionOptions> options,
        IHostEnvironment environment,
        ILogger<AesGcmSecretEncryptor> logger)
    {
        // Prefer config key; fall back to dedicated env var.
        var rawKey = options.Value.EncryptionKey
            ?? Environment.GetEnvironmentVariable("ORQENTRA_SECRET_ENCRYPTION_KEY");

        if (string.IsNullOrWhiteSpace(rawKey))
        {
            throw new InvalidOperationException(
                "Secrets:EncryptionKey (or env ORQENTRA_SECRET_ENCRYPTION_KEY) must be set — " +
                "there is no fallback key in any environment. " +
                "Generate a key: openssl rand -base64 32");
        }

        byte[] decoded;
        try
        {
            decoded = Convert.FromBase64String(rawKey);
        }
        catch (FormatException)
        {
            throw new InvalidOperationException(
                "Secrets:EncryptionKey is not valid base64. " +
                "Generate a key: openssl rand -base64 32");
        }

        if (decoded.Length != 32)
            throw new InvalidOperationException(
                $"Secrets:EncryptionKey must decode to exactly 32 bytes (AES-256). " +
                $"Got {decoded.Length} bytes. Generate a key: openssl rand -base64 32");

        _key = decoded;
    }

    public string Encrypt(string plainText)
    {
        ArgumentNullException.ThrowIfNull(plainText);

        var plainBytes  = Encoding.UTF8.GetBytes(plainText);
        var nonce       = RandomNumberGenerator.GetBytes(NonceSize);
        var cipherBytes = new byte[plainBytes.Length];
        var tag         = new byte[TagSize];

        using var aes = new AesGcm(_key, TagSize);
        aes.Encrypt(nonce, plainBytes, cipherBytes, tag);

        var combined = new byte[NonceSize + cipherBytes.Length + TagSize];
        Buffer.BlockCopy(nonce,       0, combined, 0,                              NonceSize);
        Buffer.BlockCopy(cipherBytes, 0, combined, NonceSize,                      cipherBytes.Length);
        Buffer.BlockCopy(tag,         0, combined, NonceSize + cipherBytes.Length, TagSize);

        return Prefix + Convert.ToBase64String(combined);
    }

    public string Decrypt(string cipherText)
    {
        ArgumentNullException.ThrowIfNull(cipherText);

        if (!cipherText.StartsWith(Prefix, StringComparison.Ordinal))
            throw new CryptographicException(
                $"Unsupported cipher format: expected '{Prefix}' prefix.");

        byte[] combined;
        try
        {
            combined = Convert.FromBase64String(cipherText[Prefix.Length..]);
        }
        catch (FormatException ex)
        {
            throw new CryptographicException("Cipher text is not valid base64.", ex);
        }

        if (combined.Length < NonceSize + TagSize)
            throw new CryptographicException("Cipher text is too short.");

        var nonce       = combined.AsSpan(0, NonceSize);
        var cipherSpan  = combined.AsSpan(NonceSize, combined.Length - NonceSize - TagSize);
        var tag         = combined.AsSpan(combined.Length - TagSize, TagSize);
        var plainBytes  = new byte[cipherSpan.Length];

        using var aes = new AesGcm(_key, TagSize);
        aes.Decrypt(nonce, cipherSpan, tag, plainBytes);

        return Encoding.UTF8.GetString(plainBytes);
    }
}
