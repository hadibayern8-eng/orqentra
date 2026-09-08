using Microsoft.Extensions.Logging;
using System.Reflection;
using FluentAssertions;
using OrqentraApi.Connectors;
using OrqentraApi.Connectors.Framework;
using OrqentraApi.Connectors.Odoo;
using OrqentraApi.Controllers;

namespace OrqentraApi.Tests.Connectors;

/// <summary>
/// Structural guarantees about the generic connector framework.
///
/// These are deliberately reflection/architecture tests rather than behavioural ones. The
/// properties they protect — "no credential ever enters a generic contract", "no adapter can reach
/// Kafka or ClickHouse directly", "no operation can execute without a tenant" — are things a future
/// change could quietly violate while every behavioural test still passes. Asserting them against
/// the type system catches the violation at the moment it is introduced.
/// </summary>
public sealed class ConnectorContractSafetyTests
{
    private static IEnumerable<Type> FrameworkTypes =>
        typeof(IConnectorAdapter).Assembly
            .GetTypes()
            .Where(t => t.Namespace == "OrqentraApi.Connectors.Framework" && t.IsPublic);

    // ── 5. No plaintext credential may enter a generic contract ───────────────────────────────

    [Theory]
    [InlineData("password")]
    [InlineData("secret")]
    [InlineData("token")]
    [InlineData("apikey")]
    [InlineData("api_key")]
    [InlineData("credential")]
    [InlineData("passphrase")]
    public void GenericContracts_ExposeNoCredentialShapedMember(string forbidden)
    {
        var offenders = new List<string>();

        foreach (var type in FrameworkTypes)
        {
            foreach (var member in type.GetMembers(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static)
                         .Where(m => m is PropertyInfo or FieldInfo))
            {
                var name = member.Name.Replace("_", "", StringComparison.Ordinal);
                var needle = forbidden.Replace("_", "", StringComparison.Ordinal);

                if (!name.Contains(needle, StringComparison.OrdinalIgnoreCase))
                    continue;

                // A *reference* to a secret's location is not the secret. None exist today, but a
                // future contract may legitimately carry credential_ref, which is already public
                // on ConnectorRecord and is never the value itself.
                if (name.EndsWith("Ref", StringComparison.OrdinalIgnoreCase)
                    || name.EndsWith("Reference", StringComparison.OrdinalIgnoreCase))
                    continue;

                offenders.Add($"{type.Name}.{member.Name}");
            }
        }

        offenders.Should().BeEmpty(
            "generic connector contracts are the types most likely to be logged, serialized or " +
            "returned to a caller — a credential must be resolved from Vault inside the adapter, " +
            "never carried across the generic boundary");
    }

    [Fact]
    public void ExecutionContext_CarriesTenantIdentityButNoCredential()
    {
        var properties = typeof(ConnectorExecutionContext)
            .GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Select(p => p.Name)
            .ToList();

        properties.Should().Contain("OrganizationId");
        properties.Should().BeEquivalentTo("OrganizationId", "ConnectorId", "ActorUserId");
    }

    // ── 6/9. Every operation is structurally tenant-scoped ────────────────────────────────────

    [Fact]
    public void EveryAdapterOperation_RequiresAnExecutionContext()
    {
        var operations = typeof(IConnectorAdapter)
            .GetMethods()
            .Where(m => !m.IsSpecialName)   // exclude the Descriptor property accessor
            .ToList();

        operations.Should().NotBeEmpty();

        foreach (var operation in operations)
        {
            operation.GetParameters().Should().NotBeEmpty($"{operation.Name} must take a context");
            operation.GetParameters()[0].ParameterType
                .Should().Be<ConnectorExecutionContext>(
                    $"{operation.Name} must be tenant-scoped by construction — an operation that " +
                    "could run without an organization would be an all-tenant execution path");
        }
    }

    // ── 15. The ingest/raw-event boundary cannot be bypassed ──────────────────────────────────

    [Fact]
    public void OdooAdapter_CanOnlyDelegate_AndHasNoDirectKafkaOrClickHouseDependency()
    {
        var constructors = typeof(OdooConnectorAdapter).GetConstructors();
        constructors.Should().ContainSingle();

        var dependencies = constructors[0].GetParameters().Select(p => p.ParameterType).ToList();

        // Exactly the three existing Odoo services, nothing else. The adapter therefore cannot
        // publish to Kafka, write ClickHouse, or reach the source system on its own — the raw-event
        // path stays wherever it already was (OdooConnectorService/OdooBackfillService posting to
        // the orqentra-ingest API).
        dependencies.Should().BeEquivalentTo(new[]
        {
            typeof(IOdooConnectorService),
            typeof(IOdooDiscoveryService),
            typeof(IOdooBackfillService),
        });
    }

    [Fact]
    public void GenericFrameworkSurface_ReferencesNoMessagingOrEventStoreType()
    {
        var forbiddenNamespaces = new[] { "Confluent.Kafka", "ClickHouse" };
        var offenders = new List<string>();

        foreach (var type in FrameworkTypes)
        {
            var referenced = type
                .GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly)
                .SelectMany(m => m.GetParameters().Select(p => p.ParameterType).Append(m.ReturnType))
                .Concat(type.GetProperties(BindingFlags.Public | BindingFlags.Instance).Select(p => p.PropertyType));

            foreach (var referencedType in referenced)
            {
                var ns = referencedType.Namespace ?? "";
                if (forbiddenNamespaces.Any(f => ns.StartsWith(f, StringComparison.Ordinal)))
                {
                    offenders.Add($"{type.Name} -> {referencedType.FullName}");
                }
            }
        }

        offenders.Should().BeEmpty(
            "connectors publish raw events through the ingest API; the generic execution contract " +
            "must not give any adapter a direct path to Kafka or the event store");
    }

    // ── 16. The cross-tenant scheduler fence is untouched ─────────────────────────────────────

    [Fact]
    public void CrossTenantEnumeration_RemainsFencedAndUnreachableFromTheFramework()
    {
        // The fence itself still exists on the repository contract.
        typeof(IConnectorRepository)
            .GetMethod(nameof(IConnectorRepository.ListAllEnabledBySourceSystemAsync))
            .Should().NotBeNull();

        // And the generic framework offers no alternative route to it: nothing in the framework
        // takes a bare source system and returns connector records across tenants.
        var frameworkMethods = FrameworkTypes
            .SelectMany(t => t.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly))
            .Where(m => !m.IsSpecialName);

        foreach (var method in frameworkMethods)
        {
            var returnsConnectorCollection =
                method.ReturnType.IsGenericType
                && method.ReturnType.GetGenericArguments()
                    .Any(a => a.Name.Contains("ConnectorRecord", StringComparison.Ordinal));

            returnsConnectorCollection.Should().BeFalse(
                $"{method.DeclaringType?.Name}.{method.Name} must not become a cross-tenant " +
                "connector enumeration path; that requires a dedicated scheduler identity design");
        }
    }

    // ── 12. Existing Odoo routes are untouched by Phase A ─────────────────────────────────────

    [Fact]
    public void OdooController_StillDependsOnTheOdooServicesDirectly_NotOnTheGenericAdapter()
    {
        var constructors = typeof(OdooConnectorController).GetConstructors();
        constructors.Should().ContainSingle();

        var dependencies = constructors[0].GetParameters().Select(p => p.ParameterType).ToList();

        // Phase A is additive. The Odoo routes keep returning the rich Odoo DTOs by calling the
        // Odoo services directly; routing them through the generic adapter would silently change
        // response shapes for the existing frontend.
        dependencies.Should().BeEquivalentTo(new[]
        {
            typeof(IOdooConnectorService),
            typeof(IOdooDiscoveryService),
            typeof(IOdooBackfillService),
            // D5-B: the retired legacy configuration routes are 410 tombstones, and their one
            // remaining behaviour is to record that a stale client called them. That evidence goes
            // to structured telemetry rather than to audit_log — a retired endpoint mutates
            // nothing, and there is no rate limiter anywhere in this codebase to keep an
            // append-only, read-surface-less table usable under a looping browser tab.
            typeof(ILogger<OdooConnectorController>),
        });

        dependencies.Should().NotContain(typeof(IConnectorAdapter));
        dependencies.Should().NotContain(typeof(IConnectorAdapterResolver));
    }

    /// <summary>
    /// THE RETIRED ROUTES MUST NOT LOOK ANYTHING UP.
    ///
    /// This detector exists because injection I31 — adding a sole-instance resolution to the
    /// tombstone purely to enrich its telemetry — went UNDETECTED.
    ///
    /// A retired endpoint must do nothing but authorize, log safely, and answer 410. A connector
    /// lookup there puts a database read back on a path whose entire contract is that it performs
    /// no work, and it would let the response time of a retired route disclose whether a connector
    /// exists — an existence oracle on a route that is supposed to be inert.
    /// </summary>
    [Fact]
    public void TheRetiredLegacyRoutes_ResolveNoConnector()
    {
        var source = File.ReadAllText(Path.Combine(
            RepoRoot(), "src/OrqentraApi/Controllers/OdooConnectorController.cs"));

        var start = source.IndexOf("RetiredLegacyConfigurationRoute(string route)", StringComparison.Ordinal);
        start.Should().BeGreaterThan(0, "the tombstone helper must exist");
        var body = source[start..(source.IndexOf("\n    }", start, StringComparison.Ordinal))];

        foreach (var forbidden in new[]
                 {
                     "ResolveSoleInstanceAsync", "RequireSoleInstanceAsync",
                     "TryResolveSoleConnectorIdAsync", "RequireSoleConnectorIdAsync",
                     "GetConnectorAsync", "odooService",
                 })
        {
            body.Should().NotContain(forbidden,
                $"the tombstone must not call {forbidden}: it answers 410 without touching the " +
                "database, and there is no connector id for it to log");
        }
    }

    [Fact]
    public void OnlyKnownControllersConsumeTheResolver()
    {
        // The list has grown deliberately, one phase at a time, and is asserted exactly so growth
        // is always a decision rather than a drift:
        //   Phase A    — no controller consumed the resolver at all.
        //   Phase B    — ConnectorsController, for the read-only capabilities route.
        //   Phase C2   — ConnectorExecutionController, for the generic execution routes.
        //   Phase C+1-C1 — ConnectorReadController: the adapter registry (never the history-provider
        //     registry) is the authority for whether a source_system is supported at all, so the
        //     generic sync-history route consumes this resolver too — see its class-level doc comment.
        // A fourth name appearing here means generic routing spread somewhere unreviewed.
        var controllers = typeof(OdooConnectorController).Assembly
            .GetTypes()
            .Where(t => typeof(Microsoft.AspNetCore.Mvc.ControllerBase).IsAssignableFrom(t) && !t.IsAbstract);

        var consumers = controllers
            .Where(c => c.GetConstructors()
                .SelectMany(ctor => ctor.GetParameters())
                .Any(p => p.ParameterType == typeof(IConnectorAdapterResolver)))
            .Select(c => c.Name)
            .ToList();

        consumers.Should().BeEquivalentTo(
            [nameof(ConnectorsController), nameof(ConnectorExecutionController), nameof(ConnectorReadController)]);
    }

    [Fact]
    public void NoGenericConfigureRouteExistsYet()
    {
        // Phase C2 added generic execution (test-connection, discovery, sync, backfill) but
        // deliberately NOT generic configure: connector configuration schemas differ substantially
        // between source systems, and forcing Odoo/WinCC/Slack config into one DTO prematurely
        // would bake in the wrong shape. Configuration stays source-specific until designed.
        var configureActions = typeof(ConnectorExecutionController)
            .GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
            .Concat(typeof(ConnectorsController)
                .GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly))
            .Where(m => m.Name.Contains("Configure", StringComparison.Ordinal))
            .Select(m => m.Name)
            .ToList();

        configureActions.Should().BeEmpty(
            "generic connector configuration is not part of Phase C2");
    }

    [Fact]
    public void GenericExecutionControllerContainsNoSourceSystemBranching()
    {
        // Dispatch belongs to IConnectorAdapterResolver. An `if (source_system == "odoo")` here
        // would make the "generic" routes quietly Odoo-specific and break the moment a second
        // adapter is registered.
        // Comments are stripped first: the controller's own documentation explains WHY there is no
        // `if (source_system == "odoo")`, and a prose mention of the pattern is not the pattern.
        var source = StripComments(File.ReadAllText(Path.Combine(
            RepoRoot(), "src/OrqentraApi/Controllers/ConnectorExecutionController.cs")));

        source.Should().NotContain("== \"odoo\"");
        source.Should().NotContain("SourceSystem ==");
        source.Should().NotContain("OdooSourceSystem");
    }

    /// <summary>Removes // and /* */ comments so prose about a pattern is not read as the pattern.</summary>
    private static string StripComments(string source)
    {
        var withoutBlock = System.Text.RegularExpressions.Regex.Replace(
            source, @"/\*.*?\*/", "", System.Text.RegularExpressions.RegexOptions.Singleline);
        return System.Text.RegularExpressions.Regex.Replace(
            withoutBlock, @"//.*?$", "", System.Text.RegularExpressions.RegexOptions.Multiline);
    }

    /// <summary>Walks up from the test assembly to the orqentra-api project root.</summary>
    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, "src", "OrqentraApi")))
            dir = dir.Parent;

        dir.Should().NotBeNull("the orqentra-api project root must be locatable");
        return dir!.FullName;
    }
}
