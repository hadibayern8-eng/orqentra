using System.Security.Cryptography;
using FluentAssertions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using OrqentraApi.Secrets;
using OrqentraTools.ConnectorSecretMigration.Legacy;

namespace OrqentraApi.Tests.Secrets;

public sealed class AesGcmSecretEncryptorTests
{
    private static AesGcmSecretEncryptor MakeEncryptor(string? key = null)
    {
        var base64Key = key ?? Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
        var opts = Options.Create(new SecretEncryptionOptions { EncryptionKey = base64Key });
        var env  = new FakeHostEnvironment("Development");
        return new AesGcmSecretEncryptor(opts, env, NullLogger<AesGcmSecretEncryptor>.Instance);
    }

    // ── Encrypt / Decrypt round-trip ──────────────────────────────────────────

    [Fact]
    public void EncryptDecrypt_ReturnsOriginalPlainText()
    {
        var enc = MakeEncryptor();
        var plain = "super-secret-api-key-12345";

        var cipher = enc.Encrypt(plain);
        var result = enc.Decrypt(cipher);

        result.Should().Be(plain);
    }

    [Fact]
    public void EncryptDecrypt_WorksWithEmptyString()
    {
        var enc    = MakeEncryptor();
        var cipher = enc.Encrypt("");
        enc.Decrypt(cipher).Should().Be("");
    }

    [Fact]
    public void EncryptDecrypt_WorksWithUnicodeAndSpecialChars()
    {
        var enc    = MakeEncryptor();
        var plain  = "p@$$w0rd!日本語テスト";
        enc.Decrypt(enc.Encrypt(plain)).Should().Be(plain);
    }

    [Fact]
    public void Encrypt_ProducesV1PrefixedOutput()
    {
        var enc    = MakeEncryptor();
        var cipher = enc.Encrypt("test");

        cipher.Should().StartWith("v1:");
    }

    [Fact]
    public void Encrypt_ProducesDifferentCipherText_ForSamePlainText()
    {
        var enc   = MakeEncryptor();
        var plain = "same-plain-text";

        var c1 = enc.Encrypt(plain);
        var c2 = enc.Encrypt(plain);

        c1.Should().NotBe(c2, "each encryption uses a random nonce");
    }

    [Fact]
    public void Decrypt_Throws_WhenCipherHasNoV1Prefix()
    {
        var enc = MakeEncryptor();
        var act = () => enc.Decrypt("notv1:somejunk");

        act.Should().Throw<CryptographicException>().WithMessage("*prefix*");
    }

    [Fact]
    public void Decrypt_Throws_WhenCipherIsTampered()
    {
        var enc    = MakeEncryptor();
        var cipher = enc.Encrypt("original");

        // Flip a byte deep in the base64 payload to simulate tamper.
        var bytes   = Convert.FromBase64String(cipher["v1:".Length..]);
        bytes[^5]  ^= 0xFF;
        var tampered = "v1:" + Convert.ToBase64String(bytes);

        var act = () => enc.Decrypt(tampered);
        act.Should().Throw<Exception>("AES-GCM tag mismatch should throw");
    }

    [Fact]
    public void Decrypt_Throws_WhenEncryptedWithDifferentKey()
    {
        var key1    = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
        var key2    = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
        var enc1    = MakeEncryptor(key1);
        var enc2    = MakeEncryptor(key2);
        var cipher  = enc1.Encrypt("secret");

        var act = () => enc2.Decrypt(cipher);
        act.Should().Throw<Exception>("wrong key cannot authenticate the tag");
    }

    // ── Key validation ────────────────────────────────────────────────────────

    [Fact]
    public void Constructor_Throws_WhenKeyIs31Bytes()
    {
        var shortKey = Convert.ToBase64String(RandomNumberGenerator.GetBytes(31));
        var opts     = Options.Create(new SecretEncryptionOptions { EncryptionKey = shortKey });
        var env      = new FakeHostEnvironment("Development");

        var act = () => new AesGcmSecretEncryptor(opts, env, NullLogger<AesGcmSecretEncryptor>.Instance);
        act.Should().Throw<InvalidOperationException>().WithMessage("*32 bytes*");
    }

    [Fact]
    public void Constructor_Throws_WhenKeyIsNotBase64()
    {
        var opts = Options.Create(new SecretEncryptionOptions { EncryptionKey = "not-valid-base64!!!" });
        var env  = new FakeHostEnvironment("Development");

        var act = () => new AesGcmSecretEncryptor(opts, env, NullLogger<AesGcmSecretEncryptor>.Instance);
        act.Should().Throw<InvalidOperationException>().WithMessage("*base64*");
    }

    [Fact]
    public void Constructor_Throws_InProduction_WhenKeyIsNotSet()
    {
        var opts = Options.Create(new SecretEncryptionOptions { EncryptionKey = null });
        var env  = new FakeHostEnvironment("Production");

        var act = () => new AesGcmSecretEncryptor(opts, env, NullLogger<AesGcmSecretEncryptor>.Instance);
        act.Should().Throw<InvalidOperationException>().WithMessage("*EncryptionKey*");
    }

    [Fact]
    public void Constructor_Throws_InDevelopment_WhenKeyIsNotSet()
    {
        var opts = Options.Create(new SecretEncryptionOptions { EncryptionKey = null });
        var env  = new FakeHostEnvironment("Development");

        // There is no fallback key in any environment — must fail fast here too.
        var act = () => new AesGcmSecretEncryptor(opts, env, NullLogger<AesGcmSecretEncryptor>.Instance);
        act.Should().Throw<InvalidOperationException>().WithMessage("*EncryptionKey*");
    }

    [Fact]
    public void CipherText_IsNotEqualToPlainText()
    {
        var enc    = MakeEncryptor();
        var plain  = "my-odoo-api-key";
        var cipher = enc.Encrypt(plain);

        cipher.Should().NotBe(plain);
        cipher.Should().NotContain(plain);
    }
}

// Minimal IHostEnvironment stub.
file sealed class FakeHostEnvironment(string environmentName) : IHostEnvironment
{
    public string EnvironmentName { get; set; } = environmentName;
    public string ApplicationName { get; set; } = "test";
    public string ContentRootPath { get; set; } = ".";
    public Microsoft.Extensions.FileProviders.IFileProvider ContentRootFileProvider { get; set; } =
        new Microsoft.Extensions.FileProviders.NullFileProvider();
}
