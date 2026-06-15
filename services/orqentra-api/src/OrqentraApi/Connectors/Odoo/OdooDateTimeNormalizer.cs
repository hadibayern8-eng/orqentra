using System.Globalization;

namespace OrqentraApi.Connectors.Odoo;

/// <summary>
/// Result of normalizing a raw ERP date/time string to RFC 3339 UTC ISO 8601.
/// </summary>
public sealed record DateTimeNormalizationResult(
    string OriginalValue,
    string NormalizedValue,
    string AssumedTimezone,
    string ParserUsed,
    bool   FallbackUsed);

/// <summary>
/// Reusable date/time normalization utility for ERP connector events.
///
/// SaaS safety: never throws — always returns a usable timestamp.
/// Different Odoo customers use different versions, hosting types, timezones, and
/// locale/date-format settings. This utility handles all known formats and falls
/// back gracefully when the value is unrecognisable.
///
/// Timezone rules:
/// 1. If the source string includes an explicit offset (Z, +HH:mm) — respect it and convert to UTC.
/// 2. If no offset: use connectorTimezone → else UTC.
/// 3. Always store NormalizedValue in UTC (O-format: "2026-01-15T10:00:00.0000000+00:00").
/// 4. Preserve OriginalValue for diagnostics; never log secrets.
/// </summary>
public static class OdooDateTimeNormalizer
{
    // ── Format lists ──────────────────────────────────────────────────────────

    // Odoo server-side datetime/date field formats (most common)
    private static readonly string[] OdooSpaceFormats =
    [
        "yyyy-MM-dd HH:mm:ss",
        "yyyy-MM-dd HH:mm",
        "yyyy-MM-dd",
    ];

    // ISO 8601 T-separator without timezone (custom Odoo modules)
    private static readonly string[] IsoNoTzFormats =
    [
        "yyyy-MM-ddTHH:mm:ss",
        "yyyy-MM-ddTHH:mm",
    ];

    // Day-first slash formats (European / Middle-East default)
    private static readonly string[] DmySlashFormats =
    [
        "dd/MM/yyyy HH:mm:ss",
        "dd/MM/yyyy",
    ];

    // Month-first slash formats (US locale)
    private static readonly string[] MdySlashFormats =
    [
        "MM/dd/yyyy HH:mm:ss",
        "MM/dd/yyyy",
    ];

    // Day-first dash formats (e.g., 15-01-2026)
    private static readonly string[] DmyDashFormats =
    [
        "dd-MM-yyyy HH:mm:ss",
        "dd-MM-yyyy",
    ];

    // ── Public API ────────────────────────────────────────────────────────────

    /// <summary>
    /// Normalizes a raw date/time string to RFC 3339 UTC ISO 8601.
    /// </summary>
    /// <param name="raw">Raw value from the ERP source. May be null, "false", or any format.</param>
    /// <param name="fallbackIso">
    ///   ISO fallback returned when <paramref name="raw"/> is invalid/missing.
    ///   Defaults to <see cref="DateTimeOffset.UtcNow"/>.
    /// </param>
    /// <param name="connectorTimezone">
    ///   Optional IANA or Windows timezone ID for the connector
    ///   (e.g., "Europe/Berlin", "W. Europe Standard Time").
    ///   Used when the source string has no explicit offset.
    /// </param>
    /// <param name="dateFormat">
    ///   Locale hint: "DMY" (default), "MDY" (US).
    ///   Only affects ambiguous slash-separated formats.
    /// </param>
    public static DateTimeNormalizationResult Normalize(
        string? raw,
        string? fallbackIso        = null,
        string? connectorTimezone  = null,
        string? dateFormat         = null)
    {
        var fallback = !string.IsNullOrEmpty(fallbackIso)
                       ? fallbackIso
                       : DateTimeOffset.UtcNow.ToString("O");
        var rawDisplay = raw ?? "(null)";

        // ── null / false / empty → fallback ────────────────────────────────
        if (string.IsNullOrWhiteSpace(raw) ||
            raw.Equals("false", StringComparison.OrdinalIgnoreCase))
        {
            return MakeFallback(rawDisplay, fallback, "null_or_false");
        }

        var tz = ResolveTimezone(connectorTimezone);

        // ── ISO 8601 with explicit timezone (Z or ±HH:mm) ──────────────────
        if (HasExplicitTimezone(raw))
        {
            if (DateTimeOffset.TryParse(
                    raw, null, DateTimeStyles.RoundtripKind, out var dtOffset))
            {
                var utcStr = dtOffset.UtcDateTime.ToString("O");
                var sign    = dtOffset.Offset >= TimeSpan.Zero ? "+" : "-";
                var tzLabel = dtOffset.Offset == TimeSpan.Zero
                    ? "UTC"
                    : $"UTC{sign}{dtOffset.Offset.Duration():hh\\:mm}";
                return new DateTimeNormalizationResult(
                    OriginalValue:   raw,
                    NormalizedValue: utcStr,
                    AssumedTimezone: tzLabel,
                    ParserUsed:      "iso8601_with_timezone",
                    FallbackUsed:    false);
            }
        }

        // ── ISO 8601 T-separator, no timezone ──────────────────────────────
        if (raw.Contains('T', StringComparison.Ordinal))
        {
            if (TryParseExact(raw, IsoNoTzFormats, out var isoNoTz))
            {
                var utc = LocalToUtc(isoNoTz!.Value, tz);
                return new DateTimeNormalizationResult(
                    OriginalValue:   raw,
                    NormalizedValue: utc.ToString("O"),
                    AssumedTimezone: tz.Id,
                    ParserUsed:      "iso8601_no_timezone",
                    FallbackUsed:    false);
            }
        }

        // ── Space-separated Odoo format: "YYYY-MM-DD HH:mm:ss" / "YYYY-MM-DD" ──
        if (TryParseExact(raw, OdooSpaceFormats, out var spaceSep))
        {
            var utc = LocalToUtc(spaceSep!.Value, tz);
            return new DateTimeNormalizationResult(
                OriginalValue:   raw,
                NormalizedValue: utc.ToString("O"),
                AssumedTimezone: tz.Id,
                ParserUsed:      "yyyy-MM-dd_HH:mm:ss",
                FallbackUsed:    false);
        }

        // ── Slash formats ──────────────────────────────────────────────────
        if (raw.Contains('/', StringComparison.Ordinal))
        {
            var preferMdy = dateFormat?.StartsWith("M", StringComparison.OrdinalIgnoreCase) == true;

            if (!preferMdy)
            {
                // Prefer DMY; accept unambiguous day-first (day > 12 means unambiguous)
                if (TryParseExact(raw, DmySlashFormats, out var dmy))
                {
                    // Only accept if we have a dateFormat hint OR the day part is > 12
                    if (dateFormat is not null || IsUnambiguousDmy(raw))
                    {
                        var utc = LocalToUtc(dmy!.Value, tz);
                        return new DateTimeNormalizationResult(
                            OriginalValue:   raw,
                            NormalizedValue: utc.ToString("O"),
                            AssumedTimezone: tz.Id,
                            ParserUsed:      "dd/MM/yyyy",
                            FallbackUsed:    false);
                    }
                    // Ambiguous — no locale hint — fallback
                    return MakeFallback(raw, fallback, "ambiguous_slash_no_hint");
                }
            }
            else
            {
                if (TryParseExact(raw, MdySlashFormats, out var mdy))
                {
                    var utc = LocalToUtc(mdy!.Value, tz);
                    return new DateTimeNormalizationResult(
                        OriginalValue:   raw,
                        NormalizedValue: utc.ToString("O"),
                        AssumedTimezone: tz.Id,
                        ParserUsed:      "MM/dd/yyyy",
                        FallbackUsed:    false);
                }
            }
        }

        // ── Dash formats: DD-MM-YYYY (not ISO YYYY-MM-DD) ─────────────────
        if (raw.Contains('-', StringComparison.Ordinal) &&
            !StartsWithYear(raw))
        {
            if (TryParseExact(raw, DmyDashFormats, out var dmyDash))
            {
                var utc = LocalToUtc(dmyDash!.Value, tz);
                return new DateTimeNormalizationResult(
                    OriginalValue:   raw,
                    NormalizedValue: utc.ToString("O"),
                    AssumedTimezone: tz.Id,
                    ParserUsed:      "dd-MM-yyyy",
                    FallbackUsed:    false);
            }
        }

        // ── Unrecognised format → fallback ─────────────────────────────────
        return MakeFallback(raw, fallback, "unrecognized_format");
    }

    // ── Helpers ───────────────────────────────────────────────────────────────

    /// <summary>
    /// True when the string has an explicit timezone indicator (Z or ±HH:mm offset).
    /// </summary>
    internal static bool HasExplicitTimezone(string s)
    {
        if (s.EndsWith("Z", StringComparison.OrdinalIgnoreCase)) return true;
        var tIdx = s.IndexOf('T', StringComparison.Ordinal);
        if (tIdx < 0) return false;
        var timePart = s.AsSpan(tIdx + 1);
        // Offset pattern at the end: ±HH:mm (length 6)
        if (timePart.Length >= 6)
        {
            var sign = timePart[^6];
            if ((sign == '+' || sign == '-') && timePart[^3] == ':') return true;
        }
        return false;
    }

    private static bool TryParseExact(string s, string[] formats, out DateTime? result)
    {
        result = null;
        foreach (var fmt in formats)
        {
            if (DateTime.TryParseExact(s, fmt, CultureInfo.InvariantCulture,
                    DateTimeStyles.None, out var dt))
            {
                result = dt;
                return true;
            }
        }
        return false;
    }

    private static bool IsUnambiguousDmy(string s)
    {
        // DD/MM/... → day is the first segment
        var slash = s.IndexOf('/', StringComparison.Ordinal);
        if (slash <= 0) return false;
        if (int.TryParse(s.AsSpan(0, slash), out var day))
            return day > 12;
        return false;
    }

    private static bool StartsWithYear(string s) =>
        s.Length >= 4 && char.IsDigit(s[0]) && char.IsDigit(s[1]) &&
        char.IsDigit(s[2]) && char.IsDigit(s[3]);

    private static TimeZoneInfo ResolveTimezone(string? tzName)
    {
        if (string.IsNullOrWhiteSpace(tzName)) return TimeZoneInfo.Utc;
        try { return TimeZoneInfo.FindSystemTimeZoneById(tzName); }
        catch { return TimeZoneInfo.Utc; }
    }

    private static DateTimeOffset LocalToUtc(DateTime localDt, TimeZoneInfo tz)
    {
        var offset = tz.GetUtcOffset(localDt);
        return new DateTimeOffset(
            DateTime.SpecifyKind(localDt, DateTimeKind.Unspecified), offset)
            .ToUniversalTime();
    }

    private static DateTimeNormalizationResult MakeFallback(
        string original, string fallback, string reason) =>
        new(OriginalValue:   original,
            NormalizedValue: fallback,
            AssumedTimezone: "UTC",
            ParserUsed:      $"fallback_{reason}",
            FallbackUsed:    true);
}
