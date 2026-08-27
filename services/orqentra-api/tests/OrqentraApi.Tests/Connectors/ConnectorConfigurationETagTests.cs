using FluentAssertions;
using OrqentraApi.Connectors.Framework.Configuration;

namespace OrqentraApi.Tests.Connectors;

/// <summary>
/// The CONFIGURATION concurrency token, and — more importantly — its ISOLATION from the recovery
/// one.
///
/// Both resources on a connector are validated by the same number: the configuration epoch. That is
/// exactly why the namespaces must not be interchangeable. An operator holding a recovery ETag must
/// not be able to spend it on a configuration write, and a client holding a configuration ETag must
/// not be able to resolve somebody's stuck credential mutation with it. The prefix is the only thing
/// standing between those two, so most of this file is about the prefix.
/// </summary>
public sealed class ConnectorConfigurationETagTests
{
    // ── Format ────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData(0, "\"cfg-1:0\"")]
    [InlineData(1, "\"cfg-1:1\"")]
    [InlineData(11, "\"cfg-1:11\"")]
    [InlineData(9007199254740993, "\"cfg-1:9007199254740993\"")]
    public void Format_RendersAQuotedStrongTagInTheConfigurationNamespace(long revision, string expected)
        => ConnectorConfigurationETag.Format(revision).Should().Be(expected);

    [Fact]
    public void Format_AndParse_RoundTrip()
    {
        var parsed = ConnectorConfigurationETag.Parse(ConnectorConfigurationETag.Format(42));

        parsed.Parse.Should().Be(RevisionPreconditionParse.Valid);
        parsed.ExpectedRevision.Should().Be(42);
    }

    /// <summary>
    /// Epoch 0 IS a real, issuable tag. An unadopted connector sits there, and the first write must
    /// present it — which is what makes creation a compare-and-set rather than a race between two
    /// callers who both believe they are creating the configuration.
    /// </summary>
    [Fact]
    public void ZeroIsAValidExpectedRevision_BecauseTheFirstWriteMustPresentIt()
    {
        var parsed = ConnectorConfigurationETag.Parse("\"cfg-1:0\"");

        parsed.Parse.Should().Be(RevisionPreconditionParse.Valid);
        parsed.ExpectedRevision.Should().Be(0);
    }

    // ── THE NAMESPACES MUST NOT BE INTERCHANGEABLE ────────────────────────────

    [Fact]
    public void ARecoveryTag_IsMalformedForConfiguration()
    {
        // The number is the same number. Only the namespace says which resource was observed.
        ConnectorConfigurationETag.Parse(ConnectorRecoveryETag.Format(11))
            .Parse.Should().Be(RevisionPreconditionParse.Malformed,
                "a recovery ETag proves the caller looked at the recovery resource, which says " +
                "nothing about whether they have seen the configuration they are about to replace");
    }

    [Fact]
    public void AConfigurationTag_IsMalformedForRecovery()
    {
        ConnectorRecoveryETag.Parse(ConnectorConfigurationETag.Format(11))
            .Parse.Should().Be(RecoveryPreconditionParse.Malformed,
                "a configuration ETag must not be spendable on somebody's stuck credential mutation");
    }

    [Fact]
    public void TheTwoNamespaces_RenderDifferentlyForTheSameEpoch()
        => ConnectorConfigurationETag.Format(11)
            .Should().NotBe(ConnectorRecoveryETag.Format(11));

    // ── Missing ───────────────────────────────────────────────────────────────

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void AnAbsentHeader_IsMissingNotMalformed(string? header)
        => ConnectorConfigurationETag.Parse(header)
            .Parse.Should().Be(RevisionPreconditionParse.Missing,
                "absence is 428 and must stay distinguishable from a malformed 400");

    // ── Strictness ────────────────────────────────────────────────────────────

    [Theory]
    // A wildcard means "whatever is current" - the exact semantics that makes a stale write
    // dangerous, and the reason If-Match is required in the first place.
    [InlineData("*")]
    // A weak validator asserts semantic equivalence, not identity.
    [InlineData("W/\"cfg-1:11\"")]
    [InlineData("w/\"cfg-1:11\"")]
    // A list would force the server to pick, and picking is guessing.
    [InlineData("\"cfg-1:11\", \"cfg-1:12\"")]
    [InlineData("\"cfg-1:11\",\"cfg-1:11\"")]
    // An unknown format version, whose meaning is not established.
    [InlineData("\"cfg-2:11\"")]
    [InlineData("\"cfg:11\"")]
    [InlineData("\"CFG-1:11\"")]
    // The recovery namespace, and a bare number.
    [InlineData("\"1:11\"")]
    [InlineData("\"11\"")]
    // Unquoted is not an entity tag at all.
    [InlineData("cfg-1:11")]
    [InlineData("cfg-1:11\"")]
    [InlineData("\"cfg-1:11")]
    // Not a valid epoch.
    [InlineData("\"cfg-1:-1\"")]
    [InlineData("\"cfg-1:+11\"")]
    [InlineData("\"cfg-1: 11\"")]
    [InlineData("\"cfg-1:11x\"")]
    [InlineData("\"cfg-1:1.5\"")]
    [InlineData("\"cfg-1:1,000\"")]
    [InlineData("\"cfg-1:\"")]
    [InlineData("\"cfg-1:0x0B\"")]
    // Extra material, empty tags, embedded quotes.
    [InlineData("\"cfg-1:11\" extra")]
    [InlineData("\"\"")]
    [InlineData("\"cfg-1:11\"\"cfg-1:12\"")]
    [InlineData("\"cfg-1:1\"1\"")]
    public void EverythingOutsideTheExactFormat_IsMalformed(string header)
        => ConnectorConfigurationETag.Parse(header)
            .Parse.Should().Be(RevisionPreconditionParse.Malformed);

    /// <summary>
    /// Surrounding whitespace is HTTP header noise rather than a different value, so it is trimmed —
    /// but whitespace INSIDE the tag is not, and the table above proves that separately.
    /// </summary>
    [Fact]
    public void SurroundingWhitespace_IsTrimmed()
        => ConnectorConfigurationETag.Parse("  \"cfg-1:11\"  ")
            .Parse.Should().Be(RevisionPreconditionParse.Valid);

    // ── The shared parser is genuinely parameterised ──────────────────────────

    [Fact]
    public void TheSharedParser_RejectsEveryNamespaceButTheOneItWasGiven()
    {
        // Same input, three namespaces: exactly one accepts it. If the prefix were ignored, or
        // compared loosely, this would pass for more than one.
        ConnectorRevisionETag.Parse("\"cfg-1:5\"", "cfg-1")
            .Parse.Should().Be(RevisionPreconditionParse.Valid);
        ConnectorRevisionETag.Parse("\"cfg-1:5\"", "1")
            .Parse.Should().Be(RevisionPreconditionParse.Malformed);
        ConnectorRevisionETag.Parse("\"cfg-1:5\"", "cfg-2")
            .Parse.Should().Be(RevisionPreconditionParse.Malformed);
    }

    [Fact]
    public void TheParser_RefusesToRunWithoutAnExpectedNamespace()
    {
        // A parser that defaulted its prefix would make every namespace collapse into whichever one
        // the caller forgot to name.
        var act = () => ConnectorRevisionETag.Parse("\"cfg-1:5\"", "");
        act.Should().Throw<ArgumentException>();
    }
}
