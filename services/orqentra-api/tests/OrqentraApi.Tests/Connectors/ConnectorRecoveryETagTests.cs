using FluentAssertions;
using OrqentraApi.Connectors.Framework.Configuration;

namespace OrqentraApi.Tests.Connectors;

/// <summary>
/// Phase D3C-C — the concurrency precondition for operator recovery.
///
/// This parser is the only thing standing between "recover the state I looked at" and "recover
/// whatever is pending right now". Every tolerance it might have had is a way for a stale operator
/// click to kill a mutation that opened after they looked, so all of them are refused.
/// </summary>
public sealed class ConnectorRecoveryETagTests
{
    // ── Formatting ────────────────────────────────────────────────────────────

    [Theory]
    [InlineData(0, "\"1:0\"")]
    [InlineData(1, "\"1:1\"")]
    [InlineData(11, "\"1:11\"")]
    [InlineData(9007199254740993, "\"1:9007199254740993\"")]
    public void Format_IsAStrongTagCarryingOnlyTheEpoch(long revision, string expected)
        => ConnectorRecoveryETag.Format(revision).Should().Be(expected);

    [Fact]
    public void FormatAndParse_RoundTrip()
    {
        var parsed = ConnectorRecoveryETag.Parse(ConnectorRecoveryETag.Format(4242));
        parsed.Parse.Should().Be(RecoveryPreconditionParse.Valid);
        parsed.ExpectedRevision.Should().Be(4242);
    }

    // ── Absent ────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void AbsentHeader_IsMissingNotADefault(string? header)
        => ConnectorRecoveryETag.Parse(header).Parse.Should().Be(RecoveryPreconditionParse.Missing);

    // ── The dangerous forms ───────────────────────────────────────────────────

    /// <summary>
    /// A wildcard means "whatever is current" — precisely the semantics that makes a stale operator
    /// request dangerous. It is refused rather than treated as a convenience.
    /// </summary>
    [Fact]
    public void Wildcard_IsRejected()
        => ConnectorRecoveryETag.Parse("*").Parse.Should().Be(RecoveryPreconditionParse.Malformed);

    /// <summary>A weak validator asserts semantic equivalence. Recovery needs identity.</summary>
    [Theory]
    [InlineData("W/\"1:11\"")]
    [InlineData("w/\"1:11\"")]
    public void WeakValidator_IsRejected(string header)
        => ConnectorRecoveryETag.Parse(header).Parse.Should().Be(RecoveryPreconditionParse.Malformed);

    /// <summary>A list would force the server to choose, and choosing is guessing.</summary>
    [Theory]
    [InlineData("\"1:11\", \"1:12\"")]
    [InlineData("\"1:11\",\"1:11\"")]
    public void TagList_IsRejectedAndTheFirstTagIsNotSilentlyTaken(string header)
        => ConnectorRecoveryETag.Parse(header).Parse.Should().Be(RecoveryPreconditionParse.Malformed);

    // ── Malformed shapes ──────────────────────────────────────────────────────

    [Theory]
    [InlineData("1:11")]              // unquoted — not an entity tag
    [InlineData("\"1:11")]            // unterminated
    [InlineData("1:11\"")]            // unopened
    [InlineData("\"\"")]              // empty tag
    [InlineData("\"11\"")]            // no format version
    [InlineData("\"2:11\"")]          // unknown format version
    [InlineData("\":11\"")]           // empty format version
    [InlineData("\"1:\"")]            // no revision
    [InlineData("\"1:-1\"")]          // negative epoch
    [InlineData("\"1:+11\"")]         // signed
    [InlineData("\"1: 11\"")]         // whitespace inside
    [InlineData("\"1:1x\"")]          // not an integer
    [InlineData("\"1:1.0\"")]         // not an integer
    [InlineData("\"1:11:12\"")]       // extra tokens
    [InlineData("\"1:99999999999999999999\"")] // overflows long
    [InlineData("\"1:\"11\"\"")]      // embedded quote
    public void MalformedForms_AreRejected(string header)
        => ConnectorRecoveryETag.Parse(header).Parse.Should().Be(RecoveryPreconditionParse.Malformed);

    /// <summary>
    /// Surrounding whitespace is the one thing tolerated: header values routinely arrive padded and
    /// it changes nothing about which state is addressed.
    /// </summary>
    [Fact]
    public void SurroundingWhitespace_IsTolerated()
    {
        var parsed = ConnectorRecoveryETag.Parse("  \"1:7\"  ");
        parsed.Parse.Should().Be(RecoveryPreconditionParse.Valid);
        parsed.ExpectedRevision.Should().Be(7);
    }

    /// <summary>
    /// Epoch zero parses. It can never be recovered — a connector at revision 0 has never adopted
    /// generic configuration and so can hold no marker — but rejecting it HERE would report a
    /// malformed header for a well-formed one, which is a different answer from the true one.
    /// </summary>
    [Fact]
    public void EpochZero_ParsesAndIsLeftToTheServerToRefuse()
    {
        var parsed = ConnectorRecoveryETag.Parse("\"1:0\"");
        parsed.Parse.Should().Be(RecoveryPreconditionParse.Valid);
        parsed.ExpectedRevision.Should().Be(0);
    }

    /// <summary>
    /// The tag must never carry a fencing coordinate. It is client-visible, and the operation id and
    /// Vault version are exactly the values a caller must not be able to name.
    /// </summary>
    [Fact]
    public void FormattedTag_ContainsNothingButTheEpoch()
    {
        var tag = ConnectorRecoveryETag.Format(11);
        tag.Should().Be("\"1:11\"");
        tag.Should().NotContainAny("vault", "operation", "-");
    }
}
