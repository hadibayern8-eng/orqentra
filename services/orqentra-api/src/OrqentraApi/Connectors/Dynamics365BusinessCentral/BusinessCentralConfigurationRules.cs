using System.Text.RegularExpressions;
using OrqentraApi.Connectors.Framework.Configuration;

namespace OrqentraApi.Connectors.Dynamics365BusinessCentral;

/// <summary>
/// The Business Central configuration rules, stated ONCE and applied TWICE: by the configuration
/// provider when a document is written, and again by the runtime-configuration builder when an
/// approved document is projected. The second application is defence in depth — a stored document
/// that reached the builder without passing the provider (a hand-edited row, a future migration
/// bug) is refused rather than trusted.
///
/// PURE. No I/O of any kind, and every rule REJECTS rather than repairs: an uppercase GUID, a GUID in
/// braces or a padded environment name is refused, never reformatted into something the operator did
/// not type.
/// </summary>
internal static class BusinessCentralConfigurationRules
{
    public const int GuidLength = 36;
    public const int EnvironmentNameMaxLength = 29;
    public const long LookbackMinimumDays = 1;
    public const long LookbackMaximumDays = 365;
    public const int ClientSecretMaxLength = 1024;

    /// <summary>
    /// Lowercase, hyphenated 8-4-4-4-12. <c>\A</c> and <c>\z</c> rather than <c>^</c> and <c>$</c>:
    /// in .NET <c>$</c> also matches before a trailing newline, which would accept "…\n".
    /// </summary>
    private static readonly Regex CanonicalGuid = new(
        @"\A[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}\z",
        RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));

    /// <summary>
    /// Business Central's own rule: fewer than 30 characters, starting with a letter, then letters,
    /// digits, underscore or dash. ASCII only — <c>[A-Za-z]</c>, never a Unicode letter class.
    /// </summary>
    private static readonly Regex EnvironmentName = new(
        @"\A[A-Za-z][A-Za-z0-9_-]{0,28}\z",
        RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));

    private const string NilGuid = "00000000-0000-0000-0000-000000000000";

    /// <summary>Canonical lowercase hyphenated GUID, and never the nil GUID.</summary>
    public static bool IsCanonicalGuid(string? value)
        => value is { Length: GuidLength }
           && CanonicalGuid.IsMatch(value)
           && !string.Equals(value, NilGuid, StringComparison.Ordinal);

    public static bool IsValidEnvironmentName(string? value)
        => value is not null && EnvironmentName.IsMatch(value);

    public static bool IsValidLookback(long? days)
        => days is >= LookbackMinimumDays and <= LookbackMaximumDays;

    // ── Typed reads. A value of the WRONG KIND reads as absent, never coerced. ──

    public static string? StringOf(ConnectorConfigurationDocument document, string key)
        => document.TryGetValue(key, out var value)
           && value is { Kind: ConnectorConfigurationValueKind.String }
            ? value.StringValue
            : null;

    public static bool? BooleanOf(ConnectorConfigurationDocument document, string key)
        => document.TryGetValue(key, out var value)
           && value is { Kind: ConnectorConfigurationValueKind.Boolean }
            ? value.BooleanValue
            : null;

    public static long? IntegerOf(ConnectorConfigurationDocument document, string key)
        => document.TryGetValue(key, out var value)
           && value is { Kind: ConnectorConfigurationValueKind.Integer }
            ? value.IntegerValue
            : null;
}
