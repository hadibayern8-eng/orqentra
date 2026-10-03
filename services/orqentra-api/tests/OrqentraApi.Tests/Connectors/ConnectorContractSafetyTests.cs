using Microsoft.Extensions.Logging;
using System.Reflection;
using FluentAssertions;
using OrqentraApi.Auth;
using OrqentraApi.Connectors;
using OrqentraApi.Connectors.Framework;
using OrqentraApi.Connectors.Framework.Execution;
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

        // Provenance was added by the live test-connection cutover: request id and socket peer
        // address, for the audit trail. It is DESCRIPTIVE ONLY — a separate structural guard proves
        // neither identifier reaches eligibility, the verification candidate, a runtime builder or a
        // connection tester, so it can never become an authorization or eligibility input.
        //
        // Still no credential of any kind, which is what this test exists to hold.
        properties.Should().BeEquivalentTo(
            "OrganizationId", "ConnectorId", "ActorUserId", "Provenance");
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

        // Exactly the three existing Odoo services plus the GENERIC test-connection orchestrator,
        // nothing else. The adapter therefore cannot publish to Kafka, write ClickHouse, or reach
        // the source system on its own — the raw-event path stays wherever it already was
        // (OdooConnectorService/OdooBackfillService posting to the orqentra-ingest API).
        //
        // The orchestrator was added by the live test-connection cutover. Note what is ABSENT and
        // must stay absent: no IConnectorConfigurationRepository, so the adapter cannot reach the
        // verification compare-and-set; and no audit writer, because the mandatory audit pair is
        // owned by the orchestrator rather than by each source that remembers to call it.
        dependencies.Should().BeEquivalentTo(new[]
        {
            typeof(IOdooConnectorService),
            typeof(IOdooDiscoveryService),
            typeof(IOdooBackfillService),
            typeof(IConnectorTestConnectionOrchestrator<OdooRuntimeConfiguration>),
        });

        dependencies.Should().NotContain(typeof(IConnectorConfigurationRepository),
            "a source adapter must not be able to reach the verification CAS");
        dependencies.Should().NotContain(typeof(IConnectorTestConnectionAudit),
            "audit is owned by the generic orchestrator, not by each source adapter");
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

    // ── 16. Cross-tenant enumeration is unreachable from the request contract and the framework ──

    [Fact]
    public void CrossTenantEnumeration_RemainsFencedAndUnreachableFromTheFramework()
    {
        // SI-3: the request repository contract has NO cross-tenant method at all (the fenced one was deleted, not
        // re-enabled); the fleet is read only by the dedicated scheduler identity, outside the request graph.
        typeof(IConnectorRepository).GetMethod("ListAllEnabledBySourceSystemAsync").Should().BeNull();
        typeof(IConnectorRepository).GetMethods()
            .Where(m => m.GetParameters().All(p => p.Name != "organizationId" && p.ParameterType != typeof(OrqentraApi.Connectors.Models.ConnectorRecord)))
            .Where(m => m.ReturnType.IsGenericType
                && m.ReturnType.GetGenericArguments().Any(a => a.Name.Contains("ConnectorRecord", StringComparison.Ordinal)))
            .Select(m => m.Name)
            .Should().BeEmpty("no request-repository method returns connector records without an organization");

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
    ///
    /// C+1 added the second helper, for the retired READS. Both are held to the same list, and the
    /// list forbids ANY asynchronous work outright: a tombstone that awaits something is doing
    /// something, whatever it happens to be called.
    /// </summary>
    [Theory]
    [InlineData("RetiredLegacyConfigurationRoute(string route)")]
    [InlineData("RetiredLegacyReadRoute(string route, string message)")]
    public void TheRetiredLegacyRoutes_ResolveNoConnector(string helperSignature)
    {
        var source = StripComments(File.ReadAllText(Path.Combine(
            RepoRoot(), "src/OrqentraApi/Controllers/OdooConnectorController.cs")));

        var start = source.IndexOf(helperSignature, StringComparison.Ordinal);
        start.Should().BeGreaterThan(0, "the tombstone helper {0} must exist", helperSignature);
        var body = source[start..(source.IndexOf("\n    }", start, StringComparison.Ordinal))];

        foreach (var forbidden in TombstoneForbiddenReferences)
        {
            body.Should().NotContain(forbidden,
                $"the tombstone must not reference {forbidden}: it answers 410 without touching the " +
                "database, Vault or the network, and there is no connector id for it to log");
        }
    }

    /// <summary>
    /// THE TWO RETIRED READS ARE ONE-LINE, SYNCHRONOUS DELEGATIONS TO THE READ TOMBSTONE.
    ///
    /// The helper guard above proves the helper is inert; this proves the ACTIONS cannot do work
    /// around it. Synchronous is the strong half: an action returning a plain IActionResult cannot
    /// await a service, a repository, Vault or the network at all, so a regression that restores
    /// "look the connector up first" must change the signature — which fails here — rather than
    /// slip a call in beside the tombstone.
    /// </summary>
    [Theory]
    [InlineData(nameof(OdooConnectorController.SyncHistory), "sync-history")]
    [InlineData(nameof(OdooConnectorController.GetDiscovery), "discovery")]
    public void TheRetiredReadActions_AreSynchronousDelegationsToTheTombstone(string action, string template)
    {
        var method = typeof(OdooConnectorController).GetMethod(
            action, BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly);
        method.Should().NotBeNull("{0} must stay registered — as a tombstone", action);

        Verb(method!).Should().Be("GET");
        Template(method!).Should().Be(template);
        method!.ReturnType.Should().Be(typeof(Microsoft.AspNetCore.Mvc.IActionResult),
            "a synchronous action cannot await anything, so it cannot look anything up");
        method.GetParameters().Should().BeEmpty("a tombstone binds nothing from the request");

        var source = StripComments(File.ReadAllText(Path.Combine(
            RepoRoot(), "src/OrqentraApi/Controllers/OdooConnectorController.cs")));
        var start = source.IndexOf($"public IActionResult {action}() => RetiredLegacyReadRoute(",
            StringComparison.Ordinal);
        start.Should().BeGreaterThan(0,
            "{0} must be exactly an expression-bodied delegation to RetiredLegacyReadRoute", action);

        var expression = source[start..source.IndexOf(';', start)];
        foreach (var forbidden in TombstoneForbiddenReferences)
            expression.Should().NotContain(forbidden, "{0} delegates to the tombstone and nothing else", action);
    }

    /// <summary>What no tombstone may reference: lookup, services, repositories, Vault, network, async.</summary>
    private static readonly string[] TombstoneForbiddenReferences =
    [
        "ResolveSoleInstanceAsync", "RequireSoleInstanceAsync",
        "TryResolveSoleConnectorIdAsync", "RequireSoleConnectorIdAsync",
        "GetConnectorAsync", "GetSyncHistoryAsync", "GetLatestSnapshotAsync", "GetSyncPlanAsync",
        "odooService", "discoveryService", "backfillService",
        "Repository", "SecretStore", "HttpClient",
        "RequestServices", "GetService", "await", "Async(",
    ];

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

    // ── Phase C+1: the source-wide legacy READ boundary, RETIRED ───────────────
    //
    // C+1-D moved every production frontend read onto connector-ID routes and C+1-E froze that
    // caller-free reality. The C+1 retirement then acted on it: sync-history and discovery are
    // inert, authenticated 410 tombstones; the connector-record read and sync-plan are deleted. The
    // guards below pin that FINAL state, so a read cannot quietly come back to life.

    /// <summary>
    /// THE SOURCE-WIDE ODOO ROUTE INVENTORY, PINNED EXACTLY.
    ///
    /// One assertion carries several properties that would otherwise need separate, drift-prone
    /// tests:
    ///
    ///   - the only source-wide GETs left are the three tombstones — config (D5-B), sync-history and
    ///     discovery (C+1) — and the deleted connector-record and sync-plan reads stay absent;
    ///   - the four operational POSTs survive with their exact policies, so a broad edit of this
    ///     controller during a read cleanup cannot retire an execution route by accident;
    ///   - the already-retired D5-B configuration tombstones stay classified as their own thing;
    ///   - a NEW source-wide route — a fourth legacy read especially — fails this test until
    ///     somebody records the decision here.
    ///
    /// Policies are read as the union of action and controller attributes, so this reflects what
    /// ASP.NET actually enforces rather than what a single attribute happens to say.
    /// </summary>
    [Fact]
    public void SourceWideOdooRoutes_AreExactlyTheKnownCompatibilitySurface()
    {
        var actual = SourceWideOdooActions()
            .Select(a => $"{Verb(a)} {Template(a)} [{PolicyOf(a)}] -> {a.Name}")
            .OrderBy(s => s, StringComparer.Ordinal)
            .ToList();

        actual.Should().BeEquivalentTo(new[]
        {
            // C+1 read TOMBSTONES (410 ENDPOINT_RETIRED). Still ConnectorRead-protected.
            $"GET sync-history [{ConnectorAuthorization.ReadPolicyName}] -> SyncHistory",
            $"GET discovery [{ConnectorAuthorization.ReadPolicyName}] -> GetDiscovery",

            // D5-B configuration tombstones (410 ODOO_LEGACY_CONFIGURATION_RETIRED), unchanged.
            $"GET config [{ConnectorAuthorization.ReadPolicyName}] -> GetConfig",
            $"POST configure [{ConnectorAuthorization.ManagePolicyName}] -> Configure",

            // DELETED in C+1, and deliberately absent from this list: the connector-record read
            // (GET, empty template) and GET sync-plan.

            // Operational POSTs — explicitly OUT of C+1 and preserved unchanged.
            $"POST test-connection [{ConnectorAuthorization.OperatePolicyName}] -> TestConnection",
            $"POST sync-now [{ConnectorAuthorization.OperatePolicyName}] -> SyncNow",
            $"POST discovery/run [{ConnectorAuthorization.OperatePolicyName}] -> RunDiscovery",
            $"POST backfill [{ConnectorAuthorization.ManagePolicyName}] -> Backfill",
        });
    }

    /// <summary>
    /// The four operational source-wide POSTs are still registered, with their exact policies.
    ///
    /// Deliberately separate from the inventory above and deliberately narrow: this is the single
    /// assertion a reviewer looks at to answer "did the read cleanup touch execution?". It states
    /// the four routes positively rather than relying on an exact-set match to have covered them.
    /// </summary>
    [Fact]
    public void SourceWideOdooOperationalPosts_RemainRegisteredAndUnchangedByTheReadGuard()
    {
        var posts = SourceWideOdooActions()
            .Where(a => Verb(a) == "POST" && a.Name != nameof(OdooConnectorController.Configure))
            .ToDictionary(Template, PolicyOf, StringComparer.Ordinal);

        posts.Should().BeEquivalentTo(new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["test-connection"] = ConnectorAuthorization.OperatePolicyName,
            ["sync-now"]        = ConnectorAuthorization.OperatePolicyName,
            ["discovery/run"]   = ConnectorAuthorization.OperatePolicyName,
            ["backfill"]        = ConnectorAuthorization.ManagePolicyName,
        });
    }

    /// <summary>
    /// SOLE-INSTANCE RESOLUTION IS CONFINED TO THE LEGACY CONTROLLER.
    ///
    /// "The organization's Odoo connector" is only unambiguous while a tenant owns one. The legacy
    /// routes carry no connector id and so must resolve it; everything else takes the id from the
    /// route. This proves no OTHER controller has acquired the habit.
    /// </summary>
    [Fact]
    public void OnlyTheLegacyOdooController_ResolvesASoleInstance()
    {
        var controllerDir = Path.Combine(RepoRoot(), "src/OrqentraApi/Controllers");

        var offenders = Directory
            .EnumerateFiles(controllerDir, "*.cs", SearchOption.AllDirectories)
            .Where(path => !string.Equals(
                Path.GetFileName(path), "OdooConnectorController.cs", StringComparison.Ordinal))
            .Where(path => SoleInstanceMarkers.Any(
                marker => StripComments(File.ReadAllText(path)).Contains(marker, StringComparison.Ordinal)))
            .Select(Path.GetFileName)
            .ToList();

        offenders.Should().BeEmpty(
            "only the legacy source-wide controller may resolve a tenant's sole Odoo connector; " +
            "found sole-instance resolution in: {0}", string.Join(", ", offenders));
    }

    /// <summary>
    /// THE GENERIC CONNECTOR-ID READS MUST NEVER FALL BACK TO SOURCE-WIDE RESOLUTION.
    ///
    /// This is the regression that would quietly undo C+1: a generic read that, given no connector
    /// or an unknown one, "helpfully" resolves the organization's sole Odoo connector instead of
    /// answering 404. It would reintroduce the exact multi-instance defect C+1-D fixed, and it
    /// would do so on the routes that replaced the legacy ones.
    ///
    /// The positive `connectorId:guid` assertion is also this test's ANTI-VACUITY anchor: if the
    /// file were ever not found, misnamed or emptied, the negative checks would pass silently while
    /// proving nothing, and that assertion fails instead.
    /// </summary>
    [Theory]
    [InlineData("ConnectorReadController.cs")]
    [InlineData("OdooDiscoveryDetailController.cs")]
    public void GenericConnectorIdReads_NeverResolveASoleInstance(string controllerFile)
    {
        var source = StripComments(File.ReadAllText(Path.Combine(
            RepoRoot(), "src/OrqentraApi/Controllers", controllerFile)));

        foreach (var marker in SoleInstanceMarkers)
        {
            source.Should().NotContain(marker,
                "{0} is addressed by connector id and must never fall back to sole-instance " +
                "resolution", controllerFile);
        }

        source.Should().Contain("connectorId:guid",
            "{0}'s routes must keep requiring an explicit connector id", controllerFile);
    }

    /// <summary>
    /// THE SOURCE-WIDE READS ARE EXACTLY THREE TOMBSTONES, AND THE DELETED READS ARE GONE.
    ///
    /// Every surviving source-wide GET is synchronous — a tombstone — so none can reach the
    /// database. The connector-record read and sync-plan are absent by action AND by route template,
    /// so neither can be restored under a new method name without failing here.
    /// </summary>
    [Fact]
    public void TheSourceWideReads_AreExactlyThreeTombstones_AndTheDeletedReadsAreGone()
    {
        var gets = SourceWideOdooActions().Where(a => Verb(a) == "GET").ToList();

        gets.ToDictionary(Template, a => a.Name, StringComparer.Ordinal)
            .Should().BeEquivalentTo(new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["config"]       = nameof(OdooConnectorController.GetConfig),
                ["sync-history"] = nameof(OdooConnectorController.SyncHistory),
                ["discovery"]    = nameof(OdooConnectorController.GetDiscovery),
            });

        gets.Should().OnlyContain(
            a => a.ReturnType == typeof(Microsoft.AspNetCore.Mvc.IActionResult),
            "every surviving source-wide read is a synchronous tombstone; an async one could look " +
            "a connector up");

        const BindingFlags all =
            BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly;
        typeof(OdooConnectorController).GetMethod("Get", all).Should().BeNull(
            "GET /v1/connectors/odoo was deleted; GET /v1/connectors/{id} replaces it");
        typeof(OdooConnectorController).GetMethod("GetSyncPlan", all).Should().BeNull(
            "GET /v1/connectors/odoo/sync-plan was deleted");
        typeof(OdooConnectorController).GetMethod("ResolveSoleInstanceAsync", all).Should().BeNull(
            "the tolerant sole-instance helper served only the retired reads");

        var code = StripComments(File.ReadAllText(Path.Combine(
            RepoRoot(), "src/OrqentraApi/Controllers/OdooConnectorController.cs")));
        code.Should().NotContain("\"sync-plan\"", "no route may be registered at sync-plan");
        code.Should().NotContain("[HttpGet]", "no route may be registered at the bare connector-record path");
    }

    /// <summary>
    /// RETIREMENT MUST NEVER OPEN AN ANONYMOUS SURFACE.
    ///
    /// Authorization is what makes a tombstone answer 401 before 410. The controller keeps its
    /// ConnectorRead default, and nothing on it — the controller or any action — is AllowAnonymous.
    /// </summary>
    [Fact]
    public void TheLegacyOdooController_HasNoAnonymousSurface_AndStaysConnectorReadProtected()
    {
        typeof(OdooConnectorController)
            .GetCustomAttributes<Microsoft.AspNetCore.Authorization.AuthorizeAttribute>(true)
            .Select(a => a.Policy)
            .Should().Contain(ConnectorAuthorization.ReadPolicyName);

        typeof(OdooConnectorController)
            .GetCustomAttributes<Microsoft.AspNetCore.Authorization.AllowAnonymousAttribute>(true)
            .Should().BeEmpty();

        SourceWideOdooActions()
            .Where(a => a.GetCustomAttributes<Microsoft.AspNetCore.Authorization.AllowAnonymousAttribute>(true).Any())
            .Select(a => a.Name)
            .Should().BeEmpty("a retired route must still authenticate its caller first");
    }

    /// <summary>
    /// THE RETIRED READ MEMBERS ARE GONE FROM THE CONTRACTS AND THEIR IMPLEMENTATIONS.
    ///
    /// Leaving a dead member on a contract is what lets a future caller wire itself to it; removing
    /// it from the interface but not the implementation would leave it one cast away. Both halves
    /// are asserted, by reflection, so comments and formatting cannot affect the result.
    /// </summary>
    [Fact]
    public void TheRetiredReadMembers_AreGoneFromTheServiceAndRepositoryContracts()
    {
        static IEnumerable<string> Members(Type t) => t
            .GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly)
            .Where(m => !m.IsSpecialName)
            .Select(m => m.Name);

        Members(typeof(IOdooConnectorService)).Should()
            .NotContain(["GetSyncHistoryAsync", "TryResolveSoleConnectorIdAsync"]);
        Members(typeof(OdooConnectorService)).Should()
            .NotContain(["GetSyncHistoryAsync", "TryResolveSoleConnectorIdAsync"]);

        Members(typeof(IOdooDiscoveryService)).Should().BeEquivalentTo(
            [nameof(IOdooDiscoveryService.RunDiscoveryAsync), nameof(IOdooDiscoveryService.RunDiscoveryWithCoverageAsync)],
            "discovery's service contract is execution only (H1c adds the same run with its observational coverage); "
            + "persisted discovery is read by id");
        Members(typeof(OdooDiscoveryService)).Should()
            .NotContain(["GetLatestSnapshotAsync", "GetSyncPlanAsync"]);
        typeof(OdooDiscoveryService).GetConstructors().Should().ContainSingle()
            .Which.GetParameters().Select(p => p.ParameterType).Should().ContainSingle(
                "the discovery facade holds the operational orchestrator and nothing else");

        Members(typeof(IOdooSyncHistoryRepository)).Should()
            .NotContain("GetRecentRunsAsync")
            .And.Contain(nameof(IOdooSyncHistoryRepository.GetHistoryPageAsync));
        Members(typeof(PostgresOdooSyncHistoryRepository)).Should().NotContain("GetRecentRunsAsync");
    }

    /// <summary>
    /// THE EXACT-ID REPLACEMENTS REMAIN — the other half of every retirement above. A read may only
    /// be retired while the route that replaces it is registered, GET, ConnectorRead, and addressed
    /// by the connector id the caller names.
    /// </summary>
    [Theory]
    [InlineData(typeof(ConnectorReadController), "SyncHistory", "{connectorId:guid}/sync-history")]
    [InlineData(typeof(ConnectorReadController), "Discovery", "{connectorId:guid}/discovery")]
    [InlineData(typeof(OdooDiscoveryDetailController), "OdooDiscoveryDetail", "{connectorId:guid}/odoo/discovery-detail")]
    [InlineData(typeof(ConnectorsController), "GetById", "{id:guid}")]
    public void TheExactIdReplacements_RemainRegisteredReads(Type controller, string action, string template)
    {
        var method = controller.GetMethod(
            action, BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly);

        method.Should().NotBeNull("{0}.{1} replaces a retired source-wide read", controller.Name, action);
        Verb(method!).Should().Be("GET");
        Template(method!).Should().Be(template);
        PolicyOf(method!).Should().Be(ConnectorAuthorization.ReadPolicyName);
    }

    /// <summary>Method names by which a caller reaches "the organization's sole Odoo connector".</summary>
    private static readonly string[] SoleInstanceMarkers =
    [
        "TryResolveSoleConnectorIdAsync",
        "RequireSoleConnectorIdAsync",
        "ResolveSoleInstanceAsync",
        "RequireSoleInstanceAsync",
    ];

    private static IEnumerable<MethodInfo> SourceWideOdooActions()
        => typeof(OdooConnectorController)
            .GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
            .Where(m => !m.IsSpecialName)
            .Where(m => m.GetCustomAttributes<Microsoft.AspNetCore.Mvc.Routing.HttpMethodAttribute>(true).Any());

    private static string Verb(MethodInfo action)
        => action.GetCustomAttributes<Microsoft.AspNetCore.Mvc.Routing.HttpMethodAttribute>(true)
            .SelectMany(a => a.HttpMethods).Distinct().Single();

    private static string Template(MethodInfo action)
        => action.GetCustomAttributes<Microsoft.AspNetCore.Mvc.Routing.HttpMethodAttribute>(true)
            .Select(a => a.Template).FirstOrDefault() ?? string.Empty;

    /// <summary>The effective policy: the action's own override, else the controller default.</summary>
    private static string PolicyOf(MethodInfo action)
        => action.GetCustomAttributes<Microsoft.AspNetCore.Authorization.AuthorizeAttribute>(true)
               .Select(a => a.Policy).FirstOrDefault(p => p is not null)
           ?? action.DeclaringType!
               .GetCustomAttributes<Microsoft.AspNetCore.Authorization.AuthorizeAttribute>(true)
               .Select(a => a.Policy).FirstOrDefault(p => p is not null)
           ?? "(none)";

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
