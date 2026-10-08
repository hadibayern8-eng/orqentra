using System.Reflection;
using System.Text.RegularExpressions;
using FluentAssertions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using OrqentraApi.Auth;
using OrqentraApi.Controllers;

namespace OrqentraApi.Tests.Entities;

/// <summary>
/// Build Order Step 13, S13-6 — permanent structural guards for the entity / proposal API. Pins what must never drift:
/// the policy names and their explicit role sets; exactly five routes with their policies; the API never holding or using
/// resolver-only authority (<c>evidence_changed</c>) or the evidence columns; no insert / delete; and no cache, Kafka,
/// Redis, graph or HTTP dependency in the entity module.
/// </summary>
public sealed class EntityApiGuardTests
{
    [Fact]
    public void ThePolicies_AreExactlyTheApprovedRoleSets_OverTheV028Vocabulary()
    {
        EntityAuthorization.ReadPolicyName.Should().Be("EntityRead");
        EntityAuthorization.ManagePolicyName.Should().Be("EntityManage");
        EntityAuthorization.ReadRoles.Should().BeEquivalentTo(["admin", "analyst"]);
        EntityAuthorization.ManageRoles.Should().BeEquivalentTo(["admin"]);
        EntityAuthorization.ReadRoles.Concat(EntityAuthorization.ManageRoles).Should().OnlyContain(r => OrganizationRoles.All.Contains(r));
    }

    [Fact]
    public void TheHost_RegistersBothPolicies_WithThoseRoleSets_AndNothingElse()
    {
        using var host = new ApiWebApplicationFactory();
        var options = host.Services.GetRequiredService<IOptions<AuthorizationOptions>>().Value;
        foreach (var (name, roles) in new[]
                 {
                     (EntityAuthorization.ReadPolicyName, EntityAuthorization.ReadRoles),
                     (EntityAuthorization.ManagePolicyName, EntityAuthorization.ManageRoles),
                 })
        {
            var policy = options.GetPolicy(name);
            policy.Should().NotBeNull(name);
            var requirement = policy!.Requirements.OfType<OrganizationRoleRequirement>().Should().ContainSingle().Subject;
            requirement.AllowedRoles.Should().BeEquivalentTo(roles);
            policy.Requirements.OfType<Microsoft.AspNetCore.Authorization.Infrastructure.DenyAnonymousAuthorizationRequirement>()
                .Should().ContainSingle();
        }
    }

    [Fact]
    public void TheController_HasExactlyTheFiveFrozenRoutes_WithTheirPolicies()
    {
        typeof(EntitiesController).GetCustomAttribute<RouteAttribute>()!.Template.Should().Be("v1/entities");
        typeof(EntitiesController).GetCustomAttributes<AuthorizeAttribute>().Select(a => a.Policy)
            .Should().Equal(EntityAuthorization.ReadPolicyName);
        typeof(EntitiesController).GetCustomAttributes<AllowAnonymousAttribute>().Should().BeEmpty();

        var routes = typeof(EntitiesController).GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
            .Select(m => (Method: m, Http: m.GetCustomAttribute<HttpMethodAttribute>()))
            .Where(x => x.Http is not null)
            .Select(x => (Verb: x.Http!.HttpMethods.Single(), Template: x.Http.Template ?? "",
                Policies: x.Method.GetCustomAttributes<AuthorizeAttribute>().Select(a => a.Policy).ToList(),
                Anonymous: x.Method.GetCustomAttributes<AllowAnonymousAttribute>().Any()))
            .ToList();

        routes.Select(r => $"{r.Verb} {r.Template} [{string.Join(",", r.Policies)}]").Should().BeEquivalentTo([
            "GET  []",
            "GET proposals []",
            "GET {entityId} []",
            "POST proposals/{proposalId}/approve [EntityManage]",
            "POST proposals/{proposalId}/reject [EntityManage]",
        ]);
        routes.Should().OnlyContain(r => !r.Anonymous);
        routes.Should().NotContain(r => r.Template.Contains(":guid"), "a {id:guid} constraint can never match ent_<uuid>");
    }

    [Fact]
    public void TheApi_NeverNamesResolverOnlyAuthority_OrTheEvidenceColumns()
    {
        foreach (var file in SourceFiles())
        {
            var code = Code(File.ReadAllText(file));
            code.Should().NotContain("evidence_changed", "{0}: only the resolver may supersede for changed evidence", file);
            code.Should().NotContain("subject_evidence_digest", "{0}", file);
            code.Should().NotContain("evidence_fingerprint", "{0}", file);
            code.Should().NotContain("orqentra_resolve", "{0}", file);
        }
    }

    [Fact]
    public void TheEntityModule_OnlyUpdatesTheGrantedColumns_AndNeverInsertsOrDeletes()
    {
        var repository = Code(File.ReadAllText(Path.Combine(EntitiesDir(), "PostgresEntityRegistryRepository.cs")));
        Regex.IsMatch(repository, @"(?i)\b(INSERT\s+INTO|DELETE\s+FROM|TRUNCATE|ALTER\s+|CREATE\s+|GRANT\s+|SET\s+ROLE)\b")
            .Should().BeFalse("the resolver alone creates entity rows and nothing deletes them");
        var updates = Regex.Matches(repository, @"(?is)UPDATE\s+(\w+)\s+SET\s+(.*?)\s+WHERE").Select(m =>
            m.Groups[1].Value + ":" + string.Join(",", Regex.Matches(m.Groups[2].Value, @"(\w+)\s*=").Select(c => c.Groups[1].Value)))
            .ToList();
        updates.Should().BeEquivalentTo([
            "entity_aliases:canonical_id",
            "entity_canonical:merged_into_id",
            "entity_canonical:status,merged_into_id,merged_at",
            "entity_merge_proposals:status,superseded_at,superseded_reason",
            "entity_merge_proposals:status,reviewed_by,reviewed_at",
        ]);
        repository.Should().Contain("superseded_reason = 'entity_merged'");
        repository.Should().Contain("set_config('app.current_organization_id', @org, true)");

        // subject_alias_id is read inside the approval transaction (the lock order) and nowhere else in the module.
        foreach (var file in Directory.EnumerateFiles(EntitiesDir(), "*.cs", SearchOption.AllDirectories)
                     .Append(Path.Combine(SrcDir(), "Controllers", "EntitiesController.cs")))
        {
            var code = Code(File.ReadAllText(file));
            if (file.EndsWith("PostgresEntityRegistryRepository.cs", StringComparison.Ordinal))
                Regex.Matches(code, "subject_alias_id").Should().HaveCount(1);
            else
                code.Should().NotContain("subject_alias_id", "{0}", file).And.NotContain("founding_canonical_id");
        }
    }

    [Fact]
    public void TheEntityModule_HasNoCacheKafkaRedisGraphOrHttpDependency()
    {
        foreach (var file in Directory.EnumerateFiles(EntitiesDir(), "*.cs", SearchOption.AllDirectories)
                     .Append(Path.Combine(SrcDir(), "Controllers", "EntitiesController.cs")))
        {
            var code = Code(File.ReadAllText(file));
            Regex.IsMatch(code, @"(?i)\b(Redis|StackExchange|Kafka|Confluent|IDistributedCache|IMemoryCache|HttpClient|Neo4j|DEPENDS_ON|ClickHouse)\b")
                .Should().BeFalse("{0}", file);
        }
    }

    [Fact]
    public void TheEntityModule_CarriesNoConnectionStringOrCredential_AndConnectsOnlyThroughConfiguration()
    {
        foreach (var file in Directory.EnumerateFiles(EntitiesDir(), "*.cs", SearchOption.AllDirectories)
                     .Append(Path.Combine(SrcDir(), "Controllers", "EntitiesController.cs")))
        {
            var code = Code(File.ReadAllText(file));
            Regex.IsMatch(code, @"(?i)(Host\s*=|Server\s*=|Password\s*=|Username\s*=|User\s+Id\s*=|orqentra-postgres|orqentra_dev|5432)")
                .Should().BeFalse("{0} must not carry a connection target or credential", file);
        }
        Code(File.ReadAllText(Path.Combine(EntitiesDir(), "PostgresEntityRegistryRepository.cs")))
            .Should().Contain("config.GetConnectionString(\"Postgres\")", "the one configured least-privilege connection");
    }

    // ── helpers ──────────────────────────────────────────────────────────────────────────────────────────

    private static string Code(string text)
        => Regex.Replace(Regex.Replace(text, @"(?m)^\s*//.*$", ""), @"/\*.*?\*/", "", RegexOptions.Singleline);

    private static IEnumerable<string> SourceFiles()
        => Directory.EnumerateFiles(SrcDir(), "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}")
                        && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}"));

    private static string EntitiesDir() => Path.Combine(SrcDir(), "Entities");

    private static string SrcDir()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, "migrations", "postgresql"))) dir = dir.Parent;
        dir.Should().NotBeNull();
        return Path.Combine(dir!.FullName, "services", "orqentra-api", "src", "OrqentraApi");
    }
}
