using System.Reflection;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using FluentAssertions;
using OrqentraApi.Connectors.Dto;
using OrqentraApi.Connectors.Framework;
using OrqentraApi.Tests.Connectors.Dynamics365BusinessCentral;

namespace OrqentraApi.Tests.Connectors;

/// <summary>
/// AF-4 — pins the dashboard's generic, capability-driven connector row to the unchanged backend contract: the
/// <c>GET /v1/connectors/{id}/capabilities</c> response shape, the snake_case identifiers the row gates on, and the
/// effective Business Central set (Test / Discovery / Sync / IncrementalSync — never Backfill, never Polling, whatever
/// the process-level polling verdict). Contract only: no production code is exercised beyond the existing DTO helpers.
/// </summary>
public sealed class ConnectorCapabilitiesFrontendContractTests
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

    /// <summary>The wire identifier for a flag, computed the way the response computes it (TestConnection -> test_connection).</summary>
    private static string Wire(ConnectorCapabilities c)
        => Regex.Replace(c.ToString(), "(?<!^)([A-Z])", "_$1").ToLowerInvariant();

    private static IReadOnlyList<string> WireList(ConnectorCapabilities flags) => Enum.GetValues<ConnectorCapabilities>()
        .Where(c => c != ConnectorCapabilities.None && flags.HasFlag(c))
        .Select(Wire).Order(StringComparer.Ordinal).ToList();

    private static readonly string ReadTs = Read("apps", "web-dashboard", "src", "types", "connectorRead.ts");
    private static readonly string GenericRow = Read("apps", "web-dashboard", "src", "components", "GenericConnectorActionRow.tsx");

    [Fact]
    public void CapabilitiesResult_MatchesConnectorCapabilitiesResponse()
        => TsInterfaceFields(ReadTs, "ConnectorCapabilitiesResult").Should().Equal(JsonNames(typeof(ConnectorCapabilitiesResponse)));

    [Fact]
    public void GenericRow_GatesOnIdentifiersTheBackendActuallyEmits()
    {
        var vocabulary = WireList((ConnectorCapabilities)Enum.GetValues<ConnectorCapabilities>().Cast<int>().Sum());
        foreach (var flag in new[]
                 {
                     ConnectorCapabilities.TestConnection, ConnectorCapabilities.Discovery,
                     ConnectorCapabilities.Sync, ConnectorCapabilities.IncrementalSync,
                 })
        {
            vocabulary.Should().Contain(Wire(flag));
            GenericRow.Should().Contain($"'{Wire(flag)}'");
        }
    }

    [Fact]
    public void ClientRoute_IsTheConnectorIdAddressedCapabilitiesRead()
    {
        var client = Read("apps", "web-dashboard", "src", "services", "connectorReadApi.ts");
        client.Should().Contain("`/v1/connectors/${connectorId}/capabilities`");
        var controller = Read("services", "orqentra-api", "src", "OrqentraApi", "Controllers", "ConnectorsController.cs");
        controller.Should().Contain("[HttpGet(\"{id:guid}/capabilities\")]");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void BusinessCentral_EffectiveCapabilities_HaveNoBackfillAndNoPolling(bool pollingExecutable)
    {
        var declared = BusinessCentralTestData.Adapter().Descriptor.Capabilities;
        var effective = ConnectorCapabilitiesResponse.EffectiveCapabilities(declared, pollingExecutable);

        WireList(effective).Should().Equal("discovery", "incremental_sync", "sync", "test_connection");
        effective.HasFlag(ConnectorCapabilities.Backfill).Should().BeFalse();
        effective.HasFlag(ConnectorCapabilities.Polling).Should().BeFalse();
    }

    [Fact]
    public void Polling_IsRuntimeGated_NeverReportedWhenNotExecutable()
    {
        var all = ConnectorCapabilities.TestConnection | ConnectorCapabilities.Sync | ConnectorCapabilities.Polling;
        ConnectorCapabilitiesResponse.EffectiveCapabilities(all, pollingExecutable: false)
            .HasFlag(ConnectorCapabilities.Polling).Should().BeFalse();
    }
}
