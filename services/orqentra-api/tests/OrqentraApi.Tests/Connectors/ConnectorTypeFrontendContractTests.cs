using System.Reflection;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using FluentAssertions;
using OrqentraApi.Connectors.Dto;
using OrqentraApi.Connectors.Models;

namespace OrqentraApi.Tests.Connectors;

/// <summary>
/// AF-1 — the dashboard's typed client for <c>GET /v1/connector-types</c>
/// (<c>apps/web-dashboard/src/types/connectorType.ts</c>) must model EXACTLY the backend wire contract: every JSON property
/// of the AC-0 response DTOs, and nothing invented. Compared field-for-field, so either side drifting fails here.
/// </summary>
public sealed class ConnectorTypeFrontendContractTests
{
    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, "migrations", "postgresql")))
            dir = dir.Parent;
        dir.Should().NotBeNull();
        return dir!.FullName;
    }

    private static readonly string Ts = File.ReadAllText(
        Path.Combine(RepoRoot(), "apps", "web-dashboard", "src", "types", "connectorType.ts"));

    private static IReadOnlyList<string> JsonNames(Type t) => t
        .GetProperties(BindingFlags.Public | BindingFlags.Instance)
        .Select(p => p.GetCustomAttribute<JsonPropertyNameAttribute>()?.Name)
        .Where(n => n is not null).Select(n => n!).Order(StringComparer.Ordinal).ToList();

    /// <summary>The field names of one exported TS interface, or of an inline object type assigned to a field.</summary>
    private static IReadOnlyList<string> TsFields(string body) => Regex
        .Matches(body, @"^\s*([a-z_]+)\??:", RegexOptions.Multiline)
        .Select(m => m.Groups[1].Value).Order(StringComparer.Ordinal).ToList();

    private static string TsInterface(string name)
    {
        var m = Regex.Match(Ts, @"export interface " + name + @" \{(?<body>.*?)^\}", RegexOptions.Singleline | RegexOptions.Multiline);
        m.Success.Should().BeTrue(name);
        // Inline object types are compared separately: strip their contents from the interface's own field list.
        return Regex.Replace(m.Groups["body"].Value, @"\{[^{}]*\}", "{}");
    }

    private static IReadOnlyList<string> TsInlineFields(string iface, string field)
    {
        var body = Regex.Match(Ts, @"export interface " + iface + @" \{(?<body>.*?)^\}", RegexOptions.Singleline | RegexOptions.Multiline).Groups["body"].Value;
        var inline = Regex.Match(body, field + @": \{(?<inner>[^{}]*)\}");
        inline.Success.Should().BeTrue($"{iface}.{field}");
        return Regex.Matches(inline.Groups["inner"].Value, @"([a-z_]+):").Select(x => x.Groups[1].Value).Order(StringComparer.Ordinal).ToList();
    }

    [Fact]
    public void ConnectorType_MatchesConnectorTypeResponse()
        => TsFields(TsInterface("ConnectorType")).Should().Equal(JsonNames(typeof(ConnectorTypeResponse)));

    [Fact]
    public void RegistrationDefaults_MatchConnectorRegistrationDefaultsResponse()
        => TsFields(TsInterface("ConnectorTypeRegistrationDefaults")).Should().Equal(JsonNames(typeof(ConnectorRegistrationDefaultsResponse)));

    [Fact]
    public void EventDefinitions_MatchTheRegistrationWireModel()
        => TsFields(TsInterface("ConnectorTypeEventDefinition")).Should().Equal(JsonNames(typeof(EventTypeDefinition)));

    [Fact]
    public void Policies_MatchRetryAndRateLimitPolicies()
    {
        TsInlineFields("ConnectorTypeRegistrationDefaults", "retry_policy").Should().Equal(JsonNames(typeof(RetryPolicy)));
        TsInlineFields("ConnectorTypeRegistrationDefaults", "rate_limit_policy").Should().Equal(JsonNames(typeof(RateLimitPolicy)));
    }
}
