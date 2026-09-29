using FluentAssertions;
using OrqentraApi.Common;

namespace OrqentraApi.Tests;

/// <summary>
/// The canonical request-id rule: a bounded opaque ASCII token, accepted VERBATIM or not at all. Nothing here
/// normalizes — a value that is valid only after trimming or case folding is not valid.
/// </summary>
public sealed class RequestIdFormatTests
{
    [Fact]
    public void ThePattern_IsExactlyTheContractPattern()
        => RequestIdFormat.Pattern.Should().Be("^[A-Za-z0-9._:-]{1,128}$");

    [Theory]
    [InlineData("x")]
    [InlineData("my-trace-id-123")]
    [InlineData("3f1d2c4e-1111-4222-8333-944455556666")]
    [InlineData("3F1D2C4E-1111-4222-8333-944455556666")]
    [InlineData("req_3f1d2c4e-1111-4222-8333-944455556666")]
    [InlineData("a.b_c:d-e")]
    [InlineData("MiXeD")]
    public void ACanonicalValue_IsValid(string value)
        => RequestIdFormat.IsValid(value).Should().BeTrue();

    [Fact]
    public void TheLengthBound_IsExactlyOneTwentyEight()
    {
        RequestIdFormat.IsValid(new string('a', 128)).Should().BeTrue();
        RequestIdFormat.IsValid(new string('a', 129)).Should().BeFalse();
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData(" req-a")]
    [InlineData("req-a ")]
    [InlineData("req a")]
    [InlineData("a\tb")]
    [InlineData("abc\n")]
    [InlineData("\nabc")]
    [InlineData("A, B")]
    [InlineData("A,B")]
    [InlineData("café")]
    [InlineData("ａｂｃ")]
    [InlineData("a/b")]
    [InlineData("a\"b")]
    [InlineData("a\u0000b")]
    public void AnythingElse_IsInvalid(string? value)
        => RequestIdFormat.IsValid(value).Should().BeFalse();

    [Fact]
    public void ValidityNeverDependsOnNormalization()
    {
        // Valid only AFTER trimming or lower-casing would be a rewrite; the rule rejects rather than rewrites.
        RequestIdFormat.IsValid(" Req-A ").Should().BeFalse();
        RequestIdFormat.IsValid("Req-A").Should().BeTrue("case is part of the value, never folded");
    }

    [Fact]
    public void AMintedId_IsAlwaysCanonical_AndFresh()
    {
        var a = RequestIdFormat.Mint();
        var b = RequestIdFormat.Mint();

        RequestIdFormat.IsValid(a).Should().BeTrue();
        Guid.TryParse(a, out _).Should().BeTrue();
        a.Should().NotBe(b);
    }
}
