namespace OrqentraApi.Tests.Secrets;

/// <summary>
/// A <see cref="FactAttribute"/> that runs only when a disposable Vault test server and a
/// least-privilege application token are configured via environment variables. Otherwise the
/// test is reported as Skipped with a clear reason — mirrors
/// <c>RequiresRlsTestDatabaseFactAttribute</c>.
///
/// Environment variables (values are never echoed):
///   ORQENTRA_VAULT_TEST_ADDR    Vault server address, e.g. http://localhost:8200
///   ORQENTRA_VAULT_TEST_TOKEN   token issued under the restrictive orqentra-api-* policy —
///                               never the dev root token.
/// </summary>
public sealed class RequiresVaultTestServerFactAttribute : FactAttribute
{
    public RequiresVaultTestServerFactAttribute()
    {
        var reason = VaultHarnessEnvironment.SkipReason;
        if (reason is not null)
            Skip = reason;
    }
}

internal static class VaultHarnessEnvironment
{
    private const string AddrVar  = "ORQENTRA_VAULT_TEST_ADDR";
    private const string TokenVar = "ORQENTRA_VAULT_TEST_TOKEN";

    public static string? Address => Environment.GetEnvironmentVariable(AddrVar);
    public static string? Token   => Environment.GetEnvironmentVariable(TokenVar);

    public static string? SkipReason
    {
        get
        {
            if (string.IsNullOrWhiteSpace(Address))
                return $"{AddrVar} is not set — disposable Vault harness skipped.";
            if (string.IsNullOrWhiteSpace(Token))
                return $"{TokenVar} is not set — disposable Vault harness skipped.";
            // Safeguard: never let the disposable harness run against the durable local-dev Vault.
            var refusal = PersistentVaultGuard.RefusalReason(Address);
            if (refusal is not null)
                return refusal;
            return null;
        }
    }
}
