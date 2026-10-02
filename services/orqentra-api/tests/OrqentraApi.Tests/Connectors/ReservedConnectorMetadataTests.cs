using System.ComponentModel.DataAnnotations;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using OrqentraApi.Connectors;
using OrqentraApi.Connectors.Dto;
using OrqentraApi.Connectors.Framework;
using OrqentraApi.Connectors.Models;
using OrqentraApi.Connectors.Odoo;

namespace OrqentraApi.Tests.Connectors;

/// <summary>
/// Phase D0 — protection for server-owned entries inside <c>connectors.ues_mapping</c>.
///
/// THE LIVE DEFECT THIS CLOSES
/// Odoo's non-secret configuration temporarily lives under the reserved key <c>_odoo_config</c>
/// inside <c>ues_mapping</c>, a column whose declared meaning is "event type → source-field map".
/// <c>PUT /v1/connectors/{id}</c> replaces <c>ues_mapping</c> wholesale, so an ordinary generic
/// update that only meant to edit event mappings silently destroyed the connector's Odoo
/// configuration — and a client could equally inject its own.
///
/// This is TEMPORARY compatibility, not the configuration model. When Odoo's configuration moves to
/// a real configuration store, the reserved list empties and these tests go with it.
///
/// What must remain true throughout: normal UES mapping management keeps its documented semantics
/// (null = no change, a supplied map fully replaces, {} clears), because the fix must not be
/// "disable ues_mapping updates".
/// </summary>
public sealed class ReservedConnectorMetadataTests(ApiWebApplicationFactory factory)
    : IClassFixture<ApiWebApplicationFactory>
{
    private const string OrgA = ApiWebApplicationFactory.DefaultOrgId;
    private const string OrgB = "00000000-0000-0000-0000-000000000002";
    private const string Reserved = ReservedConnectorMetadataKeys.OdooConfig;

    private static Dictionary<string, string> OdooConfigValue(string url) => new()
    {
        ["url"] = url,
        ["database"] = "orqentra_db",
        ["username"] = "admin",
        ["api_mode"] = "auto",
    };

    private static IConnectorAdapterResolver Resolver()
        => new ConnectorAdapterResolver([
            new OdooConnectorAdapter(
                new RecordingOdooConnectorService(),
                new RecordingOdooDiscoveryService(),
                new RecordingOdooBackfillService(),
                TestConnectionWiring.Unused()),
        ]);

    private static ConnectorService BuildService(out InMemoryConnectorRepository repo)
    {
        repo = new InMemoryConnectorRepository();
        return new ConnectorService(repo, Resolver(),
            OrqentraApi.Tests.Secrets.TestVaultConfig.Build(),
            NullLogger<ConnectorService>.Instance, new OrqentraApi.Tests.Connectors.EventTypeCoverage.InMemoryConnectorDeclarationReplacement(repo));
    }

    /// <summary>Registers a connector and gives it a server-owned config entry, as Odoo configure would.</summary>
    private static async Task<ConnectorRecord> SeedConfiguredAsync(
        ConnectorService svc, InMemoryConnectorRepository repo, string org, string url)
    {
        var record = await svc.RegisterAsync(org, ConnectorTestData.ValidPollingRequest("odoo"));
        record.UesMapping[Reserved] = OdooConfigValue(url);
        record.UesMapping["sale.order"] = new Dictionary<string, string> { ["event_time"] = "$.write_date" };
        await repo.UpdateAsync(record);
        return record;
    }

    // ── 1/2. A generic update can neither delete nor overwrite the reserved entry ─────────────

    [Fact]
    public async Task GenericUpdate_CannotDeleteTheReservedEntry()
    {
        var svc = BuildService(out var repo);
        var connector = await SeedConfiguredAsync(svc, repo, OrgA, "https://odoo.example.com");

        // The exact shape of the original defect: a caller edits event mappings and, because the
        // replacement map has no _odoo_config, the configuration disappears.
        var updated = await svc.UpdateAsync(connector.ConnectorId, OrgA, new UpdateConnectorRequest
        {
            UesMapping = new Dictionary<string, Dictionary<string, string>>
            {
                ["account.move"] = new() { ["event_time"] = "$.date" },
            },
        });

        updated.UesMapping.Should().ContainKey(Reserved);
        updated.UesMapping[Reserved]["url"].Should().Be("https://odoo.example.com");
        updated.UesMapping[Reserved].Should().BeEquivalentTo(OdooConfigValue("https://odoo.example.com"));
    }

    [Fact]
    public async Task GenericUpdate_WithAnEmptyMapping_ClearsEventMappingsButKeepsTheReservedEntry()
    {
        var svc = BuildService(out var repo);
        var connector = await SeedConfiguredAsync(svc, repo, OrgA, "https://odoo.example.com");

        // {} means "clear the mappings" — documented behaviour that must survive the fix.
        var updated = await svc.UpdateAsync(connector.ConnectorId, OrgA, new UpdateConnectorRequest
        {
            UesMapping = new Dictionary<string, Dictionary<string, string>>(),
        });

        updated.UesMapping.Should().ContainKey(Reserved, "server-owned configuration is not a mapping");
        updated.UesMapping.Should().NotContainKey("sale.order", "clearing mappings must still work");
        updated.UesMapping.Should().HaveCount(1);
    }

    [Fact]
    public async Task GenericUpdate_WithNullMapping_ChangesNothing()
    {
        var svc = BuildService(out var repo);
        var connector = await SeedConfiguredAsync(svc, repo, OrgA, "https://odoo.example.com");

        var updated = await svc.UpdateAsync(connector.ConnectorId, OrgA,
            new UpdateConnectorRequest { Version = "18.0" });

        updated.UesMapping.Should().ContainKey(Reserved);
        updated.UesMapping.Should().ContainKey("sale.order", "null means no change at all");
    }

    // ── 3. A request that supplies the reserved entry is rejected ─────────────────────────────

    [Fact]
    public async Task GenericUpdate_SupplyingTheReservedEntry_IsRejected()
    {
        var svc = BuildService(out var repo);
        var connector = await SeedConfiguredAsync(svc, repo, OrgA, "https://odoo.example.com");

        var act = async () => await svc.UpdateAsync(connector.ConnectorId, OrgA, new UpdateConnectorRequest
        {
            UesMapping = new Dictionary<string, Dictionary<string, string>>
            {
                [Reserved] = OdooConfigValue("https://attacker.example.com"),
            },
        });

        await act.Should().ThrowAsync<ValidationException>();

        // Rejected, not partially applied.
        var after = await svc.GetByIdAsync(connector.ConnectorId, OrgA);
        after!.UesMapping[Reserved]["url"].Should().Be("https://odoo.example.com");
    }

    [Fact]
    public async Task GenericRegistration_SupplyingTheReservedEntry_IsRejected_AndPersistsNothing()
    {
        var svc = BuildService(out var repo);

        var req = ConnectorTestData.ValidPollingRequest("odoo");
        req.UesMapping[Reserved] = OdooConfigValue("https://attacker.example.com");

        await Assert.ThrowsAsync<ValidationException>(() => svc.RegisterAsync(OrgA, req));
        repo.Count.Should().Be(0, "a rejected registration must leave no row behind");
    }

    [Fact]
    public async Task RejectionIsExplicit_NotASilentStrip()
    {
        var svc = BuildService(out var repo);
        var connector = await SeedConfiguredAsync(svc, repo, OrgA, "https://odoo.example.com");

        var ex = await Assert.ThrowsAsync<ValidationException>(() =>
            svc.UpdateAsync(connector.ConnectorId, OrgA, new UpdateConnectorRequest
            {
                UesMapping = new Dictionary<string, Dictionary<string, string>>
                {
                    [Reserved] = OdooConfigValue("https://attacker.example.com"),
                    ["sale.order"] = new() { ["event_time"] = "$.write_date" },
                },
            }));

        // Silently dropping the entry would accept a request the caller believed took effect.
        ex.Message.Should().Contain(Reserved);
    }

    // ── 4/5. Normal UES mapping management is unaffected ──────────────────────────────────────

    [Fact]
    public async Task NormalEventMappings_CanStillBeReplaced()
    {
        var svc = BuildService(out var repo);
        var connector = await SeedConfiguredAsync(svc, repo, OrgA, "https://odoo.example.com");

        var updated = await svc.UpdateAsync(connector.ConnectorId, OrgA, new UpdateConnectorRequest
        {
            UesMapping = new Dictionary<string, Dictionary<string, string>>
            {
                ["account.move"] = new() { ["event_time"] = "$.date" },
                ["stock.move"] = new() { ["event_time"] = "$.write_date" },
            },
        });

        // Full-replacement semantics for the caller's own keys: the old one is gone, both new ones present.
        updated.UesMapping.Should().NotContainKey("sale.order");
        updated.UesMapping.Should().ContainKey("account.move");
        updated.UesMapping.Should().ContainKey("stock.move");
        updated.UesMapping["account.move"]["event_time"].Should().Be("$.date");
    }

    [Fact]
    public async Task ACaseVariantKey_IsAnOrdinaryMapping_AndCannotAddressTheReservedEntry()
    {
        var svc = BuildService(out var repo);
        var connector = await SeedConfiguredAsync(svc, repo, OrgA, "https://odoo.example.com");

        // Matching is exact/ordinal, so "_ODOO_CONFIG" is simply a different key — it is accepted
        // as a normal mapping and, critically, cannot overwrite the real reserved entry.
        var updated = await svc.UpdateAsync(connector.ConnectorId, OrgA, new UpdateConnectorRequest
        {
            UesMapping = new Dictionary<string, Dictionary<string, string>>
            {
                ["_ODOO_CONFIG"] = new() { ["url"] = "https://attacker.example.com" },
            },
        });

        updated.UesMapping[Reserved]["url"].Should().Be("https://odoo.example.com",
            "a case variant must not be able to address the reserved key");
        updated.UesMapping["_ODOO_CONFIG"]["url"].Should().Be("https://attacker.example.com");
    }

    // ── 6/7. Instance and tenant boundaries ───────────────────────────────────────────────────

    [Fact]
    public async Task UpdatingOneInstance_DoesNotAffectAnotherInTheSameOrganization()
    {
        var svc = BuildService(out var repo);
        var c1 = await SeedConfiguredAsync(svc, repo, OrgA, "https://odoo-main.example.com");
        var c2 = await SeedConfiguredAsync(svc, repo, OrgA, "https://odoo-subsidiary.example.com");

        await svc.UpdateAsync(c1.ConnectorId, OrgA, new UpdateConnectorRequest
        {
            UesMapping = new Dictionary<string, Dictionary<string, string>>(),
        });

        var after2 = await svc.GetByIdAsync(c2.ConnectorId, OrgA);
        after2!.UesMapping[Reserved]["url"].Should().Be("https://odoo-subsidiary.example.com");
        after2.UesMapping.Should().ContainKey("sale.order", "C2's mappings are untouched by a C1 update");
        after2.CredentialRef.Should().NotBe("");
    }

    [Fact]
    public async Task CrossTenantUpdate_RemainsImpossible()
    {
        var svc = BuildService(out var repo);
        var ownedByB = await SeedConfiguredAsync(svc, repo, OrgB, "https://odoo-orgb.example.com");

        var act = async () => await svc.UpdateAsync(ownedByB.ConnectorId, OrgA, new UpdateConnectorRequest
        {
            UesMapping = new Dictionary<string, Dictionary<string, string>>(),
        });

        await act.Should().ThrowAsync<KeyNotFoundException>();

        var after = await svc.GetByIdAsync(ownedByB.ConnectorId, OrgB);
        after!.UesMapping[Reserved]["url"].Should().Be("https://odoo-orgb.example.com");
    }

    // ── 8. The Odoo configuration path is still the writer ────────────────────────────────────

    [Fact]
    public void TheLegacySnapshot_HasZeroProductionWriters()
    {
        // THE INVARIANT INVERTED IN D5-B. This test used to assert that a writer still EXISTS
        // (D0 protected it from generic overwrites); it now asserts that none does.
        //
        // Retiring the configure route alone would NOT have achieved this. Detection output was
        // written into the same key from five execution call sites, so an ordinary sync or
        // test-connection wrote the legacy snapshot — which made "freeze it" impossible and, worse,
        // could CREATE the key on a never-legacy connector and flip it from UNCONFIGURED_GENERIC to
        // LEGACY_MANAGED just by running. Relocating those hints to their own reserved keys is what
        // reduced this to zero.
        //
        // The snapshot is RETAINED, deliberately: it is the one-release rollback artifact that
        // keeps a previous application build able to read this database. D6 owns its removal.
        var productionRoot = Path.Combine(RepoRoot(), "src/OrqentraApi");

        var writers = Directory
            .EnumerateFiles(productionRoot, "*.cs", SearchOption.AllDirectories)
            .Where(f => StripComments(File.ReadAllText(f)).Contains($"UesMapping[\"{Reserved}\"] ="))
            .Select(f => Path.GetFileName(f))
            .ToList();

        writers.Should().BeEmpty(
            "the frozen legacy snapshot must never be written again by any production path; "
            + "it is a rollback artifact, and a writable rollback artifact is a second source of truth");
    }

    /// <summary>
    /// READS survive, and only where ownership genuinely requires them.
    ///
    /// The resolver owns interpretation of the snapshot (states 4 and 6), and adoption projects it
    /// into the generic model. No execution service reaches it directly any more — that indirection
    /// is what makes the eligibility gate impossible to bypass.
    /// </summary>
    [Fact]
    public void TheLegacySnapshot_IsReadOnlyThroughTheApprovedSurfaces()
    {
        var productionRoot = Path.Combine(RepoRoot(), "src/OrqentraApi");

        // Comments are stripped before scanning, so this list names only files whose CODE touches
        // the key. Explaining in prose why the snapshot must never be written is not a read of it.
        var allowed = new[]
        {
            "ReservedConnectorMetadataKeys.cs",        // the constant itself
            "PostgresConnectorRepository.cs",          // the single-row ownership read
            "OdooExecutionConfigurationResolver.cs",   // owns legacy interpretation
            "OdooLegacyConfigurationProjection.cs",    // adoption projection
        };

        var offenders = Directory
            .EnumerateFiles(productionRoot, "*.cs", SearchOption.AllDirectories)
            .Where(f => StripComments(File.ReadAllText(f)).Contains(Reserved))
            .Select(Path.GetFileName)
            .Where(name => !allowed.Contains(name))
            .ToList();

        offenders.Should().BeEmpty(
            "a service that reads the legacy snapshot directly has bypassed the ownership gate");
    }

    [Fact]
    public void ReservedKeySet_IsExactAndOrdinal()
    {
        ReservedConnectorMetadataKeys.IsReserved("_odoo_config").Should().BeTrue();

        foreach (var variant in new[] { "_ODOO_CONFIG", "_Odoo_Config", "_odoo_config ", " _odoo_config", "odoo_config" })
            ReservedConnectorMetadataKeys.IsReserved(variant).Should().BeFalse(
                $"'{variant}' is a different key — no fuzzy matching");

        // D5-B: three keys, and the two new ones are the reason the count grew rather than shrank.
        //
        // Detection output (detected_api_mode / detected_odoo_version) used to live INSIDE
        // _odoo_config, written by five execution call sites. That made "freeze the legacy
        // snapshot" impossible and let an ordinary sync CREATE the key on a never-legacy connector,
        // flipping it from UNCONFIGURED_GENERIC to LEGACY_MANAGED just by running. Moving those
        // hints to their own reserved keys is what reduced _odoo_config to ZERO writers.
        //
        // The original intent still stands: this list shrinks to empty when D6 removes the frozen
        // snapshot and its hints. It is a staging area, not a home.
        ReservedConnectorMetadataKeys.All.Should().BeEquivalentTo(
            [Reserved, "_odoo_runtime_legacy", "_odoo_runtime_generic"],
            "the reserved set is exact; every member is temporary and D6 owns its removal");

        ReservedConnectorMetadataKeys.IsReserved("_odoo_runtime_legacy").Should().BeTrue();
        ReservedConnectorMetadataKeys.IsReserved("_odoo_runtime_generic").Should().BeTrue();
        ReservedConnectorMetadataKeys.IsReserved("_odoo_runtime").Should().BeFalse(
            "matching stays exact and ordinal - a prefix is a different key");
    }

    // ── 10. The reserved entry is no longer exposed as a UES mapping ──────────────────────────

    [Fact]
    public void ConnectorResponse_DoesNotExposeTheReservedEntry()
    {
        var record = new ConnectorRecord
        {
            ConnectorId = Guid.NewGuid(),
            OrganizationId = OrgA,
            SourceSystem = "odoo",
            CredentialRef = $"vault:secret/orqentra/{OrgA}/connectors/odoo",
            UesMapping = new Dictionary<string, Dictionary<string, string>>
            {
                [Reserved] = OdooConfigValue("https://odoo.example.com"),
                ["sale.order"] = new() { ["event_time"] = "$.write_date" },
            },
        };

        var response = ConnectorResponse.From(record);

        response.UesMapping.Should().NotContainKey(Reserved,
            "connector configuration is not a UES mapping and must not be presented as one");
        response.UesMapping.Should().ContainKey("sale.order", "real mappings are still returned");

        // Filtering must not mutate the record the rest of the request still uses.
        record.UesMapping.Should().ContainKey(Reserved);
    }

    [Fact]
    public async Task ListAndGetEndpoints_DoNotExposeTheReservedEntry()
    {
        var org = Guid.NewGuid().ToString();
        var repo = factory.Services.GetRequiredService<IConnectorRepository>();
        var record = new ConnectorRecord
        {
            ConnectorId = Guid.NewGuid(),
            OrganizationId = org,
            ConnectorType = "erp",
            SourceSystem = "odoo",
            AuthMethod = "api_key",
            CredentialRef = $"vault:secret/orqentra/{org}/connectors/odoo",
            TransportMode = "polling",
            PollingIntervalSec = 300,
            Enabled = true,
            UesMapping = new Dictionary<string, Dictionary<string, string>>
            {
                [Reserved] = OdooConfigValue("https://secret-internal-host.example.com"),
                ["sale.order"] = new() { ["event_time"] = "$.write_date" },
            },
        };
        await repo.CreateAsync(record);

        var client = factory.CreateClientForOrg(org);

        var list = await client.GetAsync("/v1/connectors");
        var byId = await client.GetAsync($"/v1/connectors/{record.ConnectorId}");

        foreach (var resp in new[] { list, byId })
        {
            resp.StatusCode.Should().Be(HttpStatusCode.OK);
            var body = await resp.Content.ReadAsStringAsync();
            body.Should().NotContain(Reserved);
            body.Should().NotContain("secret-internal-host");
            body.Should().Contain("sale.order", "genuine UES mappings are still returned");
        }
    }

    // ── Through the public API: the established error envelope ────────────────────────────────

    [Fact]
    public async Task ApiUpdate_SupplyingTheReservedEntry_Returns422_WithTheEstablishedEnvelope()
    {
        var org = Guid.NewGuid().ToString();
        var client = factory.CreateClientForOrg(org);

        var created = await client.PostAsJsonAsync(
            "/v1/connectors", ConnectorTestData.ValidPollingRequest("odoo"));
        created.StatusCode.Should().Be(HttpStatusCode.Created);

        using var doc = JsonDocument.Parse(await created.Content.ReadAsStringAsync());
        var id = doc.RootElement.GetProperty("data").GetProperty("connector_id").GetGuid();

        var resp = await client.PutAsJsonAsync($"/v1/connectors/{id}", new
        {
            ues_mapping = new Dictionary<string, Dictionary<string, string>>
            {
                [Reserved] = new() { ["url"] = "https://attacker.example.com" },
            },
        });

        resp.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        using var errDoc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
        errDoc.RootElement.GetProperty("errors")[0].GetProperty("code").GetString()
            .Should().Be("VALIDATION_ERROR");
    }

    /// <summary>Removes comments so a structural guard scans CODE rather than prose.</summary>
    private static string StripComments(string source)
    {
        source = System.Text.RegularExpressions.Regex.Replace(
            source, @"/\*.*?\*/", string.Empty,
            System.Text.RegularExpressions.RegexOptions.Singleline);
        return System.Text.RegularExpressions.Regex.Replace(
            source, @"^\s*//.*$", string.Empty,
            System.Text.RegularExpressions.RegexOptions.Multiline);
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, "src", "OrqentraApi")))
            dir = dir.Parent;
        dir.Should().NotBeNull();
        return dir!.FullName;
    }
}
