namespace OrqentraApi.Tests.Secrets;

/// <summary>
/// Gate for the D4 MANDATORY Vault acceptance tests.
///
/// WHY A SECOND VAULT HARNESS RATHER THAN REUSING THE FIRST
///
/// The existing <c>ORQENTRA_VAULT_TEST_*</c> harness is OPTIONAL: an ordinary <c>dotnet test</c>
/// skips it, and that is deliberate — the everyday suite must stay infrastructure-light. D4's Vault
/// coverage is not optional. A generic configuration API that writes credentials cannot be accepted
/// on a run where its credential tests were skipped, so these carry their OWN environment variables
/// and their OWN category, and <c>scripts/test-d4-vault.ps1</c> proves every one of them EXECUTED
/// rather than merely did not fail.
///
/// Two variables, and neither is ever echoed:
///   ORQENTRA_D4_VAULT_ADDR    a DISPOSABLE Vault, provisioned per run
///   ORQENTRA_D4_VAULT_TOKEN   a token scoped to the isolated D4 test namespace
///
/// The durable local-development Vault is refused outright, by port and by explicit address, via
/// <see cref="PersistentVaultGuard"/> — it holds real development connector credentials and these
/// tests write, mutate and probe rejection.
/// </summary>
public sealed class RequiresD4VaultFactAttribute : FactAttribute
{
    public RequiresD4VaultFactAttribute()
    {
        var reason = D4VaultHarnessEnvironment.SkipReason;
        if (reason is not null)
            Skip = reason;
    }
}

internal static class D4VaultHarnessEnvironment
{
    public const string CategoryName = "D4VaultMandatory";

    private const string AddrVar = "ORQENTRA_D4_VAULT_ADDR";
    private const string TokenVar = "ORQENTRA_D4_VAULT_TOKEN";

    public static string? Address => Environment.GetEnvironmentVariable(AddrVar);
    public static string TokenVariableName => TokenVar;

    public static string? SkipReason
    {
        get
        {
            if (string.IsNullOrWhiteSpace(Address))
                return $"{AddrVar} is not set — run scripts/test-d4-vault.ps1 for the mandatory D4 " +
                       "Vault acceptance gate.";

            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(TokenVar)))
                return $"{TokenVar} is not set — run scripts/test-d4-vault.ps1 for the mandatory D4 " +
                       "Vault acceptance gate.";

            // Never let a disposable harness that WRITES and DELETES point at the durable Vault.
            return PersistentVaultGuard.RefusalReason(Address);
        }
    }
}
