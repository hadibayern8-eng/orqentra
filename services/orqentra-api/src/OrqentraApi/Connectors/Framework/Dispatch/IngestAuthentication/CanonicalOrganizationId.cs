namespace OrqentraApi.Connectors.Framework.Dispatch.IngestAuthentication;

/// <summary>
/// ITEM 12, S4 — THE ONE SPELLING OF AN ORGANIZATION ID AT THE SERVICE-TOKEN EDGE.
///
/// The same organization string travels three places once S5 lands: the IAM token request, the raw-event
/// body, and orqentra-ingest's S3b equality check between the two. IAM copies the requested
/// <c>organizationId</c> into the token's <c>org</c> claim VERBATIM, and S3a accepts only canonical lowercase
/// PostgreSQL UUID text. So the value must already BE canonical here — lowercase, hyphenated, no braces, no
/// whitespace — exactly what <see cref="Guid.ToString(string)"/> produces for the <c>"D"</c> format.
///
/// THIS IS A CHECK, NEVER A NORMALIZER. A non-canonical value is REFUSED, not rewritten: rewriting it for
/// IAM while the event body still carried the original would make S3b's exact equality fail, and silently
/// tidying an authority value is how two spellings of one tenant start to mean different things.
/// </summary>
public static class CanonicalOrganizationId
{
    /// <summary>
    /// True only when <paramref name="value"/> parses as a <c>"D"</c>-format GUID AND re-renders to exactly
    /// the same text, compared ordinally.
    /// </summary>
    public static bool IsCanonical(string? value)
        => value is not null
           && Guid.TryParseExact(value, "D", out var parsed)
           && string.Equals(parsed.ToString("D"), value, StringComparison.Ordinal);
}
