using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Npgsql;
using OrqentraApi.Secrets;
using OrqentraTools.ConnectorSecretMigration.Legacy;
using OrqentraTools.ConnectorSecretMigration;

namespace OrqentraApi.Tests.Migration;

/// <summary>
/// Fixtures for migration tests against the disposable database. Seeds/cleans connectors and
/// connector_secrets rows via the admin connection. Ciphertext is only ever compared, never logged.
/// </summary>
internal static class MigrationDb
{
    // The disposable DB is cloned from orqentra, which seeds this organization (V018). We ensure it
    // exists so tests are robust regardless of seed state.
    public static readonly Guid SeedOrg = Guid.Parse("00000000-0000-0000-0000-000000000001");

    public static AesGcmSecretEncryptor BuildEncryptor(string base64Key) =>
        new(Options.Create(new SecretEncryptionOptions { EncryptionKey = base64Key }),
            new MigrationTestHostEnvironment(),
            new RecordingLogger<AesGcmSecretEncryptor>());

    public static async Task EnsureOrgAsync(string adminCs, Guid org)
    {
        await using var conn = new NpgsqlConnection(adminCs);
        await conn.OpenAsync();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = @"
            INSERT INTO organizations (id, name, slug, region, plan_id)
            SELECT @id, 'Migration Test Org', @slug, 'us-east', (SELECT id FROM tenant_plans LIMIT 1)
            WHERE NOT EXISTS (SELECT 1 FROM organizations WHERE id = @id)";
        cmd.Parameters.AddWithValue("id", org);
        cmd.Parameters.AddWithValue("slug", $"mig-test-{org.ToString()[..8]}");
        await cmd.ExecuteNonQueryAsync();
    }

    public static async Task SeedConnectorAsync(string adminCs, Guid org, Guid connectorId, string credentialRef)
    {
        await using var conn = new NpgsqlConnection(adminCs);
        await conn.OpenAsync();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = @"
            INSERT INTO connectors (id, organization_id, connector_type, source_system, credential_ref, transport_mode, auth_method)
            VALUES (@id, @org, 'erp', 'odoo', @ref, 'polling', 'api_key')";
        cmd.Parameters.AddWithValue("id",  connectorId);
        cmd.Parameters.AddWithValue("org", org);
        cmd.Parameters.AddWithValue("ref", credentialRef);
        await cmd.ExecuteNonQueryAsync();
    }

    public static async Task SeedConnectorSecretAsync(
        string adminCs, Guid org, Guid connectorId, string secretName, string encryptedValue)
    {
        await using var conn = new NpgsqlConnection(adminCs);
        await conn.OpenAsync();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = @"
            INSERT INTO connector_secrets (organization_id, connector_id, secret_name, encrypted_value, encryption_version)
            VALUES (@org, @conn, @name, @val, 'v1')";
        cmd.Parameters.AddWithValue("org",  org);
        cmd.Parameters.AddWithValue("conn", connectorId);
        cmd.Parameters.AddWithValue("name", secretName);
        cmd.Parameters.AddWithValue("val",  encryptedValue);
        await cmd.ExecuteNonQueryAsync();
    }

    public static async Task<string?> GetCredentialRefAsync(string adminCs, Guid org, Guid connectorId)
    {
        await using var conn = new NpgsqlConnection(adminCs);
        await conn.OpenAsync();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT credential_ref FROM connectors WHERE id=@id AND organization_id=@org";
        cmd.Parameters.AddWithValue("id", connectorId);
        cmd.Parameters.AddWithValue("org", org);
        return (string?)await cmd.ExecuteScalarAsync();
    }

    /// <summary>Test-only read of the stored ciphertext, used to assert connector_secrets is unchanged. Never logged.</summary>
    public static async Task<string?> GetCipherAsync(string adminCs, Guid org, Guid connectorId, string secretName)
    {
        await using var conn = new NpgsqlConnection(adminCs);
        await conn.OpenAsync();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = @"SELECT encrypted_value FROM connector_secrets
                            WHERE organization_id=@org AND connector_id=@conn AND secret_name=@name";
        cmd.Parameters.AddWithValue("org", org);
        cmd.Parameters.AddWithValue("conn", connectorId);
        cmd.Parameters.AddWithValue("name", secretName);
        return (string?)await cmd.ExecuteScalarAsync();
    }

    public static async Task CleanupAsync(string adminCs, Guid org, params Guid[] connectorIds)
    {
        await using var conn = new NpgsqlConnection(adminCs);
        await conn.OpenAsync();
        foreach (var id in connectorIds)
        {
            await using var del = conn.CreateCommand();
            del.CommandText = @"DELETE FROM connector_secrets WHERE organization_id=@org AND connector_id=@id;
                                DELETE FROM connectors WHERE organization_id=@org AND id=@id;";
            del.Parameters.AddWithValue("org", org);
            del.Parameters.AddWithValue("id", id);
            await del.ExecuteNonQueryAsync();
        }
    }
}

/// <summary>Fresh HttpClient per call — required by VaultSharp (it configures the client on first use).</summary>
internal sealed class FreshHttpClientFactory : IHttpClientFactory
{
    public HttpClient CreateClient(string name) => new();
}

/// <summary>
/// Configurable in-memory ISecretStore test double. Mirrors VaultSecretStore's legacy rejection.
/// Supports deterministic fault injection for read/write/verification failure modes without a real
/// Vault. With all flags false it behaves as a persistent in-memory store (used for the retry test).
/// </summary>
internal sealed class ConfigurableVaultStore : ISecretStore
{
    private readonly Dictionary<string, string> _store = new();

    public bool ThrowOnGet   { get; set; }
    public bool ThrowOnStore { get; set; }
    /// <summary>When true, a value read back AFTER a store is returned altered, forcing verification failure.</summary>
    public bool TamperReadBack { get; set; }

    public int GetCount   { get; private set; }
    public int StoreCount { get; private set; }

    private static string Key(CredentialReference r, string name) => $"{r.VaultPath}|{name}";

    private static void EnsureCanonical(CredentialReference r)
    {
        if (r.IsLegacy)
            throw new VaultSecretStoreException("legacy references are not supported by the Vault store");
    }

    public Task StoreSecretAsync(CredentialReference r, string name, string value, CancellationToken ct = default)
    {
        EnsureCanonical(r);
        StoreCount++;
        if (ThrowOnStore) throw new VaultSecretStoreException("simulated vault write failure");
        _store[Key(r, name)] = value;
        return Task.CompletedTask;
    }

    public Task<string?> GetSecretAsync(CredentialReference r, string name, CancellationToken ct = default)
    {
        EnsureCanonical(r);
        GetCount++;
        if (ThrowOnGet) throw new VaultSecretStoreException("simulated vault read failure");
        if (!_store.TryGetValue(Key(r, name), out var v)) return Task.FromResult<string?>(null);
        return Task.FromResult<string?>(TamperReadBack ? v + "-tampered" : v);
    }

    public Task DeleteSecretAsync(CredentialReference r, string name, CancellationToken ct = default)
    {
        EnsureCanonical(r);
        throw new VaultSecretStoreException("delete not supported");
    }

    public Task<bool> HasSecretAsync(CredentialReference r, string name, CancellationToken ct = default)
    {
        EnsureCanonical(r);
        return Task.FromResult(_store.ContainsKey(Key(r, name)));
    }

    /// <summary>Seed a value directly (bypasses fault flags) to simulate a pre-existing Vault entry.</summary>
    public void Preload(CredentialReference r, string name, string value) => _store[Key(r, name)] = value;
}

/// <summary>Reference updater that throws on its first call, then delegates — proves retry safety.</summary>
internal sealed class FailOnceReferenceUpdater(IConnectorReferenceUpdater inner) : IConnectorReferenceUpdater
{
    private bool _failed;

    public Task<bool> TryUpdateAsync(
        Guid org, Guid connector, string expectedCurrentRef, string canonicalRef, CancellationToken ct)
    {
        if (!_failed)
        {
            _failed = true;
            throw new InvalidOperationException("simulated credential_ref transaction failure");
        }
        return inner.TryUpdateAsync(org, connector, expectedCurrentRef, canonicalRef, ct);
    }
}

/// <summary>Captures all formatted log messages so tests can assert no plaintext ever appears.</summary>
internal sealed class RecordingLogger<T> : ILogger<T>, ILogger
{
    public List<string> Messages { get; } = new();

    IDisposable? ILogger.BeginScope<TState>(TState state) => null;
    public bool IsEnabled(LogLevel logLevel) => true;

    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
        Func<TState, Exception?, string> formatter)
    {
        lock (Messages) Messages.Add(formatter(state, exception));
    }
}

internal sealed class MigrationTestHostEnvironment : Microsoft.Extensions.Hosting.IHostEnvironment
{
    public string EnvironmentName { get; set; } = "Test";
    public string ApplicationName { get; set; } = "migration-tests";
    public string ContentRootPath { get; set; } = ".";
    public Microsoft.Extensions.FileProviders.IFileProvider ContentRootFileProvider { get; set; } =
        new Microsoft.Extensions.FileProviders.NullFileProvider();
}
