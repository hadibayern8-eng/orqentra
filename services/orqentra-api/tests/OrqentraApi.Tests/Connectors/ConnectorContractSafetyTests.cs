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
        });

        dependencies.Should().NotContain(typeof(IConnectorAdapter));
        dependencies.Should().NotContain(typeof(IConnectorAdapterResolver));
    }

    [Fact]
    public void OnlyTheControlPlaneControllerConsumesTheResolver()
    {
        // Phase A asserted NO controller took the resolver. Phase B deliberately introduces exactly
        // one consumer — the read-only capabilities route on ConnectorsController — so this test was
        // narrowed rather than deleted: the point it protects is still "generic routing does not
        // spread silently", which now means "spreads to exactly one known place".
        var controllers = typeof(OdooConnectorController).Assembly
            .GetTypes()
            .Where(t => typeof(Microsoft.AspNetCore.Mvc.ControllerBase).IsAssignableFrom(t) && !t.IsAbstract);

        var consumers = controllers
            .Where(c => c.GetConstructors()
                .SelectMany(ctor => ctor.GetParameters())
                .Any(p => p.ParameterType == typeof(IConnectorAdapterResolver)))
            .Select(c => c.Name)
            .ToList();

        consumers.Should().BeEquivalentTo([nameof(ConnectorsController)]);
    }

    [Fact]
    public void NoGenericExecutionRouteExistsYet()
    {
        // Phase B is READ ONLY. Generic execute/sync/discovery/backfill/configure routes belong to
        // Phase C. A new generic mutating route should be a deliberate decision, not something a
        // frontend discovers.
        var genericExecutionVerbs = typeof(ConnectorsController)
            .GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
            .Where(m => m.Name is "Sync" or "Discovery" or "Backfill" or "Configure" or "Execute")
            .Select(m => m.Name)
            .ToList();

        genericExecutionVerbs.Should().BeEmpty(
            "generic execution through the adapter is Phase C; Phase B exposes capabilities only");
    }
}
