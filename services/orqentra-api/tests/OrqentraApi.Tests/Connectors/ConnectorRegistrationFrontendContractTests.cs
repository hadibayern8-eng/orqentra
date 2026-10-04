using System.ComponentModel.DataAnnotations;
using System.Reflection;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using FluentAssertions;
using OrqentraApi.Connectors.Dto;

namespace OrqentraApi.Tests.Connectors;

/// <summary>
/// AF-2 — the dashboard's typed body for <c>POST /v1/connectors</c>
/// (<c>apps/web-dashboard/src/types/connectorRegistration.ts</c>) must stay a faithful subset of the backend
/// <see cref="RegisterConnectorRequest"/>: every field it sends exists on the DTO under that JSON name, every
/// <c>[Required]</c> DTO field is sent, and the server-owned <c>credential_ref</c> is never part of it.
/// </summary>
public sealed class ConnectorRegistrationFrontendContractTests
{
    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, "migrations", "postgresql")))
            dir = dir.Parent;
        dir.Should().NotBeNull();
        return dir!.FullName;
    }

    private static readonly IReadOnlyList<string> TsFields = ReadTsFields();

    private static IReadOnlyList<string> ReadTsFields()
    {
        var ts = File.ReadAllText(Path.Combine(RepoRoot(), "apps", "web-dashboard", "src", "types", "connectorRegistration.ts"));
        var m = Regex.Match(ts, @"export interface RegisterConnectorRequest \{(?<body>.*?)^\}", RegexOptions.Singleline | RegexOptions.Multiline);
        m.Success.Should().BeTrue();
        return Regex.Matches(m.Groups["body"].Value, @"^\s*([a-z_]+)\??:", RegexOptions.Multiline)
            .Select(x => x.Groups[1].Value).Order(StringComparer.Ordinal).ToList();
    }

    private static IEnumerable<PropertyInfo> DtoProperties() => typeof(RegisterConnectorRequest)
        .GetProperties(BindingFlags.Public | BindingFlags.Instance)
        .Where(p => p.GetCustomAttribute<JsonPropertyNameAttribute>() is not null);

    private static string JsonName(PropertyInfo p) => p.GetCustomAttribute<JsonPropertyNameAttribute>()!.Name;

    [Fact]
    public void EveryFrontendField_IsARegisterConnectorRequestField()
        => TsFields.Should().BeSubsetOf(DtoProperties().Select(JsonName));

    [Fact]
    public void EveryRequiredBackendField_IsSentByTheFrontend()
        => TsFields.Should().Contain(DtoProperties().Where(p => p.GetCustomAttribute<RequiredAttribute>() is not null).Select(JsonName));

    [Fact]
    public void ServerOwnedFields_AreNeverPartOfTheFrontendRequest()
    {
        TsFields.Should().NotContain("credential_ref");
        TsFields.Should().NotContain(new[] { "organization_id", "connector_id", "enabled", "health", "created_at", "updated_at" });
    }

    [Fact]
    public void TheFrontendRequest_IsExactlyTheApprovedAf2FieldSet()
        => TsFields.Should().Equal(new[]
        {
            "auth_method", "backfill_supported", "connector_type", "event_type_definitions", "incremental_sync_supported",
            "polling_interval_sec", "rate_limit_policy", "retry_policy", "source_system", "transport_mode", "ues_mapping",
            "version",
        });
}
