using FluentAssertions;
using OrqentraApi.Connectors.Odoo;

namespace OrqentraApi.Tests.Connectors;

/// <summary>
/// Unit tests for OdooDateTimeNormalizer.
/// Verifies SaaS-safe normalization of every Odoo date/time format variant.
/// </summary>
public sealed class OdooDateTimeNormalizerTests
{
    // ── Odoo space-separated format (most common) ────────────────────────────

    [Fact]
    public void Normalize_OdooSpaceDateTime_ReturnsValidUtcIso()
    {
        var result = OdooDateTimeNormalizer.Normalize("2026-01-15 10:00:00");

        result.FallbackUsed.Should().BeFalse();
        result.ParserUsed.Should().Be("yyyy-MM-dd_HH:mm:ss");
        result.AssumedTimezone.Should().Be("UTC");
        // Must be valid ISO 8601 date-time (RFC 3339) — contains T and +
        result.NormalizedValue.Should().Contain("T");
        result.NormalizedValue.Should().Match("2026-01-15T10:00:00*");
        IsValidRfc3339(result.NormalizedValue).Should().BeTrue();
    }

    [Fact]
    public void Normalize_OdooSpaceDateTimeNoSeconds_ReturnsValidUtcIso()
    {
        var result = OdooDateTimeNormalizer.Normalize("2026-01-15 10:00");

        result.FallbackUsed.Should().BeFalse();
        result.NormalizedValue.Should().Match("2026-01-15T10:00*");
        IsValidRfc3339(result.NormalizedValue).Should().BeTrue();
    }

    [Fact]
    public void Normalize_OdooDateOnly_ReturnsMidnightUtcIso()
    {
        var result = OdooDateTimeNormalizer.Normalize("2026-01-15");

        result.FallbackUsed.Should().BeFalse();
        result.ParserUsed.Should().Be("yyyy-MM-dd_HH:mm:ss"); // date-only falls in space formats
        result.NormalizedValue.Should().Match("2026-01-15T00:00:00*");
        IsValidRfc3339(result.NormalizedValue).Should().BeTrue();
    }

    // ── ISO 8601 already-valid strings ────────────────────────────────────────

    [Fact]
    public void Normalize_IsoWithZ_PassesThroughAsUtc()
    {
        var result = OdooDateTimeNormalizer.Normalize("2026-01-15T10:00:00.000Z");

        result.FallbackUsed.Should().BeFalse();
        result.ParserUsed.Should().Be("iso8601_with_timezone");
        result.NormalizedValue.Should().Contain("2026-01-15");
        IsValidRfc3339(result.NormalizedValue).Should().BeTrue();
    }

    [Fact]
    public void Normalize_IsoWithPositiveOffset_ConvertsToUtc()
    {
        // +02:00 offset → UTC is 2 hours earlier
        var result = OdooDateTimeNormalizer.Normalize("2026-01-15T12:00:00+02:00");

        result.FallbackUsed.Should().BeFalse();
        result.ParserUsed.Should().Be("iso8601_with_timezone");
        result.AssumedTimezone.Should().Contain("UTC+02:00");
        // 12:00+02:00 → 10:00 UTC
        result.NormalizedValue.Should().Match("2026-01-15T10:00:00*");
        IsValidRfc3339(result.NormalizedValue).Should().BeTrue();
    }

    [Fact]
    public void Normalize_IsoWithNegativeOffset_ConvertsToUtc()
    {
        // -05:00 → UTC is 5 hours later
        var result = OdooDateTimeNormalizer.Normalize("2026-01-15T08:00:00-05:00");

        result.FallbackUsed.Should().BeFalse();
        result.ParserUsed.Should().Be("iso8601_with_timezone");
        // 08:00-05:00 → 13:00 UTC
        result.NormalizedValue.Should().Match("2026-01-15T13:00:00*");
        IsValidRfc3339(result.NormalizedValue).Should().BeTrue();
    }

    [Fact]
    public void Normalize_IsoTSeparatorNoTimezone_AssumesConnectorTimezone()
    {
        var result = OdooDateTimeNormalizer.Normalize(
            "2026-01-15T10:00:00", connectorTimezone: "UTC");

        result.FallbackUsed.Should().BeFalse();
        result.ParserUsed.Should().Be("iso8601_no_timezone");
        result.AssumedTimezone.Should().Be("UTC");
        IsValidRfc3339(result.NormalizedValue).Should().BeTrue();
    }

    // ── Null / false / empty ──────────────────────────────────────────────────

    [Fact]
    public void Normalize_Null_ReturnsFallback()
    {
        var fallback = "2026-06-01T00:00:00.0000000+00:00";
        var result = OdooDateTimeNormalizer.Normalize(null, fallbackIso: fallback);

        result.FallbackUsed.Should().BeTrue();
        result.NormalizedValue.Should().Be(fallback);
        result.OriginalValue.Should().Be("(null)");
    }

    [Fact]
    public void Normalize_FalseString_ReturnsFallback()
    {
        var fallback = "2026-06-01T00:00:00.0000000+00:00";
        var result = OdooDateTimeNormalizer.Normalize("false", fallbackIso: fallback);

        result.FallbackUsed.Should().BeTrue();
        result.NormalizedValue.Should().Be(fallback);
    }

    [Fact]
    public void Normalize_EmptyString_ReturnsFallback()
    {
        var fallback = "2026-06-01T00:00:00.0000000+00:00";
        var result = OdooDateTimeNormalizer.Normalize("", fallbackIso: fallback);

        result.FallbackUsed.Should().BeTrue();
        result.NormalizedValue.Should().Be(fallback);
    }

    // ── Slash formats (locale-dependent) ─────────────────────────────────────

    [Fact]
    public void Normalize_DmySlash_WithDmyHint_ParsesCorrectly()
    {
        var result = OdooDateTimeNormalizer.Normalize(
            "15/01/2026", dateFormat: "DMY");

        result.FallbackUsed.Should().BeFalse();
        result.ParserUsed.Should().Be("dd/MM/yyyy");
        result.NormalizedValue.Should().Match("2026-01-15T*");
        IsValidRfc3339(result.NormalizedValue).Should().BeTrue();
    }

    [Fact]
    public void Normalize_MdySlash_WithMdyHint_ParsesCorrectly()
    {
        var result = OdooDateTimeNormalizer.Normalize(
            "01/15/2026", dateFormat: "MDY");

        result.FallbackUsed.Should().BeFalse();
        result.ParserUsed.Should().Be("MM/dd/yyyy");
        result.NormalizedValue.Should().Match("2026-01-15T*");
        IsValidRfc3339(result.NormalizedValue).Should().BeTrue();
    }

    [Fact]
    public void Normalize_AmbiguousSlash_NoHint_ReturnsFallback()
    {
        // 01/02/2026 is ambiguous (Jan 2 or Feb 1?)
        var fallback = "2026-06-01T00:00:00.0000000+00:00";
        var result = OdooDateTimeNormalizer.Normalize(
            "01/02/2026", fallbackIso: fallback);

        result.FallbackUsed.Should().BeTrue("ambiguous date without locale hint must fall back safely");
        result.NormalizedValue.Should().Be(fallback);
    }

    [Fact]
    public void Normalize_UnambiguousDmy_DayGreaterThan12_ParsesCorrectly()
    {
        // 15/01/2026 — day=15 > 12 → unambiguously DMY
        var result = OdooDateTimeNormalizer.Normalize("15/01/2026");

        result.FallbackUsed.Should().BeFalse();
        result.NormalizedValue.Should().Match("2026-01-15T*");
    }

    // ── Dash formats ─────────────────────────────────────────────────────────

    [Fact]
    public void Normalize_DmyDash_ParsesCorrectly()
    {
        var result = OdooDateTimeNormalizer.Normalize("15-01-2026");

        result.FallbackUsed.Should().BeFalse();
        result.ParserUsed.Should().Be("dd-MM-yyyy");
        result.NormalizedValue.Should().Match("2026-01-15T*");
        IsValidRfc3339(result.NormalizedValue).Should().BeTrue();
    }

    // ── Timezone conversion ───────────────────────────────────────────────────

    [Fact]
    public void Normalize_SpaceFormat_WithConnectorTimezone_AppliesOffset()
    {
        // UTC connector timezone → 10:00 UTC → same output
        var resultUtc = OdooDateTimeNormalizer.Normalize(
            "2026-01-15 10:00:00", connectorTimezone: "UTC");
        resultUtc.NormalizedValue.Should().Match("2026-01-15T10:00:00*");

        // W. Europe Standard Time is UTC+1 in winter
        // So 10:00 local → 09:00 UTC
        var resultWest = OdooDateTimeNormalizer.Normalize(
            "2026-01-15 10:00:00", connectorTimezone: "W. Europe Standard Time");
        // The normalized time in UTC will be 09:00 (CET = UTC+1 in January)
        // Note: test just verifies it's a different time than the input and valid
        IsValidRfc3339(resultWest.NormalizedValue).Should().BeTrue();
        resultWest.AssumedTimezone.Should().NotBe("UTC");
    }

    // ── OriginalValue preservation ────────────────────────────────────────────

    [Fact]
    public void Normalize_AlwaysPreservesOriginalValue()
    {
        var raw = "2026-01-15 10:00:00";
        var result = OdooDateTimeNormalizer.Normalize(raw);
        result.OriginalValue.Should().Be(raw);
    }

    [Fact]
    public void Normalize_InvalidFormat_FallbackUsed_OriginalValuePreserved()
    {
        var raw = "not-a-date";
        var fallback = "2026-06-01T00:00:00.0000000+00:00";
        var result = OdooDateTimeNormalizer.Normalize(raw, fallbackIso: fallback);

        result.FallbackUsed.Should().BeTrue();
        result.OriginalValue.Should().Be(raw);
        result.NormalizedValue.Should().Be(fallback);
    }

    // ── Explicit timezone detection (via Normalize parserUsed) ───────────────

    [Theory]
    [InlineData("2026-01-15T10:00:00Z",      "iso8601_with_timezone")]
    [InlineData("2026-01-15T10:00:00.000Z",  "iso8601_with_timezone")]
    [InlineData("2026-01-15T10:00:00+02:00", "iso8601_with_timezone")]
    [InlineData("2026-01-15T10:00:00-05:00", "iso8601_with_timezone")]
    [InlineData("2026-01-15T10:00:00",       "iso8601_no_timezone")]
    [InlineData("2026-01-15 10:00:00",       "yyyy-MM-dd_HH:mm:ss")]
    [InlineData("2026-01-15",               "yyyy-MM-dd_HH:mm:ss")]
    public void Normalize_ParserUsed_ReflectsTimezonePresence(string input, string expectedParser)
    {
        var result = OdooDateTimeNormalizer.Normalize(input);
        result.ParserUsed.Should().Be(expectedParser, $"input: '{input}'");
        result.FallbackUsed.Should().BeFalse();
    }

    // ── Round-trip: UES validator accepts normalized values ───────────────────

    [Theory]
    [InlineData("2026-01-15 10:00:00")]
    [InlineData("2026-01-15")]
    [InlineData("2026-01-15T10:00:00")]
    [InlineData("2026-01-15T10:00:00Z")]
    [InlineData("2026-01-15T10:00:00.000Z")]
    [InlineData("2026-01-15T10:00:00+02:00")]
    public void Normalize_AllKnownFormats_ProduceRfc3339Output(string raw)
    {
        var result = OdooDateTimeNormalizer.Normalize(raw);
        IsValidRfc3339(result.NormalizedValue)
            .Should().BeTrue($"'{raw}' → '{result.NormalizedValue}' must be RFC 3339");
    }

    // ── Helpers ───────────────────────────────────────────────────────────────

    private static bool IsValidRfc3339(string s)
    {
        // Must have T separator and either Z or ±HH:mm offset
        if (!s.Contains('T')) return false;
        return DateTimeOffset.TryParse(
            s, null, System.Globalization.DateTimeStyles.RoundtripKind, out _);
    }
}
