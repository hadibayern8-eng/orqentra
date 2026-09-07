using System.Text.Json;
using FluentAssertions;
using OrqentraApi.Organizations;
using Xunit;

namespace OrqentraApi.Tests.Organizations;

/// <summary>
/// The .NET half of the company-name normalization contract.
///
/// These vectors are the SAME FILE the IAM suite asserts against
/// (services/orqentra-iam/test/company-name.spec.ts). Neither side may keep a private expectation:
/// a disagreement between them means a rename this service judged unique produced two
/// organizations IAM judges identical, and IAM refuses ambiguity — so both tenants lose login.
/// That makes a failure here a release blocker, not a test to relax.
/// </summary>
public sealed class CompanyNameParityTests
{
    private sealed record Vector(string Name, string Input, string Expected);

    private static readonly IReadOnlyList<Vector> Vectors = LoadVectors();

    private static IReadOnlyList<Vector> LoadVectors()
    {
        var path = FindVectorFile();
        using var doc = JsonDocument.Parse(File.ReadAllText(path));
        return doc.RootElement.GetProperty("vectors").EnumerateArray()
            .Select(v => new Vector(
                v.GetProperty("name").GetString()!,
                v.GetProperty("input").GetString()!,
                v.GetProperty("expected").GetString()!))
            .ToList();
    }

    /// <summary>
    /// Walks up from the test binary to the repository root. The vectors are deliberately NOT
    /// copied into the build output: a stale copy would let this suite and the IAM suite drift
    /// apart while both stayed green, which is the exact failure the shared file prevents.
    /// </summary>
    private static string FindVectorFile()
    {
        const string relative = "contracts/company-name-normalization.vectors.json";
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            var candidate = Path.Combine(dir.FullName, relative.Replace('/', Path.DirectorySeparatorChar));
            if (File.Exists(candidate)) return candidate;
            dir = dir.Parent;
        }
        throw new FileNotFoundException(
            $"Could not locate {relative} above {AppContext.BaseDirectory}.");
    }

    public static TheoryData<string, string, string> VectorCases()
    {
        var data = new TheoryData<string, string, string>();
        foreach (var v in Vectors) data.Add(v.Name, v.Input, v.Expected);
        return data;
    }

    [Theory]
    [MemberData(nameof(VectorCases))]
    public void Normalize_matches_the_shared_vector(string name, string input, string expected)
        => CompanyName.Normalize(input).Should().Be(expected, because: name);

    [Fact]
    public void Vector_file_is_actually_loaded()
        // Guards against a silently empty theory: an unreadable or renamed file would otherwise
        // make every parity assertion vacuous rather than failing.
        => Vectors.Count.Should().BeGreaterThan(20);

    [Fact]
    public void Normalize_is_idempotent_for_every_vector()
    {
        foreach (var v in Vectors)
        {
            var once = CompanyName.Normalize(v.Input);
            CompanyName.Normalize(once).Should().Be(once, because: v.Name);
        }
    }

    [Theory]
    [InlineData("Muller", "Müller")]
    [InlineData("Acme", "Acme Ltd")]
    [InlineData("Acme", "Acme.")]
    [InlineData("Acme-Corp", "Acme Corp")]
    [InlineData("Nordwind", "Nord Wind")]
    public void Distinct_companies_do_not_collapse_onto_one_key(string a, string b)
        // Over-eager normalization is an availability defect here: two tenants sharing a key are
        // ambiguous, and ambiguity fails login closed for BOTH of them.
        => CompanyName.Normalize(a).Should().NotBe(CompanyName.Normalize(b));

    [Fact]
    public void Case_and_spacing_variants_share_one_key()
    {
        var keys = new[] { "Acme Corp", "ACME CORP", "  acme   corp  ", "AcMe\tCorp" }
            .Select(CompanyName.Normalize)
            .Distinct()
            .ToList();
        keys.Should().ContainSingle();
    }

    [Fact]
    public void Max_length_matches_the_documented_bound()
        => CompanyName.MaxLength.Should().Be(200);
}
