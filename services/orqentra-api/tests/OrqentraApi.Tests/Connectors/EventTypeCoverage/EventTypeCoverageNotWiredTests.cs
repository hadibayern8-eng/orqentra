using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using FluentAssertions;

namespace OrqentraApi.Tests.Connectors.EventTypeCoverage;

/// <summary>
/// RUNTIME EVENT-TYPE H1a IS NOT WIRED — a permanent guard, to be amended (not deleted) by H1b / H1c / H1d.
///
/// <para>
/// H1a adds the coverage authority, the producible-set calculations and the Odoo adapters' emittable metadata, and
/// changes NO runtime behaviour: no execution admission, sync, backfill, scheduler, connector update, discovery,
/// health or audit path may consult them yet. This scans every production C# file of the API and every operator
/// tool (comments stripped) and fails if one of the H1a symbols — or the approved error code — appears anywhere but
/// the files that define it. When H1b mounts the guard, this test's allowlist changes in that reviewed slice.
/// </para>
/// </summary>
public sealed class EventTypeCoverageNotWiredTests
{
    /// <summary>Symbol → the ONLY production files allowed to name it (paths relative to the repository root).</summary>
    private static readonly Dictionary<string, string[]> Allowed = new(StringComparer.Ordinal)
    {
        [@"\bEventTypeCoverageAuthority\b"] = [Coverage("EventTypeCoverageAuthority.cs")],
        [@"\bEventTypeCoverageResult\b"] = [Coverage("EventTypeCoverageAuthority.cs")],
        [@"\bEventTypeCoverageRefusal\b"] = [Coverage("EventTypeCoverageAuthority.cs")],
        [@"\bEventTypeCoverageOutcome\b"] = [Coverage("EventTypeCoverageAuthority.cs")],
        [@"\bStrictEventTypeDeclaration\b"] = [Coverage("StrictEventTypeDeclaration.cs"), Coverage("EventTypeCoverageAuthority.cs")],
        [@"\bProducibleEventTypes\b"] =
        [
            Coverage("ProducibleEventTypes.cs"), Coverage("EventTypeCoverageAuthority.cs"),
            Odoo("OdooProducibleEventTypes.cs"), Bc("BusinessCentralProducibleEventTypes.cs"),
        ],
        [@"\bProducibleEventTypesUndeterminableReason\b"] =
        [
            Coverage("ProducibleEventTypes.cs"), Coverage("EventTypeCoverageAuthority.cs"),
            Odoo("OdooProducibleEventTypes.cs"), Bc("BusinessCentralProducibleEventTypes.cs"),
        ],
        [@"\bOdooProducibleEventTypes\b"] = [Odoo("OdooProducibleEventTypes.cs")],
        [@"\bOdooProducibleEventTypesCalculation\b"] = [Odoo("OdooProducibleEventTypes.cs")],
        [@"\bBusinessCentralProducibleEventTypes\b"] = [Bc("BusinessCentralProducibleEventTypes.cs")],
        [@"\bEmittableEventTypes\b"] =
        [
            Odoo("Adapters/IOdooModelSyncAdapter.cs"), Odoo("Adapters/OdooModelAdapters.cs"), Odoo("OdooProducibleEventTypes.cs"),
        ],
        [@"Framework\.EventTypeCoverage\b"] =
        [
            Coverage("StrictEventTypeDeclaration.cs"), Coverage("ProducibleEventTypes.cs"), Coverage("EventTypeCoverageAuthority.cs"),
            Odoo("OdooProducibleEventTypes.cs"), Bc("BusinessCentralProducibleEventTypes.cs"),
        ],
        ["CONNECTOR_EVENT_TYPE_COVERAGE_INCOMPLETE"] = [Coverage("EventTypeCoverageAuthority.cs")],
    };

    private static string Coverage(string file) => "services/orqentra-api/src/OrqentraApi/Connectors/Framework/EventTypeCoverage/" + file;
    private static string Odoo(string file) => "services/orqentra-api/src/OrqentraApi/Connectors/Odoo/" + file;
    private static string Bc(string file) => "services/orqentra-api/src/OrqentraApi/Connectors/Dynamics365BusinessCentral/" + file;

    [Fact]
    public void NoProductionPathConsultsTheH1aAuthority_YetEverySymbolStillExistsWhereItIsDefined()
    {
        var root = RepoRoot();
        var files = Directory.EnumerateFiles(Path.Combine(root, "services", "orqentra-api", "src"), "*.cs", SearchOption.AllDirectories)
            .Concat(Directory.EnumerateFiles(Path.Combine(root, "tools"), "*.cs", SearchOption.AllDirectories))
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}")
                     && !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}"))
            .Select(f => (Path: Path.GetRelativePath(root, f).Replace('\\', '/'), Code: StripComments(File.ReadAllText(f))))
            .ToList();

        files.Count.Should().BeGreaterThan(100, "anti-vacuity: the scan must see the API and the tools");

        using var scope = new FluentAssertions.Execution.AssertionScope();
        foreach (var (pattern, allowed) in Allowed)
        {
            var users = files.Where(f => Regex.IsMatch(f.Code, pattern)).Select(f => f.Path).Order(StringComparer.Ordinal).ToArray();

            users.Except(allowed, StringComparer.Ordinal).Should().BeEmpty(
                "H1a is NOT WIRED: '{0}' may appear only in its defining files until H1b/H1c/H1d are authorized", pattern);
            users.Should().NotBeEmpty("anti-vacuity: '{0}' must still exist in production", pattern);
        }
    }

    [Fact]
    public void TheCompositionRoot_RegistersNoCoverageService()
    {
        var registration = StripComments(File.ReadAllText(Path.Combine(
            RepoRoot(), "services", "orqentra-api", "src", "OrqentraApi", "OrqentraApiServiceRegistration.cs")));

        registration.Should().NotContain("Coverage", "nothing coverage-related is composed into the running API in H1a");
        registration.Should().Contain("AddScoped", "anti-vacuity: this is the composition root");
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, "services", "orqentra-api", "src")))
            dir = dir.Parent;
        dir.Should().NotBeNull();
        return dir!.FullName;
    }

    private static string StripComments(string source)
    {
        var withoutBlock = Regex.Replace(source, @"/\*.*?\*/", "", RegexOptions.Singleline);
        return Regex.Replace(withoutBlock, @"//.*?$", "", RegexOptions.Multiline);
    }
}
