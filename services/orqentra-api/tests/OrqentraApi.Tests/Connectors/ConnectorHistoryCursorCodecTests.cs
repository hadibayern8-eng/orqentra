using System.Text;
using System.Text.Json;
using FluentAssertions;
using OrqentraApi.Connectors.Framework.Reads;

namespace OrqentraApi.Tests.Connectors;

/// <summary>
/// Phase C+1-B — the versioned, opaque history-page cursor codec.
///
/// The cursor is NOT authentication material and needs no encryption; these tests prove only that
/// it round-trips exactly, is genuinely URL-safe, and rejects every malformed shape a hostile or
/// buggy client could present rather than silently decoding into nonsense.
/// </summary>
public sealed class ConnectorHistoryCursorCodecTests
{
    private static ConnectorHistoryCursor SampleCursor() => new()
    {
        Version = ConnectorHistoryCursorCodec.CurrentVersion,
        StartedAt = DateTimeOffset.Parse("2026-03-14T12:34:56.7654321+00:00"),
        SyncRunId = Guid.Parse("3fa85f64-5717-4562-b3fc-2c963f66afa6"),
    };

    // ── Round trip ─────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void EncodeThenDecode_RoundTripsExactly()
    {
        var original = SampleCursor();

        var encoded = ConnectorHistoryCursorCodec.Encode(original);
        var decoded = ConnectorHistoryCursorCodec.Decode(encoded);

        decoded.Should().Be(original);
    }

    [Fact]
    public void RoundTrip_PreservesTheExactUtcInstant_RegardlessOfInputOffset()
    {
        // A caller might construct a cursor from a non-UTC offset; the wire value and the decoded
        // value must agree on the same instant even though the ORIGINAL offset is not preserved.
        var withOffset = new ConnectorHistoryCursor
        {
            Version = ConnectorHistoryCursorCodec.CurrentVersion,
            StartedAt = new DateTimeOffset(2026, 6, 1, 9, 0, 0, TimeSpan.FromHours(4)),
            SyncRunId = Guid.NewGuid(),
        };

        var decoded = ConnectorHistoryCursorCodec.Decode(ConnectorHistoryCursorCodec.Encode(withOffset));

        decoded.StartedAt.Should().Be(withOffset.StartedAt);
        decoded.StartedAt.ToUniversalTime().Should().Be(withOffset.StartedAt.ToUniversalTime());
    }

    [Fact]
    public void RoundTrip_PreservesSubSecondPrecision()
    {
        var cursor = SampleCursor(); // .7654321 fractional seconds

        var decoded = ConnectorHistoryCursorCodec.Decode(ConnectorHistoryCursorCodec.Encode(cursor));

        decoded.StartedAt.ToUniversalTime().Should().Be(cursor.StartedAt.ToUniversalTime());
    }

    [Fact]
    public void RoundTrip_PreservesTheSyncRunIdExactly()
    {
        var cursor = SampleCursor();

        var decoded = ConnectorHistoryCursorCodec.Decode(ConnectorHistoryCursorCodec.Encode(cursor));

        decoded.SyncRunId.Should().Be(cursor.SyncRunId);
    }

    // ── Output shape ───────────────────────────────────────────────────────────────────────────

    [Fact]
    public void EncodedOutput_IsUrlSafe()
    {
        var encoded = ConnectorHistoryCursorCodec.Encode(SampleCursor());

        encoded.Should().NotContain("+");
        encoded.Should().NotContain("/");
        encoded.Should().NotContain("=");
        encoded.Should().NotBeNullOrEmpty();

        // Every character must be a member of the URL-safe Base64 alphabet.
        encoded.Should().MatchRegex("^[A-Za-z0-9_-]+$");
    }

    [Fact]
    public void EncodedOutput_IsOpaque_AndCarriesNoRawDelimitedFields()
    {
        // Clients must not be able to trivially eyeball the internal layout. This is not a security
        // boundary (the cursor is not a secret), only a design property: the encoded form must not
        // be plain-text JSON.
        var encoded = ConnectorHistoryCursorCodec.Encode(SampleCursor());

        encoded.Should().NotContain("{");
        encoded.Should().NotContain("\"");
    }

    // ── Malformed input rejection ──────────────────────────────────────────────────────────────

    [Theory]
    [InlineData("")]
    public void Decode_RejectsEmptyCursor(string cursor)
    {
        var act = () => ConnectorHistoryCursorCodec.Decode(cursor);
        act.Should().Throw<ConnectorHistoryCursorException>();
    }

    [Theory]
    [InlineData("not base64 url!!!")]
    [InlineData("%%%")]
    [InlineData("a")] // length % 4 == 1 is not producible by any valid Base64
    public void Decode_RejectsInvalidBase64Url(string cursor)
    {
        var act = () => ConnectorHistoryCursorCodec.Decode(cursor);
        act.Should().Throw<ConnectorHistoryCursorException>();
    }

    [Fact]
    public void Decode_RejectsValidBase64Url_ThatIsNotValidJson()
    {
        var garbage = Convert.ToBase64String(Encoding.UTF8.GetBytes("this is not json"))
            .TrimEnd('=').Replace('+', '-').Replace('/', '_');

        var act = () => ConnectorHistoryCursorCodec.Decode(garbage);
        act.Should().Throw<ConnectorHistoryCursorException>();
    }

    [Fact]
    public void Decode_RejectsValidJson_ThatIsNotAnObject()
    {
        var arrayPayload = EncodeRaw("[1,2,3]");

        var act = () => ConnectorHistoryCursorCodec.Decode(arrayPayload);
        act.Should().Throw<ConnectorHistoryCursorException>();
    }

    [Fact]
    public void Decode_RejectsAnUnsupportedVersion()
    {
        var futureVersion = EncodeRaw(
            $"{{\"v\":{ConnectorHistoryCursorCodec.CurrentVersion + 1}," +
            "\"s\":\"2026-01-01T00:00:00.0000000+00:00\"," +
            "\"i\":\"3fa85f64-5717-4562-b3fc-2c963f66afa6\"}");

        var act = () => ConnectorHistoryCursorCodec.Decode(futureVersion);

        act.Should().Throw<ConnectorHistoryCursorException>().WithMessage("*version*");
    }

    [Fact]
    public void Decode_RejectsAMissingStartedAtField()
    {
        var missingStartedAt = EncodeRaw(
            $"{{\"v\":{ConnectorHistoryCursorCodec.CurrentVersion}," +
            "\"i\":\"3fa85f64-5717-4562-b3fc-2c963f66afa6\"}");

        var act = () => ConnectorHistoryCursorCodec.Decode(missingStartedAt);
        act.Should().Throw<ConnectorHistoryCursorException>();
    }

    [Fact]
    public void Decode_RejectsAMissingSyncRunIdField()
    {
        var missingSyncRunId = EncodeRaw(
            $"{{\"v\":{ConnectorHistoryCursorCodec.CurrentVersion}," +
            "\"s\":\"2026-01-01T00:00:00.0000000+00:00\"}");

        var act = () => ConnectorHistoryCursorCodec.Decode(missingSyncRunId);
        act.Should().Throw<ConnectorHistoryCursorException>();
    }

    [Theory]
    [InlineData("not-a-timestamp")]
    [InlineData("2026-13-99T99:99:99Z")]
    [InlineData("")]
    public void Decode_RejectsAMalformedTimestamp(string badTimestamp)
    {
        var payload = EncodeRaw(
            $"{{\"v\":{ConnectorHistoryCursorCodec.CurrentVersion}," +
            $"\"s\":\"{badTimestamp}\"," +
            "\"i\":\"3fa85f64-5717-4562-b3fc-2c963f66afa6\"}");

        var act = () => ConnectorHistoryCursorCodec.Decode(payload);
        act.Should().Throw<ConnectorHistoryCursorException>();
    }

    [Theory]
    [InlineData("not-a-guid")]
    [InlineData("12345")]
    [InlineData("")]
    public void Decode_RejectsAMalformedSyncRunId(string badGuid)
    {
        var payload = EncodeRaw(
            $"{{\"v\":{ConnectorHistoryCursorCodec.CurrentVersion}," +
            "\"s\":\"2026-01-01T00:00:00.0000000+00:00\"," +
            $"\"i\":\"{badGuid}\"}}");

        var act = () => ConnectorHistoryCursorCodec.Decode(payload);
        act.Should().Throw<ConnectorHistoryCursorException>();
    }

    [Fact]
    public void Decode_RejectsTrailingGarbageAfterAnOtherwiseValidPayload()
    {
        // System.Text.Json requires the entire input to be one JSON value; trailing bytes after the
        // object must not be silently ignored.
        var payload = EncodeRaw(
            $"{{\"v\":{ConnectorHistoryCursorCodec.CurrentVersion}," +
            "\"s\":\"2026-01-01T00:00:00.0000000+00:00\"," +
            "\"i\":\"3fa85f64-5717-4562-b3fc-2c963f66afa6\"}TRAILING_GARBAGE");

        var act = () => ConnectorHistoryCursorCodec.Decode(payload);
        act.Should().Throw<ConnectorHistoryCursorException>();
    }

    [Fact]
    public void Decode_DoesNotThrowAnUnrelatedExceptionType()
    {
        // Every failure mode above must surface as the one documented exception type, never a raw
        // JsonException/FormatException leaking through the abstraction.
        var act = () => ConnectorHistoryCursorCodec.Decode("!!!not-decodable!!!");

        act.Should().Throw<ConnectorHistoryCursorException>();
        act.Should().NotThrow<JsonException>();
        act.Should().NotThrow<FormatException>();
    }

    // ── Helper: encode an arbitrary raw JSON payload the same way Encode() would ─────────────────

    private static string EncodeRaw(string json)
        => Convert.ToBase64String(Encoding.UTF8.GetBytes(json))
            .TrimEnd('=').Replace('+', '-').Replace('/', '_');
}
