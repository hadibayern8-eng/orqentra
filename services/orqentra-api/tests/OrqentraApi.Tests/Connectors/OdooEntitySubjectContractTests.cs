using System.Net;
using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using OrqentraApi.Connectors.Framework;
using OrqentraApi.Connectors.Framework.Execution;
using OrqentraApi.Connectors.Odoo;
using OrqentraApi.Connectors.Odoo.Adapters;
using OrqentraApi.Secrets;
using OrqentraApi.Tests.Connectors.EventTypeCoverage;
using OrqentraApi.Tests.Events;

namespace OrqentraApi.Tests.Connectors;

/// <summary>
/// BUILD ORDER STEP 13, S13-1 — THE ODOO ENTITY SUBJECT CONTRACT.
///
/// <list type="bullet">
///   <item>CATALOG: exactly <c>res.partner → party</c> and <c>product.template → product</c> (D-S13-2); every other
///   model — <c>product.product</c> explicitly — has none.</item>
///   <item>CARRIERS: <c>_source_entity_type</c> / <c>_source_entity_name</c> appear as a PAIR or not at all, the type
///   only from the catalog descriptor and the name only from the catalog-named record field, verbatim.</item>
///   <item>PRESERVATION: every property the mapper already produced keeps its exact bytes; ineligible models are not
///   touched at all; <c>_source_record_id</c>, event types and <c>source_system</c> are unchanged.</item>
///   <item>PATHS: incremental sync and backfill both reach ingest with the carriers, through the real
///   orchestrator / executor and the real dispatcher.</item>
/// </list>
/// Mocked Odoo data only: no real source, ingest, database or broker.
/// </summary>
public sealed class OdooEntitySubjectContractTests
{
    private const string ConnectorId = "5e1b0000-0000-4000-8000-0000000000c1";
    private const string OrganizationId = "5e1b0000-0000-4000-8000-0000000000a1";
    private const string TypeCarrier = "_source_entity_type";
    private const string NameCarrier = "_source_entity_name";

    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);

    // ════════════════════════════════════════════════════════════════════════
    // 1. THE CATALOG
    // ════════════════════════════════════════════════════════════════════════

    [Fact]
    public void Catalog_DeclaresExactlyTheApprovedSubjects()
    {
        OdooAdapterRegistry.All.Should().HaveCount(19, "anti-vacuity: every registered Odoo model is examined");

        var subjects = OdooAdapterRegistry.All.Values
            .Where(a => a.EntitySubject is not null)
            .ToDictionary(a => a.ModelName, a => (a.EntitySubject!.EntityType, a.EntitySubject.NameField));

        subjects.Should().BeEquivalentTo(new Dictionary<string, (string, string)>
        {
            ["res.partner"] = (EntitySubjectTypes.Party, "name"),
            ["product.template"] = (EntitySubjectTypes.Product, "name"),
        });
    }

    [Fact]
    public void ProductVariant_IsNotAnEntitySubject()
    {
        OdooAdapterRegistry.TryGet("product.product", out var variant).Should().BeTrue();
        variant.EntitySubject.Should().BeNull("variants are not canonical products under S13-1");
    }

    [Fact]
    public void Catalog_OdooEmitsOnlyPartyAndProduct_FromTheApprovedVocabulary()
    {
        var emitted = OdooAdapterRegistry.All.Values
            .Select(a => a.EntitySubject?.EntityType).Where(t => t is not null).ToHashSet();

        emitted.Should().BeEquivalentTo(new[] { EntitySubjectTypes.Party, EntitySubjectTypes.Product });
        emitted.Should().BeSubsetOf(EntitySubjectTypes.Approved);
    }

    [Fact]
    public void EveryEligibleModel_NamesAFieldItsMapperAlreadyRequires()
    {
        foreach (var adapter in OdooAdapterRegistry.All.Values.Where(a => a.EntitySubject is not null))
            adapter.RequiredFields.Should().Contain(adapter.EntitySubject!.NameField,
                "{0}'s subject name must come from a field its mapper already fetches", adapter.ModelName);
    }

    [Fact]
    public void ApprovedVocabulary_IsExactlyTheSevenD_S13_2Literals()
    {
        EntitySubjectTypes.Approved.Should().BeEquivalentTo(new[]
            { "equipment", "team", "location", "system", "person", "party", "product" });
    }

    [Theory]
    [InlineData("customer")]
    [InlineData("vendor")]
    [InlineData("company")]
    [InlineData("contact")]
    [InlineData("inventory_item")]
    [InlineData("sku")]
    [InlineData("unknown")]
    [InlineData("Party")]
    [InlineData(" party")]
    [InlineData("")]
    public void Descriptor_RefusesAnythingOutsideTheApprovedVocabulary(string entityType)
    {
        var create = () => new OdooEntitySubject(entityType, "name");
        create.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void Descriptor_RefusesABlankNameField()
    {
        var create = () => new OdooEntitySubject(EntitySubjectTypes.Party, " ");
        create.Should().Throw<ArgumentException>();
    }

    // ════════════════════════════════════════════════════════════════════════
    // 2. res.partner — model-owned, across all three event types
    // ════════════════════════════════════════════════════════════════════════

    [Theory]
    [InlineData(5, 0, "customer_snapshot")]
    [InlineData(0, 3, "vendor_snapshot")]
    [InlineData(0, 0, "partner_snapshot")]
    public void Partner_CarriesParty_ForEveryEventTypeItEmits(int customerRank, int supplierRank, string expectedType)
    {
        var adapter = Adapter("res.partner");
        var record = PartnerRecord(customerRank, supplierRank);

        var evt = adapter.MapRecord(record, ConnectorId, OrganizationId, null, null)!;

        evt.Should().NotBeNull();
        evt.EventType.Should().Be(expectedType, "the entity subject never changes the event type");
        evt.RecordId.Should().Be("7");

        var root = Serialize(evt.Payload);
        root.GetProperty("source_system").GetString().Should().Be("odoo");
        root.GetProperty("organization_id").GetString().Should().Be(OrganizationId);
        root.GetProperty("connector_id").GetString().Should().Be(ConnectorId);

        var payload = root.GetProperty("payload");
        payload.GetProperty("_source_record_id").GetString().Should().Be("7");
        payload.GetProperty("_source_event_type").GetString().Should().Be(expectedType);
        payload.GetProperty(TypeCarrier).GetString().Should().Be("party");
        payload.GetProperty(NameCarrier).GetString().Should().Be("Acme Trading");
        payload.TryGetProperty("organization_id", out _).Should().BeFalse("binding identity stays out of the payload");
        payload.TryGetProperty("connector_id", out _).Should().BeFalse();

        AssertOnlyCarriersAdded(adapter, record, evt);
    }

    // ════════════════════════════════════════════════════════════════════════
    // 3. product.template
    // ════════════════════════════════════════════════════════════════════════

    [Fact]
    public void ProductTemplate_CarriesProduct_AndKeepsItsRecordIdAndEventType()
    {
        var adapter = Adapter("product.template");
        var record = Record(("id", 42), ("name", "Steel Bracket 40mm"), ("list_price", 12.5), ("active", true),
            ("default_code", "SB-40"), ("write_date", "2026-02-01 10:00:00"), ("create_date", "2026-01-01 08:00:00"));

        var evt = adapter.MapRecord(record, ConnectorId, OrganizationId, null, null)!;

        evt.EventType.Should().Be(OdooEventTypes.ProductSnapshot.EventType);
        evt.RecordId.Should().Be("42");
        var payload = Serialize(evt.Payload).GetProperty("payload");
        payload.GetProperty("_source_record_id").GetString().Should().Be("42");
        payload.GetProperty("_source_record_model").GetString().Should().Be("product.template");
        payload.GetProperty(TypeCarrier).GetString().Should().Be("product");
        payload.GetProperty(NameCarrier).GetString().Should().Be("Steel Bracket 40mm");

        AssertOnlyCarriersAdded(adapter, record, evt);
    }

    // ════════════════════════════════════════════════════════════════════════
    // 4. Negatives: product.product and every other model, byte-identical
    // ════════════════════════════════════════════════════════════════════════

    [Fact]
    public void ProductVariant_GetsNoCarriers_AndIsByteIdenticalToItsMapper()
    {
        var adapter = Adapter("product.product");
        var record = Record(("id", 9), ("name", "Steel Bracket 40mm (Red)"), ("active", true),
            ("write_date", "2026-02-01 10:00:00"), ("create_date", "2026-01-01 08:00:00"));

        var evt = adapter.MapRecord(record, ConnectorId, OrganizationId, null, null)!;

        Json(evt.Payload).Should().NotContain("_source_entity_");
        Json(evt.Payload).Should().Be(Json(Core(adapter, record)!.Payload));
    }

    [Fact]
    public void EveryIneligibleModel_IsByteIdenticalToItsMapper_AndCarriesNoSubject()
    {
        var mapped = 0;
        foreach (var (model, _, _, record) in OdooEmittedEventTypeVocabularyTests.MappingCasesForCoverage)
        {
            var adapter = Adapter(model);
            if (adapter.EntitySubject is not null) continue;

            var evt = adapter.MapRecord(record, ConnectorId, OrganizationId, null, null);
            evt.Should().NotBeNull("{0} must map its case record", model);
            Json(evt!.Payload).Should().NotContain("_source_entity_", "{0} has no entity subject", model);
            Json(evt.Payload).Should().Be(Json(Core(adapter, record)!.Payload),
                "{0} is ineligible, so S13-1 must not alter a single byte of its event", model);
            mapped++;
        }

        var ineligibleModels = OdooAdapterRegistry.All.Values.Count(a => a.EntitySubject is null);
        mapped.Should().BeGreaterThanOrEqualTo(ineligibleModels, "anti-vacuity: every ineligible model is exercised");
    }

    // ════════════════════════════════════════════════════════════════════════
    // 5. Reserved-key spoofing
    // ════════════════════════════════════════════════════════════════════════

    [Fact]
    public void VendorRecordKeys_CannotSpoofAnEligibleModelsCarriers()
    {
        var adapter = Adapter("res.partner");
        var record = PartnerRecord(5, 0);
        record[TypeCarrier] = EntitySubjectTypes.Equipment;
        record[NameCarrier] = "Spoofed Name";

        var evt = adapter.MapRecord(record, ConnectorId, OrganizationId, null, null)!;

        var payload = Serialize(evt.Payload).GetProperty("payload");
        payload.GetProperty(TypeCarrier).GetString().Should().Be("party");
        payload.GetProperty(NameCarrier).GetString().Should().Be("Acme Trading");
        Json(evt.Payload).Should().NotContain("Spoofed Name").And.NotContain("\"equipment\"");
    }

    [Fact]
    public void VendorRecordKeys_CannotCreateASubjectOnAnyIneligibleModel()
    {
        var checkedModels = 0;
        foreach (var (model, _, _, caseRecord) in OdooEmittedEventTypeVocabularyTests.MappingCasesForCoverage)
        {
            var adapter = Adapter(model);
            if (adapter.EntitySubject is not null) continue;

            var hostile = new Dictionary<string, object?>(caseRecord, StringComparer.Ordinal)
            {
                [TypeCarrier] = EntitySubjectTypes.Party,
                [NameCarrier] = "Injected Subject",
            };

            var evt = adapter.MapRecord(hostile, ConnectorId, OrganizationId, null, null);
            evt.Should().NotBeNull();
            Json(evt!.Payload).Should().NotContain("_source_entity_").And.NotContain("Injected Subject",
                "{0} never copies vendor keys into its envelope", model);
            checkedModels++;
        }

        checkedModels.Should().BeGreaterThan(0);
    }

    [Fact]
    public void AMapperThatLeaksReservedKeys_IsOverwrittenByTheCatalog()
    {
        var probe = new SubjectProbeAdapter(new OdooEntitySubject(EntitySubjectTypes.Team, "label"), leakReserved: true);

        var evt = probe.MapRecord(Record(("id", 1), ("label", "Shift B")), ConnectorId, OrganizationId, null, null)!;

        var payload = Serialize(evt.Payload).GetProperty("payload");
        payload.GetProperty(TypeCarrier).GetString().Should().Be("team");
        payload.GetProperty(NameCarrier).GetString().Should().Be("Shift B");
    }

    [Fact]
    public void AMapperThatLeaksReservedKeys_WithoutAUsableName_EmitsNeitherCarrier()
    {
        var probe = new SubjectProbeAdapter(new OdooEntitySubject(EntitySubjectTypes.Team, "label"), leakReserved: true);

        var evt = probe.MapRecord(Record(("id", 1), ("label", "  ")), ConnectorId, OrganizationId, null, null)!;

        Json(evt.Payload).Should().NotContain("_source_entity_", "never a half-carrier, never a leaked one");
    }

    // ════════════════════════════════════════════════════════════════════════
    // 6. Missing / blank / non-string names — no fallback, no half-carrier
    // ════════════════════════════════════════════════════════════════════════

    public static TheoryData<string, object?> UnusableNames => new()
    {
        { "missing", "<<absent>>" },
        { "null", null },
        { "odoo False", false },
        { "empty", "" },
        { "whitespace", "   " },
        { "number", 123 },
    };

    [Theory]
    [MemberData(nameof(UnusableNames))]
    public void EligibleRecordWithoutAUsableName_KeepsItsEvent_ButCarriesNoSubject(string label, object? name)
    {
        foreach (var model in new[] { "res.partner", "product.template" })
        {
            var adapter = Adapter(model);
            var record = model == "res.partner"
                ? PartnerRecord(5, 0)
                : Record(("id", 42), ("name", "x"), ("list_price", 1.0), ("active", true),
                    ("write_date", "2026-02-01 10:00:00"), ("create_date", "2026-01-01 08:00:00"));
            if (name is "<<absent>>") record.Remove("name"); else record["name"] = name;

            var evt = adapter.MapRecord(record, ConnectorId, OrganizationId, null, null);

            evt.Should().NotBeNull("{0} ({1}): the ordinary event is preserved", model, label);
            Json(evt!.Payload).Should().NotContain("_source_entity_",
                "{0} ({1}): no invented name and no type without a name", model, label);
            Json(evt.Payload).Should().Be(Json(Core(adapter, record)!.Payload),
                "{0} ({1}): the event keeps its prior semantics byte for byte", model, label);
        }
    }

    [Fact]
    public void UsableName_IsTransportedVerbatim_NotNormalizedAndNotSourceRaw()
    {
        var adapter = Adapter("res.partner");
        var record = PartnerRecord(5, 0);
        record["name"] = "  ACME  Trading GmbH ";

        var root = Serialize(adapter.MapRecord(record, ConnectorId, OrganizationId, null, null)!.Payload);

        root.GetProperty("payload").GetProperty(NameCarrier).GetString().Should().Be("  ACME  Trading GmbH ");
        root.GetProperty("source_raw").GetString().Should().StartWith("Customer: ",
            "source_raw keeps its display prefix; the subject name never comes from it");
    }

    // ════════════════════════════════════════════════════════════════════════
    // 7. Catalog-driven, not model-switched
    // ════════════════════════════════════════════════════════════════════════

    [Fact]
    public void Stamping_FollowsTheDescriptor_ForAnyModel()
    {
        var withSubject = new SubjectProbeAdapter(new OdooEntitySubject(EntitySubjectTypes.Location, "label"));
        var withoutSubject = new SubjectProbeAdapter(null);
        var record = Record(("id", 3), ("label", "Line 2"));

        var stamped = Serialize(withSubject.MapRecord(record, ConnectorId, OrganizationId, null, null)!.Payload)
            .GetProperty("payload");
        stamped.GetProperty(TypeCarrier).GetString().Should().Be("location");
        stamped.GetProperty(NameCarrier).GetString().Should().Be("Line 2");

        Json(withoutSubject.MapRecord(record, ConnectorId, OrganizationId, null, null)!.Payload)
            .Should().NotContain("_source_entity_");
    }

    [Fact]
    public void AdapterSource_NeverHardCodesASubject_AndEveryModelGoesThroughTheTemplate()
    {
        var source = StripComments(ReadSource("src/OrqentraApi/Connectors/Odoo/Adapters/OdooModelAdapters.cs"));

        source.Should().NotContain("\"_source_entity", "carrier keys are written only by OdooEntitySubject.Stamp");
        foreach (var literal in EntitySubjectTypes.Approved)
            source.Should().NotContain($"\"{literal}\"", "entity types are selected from EntitySubjectTypes, never typed");

        Regex.Matches(source, @"EntitySubject \{ get; \} = new\(").Count.Should().Be(2,
            "exactly the two approved models declare a subject");
        Regex.Matches(source, @"protected override AdapterEvent\? MapRecordCore\(").Count.Should().Be(19);
        source.Should().NotContain("public override AdapterEvent? MapRecord(",
            "no model may bypass the stamping template");
    }

    // ════════════════════════════════════════════════════════════════════════
    // 8. Business Central is untouched
    // ════════════════════════════════════════════════════════════════════════

    [Fact]
    public void BusinessCentral_HasNoEntitySubjectMapping()
    {
        var root = Path.Combine(ApiRoot(), "src/OrqentraApi/Connectors/Dynamics365BusinessCentral");
        var files = Directory.GetFiles(root, "*.cs", SearchOption.AllDirectories);
        files.Should().NotBeEmpty();

        foreach (var file in files)
        {
            var text = File.ReadAllText(file);
            text.Should().NotContain("_source_entity", "{0} must not stamp entity carriers under S13-1", file);
            text.Should().NotContain("EntitySubject", "{0} must not declare entity subjects under S13-1", file);
        }
    }

    // ════════════════════════════════════════════════════════════════════════
    // 9. The real execution paths reach ingest with the carriers
    // ════════════════════════════════════════════════════════════════════════

    [Fact]
    public async Task IncrementalSync_DispatchesCarriersOnlyForEligibleModels()
    {
        var source = SeededSource();
        var ingest = new BodyCapturingIngest();
        var orchestrator = new OdooModelSyncOrchestrator(
            new InMemoryOdooSyncHistoryRepository(), new FixedDiscovery(SnapshotWith(Models)),
            OdooSyncDispatchHarness.Real(ingest), NullLogger<OdooModelSyncOrchestrator>.Instance, new ManualClock());

        await orchestrator.RunAsync(Guid.NewGuid(), Guid.Parse(ConnectorId), OrganizationId, source, 7, "fixture-key",
            "db", null, null, ConnectorRequestProvenance.System, TestEventTypeFences.One, CancellationToken.None);

        AssertDispatchedCarriers(ingest);
    }

    [Fact]
    public async Task Backfill_DispatchesCarriersOnlyForEligibleModels()
    {
        var source = SeededSource();
        var ingest = new BodyCapturingIngest();
        var secrets = new InMemorySecretStore();
        var reference = CredentialReference.Create("development", Guid.Parse(OrganizationId), Guid.Parse(ConnectorId));
        await secrets.StoreSecretAsync(reference, "api_key", "fixture-not-a-real-credential");

        var executor = new OdooBackfillExecutor(
            secrets, new FixedClientFactory(source), new InMemoryOdooSyncHistoryRepository(),
            new InMemoryEventRepository(), OdooBackfillDispatchHarness.Real(ingest),
            NullLogger<OdooBackfillExecutor>.Instance, new ManualClock(), OdooScanLimits.Default);

        await executor.ExecuteAsync(
            ConnectorExecutionContext.ForOrganization(OrganizationId, Guid.Parse(ConnectorId)),
            new OdooRuntimeConfiguration
            {
                Scope = OdooConfigurationScope.Generic,
                Url = "https://odoo.example.com", Database = "db", Username = "user",
                ApiMode = OdooApiMode.XmlRpc, CredentialReference = reference, ConfigurationRevision = 5,
            },
            new OdooBackfillExecution
            {
                Mode = ConnectorBackfillMode.ForceRepublish, DryRun = false,
                Plan = new OdooBackfillPlan
                {
                    Models = Models,
                    Warnings = [],
                    AvailableFieldsByModel = new Dictionary<string, IReadOnlySet<string>>(StringComparer.Ordinal),
                },
            }, TestEventTypeFences.One);

        AssertDispatchedCarriers(ingest);
    }

    // ── helpers ──────────────────────────────────────────────────────────────

    private static readonly string[] Models = ["res.partner", "product.template", "product.product", "sale.order"];

    private static StatefulOdooSource SeededSource()
    {
        var source = new StatefulOdooSource();
        var at = new DateTime(2026, 3, 1, 10, 0, 0, DateTimeKind.Utc);
        source.Put("res.partner", 1, at, customize: r => { r["name"] = "Acme Trading"; r["customer_rank"] = 2; });
        source.Put("product.template", 2, at, customize: r => { r["name"] = "Steel Bracket"; r["list_price"] = 3.5; });
        source.Put("product.product", 3, at, customize: r => r["name"] = "Steel Bracket (Red)");
        source.Put("sale.order", 4, at);
        return source;
    }

    private static void AssertDispatchedCarriers(BodyCapturingIngest ingest)
    {
        var byModel = ingest.Bodies
            .Select(b => JsonDocument.Parse(b).RootElement.GetProperty("payload").Clone())
            .ToDictionary(p => p.GetProperty("_source_record_model").GetString()!);

        byModel.Keys.Should().BeEquivalentTo(Models, "anti-vacuity: every seeded model reached ingest");

        byModel["res.partner"].GetProperty(TypeCarrier).GetString().Should().Be("party");
        byModel["res.partner"].GetProperty(NameCarrier).GetString().Should().Be("Acme Trading");
        byModel["res.partner"].GetProperty("_source_record_id").GetString().Should().Be("1");
        byModel["product.template"].GetProperty(TypeCarrier).GetString().Should().Be("product");
        byModel["product.template"].GetProperty(NameCarrier).GetString().Should().Be("Steel Bracket");
        byModel["product.product"].TryGetProperty(TypeCarrier, out _).Should().BeFalse();
        byModel["product.product"].TryGetProperty(NameCarrier, out _).Should().BeFalse();
        byModel["sale.order"].TryGetProperty(TypeCarrier, out _).Should().BeFalse();
        byModel["sale.order"].TryGetProperty(NameCarrier, out _).Should().BeFalse();
    }

    private static void AssertOnlyCarriersAdded(
        IOdooModelSyncAdapter adapter, IReadOnlyDictionary<string, object?> record, AdapterEvent stamped)
    {
        var core = Serialize(Core(adapter, record)!.Payload);
        var after = Serialize(stamped.Payload);

        // Every envelope property except payload is byte-identical.
        after.EnumerateObject().Select(p => p.Name).Should().Equal(core.EnumerateObject().Select(p => p.Name));
        foreach (var p in core.EnumerateObject().Where(p => p.Name != "payload"))
            after.GetProperty(p.Name).GetRawText().Should().Be(p.Value.GetRawText());

        // The payload keeps every existing property, in order and byte for byte, then appends exactly the pair.
        var before = core.GetProperty("payload").EnumerateObject().ToList();
        var now = after.GetProperty("payload").EnumerateObject().ToList();
        now.Select(p => p.Name).Should().Equal(before.Select(p => p.Name).Concat([TypeCarrier, NameCarrier]));
        for (var i = 0; i < before.Count; i++)
            now[i].Value.GetRawText().Should().Be(before[i].Value.GetRawText(), "property {0}", before[i].Name);
    }

    /// <summary>The model's own mapping, before the stamping step: the byte baseline.</summary>
    private static AdapterEvent? Core(IOdooModelSyncAdapter adapter, IReadOnlyDictionary<string, object?> record)
    {
        var method = typeof(OdooAdapterBase).GetMethod("MapRecordCore", BindingFlags.Instance | BindingFlags.NonPublic)!;
        return (AdapterEvent?)method.Invoke(adapter, [record, ConnectorId, OrganizationId, null, null]);
    }

    private static IOdooModelSyncAdapter Adapter(string model)
    {
        OdooAdapterRegistry.TryGet(model, out var adapter).Should().BeTrue("{0} must be registered", model);
        return adapter;
    }

    private static Dictionary<string, object?> PartnerRecord(int customerRank, int supplierRank) => Record(
        ("id", 7), ("name", "Acme Trading"), ("email", "ops@acme.example"), ("active", true),
        ("customer_rank", customerRank), ("supplier_rank", supplierRank),
        ("write_date", "2026-02-01 10:00:00"), ("create_date", "2026-01-01 08:00:00"));

    private static Dictionary<string, object?> Record(params (string Key, object? Value)[] fields)
    {
        var record = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var (key, value) in fields) record[key] = value;
        return record;
    }

    private static string Json(object payload) => JsonSerializer.Serialize(payload, Web);

    private static JsonElement Serialize(object payload) => JsonDocument.Parse(Json(payload)).RootElement.Clone();

    private static OdooDiscoverySnapshot SnapshotWith(params string[] models) => new()
    {
        SnapshotId = Guid.NewGuid(),
        OrganizationId = OrganizationId,
        ConnectorId = ConnectorId,
        Status = "success",
        DiscoveredAt = DateTimeOffset.UtcNow,
        SyncPlan = new OdooSyncPlanResponse
        {
            Domains =
            [
                new OdooDiscoveryDomain
                {
                    Domain = ModelDomain.Products,
                    Models = models.Select(m => new OdooDiscoveryModelResult
                    {
                        Model = m, Available = true, Accessible = true, SyncEnabledRecommended = true,
                    }).ToList(),
                },
            ],
        },
    };

    private static string StripComments(string source)
    {
        var noBlock = Regex.Replace(source, @"/\*.*?\*/", "", RegexOptions.Singleline);
        return Regex.Replace(noBlock, @"//.*?$", "", RegexOptions.Multiline);
    }

    private static string ReadSource(string relativePath) => File.ReadAllText(Path.Combine(ApiRoot(), relativePath));

    private static string ApiRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "src", "OrqentraApi", "OrqentraApi.csproj")))
            dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("orqentra-api root not found");
    }

    /// <summary>
    /// A test-only model whose catalog descriptor is whatever the test passes. It proves the stamping step reads
    /// the DESCRIPTOR rather than a model name, and that reserved keys a mapper leaks are never trusted.
    /// </summary>
    private sealed class SubjectProbeAdapter(OdooEntitySubject? subject, bool leakReserved = false) : OdooAdapterBase
    {
        public override string ModelName => "test.subject_probe";
        public override string DomainName => "test";
        public override string SyncKind => OrqentraApi.Connectors.Odoo.Adapters.SyncKind.Snapshot;
        public override IReadOnlyList<string> RequiredFields => ["id", "label"];
        public override IReadOnlyList<DeclarableEventType> EmittableEventTypes { get; } = [OdooEventTypes.PartnerSnapshot];
        public override OdooEntitySubject? EntitySubject => subject;

        protected override AdapterEvent? MapRecordCore(
            IReadOnlyDictionary<string, object?> r, string connectorId, string organizationId,
            string? tz, string? dtFmt)
        {
            var id = OdooRecordReader.GetInt(r, "id").ToString();
            object envelope = leakReserved
                ? new
                {
                    organization_id = organizationId, connector_id = connectorId, source_system = "odoo",
                    payload = new { _source_record_id = id, _source_entity_type = "equipment", _source_entity_name = "Leaked" },
                }
                : new
                {
                    organization_id = organizationId, connector_id = connectorId, source_system = "odoo",
                    payload = new { _source_record_id = id },
                };
            return new AdapterEvent(envelope, id, "2026-01-01T00:00:00Z", OdooEventTypes.PartnerSnapshot.EventType);
        }
    }

    /// <summary>Captures every ingest body verbatim and answers 202.</summary>
    private sealed class BodyCapturingIngest : IHttpClientFactory
    {
        private readonly Handler _handler;
        public BodyCapturingIngest() => _handler = new Handler(this);
        public List<string> Bodies { get; } = [];
        public HttpClient CreateClient(string name) => new(_handler, disposeHandler: false);

        private sealed class Handler(BodyCapturingIngest owner) : HttpMessageHandler
        {
            protected override async Task<HttpResponseMessage> SendAsync(
                HttpRequestMessage request, CancellationToken cancellationToken)
            {
                var body = await request.Content!.ReadAsStringAsync(cancellationToken);
                lock (owner.Bodies) owner.Bodies.Add(body);
                return new HttpResponseMessage(HttpStatusCode.Accepted);
            }
        }
    }
}
