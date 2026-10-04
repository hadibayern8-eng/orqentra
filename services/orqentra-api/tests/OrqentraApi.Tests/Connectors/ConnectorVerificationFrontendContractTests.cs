using System.Reflection;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using FluentAssertions;
using OrqentraApi.Connectors.Dto;

namespace OrqentraApi.Tests.Connectors;

/// <summary>
/// AF-3 — pins the dashboard's verification / discovery / declaration wire assumptions to the unchanged backend DTOs:
/// the Discovery coverage report (<c>event_type_coverage.status</c> / <c>missing_event_types</c>), and the partial
/// connector update carrying <c>event_type_definitions</c> with no fence field anywhere in the request.
/// </summary>
public sealed class ConnectorVerificationFrontendContractTests
{
    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, "migrations", "postgresql")))
            dir = dir.Parent;
        dir.Should().NotBeNull();
        return dir!.FullName;
    }

    private static string Read(params string[] parts) => File.ReadAllText(Path.Combine([RepoRoot(), .. parts]));

    private static IReadOnlyList<string> JsonNames(Type t) => t
        .GetProperties(BindingFlags.Public | BindingFlags.Instance)
        .Select(p => p.GetCustomAttribute<JsonPropertyNameAttribute>()?.Name)
        .Where(n => n is not null).Select(n => n!).Order(StringComparer.Ordinal).ToList();

    private static IReadOnlyList<string> TsInterfaceFields(string ts, string name)
    {
        var m = Regex.Match(ts, @"export interface " + name + @"(?: extends \w+)? \{(?<body>.*?)^\}", RegexOptions.Singleline | RegexOptions.Multiline);
        m.Success.Should().BeTrue(name);
        return Regex.Matches(m.Groups["body"].Value, @"^\s*([a-z_]+)\??:", RegexOptions.Multiline)
            .Select(x => x.Groups[1].Value).Order(StringComparer.Ordinal).ToList();
    }

    private static readonly string ExecutionTs = Read("apps", "web-dashboard", "src", "types", "connectorExecution.ts");

    [Fact]
    public void CoverageReport_MatchesConnectorEventTypeCoverageResponse()
        => TsInterfaceFields(ExecutionTs, "ConnectorEventTypeCoverage").Should().Equal(JsonNames(typeof(ConnectorEventTypeCoverageResponse)));

    [Fact]
    public void CoverageStatuses_AreTheBackendVocabulary()
    {
        foreach (var status in new[]
                 {
                     ConnectorEventTypeCoverageResponse.Covered, ConnectorEventTypeCoverageResponse.Incomplete,
                     ConnectorEventTypeCoverageResponse.DeclarationUnusable, ConnectorEventTypeCoverageResponse.Undeterminable,
                 })
            ExecutionTs.Should().Contain($"'{status}'");
    }

    [Fact]
    public void DiscoveryResult_FieldsExistOnTheDiscoveryResponse()
        => TsInterfaceFields(ExecutionTs, "ConnectorDiscoveryResult").Should().BeSubsetOf(JsonNames(typeof(ConnectorDiscoveryResponse)));

    [Fact]
    public void DeclarationUpdate_SendsOnlyAnExistingPartialUpdateField_AndNoFence()
    {
        JsonNames(typeof(UpdateConnectorRequest)).Should().Contain("event_type_definitions");
        JsonNames(typeof(UpdateConnectorRequest)).Should().NotContain(n => n.Contains("fence"));
        var client = Read("apps", "web-dashboard", "src", "services", "connectorDeclarationApi.ts");
        client.Should().Contain("JSON.stringify({ event_type_definitions: definitions })");
    }

    [Fact]
    public void ConnectorRead_CarriesTheCurrentDeclaration()
        => JsonNames(typeof(ConnectorResponse)).Should().Contain("event_type_definitions");
}
