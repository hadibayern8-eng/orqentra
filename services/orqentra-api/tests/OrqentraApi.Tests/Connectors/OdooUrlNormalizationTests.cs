using FluentAssertions;
using OrqentraApi.Connectors.Odoo;

namespace OrqentraApi.Tests.Connectors;

public sealed class OdooUrlNormalizationTests
{
    [Theory]
    [InlineData("https://company.odoo.com",             "https://company.odoo.com")]
    [InlineData("https://company.odoo.com/",            "https://company.odoo.com")]
    [InlineData("https://company.odoo.com//",           "https://company.odoo.com")]
    [InlineData("https://company.odoo.com/web",         "https://company.odoo.com")]
    [InlineData("https://company.odoo.com/web/",        "https://company.odoo.com")]
    [InlineData("https://company.odoo.com/WEB",         "https://company.odoo.com")]
    [InlineData("https://company.odoo.com/web/login",   "https://company.odoo.com")]
    [InlineData("https://company.odoo.com/web/database/selector", "https://company.odoo.com")]
    [InlineData("https://company.odoo.com/web/database/manager",  "https://company.odoo.com")]
    [InlineData("http://localhost:8069",                "http://localhost:8069")]
    [InlineData("http://localhost:8069/",               "http://localhost:8069")]
    [InlineData("http://localhost:8069/web",            "http://localhost:8069")]
    public void Normalize_StripsKnownSuffixes(string input, string expected)
    {
        OdooUrlNormalizer.Normalize(input).Should().Be(expected);
    }

    [Theory]
    [InlineData("https://company.odoo.com/xmlrpc/2/common")]
    [InlineData("https://company.odoo.com/api/res.users")]
    [InlineData("https://company.odoo.com/website")]
    public void Normalize_PreservesUnknownPaths(string url)
    {
        // URLs with paths other than the known suffixes should be left unchanged
        // (after trailing-slash strip).
        OdooUrlNormalizer.Normalize(url).Should().Be(url.TrimEnd('/'));
    }

    [Fact]
    public void Normalize_HandlesLeadingAndTrailingWhitespace()
    {
        OdooUrlNormalizer.Normalize("  https://odoo.example.com/web  ")
            .Should().Be("https://odoo.example.com");
    }
}
