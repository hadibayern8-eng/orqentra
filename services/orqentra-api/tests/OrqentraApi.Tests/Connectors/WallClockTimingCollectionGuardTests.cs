using System.Reflection;
using System.Text.RegularExpressions;
using FluentAssertions;

namespace OrqentraApi.Tests.Connectors;

/// <summary>
/// H1 test-determinism guard: every test class that runs a REAL wall-clock race is in the non-parallel
/// <see cref="WallClockTimingCollection"/> — and nothing else is.
///
/// <para>
/// MEMBERSHIP IS DERIVED, NOT LISTED. A class belongs iff its source constructs a PRODUCTION Business Central or Odoo
/// HTTP client (whose real <c>CancelAfter</c> deadlines race a scripted handler) or waits through
/// <c>TestStageWaits.ReachAsync</c> (a bounded wall-clock wait). So a new real-timer class that forgets the attribute
/// fails here, and so does an attribute on a class that has no real timer. Removing the collection's
/// <c>DisableParallelization</c>, or disabling parallelism for the whole assembly instead, also fails.
/// </para>
/// </summary>
public sealed class WallClockTimingCollectionGuardTests
{
    private static readonly Regex RealTimer = new(
        @"new (BusinessCentralClientFactory|BusinessCentralTokenClient|BusinessCentralApiClient|OdooXmlRpcClient|OdooJson2Client|OdooApiClientFactory)\(|TestStageWaits\.ReachAsync",
        RegexOptions.Compiled);

    [Fact]
    public void TheCollection_IsNonParallel()
    {
        var definition = typeof(WallClockTimingCollection).GetCustomAttribute<CollectionDefinitionAttribute>();
        definition.Should().NotBeNull();
        definition!.DisableParallelization.Should().BeTrue(
            "a real-timer race must be judged against an unloaded scheduler, after the parallel collections");
    }

    [Fact]
    public void ExactlyTheRealTimerClasses_AreInTheCollection()
    {
        // Source criterion over the Connectors test tree. Tenancy suites are excluded: they already run in the
        // non-parallel RealPostgres collection (a class can be in one collection only).
        var connectors = Path.Combine(TestsRoot(), "Connectors");
        var required = Directory.EnumerateFiles(connectors, "*Tests.cs", SearchOption.AllDirectories)
            .Where(f => Path.GetFileName(f) != $"{nameof(WallClockTimingCollectionGuardTests)}.cs")   // this guard names the pattern
            .Where(f => RealTimer.IsMatch(File.ReadAllText(f)))
            .Select(Path.GetFileNameWithoutExtension)
            .Order(StringComparer.Ordinal)
            .ToList();
        required.Should().HaveCountGreaterThanOrEqualTo(10, "anti-vacuity: the criterion must find the real-timer classes");
        required.Should().Contain(["BusinessCentralResponseDeadlineTests", "BusinessCentralTokenClientTests",
            "BusinessCentralTestConnectionTests", "OdooTransportBoundsTests", "TestStageWaitsTests"],
            "the five classes the first H1 closeout observed failing under load");

        var members = typeof(WallClockTimingCollectionGuardTests).Assembly.GetTypes()
            .Where(t => t.GetCustomAttributesData().Any(a =>
                a.AttributeType == typeof(CollectionAttribute)
                && a.ConstructorArguments.Count == 1
                && Equals(a.ConstructorArguments[0].Value, WallClockTimingCollection.Name)))
            .Select(t => t.Name)
            .Order(StringComparer.Ordinal)
            .ToList();

        members.Should().Equal(required);
    }

    [Fact]
    public void ParallelismIsNotDisabledForTheWholeAssembly()
    {
        var behavior = typeof(WallClockTimingCollectionGuardTests).Assembly.GetCustomAttribute<CollectionBehaviorAttribute>();
        (behavior?.DisableTestParallelization ?? false).Should().BeFalse("only the real-timer classes are serialized");

        var runnerJson = Path.Combine(AppContext.BaseDirectory, "xunit.runner.json");
        if (File.Exists(runnerJson))
            File.ReadAllText(runnerJson).Should().NotMatchRegex("\"parallelizeTestCollections\"\\s*:\\s*false");
    }

    private static string TestsRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "OrqentraApi.Tests.csproj")))
            dir = dir.Parent;
        dir.Should().NotBeNull();
        return dir!.FullName;
    }
}
