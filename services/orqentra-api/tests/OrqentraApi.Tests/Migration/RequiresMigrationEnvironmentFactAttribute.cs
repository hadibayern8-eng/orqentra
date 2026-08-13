using OrqentraApi.Tests.Tenancy;

namespace OrqentraApi.Tests.Migration;

/// <summary>
/// Runs only when a disposable PostgreSQL admin connection is configured (the same disposable RLS
/// test database used by the RLS harness). Used by migration fault-injection tests that seed real
/// rows but inject a fake Vault to force failure modes deterministically.
/// </summary>
public sealed class RequiresDisposableDbFactAttribute : FactAttribute
{
    public RequiresDisposableDbFactAttribute()
    {
        var reason = MigrationHarnessEnvironment.DbSkipReason;
        if (reason is not null)
            Skip = reason;
    }
}

/// <summary>
/// Runs only when BOTH a disposable PostgreSQL admin connection AND a disposable Vault with a
/// restricted migration-identity token are configured. Used by the real-infrastructure migration
/// tests (happy path, idempotency, conflict, identity path-scoping, no-plaintext-logs).
/// </summary>
public sealed class RequiresMigrationVaultFactAttribute : FactAttribute
{
    public RequiresMigrationVaultFactAttribute()
    {
        var reason = MigrationHarnessEnvironment.DbSkipReason
                  ?? MigrationHarnessEnvironment.VaultSkipReason;
        if (reason is not null)
            Skip = reason;
    }
}

/// <summary>
/// Reads migration-harness settings from environment variables only; never echoes their values.
/// Reuses the disposable RLS test database (admin connection) for PostgreSQL and the disposable
/// Vault test server for Vault.
/// </summary>
internal static class MigrationHarnessEnvironment
{
    private const string VaultAddrVar       = "ORQENTRA_VAULT_TEST_ADDR";
    private const string MigrationTokenVar  = "ORQENTRA_MIGRATION_VAULT_TOKEN";

    public static string? AdminConnectionString => RlsHarnessEnvironment.AdminConnectionString;
    public static string? VaultAddress          => Environment.GetEnvironmentVariable(VaultAddrVar);
    public static string? MigrationToken        => Environment.GetEnvironmentVariable(MigrationTokenVar);

    public static string? DbSkipReason => RlsHarnessEnvironment.AdminSkipReason;

    public static string? VaultSkipReason
    {
        get
        {
            if (string.IsNullOrWhiteSpace(VaultAddress))
                return $"{VaultAddrVar} is not set — migration Vault harness skipped.";
            if (string.IsNullOrWhiteSpace(MigrationToken))
                return $"{MigrationTokenVar} is not set — migration Vault harness skipped.";
            // Safeguard: never let the disposable migration harness run against the durable Vault.
            var refusal = OrqentraApi.Tests.Secrets.PersistentVaultGuard.RefusalReason(VaultAddress);
            if (refusal is not null)
                return refusal;
            return null;
        }
    }
}
