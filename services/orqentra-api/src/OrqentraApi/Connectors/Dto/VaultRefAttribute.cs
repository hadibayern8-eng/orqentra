using System.ComponentModel.DataAnnotations;

namespace OrqentraApi.Connectors.Dto;

/// <summary>
/// Enforces that credential references are Vault paths, never raw credentials.
/// Security rule: credentials must never be stored directly — only as Vault references.
/// </summary>
[AttributeUsage(AttributeTargets.Property)]
public sealed class VaultRefAttribute : ValidationAttribute
{
    private const string VaultPrefix = "vault:secret/orqentra/";

    /// <summary>When true, null is accepted (for optional update fields).</summary>
    public bool AllowNull { get; set; }

    protected override ValidationResult? IsValid(object? value, ValidationContext ctx)
    {
        if (value is null)
            return AllowNull
                ? ValidationResult.Success
                : new ValidationResult($"{ctx.MemberName} is required");

        if (value is not string s || string.IsNullOrWhiteSpace(s))
            return new ValidationResult($"{ctx.MemberName} cannot be empty");

        if (!s.StartsWith(VaultPrefix, StringComparison.OrdinalIgnoreCase))
            return new ValidationResult(
                $"{ctx.MemberName} must be a Vault path starting with '{VaultPrefix}'. " +
                "Actual credentials must never be stored directly.");

        return ValidationResult.Success;
    }
}
