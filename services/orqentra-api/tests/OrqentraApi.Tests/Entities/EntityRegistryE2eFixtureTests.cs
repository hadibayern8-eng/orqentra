using System.Reflection;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using FluentAssertions;
using OrqentraApi.Connectors.Framework;
using OrqentraApi.Connectors.Odoo.Adapters;

namespace OrqentraApi.Tests.Entities;

/// <summary>
/// Build Order Step 13, S13-8 — THE DISPOSABLE E2E'S ODOO FIXTURE IS THE REAL S13-1 MAPPER'S OUTPUT.
///
/// The cross-service E2E (apps/web-dashboard/e2e) publishes validated events whose payloads it reads from
/// <c>apps/web-dashboard/e2e/fixtures/odoo-entity-subjects.json</c>. That file is not hand-authored: this test maps every
/// fixture record through the REAL registered Odoo adapter (<see cref="OdooAdapterRegistry"/>, the same
/// <c>MapRecord</c> the sync orchestrator and backfill executor call) and requires the committed file to be exactly
/// that output. A drift in the carrier names, the entity types, the eligible models or the mapper bytes fails here, and
/// a hand edit of the fixture fails here too.
///
/// Each record also carries the PRE-S13-1 payload (the model's own mapper, <c>MapRecordCore</c>, before the catalog
/// stamping step) so the E2E can rehearse the documented ingest idempotency-key effect of the S13-1 carriers.
///
/// Test-only: no production hook. Set <c>ORQENTRA_S138_FIXTURE_OUT</c> to a path to write the generated document
/// there instead of comparing (used once to create the committed file; never by the harness).
/// </summary>
public sealed class EntityRegistryE2eFixtureTests
{
    // Mapper-envelope identity only. The E2E substitutes its own organization and connector per scenario.
    private const string GeneratorOrganization = "5e180000-0000-4000-8000-0000000000f1";
    private const string GeneratorConnector = "5e18c000-0000-4000-8000-0000000000f1";

    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);

    private static readonly JsonSerializerOptions FileFormat = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private sealed record FixtureRecord(string Label, string Model, int Id, string Name);

    /// <summary>Every record the E2E publishes. Names are the pinned Jaro-Winkler families documented in docs/09.</summary>
    private static readonly FixtureRecord[] Records =
    [
        new("partner_northwind", "res.partner", 1001, "Northwind Traders"),
        new("partner_contoso", "res.partner", 1100, "Contoso Pharmacy"),
        new("partner_fabrikam", "res.partner", 1100, "Fabrikam Logistics"),
        new("partner_acme", "res.partner", 1200, "Acme Trading"),
        new("partner_acme_gmbh", "res.partner", 1201, "Acme Trading GmbH"),
        new("partner_blue_harbor", "res.partner", 1300, "Blue Harbor Foods"),
        new("partner_green_harbor", "res.partner", 1301, "Green Harbor Foods"),
        new("partner_green_harbour", "res.partner", 1302, "Green Harbour Foods"),
        new("partner_green_harbor_food", "res.partner", 1303, "Green Harbor Food"),
        new("partner_kestrel", "res.partner", 1400, "Kestrel Paper"),
        new("partner_kestral", "res.partner", 1401, "Kestral Paper Mill"),
        new("partner_kestral_renamed", "res.partner", 1401, "Kestral Paper Mills"),
        new("partner_orion", "res.partner", 1500, "Orion Freight"),
        new("partner_orion_lines", "res.partner", 1501, "Orion Fright Lines"),
        new("partner_orion_lines_renamed", "res.partner", 1501, "Orion Fright Lines Co"),
        new("partner_juniper", "res.partner", 1600, "Juniper Textiles"),
        new("partner_jupiter", "res.partner", 1601, "Jupiter Textiles"),
        new("partner_quartz", "res.partner", 1700, "Quartz Ridge Labs"),
        new("partner_maple", "res.partner", 1701, "Maple Grove Dairy"),
        new("partner_pinecone", "res.partner", 1702, "Pinecone Analytics"),
        new("template_bracket", "product.template", 2001, "Steel Bracket 40mm"),
        new("variant_bracket_red", "product.product", 2002, "Steel Bracket 40mm (Red)"),
    ];

    private static Dictionary<string, object?> RecordFor(FixtureRecord r)
    {
        var record = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["id"] = r.Id,
            ["name"] = r.Name,
            ["active"] = true,
            ["write_date"] = "2026-10-01 10:00:00",
            ["create_date"] = "2026-09-01 08:00:00",
        };
        if (r.Model == "res.partner")
        {
            record["email"] = $"ops{r.Id}@s138.invalid";
            record["customer_rank"] = 1;
            record["supplier_rank"] = 0;
        }
        if (r.Model == "product.template")
        {
            record["list_price"] = 12.5;
            record["default_code"] = $"SB-{r.Id}";
        }
        return record;
    }

    private static IOdooModelSyncAdapter Adapter(string model)
    {
        OdooAdapterRegistry.TryGet(model, out var adapter).Should().BeTrue("{0} must be a registered Odoo adapter", model);
        return adapter;
    }

    private static JsonNode Node(object payload) => JsonNode.Parse(JsonSerializer.Serialize(payload, Web))!;

    private static string Generate()
    {
        var records = new JsonObject();
        foreach (var r in Records)
        {
            var adapter = Adapter(r.Model);
            var source = RecordFor(r);
            var mapped = adapter.MapRecord(source, GeneratorConnector, GeneratorOrganization, null, null);
            mapped.Should().NotBeNull("{0} must map", r.Label);
            var core = (AdapterEvent?)typeof(OdooAdapterBase)
                .GetMethod("MapRecordCore", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(adapter, [source, GeneratorConnector, GeneratorOrganization, null, null]);
            core.Should().NotBeNull();

            records[r.Label] = new JsonObject
            {
                ["model"] = r.Model,
                ["record_id"] = mapped!.RecordId,
                ["event_type"] = mapped.EventType,
                ["entity_subject_type"] = adapter.EntitySubject?.EntityType,
                ["envelope"] = Node(mapped.Payload),
                ["pre_s13_1_envelope"] = Node(core!.Payload),
            };
        }

        var document = new JsonObject
        {
            ["generated_by"] = "services/orqentra-api/tests/OrqentraApi.Tests/Entities/EntityRegistryE2eFixtureTests.cs",
            ["note"] = "Real S13-1 Odoo mapper output for synthetic records. Do not edit by hand: the parity test rejects any difference.",
            ["generator_organization_id"] = GeneratorOrganization,
            ["generator_connector_id"] = GeneratorConnector,
            ["records"] = records,
        };
        return document.ToJsonString(FileFormat).Replace("\r\n", "\n") + "\n";
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, "migrations", "postgresql")))
            dir = dir.Parent;
        dir.Should().NotBeNull();
        return dir!.FullName;
    }

    private static string FixturePath()
        => Path.Combine(RepoRoot(), "apps", "web-dashboard", "e2e", "fixtures", "odoo-entity-subjects.json");

    [Fact]
    public void TheCommittedE2eFixture_IsExactlyTheRealS13_1MapperOutput()
    {
        var generated = Generate();
        var outPath = Environment.GetEnvironmentVariable("ORQENTRA_S138_FIXTURE_OUT");
        if (!string.IsNullOrEmpty(outPath))
        {
            File.WriteAllText(outPath, generated, new UTF8Encoding(false));
            return;
        }

        var committed = File.ReadAllText(FixturePath()).Replace("\r\n", "\n");
        committed.Should().Be(generated,
            "the E2E fixture must be byte-identical to what the registered Odoo adapters produce today; regenerate it only " +
            "together with a reviewed S13-1 change");
    }

    [Fact]
    public void TheFixture_CarriesTheApprovedSubjects_AndProductVariantCarriesNone()
    {
        var doc = JsonNode.Parse(Generate())!["records"]!.AsObject();
        foreach (var (label, node) in doc)
        {
            var payload = node!["envelope"]!["payload"]!.AsObject();
            var model = node["model"]!.GetValue<string>();
            switch (model)
            {
                case "res.partner":
                    payload["_source_entity_type"]!.GetValue<string>().Should().Be("party", label);
                    payload["_source_entity_name"]!.GetValue<string>().Should().NotBeNullOrWhiteSpace();
                    break;
                case "product.template":
                    payload["_source_entity_type"]!.GetValue<string>().Should().Be("product", label);
                    break;
                default:
                    payload.ContainsKey("_source_entity_type").Should().BeFalse("{0} ({1}) is not an entity subject", label, model);
                    payload.ContainsKey("_source_entity_name").Should().BeFalse();
                    break;
            }
            payload["_source_record_model"]!.GetValue<string>().Should().Be(model);
            payload["_source_record_id"]!.GetValue<string>().Should().Be(node["record_id"]!.GetValue<string>());
            node["pre_s13_1_envelope"]!["payload"]!.AsObject().ContainsKey("_source_entity_type").Should().BeFalse();
        }
        doc.Should().ContainKey("variant_bracket_red");
    }
}
