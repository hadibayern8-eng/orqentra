using System.Text.Json;
using System.Text.RegularExpressions;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using OrqentraApi.Connectors.Dynamics365BusinessCentral;
using OrqentraApi.Connectors.Framework;
using OrqentraApi.Connectors.Framework.Configuration;
using OrqentraApi.Connectors.Models;
using OrqentraApi.Connectors.Odoo;
using OrqentraApi.Connectors.Odoo.Adapters;
using OrqentraTools.EventTypeDeclarationPreflight;
using OrqentraTools.EventTypeDeclarationRepair;

namespace OrqentraApi.Tests.Connectors;

/// <summary>
/// The event-type declaration repair tool, without a database: the argument contract (dry run by
/// default, <c>repair --yes</c>, the full expected-state fence), the decision against the REAL adapter
/// registry, catalogs, configuration providers and ownership model, the identity posture rule, output
/// privacy, exit codes and the source guards.
///
/// The PostgreSQL half (RLS, row lock, the one-column write, the drift fence under a real database, audit
/// atomicity) lives in Tenancy/EventTypeDeclarationRepairRlsTests.
/// </summary>
public sealed class EventTypeDeclarationRepairTests
{
    private const string Odoo = OdooConnectorAdapter.OdooSourceSystem;
    private static readonly string BusinessCentral = BusinessCentralSourceIdentity.SourceSystem;

    private static readonly DeclarationClassifier Classifier = DeclarationClassifier.ForRegisteredAdapters();
    private static readonly IConnectorConfigurationProviderResolver Providers = RepairPlanner.RegisteredProviders();

    private static readonly string Created = OdooEventTypes.SaleOrderCreated.EventType;
    private static readonly string Confirmed = OdooEventTypes.SaleOrderConfirmed.EventType;
    private static readonly string InvoicePaid = OdooEventTypes.InvoicePaid.EventType;

    private static readonly Guid Org = Guid.Parse("11111111-0000-4000-8000-000000000001");
    private static readonly Guid Connector = Guid.Parse("22222222-0000-4000-8000-000000000002");
    private static readonly Guid Snapshot = Guid.Parse("33333333-0000-4000-8000-000000000003");

    // ── The argument contract ────────────────────────────────────────────────────

    private static string[] Args(params string[] extra) =>
        ["--org", Org.ToString(), "--connector", Connector.ToString(), "--event-types", $"{Created},{Confirmed}", .. extra];

    private static string[] FullFence() =>
        ["--expect-snapshot", Snapshot.ToString(), "--expect-configuration-revision", "1",
         "--expect-declaration-sha256", RepairPlanner.Sha256Of("[]")];

    [Fact]
    public void WithNoMode_TheInvocationIsADryRun()
        => RepairCommand.Parse(Args(), out _)!.Mode.Should().Be(RepairMode.DryRun);

    [Fact]
    public void RepairWithoutYes_IsRefusedAtParse()
    {
        RepairCommand.Parse(["repair", .. Args(FullFence())], out var error).Should().BeNull();
        error.Should().Contain("--yes");
    }

    [Fact]
    public void RepairWithoutTheFullExpectedStateFence_IsRefusedAtParse()
    {
        var fence = FullFence();
        for (var drop = 0; drop < fence.Length; drop += 2)
        {
            var partial = fence.Where((_, i) => i != drop && i != drop + 1).ToArray();
            RepairCommand.Parse(["repair", "--yes", .. Args(partial)], out var error)
                .Should().BeNull($"{fence[drop]} is part of the mandatory fence");
            error.Should().Contain("--expect-");
        }

        RepairCommand.Parse(["repair", "--yes", .. Args(FullFence())], out _).Should().NotBeNull();
    }

    public static IEnumerable<object[]> MalformedInvocations() =>
    [
        [new[] { "fix" }],
        [new[] { "dry-run", "--yes", "--org", Guid.NewGuid().ToString(), "--connector", Guid.NewGuid().ToString(), "--event-types", "x" }],
        [new[] { "--org", "not-a-uuid", "--connector", Guid.NewGuid().ToString(), "--event-types", "x" }],
        [new[] { "--org", Guid.NewGuid().ToString(), "--event-types", "x" }],
        [new[] { "--org", Guid.NewGuid().ToString(), "--connector", Guid.NewGuid().ToString() }],
        [new[] { "--org", Guid.NewGuid().ToString(), "--org", Guid.NewGuid().ToString(), "--connector", Guid.NewGuid().ToString(), "--event-types", "x" }],
        [new[] { "--org", Guid.NewGuid().ToString(), "--connector", Guid.NewGuid().ToString(), "--event-types", "x", "--expect-declaration-sha256", "ABC" }],
        [new[] { "--org", Guid.NewGuid().ToString(), "--connector", Guid.NewGuid().ToString(), "--event-types", "x", "--expect-snapshot", "latest" }],
        // Metadata is never accepted from the operator: there is no option for it.
        [new[] { "--org", Guid.NewGuid().ToString(), "--connector", Guid.NewGuid().ToString(), "--event-types", "x", "--default-category", "finance" }],
        [new[] { "--org", Guid.NewGuid().ToString(), "--connector", Guid.NewGuid().ToString(), "--event-types", "x", "--default-severity", "critical" }],
    ];

    [Theory]
    [MemberData(nameof(MalformedInvocations))]
    public async Task EveryMalformedInvocation_IsExitTwo_AndReachesNoDatabase(string[] args)
    {
        RepairCommand.Parse(args, out _).Should().BeNull();
        var (exit, stdout, _) = await RunAsync(args, _ => "Host=unused");
        exit.Should().Be(RepairCommand.ExitFailure);
        stdout.Should().BeEmpty();
    }

    [Fact]
    public void Identifiers_AreSplitOnCommaOnly_NeverTrimmedOrCaseFolded()
    {
        var request = RepairCommand.Parse(
            ["--org", Org.ToString(), "--connector", Connector.ToString(), "--event-types", $" {Created},{Confirmed.ToUpperInvariant()},"], out _)!;
        request.EventTypes.Should().Equal($" {Created}", Confirmed.ToUpperInvariant(), "");
    }

    [Fact]
    public async Task AMissingConnectionVariable_IsExitTwo()
    {
        var (exit, stdout, stderr) = await RunAsync(Args(), _ => null);
        exit.Should().Be(RepairCommand.ExitFailure);
        stderr.Should().Contain(RepairCommand.ConnectionVariable);
        stdout.Should().BeEmpty();
    }

    [Fact]
    public async Task AnUnreachableDatabase_IsExitTwo_AndLeaksNoConnectionDetail()
    {
        const string secret = "CANARY-REPAIR-PASSWORD-61be";
        var connection = $"Host=127.0.0.1;Port=1;Database=canary_db_61be;Username=canary_user_61be;Password={secret};Timeout=3";

        var (exit, stdout, stderr) = await RunAsync(Args(), _ => connection);

        exit.Should().Be(RepairCommand.ExitFailure);
        (stdout + stderr).Should().NotContainAny(secret, "canary_db_61be", "canary_user_61be", connection);
    }

    // ── The decision (real registry, catalogs, providers, ownership) ─────────────

    private static ConnectorRepairState State(
        string source = "odoo", string? declaration = "[]", int? schema = 1, long revision = 1, long? verified = 1,
        Guid? pending = null, bool legacy = false, Guid? snapshot = null, bool noSnapshot = false) => new()
    {
        SourceSystem = source,
        DeclarationJson = declaration,
        ConfigurationSchemaVersion = schema,
        ConfigurationRevision = revision,
        VerifiedConfigurationRevision = verified,
        PendingSecretMutationId = pending,
        HasLegacySnapshot = legacy,
        LatestDiscoverySnapshotId = noSnapshot ? null : snapshot ?? Snapshot,
    };

    private static RepairRequest Request(
        IReadOnlyList<string> types, RepairMode mode = RepairMode.Repair, ExpectedState? expected = null) =>
        new(mode, Org, Connector, types,
            expected ?? new ExpectedState(true, Snapshot, 1, RepairPlanner.Sha256Of("[]")), null);

    private static RepairPlanner.Decision Decide(RepairRequest request, ConnectorRepairState state) =>
        RepairPlanner.Evaluate(request, state, Classifier, Providers);

    [Fact]
    public void AGenericActiveLegacyRow_WithTheFullMatchingFence_IsEligible()
    {
        var decision = Decide(Request([Created, Confirmed]), State());

        decision.Result.Outcome.Should().Be(RepairOutcome.Eligible, decision.Result.Reason);
        decision.Result.CatalogValidationPassed.Should().BeTrue();
        decision.Result.CurrentStatus.Should().Be("LEGACY_EMPTY");
        decision.Result.SnapshotFence.Should().Be(FenceResult.Match);
        decision.Result.ConfigurationRevisionFence.Should().Be(FenceResult.Match);
        decision.Result.DeclarationFence.Should().Be(FenceResult.Match);
        decision.NewDeclarationJson.Should().NotBeNull();
    }

    public static IEnumerable<object[]> RefusedRequests()
    {
        var wrongCase = char.ToUpperInvariant(Created[0]) + Created[1..];
        yield return ["empty list", Array.Empty<string>(), "odoo"];
        yield return ["blank identifier", new[] { Created, "  " }, "odoo"];
        yield return ["empty identifier", new[] { Created, "" }, "odoo"];
        yield return ["duplicate identifier", new[] { Created, Created }, "odoo"];
        yield return ["outside the catalog", new[] { Created, "not_an_odoo_event_type" }, "odoo"];
        yield return ["wrong case", new[] { wrongCase }, "odoo"];
        yield return ["whitespace-padded", new[] { " " + Created }, "odoo"];
        yield return ["another adapter's type", new[] { BusinessCentralEventTypes.SalesOrderUpsertedDefinition.EventType }, "odoo"];
        yield return ["missing a required type", new[] { BusinessCentralEventTypes.SalesOrderUpsertedDefinition.EventType }, BusinessCentral];
        yield return ["unknown adapter", new[] { Created }, "d4test"];
        yield return ["unknown adapter (case)", new[] { Created }, "Odoo"];
    }

    [Theory]
    [MemberData(nameof(RefusedRequests))]
    public void InvalidRequests_AreRefused_AndBuildNothing(string name, string[] types, string source)
    {
        var decision = Decide(Request(types), State(source: source));

        decision.Result.Outcome.Should().Be(RepairOutcome.Refused, name);
        decision.NewDeclarationJson.Should().BeNull(name);
        decision.Result.RequestedEventTypes.Should().BeNull("{0}: unvalidated input is never echoed", name);
    }

    public static IEnumerable<object[]> RefusedStates() =>
    [
        ["already VALID", State(declaration: JsonSerializer.Serialize(new[] { new { event_type = "sale_order_created" } }))],
        ["pending secret mutation (RecoveryRequired)", State(revision: 2, verified: 1, pending: Guid.NewGuid())],
        ["unverified current revision", State(revision: 2, verified: 1)],
        ["never verified, legacy snapshot (LegacyAdoptionCandidate)", State(verified: null, legacy: true)],
        ["unconfigured generic", State(schema: null, revision: 0, verified: null)],
        ["stored schema is not the provider's", State(schema: 2)],
    ];

    [Theory]
    [MemberData(nameof(RefusedStates))]
    public void IneligibleStates_AreRefused(string name, ConnectorRepairState state)
    {
        // A valid-looking stored declaration changes the declaration hash; keep the fence consistent with
        // the state so only the state rule can refuse.
        var request = Request([Created], expected: new ExpectedState(
            true, state.LatestDiscoverySnapshotId, state.ConfigurationRevision, RepairPlanner.Sha256Of(state.DeclarationJson)));

        var decision = Decide(request, state);
        decision.Result.Outcome.Should().Be(RepairOutcome.Refused, name);
        decision.NewDeclarationJson.Should().BeNull(name);
    }

    [Fact]
    public void EveryFenceMismatch_IsRefused_EvenInADryRun()
    {
        var sha = RepairPlanner.Sha256Of("[]");
        var cases = new (string Name, ExpectedState Fence, ConnectorRepairState State)[]
        {
            ("a newer discovery snapshot", new(true, Snapshot, 1, sha), State(snapshot: Guid.NewGuid())),
            ("a snapshot where none was expected", new(true, null, 1, sha), State()),
            ("no snapshot where one was expected", new(true, Snapshot, 1, sha), State(noSnapshot: true)),
            ("the configuration revision moved", new(true, Snapshot, 7, sha), State()),
            ("the stored declaration changed", new(true, Snapshot, 1, RepairPlanner.Sha256Of("{}")), State()),
        };

        foreach (var (name, fence, state) in cases)
        foreach (var mode in new[] { RepairMode.DryRun, RepairMode.Repair })
        {
            var decision = Decide(Request([Created], mode, fence), state);
            decision.Result.Outcome.Should().Be(RepairOutcome.Refused, "{0} ({1})", name, mode);
            decision.NewDeclarationJson.Should().BeNull();
        }
    }

    [Fact]
    public void ADryRun_WithoutFenceValues_ReportsTheStateToFenceOn()
    {
        var decision = Decide(Request([Created], RepairMode.DryRun, ExpectedState.None), State());

        decision.Result.Outcome.Should().Be(RepairOutcome.Eligible);
        decision.Result.SnapshotFence.Should().Be(FenceResult.NotSupplied);
        decision.Result.LatestDiscoverySnapshot.Should().Be(Snapshot.ToString());
        decision.Result.ConfigurationRevision.Should().Be(1);
        decision.Result.CurrentDeclarationSha256.Should().Be(RepairPlanner.Sha256Of("[]"));
    }

    [Fact]
    public void ARepairRequest_WithAnIncompleteFence_IsRefusedByTheDecisionToo()
    {
        var decision = Decide(Request([Created], RepairMode.Repair, new ExpectedState(true, Snapshot, 1, null)), State());
        decision.Result.Outcome.Should().Be(RepairOutcome.Refused);
    }

    // ── The declaration built — catalog metadata, catalog order ──────────────────

    [Fact]
    public void TheBuiltDeclaration_CarriesExactlyTheCatalogMetadata_InCatalogOrder()
    {
        var decision = Decide(Request([InvoicePaid, Created, Confirmed]), State());
        var built = JsonSerializer.Deserialize<List<EventTypeDefinition>>(decision.NewDeclarationJson!)!;

        var expected = OdooEventTypes.All.Where(d => d.EventType == Created || d.EventType == Confirmed || d.EventType == InvoicePaid).ToList();
        built.Select(d => d.EventType).Should().Equal(expected.Select(d => d.EventType), "catalog order, not input order");
        foreach (var (actual, catalog) in built.Zip(expected))
        {
            actual.DefaultCategory.Should().Be(catalog.DefaultCategory);
            actual.DefaultSubcategory.Should().Be(catalog.DefaultSubcategory);
            actual.DefaultSeverity.Should().Be(catalog.DefaultSeverity);
            actual.DefaultAiTags.Should().Equal(catalog.DefaultAiTags);
        }

        Classifier.Classify(Odoo, decision.NewDeclarationJson).Status.Should().Be(DeclarationStatus.Valid);
    }

    [Fact]
    public void TheBuiltDeclaration_ForBusinessCentral_CarriesBothRequiredFamilies()
    {
        var both = BusinessCentralEventTypes.Declarable.Select(d => d.EventType).ToArray();
        var decision = Decide(Request(both), State(source: BusinessCentral));

        decision.Result.Outcome.Should().Be(RepairOutcome.Eligible, decision.Result.Reason);
        Classifier.Classify(BusinessCentral, decision.NewDeclarationJson).Status.Should().Be(DeclarationStatus.Valid);
    }

    // ── Identity posture ─────────────────────────────────────────────────────────

    [Theory]
    [InlineData("orqentra_api", "orqentra_api", false, false, false, false, true)]
    [InlineData("orqentra_dev", "orqentra_api", true, true, false, false, false)]   // SET ROLE from a superuser
    [InlineData("orqentra_api", "orqentra_api", true, false, true, false, false)]   // superuser
    [InlineData("orqentra_api", "orqentra_api", false, true, false, true, false)]   // BYPASSRLS
    [InlineData("orqentra_iam", "orqentra_iam", false, false, false, false, false)] // a different runtime role
    [InlineData("orqentra_dev", "orqentra_dev", true, true, true, true, false)]     // the owner
    public void OnlyADirectLoginOfTheRestrictedApiRole_IsAccepted(
        string session, string current, bool sSuper, bool sBypass, bool cSuper, bool cBypass, bool accepted)
        => (RepairPlanner.IdentityRefusal(session, current, sSuper, sBypass, cSuper, cBypass) is null).Should().Be(accepted);

    // ── Output privacy and exit codes ────────────────────────────────────────────

    [Fact]
    public void TheReportAndTheResult_CarryNoStoredOrUnvalidatedText()
    {
        const string declarationCanary = "CANARY_STORED_DECLARATION_61be";
        const string inputCanary = "CANARY_OPERATOR_INPUT_61be";
        var stored = $"[{{\"event_type\":\"{declarationCanary}\"}}]";

        var decision = Decide(
            Request([inputCanary], RepairMode.DryRun, ExpectedState.None),
            State(declaration: stored));

        var report = new StringWriter();
        RepairCommand.WriteReport(report, RepairMode.DryRun, decision.Result);
        var serialized = JsonSerializer.Serialize(decision.Result);

        (report + serialized + decision.Result).Should().NotContainAny(declarationCanary, inputCanary);
        report.ToString().Should().Contain("withheld (1 supplied");
    }

    [Theory]
    [InlineData(RepairOutcome.Eligible, 0)]
    [InlineData(RepairOutcome.Repaired, 0)]
    [InlineData(RepairOutcome.Refused, 1)]
    [InlineData(RepairOutcome.NotFound, 1)]
    public void ExitCodes_ArePinned(RepairOutcome outcome, int exit)
        => RepairCommand.ExitCodeFor(new RepairResult
        {
            Outcome = outcome, Reason = "", ConnectorId = Connector, OrganizationId = Org,
        }).Should().Be(exit);

    // ── Authority and source guards ──────────────────────────────────────────────

    [Fact]
    public void TheToolsConfigurationProviders_AreTheOnesTheApiHostRegisters()
    {
        using var factory = new ApiWebApplicationFactory();
        using var scope = factory.Services.CreateScope();
        var api = scope.ServiceProvider.GetRequiredService<IConnectorConfigurationProviderResolver>();
        var adapters = scope.ServiceProvider.GetRequiredService<IConnectorAdapterResolver>().RegisteredIdentities;

        foreach (var identity in adapters.Concat(["d4test", "rehearsal_fixture"]))
        {
            Providers.Supports(identity).Should().Be(api.Supports(identity), identity);
            if (api.Supports(identity))
                Providers.Resolve(identity).Definition.SchemaVersion.Should().Be(api.Resolve(identity).Definition.SchemaVersion, identity);
        }
    }

    [Fact]
    public void TheToolSource_HoldsNoEventTypeVocabulary_AndNoMetadata()
    {
        var identifiers = OdooEventTypes.All.Select(d => d.EventType)
            .Concat(BusinessCentralEventTypes.Declarable.Select(d => d.EventType)).ToList();

        foreach (var (file, text) in ToolSources())
        {
            foreach (var id in identifiers)
                text.Should().NotContain($"\"{id}\"", "{0} must take the vocabulary from the descriptors", file);
            foreach (var metadata in new[] { "\"commercial\"", "\"finance\"", "\"inventory\"", "\"master_data\"", "\"info\"" })
                text.Should().NotContain(metadata, "{0} must take metadata from DeclarableEventType", file);
        }
    }

    [Fact]
    public void TheToolSource_WritesOnlyTheDeclarationColumn_AndAppendsOnlyTheAuditRow()
    {
        var source = string.Concat(ToolSources().Select(s => s.Text));

        var updates = Regex.Matches(source, @"\bUPDATE\s+(\w+)\s+SET\s+(.+?)\s+WHERE", RegexOptions.Singleline);
        updates.Should().ContainSingle();
        updates[0].Groups[1].Value.Should().Be("connectors");
        updates[0].Groups[2].Value.Trim().Should().Be("event_type_definitions = @declaration::jsonb");

        var inserts = Regex.Matches(source, @"\bINSERT\s+INTO\s+(\w+)");
        inserts.Select(m => m.Groups[1].Value).Should().Equal("audit_log");
        Regex.IsMatch(source, @"\b(DELETE|TRUNCATE|ALTER|DROP|GRANT|CREATE)\b").Should().BeFalse();
    }

    [Fact]
    public void ThePreflight_RemainsFreeOfAnyWriteStatement()
    {
        var dir = Path.Combine(RepositoryRoot(), "tools", "OrqentraEventTypeDeclarationPreflight");
        foreach (var file in Directory.GetFiles(dir, "*.cs"))
            Regex.IsMatch(File.ReadAllText(file), @"\b(INSERT|UPDATE|DELETE|TRUNCATE|MERGE)\b")
                .Should().BeFalse($"{Path.GetFileName(file)} belongs to the permanently read-only preflight");
    }

    // ── helpers ──────────────────────────────────────────────────────────────────

    private static async Task<(int Exit, string Stdout, string Stderr)> RunAsync(string[] args, Func<string, string?> env)
    {
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        var exit = await RepairCommand.RunAsync(args, env, stdout, stderr);
        return (exit, stdout.ToString(), stderr.ToString());
    }

    private static IEnumerable<(string File, string Text)> ToolSources()
    {
        var dir = Path.Combine(RepositoryRoot(), "tools", "OrqentraEventTypeDeclarationRepair");
        var files = Directory.GetFiles(dir, "*.cs", SearchOption.TopDirectoryOnly);
        files.Should().HaveCountGreaterThanOrEqualTo(3, "the guard must actually read the tool source");
        return files.Select(f => (Path.GetFileName(f), File.ReadAllText(f))).ToList();
    }

    private static string RepositoryRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, "tools", "OrqentraEventTypeDeclarationRepair")))
            dir = dir.Parent;
        dir.Should().NotBeNull("the repository root must be locatable from the test output");
        return dir!.FullName;
    }
}
