using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Options;

namespace OrqentraApi.Secrets;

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
///   3. Local dev fallback (non-production only) — logs a prominent warning
///
/// Production startup will fail with a clear error if no key is configured.
/// </summary>
public sealed class AesGcmSecretEncryptor : ISecretEncryptor
{
    private const int NonceSize = 12;
    private const int TagSize   = 16;
    private const string Prefix = "v1:";

    // Local dev fallback — 32 bytes, clearly labeled, never for production.
    // "OrqDevFallback2026!NotForProd!!!" = exactly 32 ASCII bytes.
    private static readonly byte[] LocalDevFallbackKey =
        Encoding.ASCII.GetBytes("OrqDevFallback2026!NotForProd!!!");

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
            if (environment.IsProduction())
                throw new InvalidOperationException(
                    "Secrets:EncryptionKey (or env ORQENTRA_SECRET_ENCRYPTION_KEY) must be set in production. " +
                    "Generate a key: openssl rand -base64 32");

            logger.LogWarning(
                "*** SECRET ENCRYPTION WARNING *** " +
                "Secrets:EncryptionKey is not configured — using local dev fallback key. " +
                "Secrets encrypted with this key cannot be decrypted after deploying a real key. " +
                "Set ORQENTRA_SECRET_ENCRYPTION_KEY before going to production.");

            _key = LocalDevFallbackKey;
        }
        else
        {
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
