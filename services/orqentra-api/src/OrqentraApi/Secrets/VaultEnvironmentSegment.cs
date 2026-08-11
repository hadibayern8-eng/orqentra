namespace OrqentraApi.Secrets;

/// <summary>
/// Resolves the server-side deployment environment segment used in every
/// <see cref="CredentialReference"/>. Read from the <c>Vault:EnvironmentSegment</c>
/// configuration key only — never from client input, never per-tenant.
///
/// Fails fast (in every environment, including local Development) if the value is missing or
/// is not one of <see cref="CredentialReference.ValidEnvironments"/>.
/// </summary>
public static class VaultEnvironmentSegment
{
    public static string Resolve(IConfiguration configuration)
    {
        var value = configuration["Vault:EnvironmentSegment"];

        if (string.IsNullOrWhiteSpace(value))
            throw new InvalidOperationException(
                "Vault:EnvironmentSegment is not configured. Set it to one of: " +
                string.Join(", ", CredentialReference.ValidEnvironments) + ".");

        if (!CredentialReference.IsValidEnvironment(value))
            throw new InvalidOperationException(
                $"Vault:EnvironmentSegment value '{value}' is not approved. Allowed values: " +
                string.Join(", ", CredentialReference.ValidEnvironments) + ".");

        return value;
    }
}
