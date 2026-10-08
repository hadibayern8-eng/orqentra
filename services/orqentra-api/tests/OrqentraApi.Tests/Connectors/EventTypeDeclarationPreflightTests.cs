using System.Text.Json;
using System.Text.RegularExpressions;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using OrqentraApi.Connectors.Dynamics365BusinessCentral;
using OrqentraApi.Connectors.Framework;
using OrqentraApi.Connectors.Odoo;
using OrqentraApi.Connectors.Odoo.Adapters;
using OrqentraTools.EventTypeDeclarationPreflight;

namespace OrqentraApi.Tests.Connectors;

/// <summary>
/// The event-type declaration preflight tool, without a database: classification against the REAL
/// adapter registry, the frozen status precedence, the exit-code contract, output privacy, the
/// no-write/no-vocabulary source guards — and the permanent gate over the repository's own connector
/// fixtures, which is what turns the earlier scratch-only compatibility check into a failing test.
///
/// The PostgreSQL half (Row-Level Security, READ ONLY transactions, tenant and fleet scans) lives in
/// Tenancy/EventTypeDeclarationPreflightRlsTests.
/// </summary>
public sealed class EventTypeDeclarationPreflightTests
{
    private const string Odoo = OdooConnectorAdapter.OdooSourceSystem;
    private static readonly string BusinessCentral = BusinessCentralSourceIdentity.SourceSystem;

    private static readonly DeclarationClassifier Classifier = DeclarationClassifier.ForRegisteredAdapters();

    // Real catalog members — never literals.
    private static readonly string SaleOrderCreated = OdooEventTypes.SaleOrderCreated.EventType;
    private static readonly string InvoicePaid = OdooEventTypes.InvoicePaid.EventType;
    private static readonly string SalesOrderUpserted = BusinessCentralEventTypes.SalesOrderUpsertedDefinition.EventType;
    private static readonly string InventoryUpserted = BusinessCentralEventTypes.InventoryLedgerEntryUpsertedDefinition.EventType;

    private static DeclarationClassification Classify(string source, string? json) => Classifier.Classify(source, json);

    // ── Classification matrix (real descriptors) ────────────────────────────────

    public static IEnumerable<object?[]> Matrix()
    {
        // name, source, json, json_type, entries, invalid, unknown, missing, status
        object?[] Row(string name, string source, string json, string jsonType, int? entries, int? invalid,
                      int? unknown, int? missing, DeclarationStatus status)
            => [name, source, json, jsonType, entries, invalid, unknown, missing, status];

        var wrongCase = char.ToUpperInvariant(SaleOrderCreated[0]) + SaleOrderCreated[1..];
        var lookAlike = SaleOrderCreated.Replace('a', 'а');   // Cyrillic small a

        yield return Row("01 object default", Odoo, ContractFixtures.ObjectDefault, "object", null, null, null, null, DeclarationStatus.Malformed);
        yield return Row("02 empty array", Odoo, ContractFixtures.EmptyArray, "array", 0, 0, 0, 0, DeclarationStatus.LegacyEmpty);
        yield return Row("03 valid odoo subset", Odoo, ContractFixtures.Declaration(SaleOrderCreated, InvoicePaid), "array", 2, 0, 0, 0, DeclarationStatus.Valid);
        yield return Row("04 unknown odoo type", Odoo, ContractFixtures.Declaration(SaleOrderCreated, "not_an_odoo_event_type"), "array", 2, 0, 1, 0, DeclarationStatus.LegacyUnknown);
        yield return Row("05 wrong-case odoo type", Odoo, ContractFixtures.Declaration(wrongCase), "array", 1, 0, 1, 0, DeclarationStatus.LegacyUnknown);
        yield return Row("06 whitespace-modified type", Odoo, ContractFixtures.Declaration(" " + SaleOrderCreated), "array", 1, 0, 1, 0, DeclarationStatus.LegacyUnknown);
        yield return Row("07 unicode look-alike", Odoo, ContractFixtures.Declaration(lookAlike), "array", 1, 0, 1, 0, DeclarationStatus.LegacyUnknown);
        yield return Row("08 valid bc pair", BusinessCentral, ContractFixtures.Declaration(SalesOrderUpserted, InventoryUpserted), "array", 2, 0, 0, 0, DeclarationStatus.Valid);
        yield return Row("09 bc missing required", BusinessCentral, ContractFixtures.Declaration(SalesOrderUpserted), "array", 1, 0, 0, 1, DeclarationStatus.LegacyMissingRequired);
        yield return Row("10 bc unknown extra", BusinessCentral, ContractFixtures.Declaration(SalesOrderUpserted, InventoryUpserted, SaleOrderCreated), "array", 3, 0, 1, 0, DeclarationStatus.LegacyUnknown);
        yield return Row("11 blank event_type", Odoo, ContractFixtures.BlankType, "array", 1, 1, 0, 0, DeclarationStatus.Malformed);
        yield return Row("12 missing event_type", Odoo, ContractFixtures.MissingType, "array", 1, 1, 0, 0, DeclarationStatus.Malformed);
        yield return Row("13 non-string event_type", Odoo, ContractFixtures.NonStringType, "array", 1, 1, 0, 0, DeclarationStatus.Malformed);
        yield return Row("14 non-object entry", Odoo, ContractFixtures.StringEntry, "array", 1, 1, 0, 0, DeclarationStatus.Malformed);
        yield return Row("15 duplicate valid odoo", Odoo, ContractFixtures.Declaration(SaleOrderCreated, SaleOrderCreated), "array", 2, 0, 0, 0, DeclarationStatus.Valid);
        yield return Row("16 bc duplicate, other required missing", BusinessCentral, ContractFixtures.Declaration(SalesOrderUpserted, SalesOrderUpserted), "array", 2, 0, 0, 1, DeclarationStatus.LegacyMissingRequired);
        yield return Row("17 unknown adapter, valid-looking", "d4test", ContractFixtures.Declaration(SaleOrderCreated), "array", 1, 0, null, null, DeclarationStatus.UnknownAdapter);
        yield return Row("18 unknown adapter, empty array", "rehearsal_fixture", ContractFixtures.EmptyArray, "array", 0, 0, null, null, DeclarationStatus.UnknownAdapter);
        yield return Row("19 unknown adapter, object default", "d4test", ContractFixtures.ObjectDefault, "object", null, null, null, null, DeclarationStatus.UnknownAdapter);
        yield return Row("20 bc unknown AND missing required", BusinessCentral, ContractFixtures.Declaration(SalesOrderUpserted, "not_a_bc_event_type"), "array", 2, 0, 1, 1, DeclarationStatus.LegacyUnknown);
        yield return Row("21 malformed entry beside unknown type", Odoo, "[{\"event_type\":\"not_an_odoo_event_type\"},{\"event_type\":\"\"}]", "array", 2, 1, 1, 0, DeclarationStatus.Malformed);
        yield return Row("22 unknown adapter, malformed entries", "d4test", ContractFixtures.StringEntry, "array", 1, 1, null, null, DeclarationStatus.UnknownAdapter);
        yield return Row("23 source system wrong case", "Odoo", ContractFixtures.Declaration(SaleOrderCreated), "array", 1, 0, null, null, DeclarationStatus.UnknownAdapter);
        yield return Row("24 source system padded", "odoo ", ContractFixtures.Declaration(SaleOrderCreated), "array", 1, 0, null, null, DeclarationStatus.UnknownAdapter);
        yield return Row("25 top-level string", Odoo, "\"sale\"", "string", null, null, null, null, DeclarationStatus.Malformed);
        yield return Row("26 top-level json null", Odoo, "null", "null", null, null, null, null, DeclarationStatus.Malformed);
    }

    [Theory]
    [MemberData(nameof(Matrix))]
    public void Classification_MatchesTheFrozenContract(
        string name, string source, string json, string jsonType, int? entries, int? invalid,
        int? unknown, int? missing, DeclarationStatus status)
    {
        var result = Classify(source, json);

        result.Should().Be(
            new DeclarationClassification(jsonType, entries, invalid, unknown, missing, status), name);
    }

    [Fact]
    public void ANullColumnValue_IsMalformed_WithNoCountsInvented()
        => Classify(Odoo, null).Should().Be(
            new DeclarationClassification("null", null, null, null, null, DeclarationStatus.Malformed));

    [Theory]
    [InlineData("d4test")]
    [InlineData("rehearsal_fixture")]
    public void TheTwoAdapterlessRepositorySources_AreUnknownAdapter_WhateverTheyDeclare(string source)
    {
        // The two fixtures deliberately left out of the event-type repair. No catalog exists for them, so
        // nothing may be judged — including a declaration that happens to look like a valid Odoo one.
        Classifier.Adapters.Supports(source).Should().BeFalse();
        foreach (var json in new[]
                 {
                     ContractFixtures.EmptyArray, ContractFixtures.ObjectDefault,
                     ContractFixtures.Declaration(SaleOrderCreated), ContractFixtures.Declaration(SalesOrderUpserted, InventoryUpserted),
                 })
        {
            var result = Classify(source, json);
            result.Status.Should().Be(DeclarationStatus.UnknownAdapter);
            result.UnknownTypes.Should().BeNull("no catalog exists, so an unknown-type count would be invented");
            result.MissingRequired.Should().BeNull("no catalog exists, so a missing-required count would be invented");
        }
    }

    // ── The four states the earlier fixture probes planted: each is now a permanent failure ──

    [Fact]
    public void TheFourPreviouslyUndetectedFixtureStates_AreAllNonValid_AndFailTheScan()
    {
        var wrongCase = char.ToUpperInvariant(SaleOrderCreated[0]) + SaleOrderCreated[1..];
        var states = new (string Name, string Source, string Json, DeclarationStatus Expected)[]
        {
            ("A odoo []",                     Odoo,            ContractFixtures.EmptyArray,                      DeclarationStatus.LegacyEmpty),
            ("B omitted column / {}",         Odoo,            ContractFixtures.ObjectDefault,                   DeclarationStatus.Malformed),
            ("C bc missing inventory type",   BusinessCentral, ContractFixtures.Declaration(SalesOrderUpserted), DeclarationStatus.LegacyMissingRequired),
            ("D odoo Sale_Order_Created",     Odoo,            ContractFixtures.Declaration(wrongCase),          DeclarationStatus.LegacyUnknown),
        };

        foreach (var (name, source, json, expected) in states)
        {
            var row = new PreflightRow(Guid.NewGuid(), Guid.NewGuid(), source, true, Classify(source, json));
            row.Classification.Status.Should().Be(expected, name);
            PreflightCommand.ExitCodeFor([row]).Should().Be(PreflightCommand.ExitNonValidFound, name);
        }
    }

    // ── Real catalog authority ───────────────────────────────────────────────────

    [Fact]
    public void TheToolsAdapterRegistry_IsTheOneTheApiHostRegisters()
    {
        using var factory = new ApiWebApplicationFactory();
        using var scope = factory.Services.CreateScope();
        var api = scope.ServiceProvider.GetRequiredService<IConnectorAdapterResolver>();

        Classifier.Adapters.RegisteredIdentities.Should().Equal(api.RegisteredIdentities,
            "the tool must know exactly the adapters the API resolves — no more (an invented catalog) and " +
            "no fewer (a real connector misreported as UNKNOWN_ADAPTER)");
    }

    [Fact]
    public void TheToolsCatalogs_AreTheProductionCatalogs()
    {
        var odoo = Classifier.Adapters.Resolve(Odoo);
        odoo.Should().BeOfType<OdooConnectorAdapter>();
        odoo.Descriptor.DeclarableEventTypes!.Should().BeSameAs(OdooEventTypes.All);
        odoo.Descriptor.RequiredEventTypes.Should().BeNull("Odoo imposes no required minimum");

        var bc = Classifier.Adapters.Resolve(BusinessCentral);
        bc.Should().BeOfType<BusinessCentralConnectorAdapter>();
        bc.Descriptor.DeclarableEventTypes!.Should().BeSameAs(BusinessCentralEventTypes.Declarable);
        bc.Descriptor.RequiredEventTypes.Should().BeSameAs(BusinessCentralEventTypes.Required);
        bc.Descriptor.RequiredEventTypes!.Should().BeEquivalentTo([SalesOrderUpserted, InventoryUpserted]);
    }

    [Fact]
    public void EveryRealCatalogMember_IsValid_AndEveryCaseMutationOfIt_IsNot()
    {
        foreach (var definition in OdooEventTypes.All)
        {
            var id = definition.EventType;
            Classify(Odoo, ContractFixtures.Declaration(id)).Status.Should().Be(DeclarationStatus.Valid, id);
            Classify(Odoo, ContractFixtures.Declaration(id.ToUpperInvariant())).Status
                .Should().Be(DeclarationStatus.LegacyUnknown, $"{id} upper-cased is not a member");
        }
    }

    // ── Exit codes ────────────────────────────────────────────────────────────────

    [Fact]
    public void ExitCode_IsZeroOnlyWhenEveryRowIsValid_AndZeroRowsIsNotAFailure()
    {
        PreflightRow Row(DeclarationStatus s) =>
            new(Guid.NewGuid(), Guid.NewGuid(), Odoo, true, new DeclarationClassification("array", 1, 0, 0, 0, s));

        PreflightCommand.ExitCodeFor([]).Should().Be(0);
        PreflightCommand.ExitCodeFor([Row(DeclarationStatus.Valid), Row(DeclarationStatus.Valid)]).Should().Be(0);
        foreach (var bad in Enum.GetValues<DeclarationStatus>().Where(s => s != DeclarationStatus.Valid))
            PreflightCommand.ExitCodeFor([Row(DeclarationStatus.Valid), Row(bad)]).Should().Be(1, bad.ToWireName());
    }

    public static IEnumerable<object[]> BadInvocations() =>
    [
        [Array.Empty<string>()],
        [new[] { "repair" }],
        [new[] { "fix" }],
        [new[] { "--org" }],
        [new[] { "--org", "not-a-uuid" }],
        [new[] { "fleet", "--org", Guid.NewGuid().ToString() }],
        [new[] { "fleet", "--yes" }],
        [new[] { "FLEET" }],
    ];

    [Theory]
    [MemberData(nameof(BadInvocations))]
    public async Task EveryOtherInvocation_IsAUsageFailure_WithExitTwo(string[] args)
    {
        var (exit, _, _) = await RunAsync(args, _ => "Host=unused");
        exit.Should().Be(PreflightCommand.ExitFailure);
    }

    [Theory]
    [InlineData("fleet")]
    [InlineData("--org")]
    public async Task AMissingConnectionVariable_IsExitTwo_AndNamesOnlyTheVariable(string mode)
    {
        var args = mode == "fleet" ? new[] { "fleet" } : new[] { "--org", Guid.NewGuid().ToString() };
        var (exit, stdout, stderr) = await RunAsync(args, _ => null);

        exit.Should().Be(PreflightCommand.ExitFailure);
        stderr.Should().Contain(mode == "fleet"
            ? PreflightCommand.FleetConnectionVariable
            : PreflightCommand.TenantConnectionVariable);
        stdout.Should().BeEmpty("no report exists without a completed scan");
    }

    [Theory]
    [InlineData("fleet")]
    [InlineData("--org")]
    public async Task AnUnreachableDatabase_IsExitTwo_AndLeaksNoConnectionDetail(string mode)
    {
        const string secret = "CANARY-PREFLIGHT-PASSWORD-5c1e";
        var connection = $"Host=127.0.0.1;Port=1;Database=canary_db_5c1e;Username=canary_user_5c1e;Password={secret};Timeout=3";
        var args = mode == "fleet" ? new[] { "fleet" } : new[] { "--org", Guid.NewGuid().ToString() };

        var (exit, stdout, stderr) = await RunAsync(args, _ => connection);

        exit.Should().Be(PreflightCommand.ExitFailure);
        (stdout + stderr).Should().NotContainAny(secret, "canary_db_5c1e", "canary_user_5c1e", connection);
        stdout.Should().BeEmpty();
    }

    // ── Output privacy ────────────────────────────────────────────────────────────

    [Fact]
    public void TheReport_CarriesCountsAndStatus_NeverDeclarationText()
    {
        const string typeCanary = "CANARY_UNKNOWN_TYPE_7f3a";
        const string rawCanary = "CANARY_RAW_DECLARATION_7f3a";
        var declarations = new[]
        {
            ContractFixtures.Declaration(SaleOrderCreated, typeCanary),
            $"{{\"{rawCanary}\":true}}",
            $"[\"{rawCanary}\"]",
            $"[{{\"event_type\":\"{SaleOrderCreated}\",\"default_category\":\"{rawCanary}\"}}]",
        };
        var rows = declarations
            .Select(json => new PreflightRow(Guid.NewGuid(), Guid.NewGuid(), Odoo, true, Classify(Odoo, json)))
            .ToList();

        var output = new StringWriter();
        PreflightCommand.WriteReport(output, "tenant", rows);
        var text = output.ToString();

        text.Should().NotContainAny(typeCanary, rawCanary, SaleOrderCreated);
        text.Should().Contain("connector_id\torganization_id\tsource_system\tenabled\tjson_type\tentries\t" +
                              "invalid_entries\tunknown_types\tmissing_required\tstatus");
        text.Should().Contain("LEGACY_UNKNOWN").And.Contain("MALFORMED");
    }

    [Fact]
    public void TheReport_PrintsNotApplicable_ForAnUnknownAdaptersCatalogCounts()
    {
        var row = new PreflightRow(Guid.NewGuid(), Guid.NewGuid(), "d4test", false,
            Classify("d4test", ContractFixtures.EmptyArray));
        var output = new StringWriter();

        PreflightCommand.WriteReport(output, "fleet", [row]);

        output.ToString().Should().Contain("\td4test\tfalse\tarray\t0\t0\tn/a\tn/a\tUNKNOWN_ADAPTER");
    }

    [Fact]
    public void AZeroRowReport_IsASafeSummary_AndCompatible()
    {
        var output = new StringWriter();
        PreflightCommand.WriteReport(output, "tenant", []);

        output.ToString().Should().Contain("summary rows=0 VALID=0")
            .And.Contain("result: COMPATIBLE");
    }

    // ── Source guards (architectural properties behavior cannot show) ─────────────

    [Fact]
    public void TheToolSource_ContainsNoWriteStatement()
    {
        foreach (var (file, text) in ToolSources())
        {
            Regex.Matches(text, @"\b(INSERT|UPDATE|DELETE|TRUNCATE|MERGE|ALTER|CREATE|DROP|GRANT|COPY)\b")
                .Should().BeEmpty($"{file} is part of a read-only tool");
        }
    }

    [Fact]
    public void TheToolSource_HoldsNoEventTypeVocabulary()
    {
        var identifiers = OdooEventTypes.All.Select(d => d.EventType)
            .Concat(BusinessCentralEventTypes.Declarable.Select(d => d.EventType))
            .ToList();
        identifiers.Should().HaveCountGreaterThan(30, "the check must run against the real catalogs");

        foreach (var (file, text) in ToolSources())
        {
            foreach (var id in identifiers)
                text.Should().NotContain(id, $"{file} must take the catalog from the adapter descriptors, never its own copy");
        }
    }

    [Fact]
    public void TheReader_SelectsOnlyTheFiveClassificationColumns()
    {
        var select = PostgresDeclarationReader.SelectDeclarationsSql;
        var columns = Regex.Match(select, @"^SELECT (.+?) FROM connectors\b").Groups[1].Value
            .Split(',', StringSplitOptions.TrimEntries);

        columns.Should().Equal("id", "organization_id", "source_system", "enabled", "event_type_definitions::text");
        select.Should().NotContainAny("*", "credential_ref", "configuration", "ues_mapping", "retry_policy",
            "rate_limit_policy");
    }

    // ── The permanent gate over the repository's own connector fixtures ───────────

    /// <summary>
    /// Every repository fixture that seeds a connector row with a catalog-backed source system, and how
    /// many rows it seeds. A row with no declaration (the column default) shows up as a count mismatch.
    /// </summary>
    private static readonly (string Path, int Rows)[] CatalogBackedFixtures =
    [
        ("services/orqentra-api/tests/OrqentraApi.Tests/Tenancy/TestConnectionVerificationLiveRlsTests.cs", 1),
        ("services/orqentra-api/tests/OrqentraApi.Tests/Tenancy/SyncCutoverLiveRlsTests.cs", 1),
        ("services/orqentra-api/tests/OrqentraApi.Tests/Tenancy/DiscoveryCutoverLiveRlsTests.cs", 1),
        ("services/orqentra-api/tests/OrqentraApi.Tests/Tenancy/BackfillCutoverLiveRlsTests.cs", 1),
        ("services/orqentra-api/tests/OrqentraApi.Tests/Tenancy/ConnectorSecretRecoveryRowLockRlsTests.cs", 1),
        ("services/orqentra-api/tests/OrqentraApi.Tests/Tenancy/ConnectorSecretMutationCasRlsTests.cs", 1),
        ("services/orqentra-api/tests/OrqentraApi.Tests/Tenancy/ConnectorPolicyCrossTenantRlsTests.cs", 1),
        ("services/orqentra-api/tests/OrqentraApi.Tests/Tenancy/ConnectorConfigurationCasRlsTests.cs", 1),
        ("services/orqentra-api/tests/OrqentraApi.Tests/Tenancy/ConnectorHealthWriterRlsTests.cs", 1),
        ("services/orqentra-api/tests/OrqentraApi.Tests/Tenancy/ConnectorLookupRlsTests.cs", 1),
        ("services/orqentra-api/tests/OrqentraApi.Tests/Tenancy/GenericPersistenceRlsFixture.cs", 1),
        ("services/orqentra-api/tests/OrqentraApi.Tests/Tenancy/RealRlsHarnessCoverageTests.cs", 4),
        ("services/orqentra-api/tests/OrqentraApi.Tests/Tenancy/EventTypeFenceOwnershipReadRlsTests.cs", 1),
        ("services/orqentra-api/tests/OrqentraApi.Tests/Tenancy/DeclarationReplacementRlsTests.cs", 1),
        ("services/orqentra-api/tests/OrqentraApi.Tests/Migration/MigrationTestSupport.cs", 1),
        ("services/orqentra-api/tests/OrqentraApi.Tests/Connectors/LegacySnapshotCleanupTests.cs", 1),
        ("scripts/test-ingest-rls-harness.ps1", 2),
        ("scripts/test-ingest-binding-rls-harness.ps1", 4),
        ("scripts/test-validate-contract-rls-harness.ps1", 3),
        ("scripts/test-validate-contract-lookup-harness.ps1", 4),
        ("scripts/test-validate-enforcement-harness.ps1", 4),
        ("scripts/test-validate-runtime-harness.ps1", 2),
        ("scripts/test-connector-config-migration.ps1", 1),
        ("scripts/test-ingest-fence-harness.ps1", 3),
        ("scripts/test-fleet-coverage-preflight-harness.ps1", 2),
        ("scripts/test-scheduler-authority-harness.ps1", 5),
        ("scripts/test-scheduler-credential-harness.ps1", 5),
        ("scripts/test-entity-registry-authority-harness.ps1", 3),
        ("scripts/test-resolve-credential-runtime-harness.ps1", 1),
        ("services/orqentra-api/tests/OrqentraApi.Tests/Tenancy/SchedulerRuntimeRlsTests.cs", 2),
        ("services/orqentra-api/tests/OrqentraApi.Tests/Tenancy/SchedulerEndToEndRehearsalTests.cs", 2),
        ("services/orqentra-api/tests/OrqentraApi.Tests/Tenancy/EntityRegistryRlsFixture.cs", 1),
        ("services/orqentra-ingest/src/auth/connector-binding.integration.spec.ts", 1),
    ];

    /// <summary>Seed rows whose source system has no adapter, so there is no catalog to repair them to.</summary>
    private static readonly string[] AdapterlessFixtures =
    [
        "services/orqentra-api/tests/OrqentraApi.Tests/Tenancy/ConnectorConfigurationCombinedWriteRlsTests.cs",
        "scripts/test-connector-config-rehearsal.ps1",
    ];

    [Fact]
    public void EveryCatalogBackedFixtureDeclaration_IsValid_UnderTheToolsClassifier()
    {
        var failures = new List<string>();
        foreach (var (path, rows) in CatalogBackedFixtures)
        {
            var declarations = ExtractFixtureDeclarations(path);
            if (declarations.Count != rows)
                failures.Add($"{path}: {declarations.Count} declaration(s) for {rows} seeded row(s)");

            foreach (var (line, source, json) in declarations)
            {
                var result = Classify(source, json);
                if (result.Status != DeclarationStatus.Valid)
                    failures.Add($"{path}:{line} [{source}] {result.Status.ToWireName()}");
            }
        }

        failures.Should().BeEmpty("a connector fixture must seed a declaration runtime enforcement would accept");
    }

    [Fact]
    public void EveryFileThatSeedsAConnector_IsGated_ExemptAsAdapterless_OrDeliberatelyMalformed()
    {
        var root = RepositoryRoot();
        var gated = CatalogBackedFixtures.Select(f => f.Path).Concat(AdapterlessFixtures)
            .ToHashSet(StringComparer.Ordinal);

        var seeders = new[]
            {
                ("services/orqentra-api/tests/OrqentraApi.Tests", "*.cs"),
                ("scripts", "*.ps1"),
                ("services/orqentra-ingest/src", "*.ts"),
            }
            .SelectMany(d => Directory.EnumerateFiles(Path.Combine(root, d.Item1), d.Item2, SearchOption.AllDirectories))
            .Select(f => Path.GetRelativePath(root, f).Replace('\\', '/'))
            .Where(f => !f.Contains("/bin/") && !f.Contains("/obj/"))
            .Where(f => Regex.IsMatch(File.ReadAllText(Path.Combine(root, f)), @"INSERT INTO (public\.)?connectors\b"))
            .ToList();

        seeders.Should().NotBeEmpty();
        foreach (var file in seeders)
        {
            var deliberate = File.ReadAllText(Path.Combine(root, file)).Contains(nameof(ContractFixtures));
            (gated.Contains(file) || deliberate).Should().BeTrue(
                $"{file} seeds connector rows: add it to the fixture gate, or spell a malformed declaration " +
                $"through {nameof(ContractFixtures)} so it is deliberate");
        }

        foreach (var (path, _) in CatalogBackedFixtures)
            seeders.Should().Contain(path, "a gated fixture that no longer seeds a connector is a stale entry");
    }

    /// <summary>
    /// The declarations a fixture seeds, as the JSON PostgreSQL stores: C# verbatim literals are
    /// unescaped, and the PowerShell harnesses' quote-free jsonb_build_array(jsonb_build_object(...))
    /// form is rebuilt. Two negative probes on the configuration column are not declarations.
    /// </summary>
    private static List<(int Line, string Source, string Json)> ExtractFixtureDeclarations(string relativePath)
    {
        var text = File.ReadAllText(Path.Combine(RepositoryRoot(), relativePath)).Replace("\r\n", "\n");
        var found = new List<(int, string, string)>();

        foreach (Match m in Regex.Matches(text, @"'\[.*?\]'::jsonb|jsonb_build_array\("))
        {
            var lineStart = text.LastIndexOf('\n', m.Index) + 1;
            if (text[lineStart..m.Index].Contains("configuration") || text[m.Index - 1] == '"')
                continue;

            string json;
            if (m.Value.StartsWith("jsonb_build_array", StringComparison.Ordinal))
            {
                var end = text.IndexOf("))", m.Index, StringComparison.Ordinal);
                var body = text[m.Index..end];
                var objects = Regex.Matches(body, @"jsonb_build_object\(([^)]*)")
                    .Select(o => Regex.Matches(o.Groups[1].Value, "'([^']*)'").Select(a => a.Groups[1].Value).ToList())
                    .Select(a => Enumerable.Range(0, a.Count / 2).ToDictionary(i => a[2 * i], i => a[2 * i + 1]));
                json = JsonSerializer.Serialize(objects);
            }
            else
            {
                json = m.Value[1..m.Value.LastIndexOf('\'')];
                if (relativePath.EndsWith(".cs", StringComparison.Ordinal))
                {
                    json = json.Replace("\"\"", "\"");
                    var opener = text.LastIndexOf("@\"", m.Index, StringComparison.Ordinal);
                    if (opener > 0 && text[opener - 1] == '$')
                        json = json.Replace("{{", "{").Replace("}}", "}");
                }
            }

            var before = text[Math.Max(0, m.Index - 400)..m.Index];
            var source = before.LastIndexOf("'odoo'", StringComparison.Ordinal)
                       > before.LastIndexOf($"'{BusinessCentral}'", StringComparison.Ordinal)
                ? Odoo
                : BusinessCentral;

            found.Add((text[..m.Index].Count(c => c == '\n') + 1, source, json));
        }

        return found;
    }

    // ── helpers ───────────────────────────────────────────────────────────────────

    private static async Task<(int Exit, string Stdout, string Stderr)> RunAsync(
        string[] args, Func<string, string?> environment)
    {
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        var exit = await PreflightCommand.RunAsync(args, environment, stdout, stderr);
        return (exit, stdout.ToString(), stderr.ToString());
    }

    private static IEnumerable<(string File, string Text)> ToolSources()
    {
        var dir = Path.Combine(RepositoryRoot(), "tools", "OrqentraEventTypeDeclarationPreflight");
        var files = Directory.GetFiles(dir, "*.cs", SearchOption.TopDirectoryOnly);
        files.Should().HaveCountGreaterThanOrEqualTo(4, "the guard must actually read the tool source");
        return files.Select(f => (Path.GetFileName(f), File.ReadAllText(f)));
    }

    private static string RepositoryRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, "tools", "OrqentraEventTypeDeclarationPreflight")))
            dir = dir.Parent;

        dir.Should().NotBeNull("the repository root must be locatable from the test output");
        return dir!.FullName;
    }
}
