using System.Net;
using System.Net.Http.Json;
using System.Reflection;
using System.Text.Json;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using OrqentraApi.Connectors;
using OrqentraApi.Connectors.Dto;
using OrqentraApi.Connectors.Framework;
using OrqentraApi.Connectors.Models;
using OrqentraApi.Connectors.Odoo;

namespace OrqentraApi.Tests.Connectors;

/// <summary>
/// THE GENERIC BACKFILL BREAKDOWN.
///
/// The dashboard renders a per-unit results table. It used to get that from the sole-instance Odoo
/// route, which cannot say WHICH connector to run once a tenant has two. Moving the frontend to
/// /v1/connectors/{connectorId}/backfill meant the generic response had to carry the same detail —
/// otherwise the migration would have silently deleted a working screen.
///
/// What these tests protect is that the detail is ADAPTER-AGNOSTIC. `key` is whatever the adapter
/// calls its execution unit; the framework never interprets it. A second connector fills the same
/// record for its own unit, and no Odoo vocabulary reaches the generic contract.
/// </summary>
public sealed class ConnectorBackfillItemResultTests(ApiWebApplicationFactory factory)
    : IClassFixture<ApiWebApplicationFactory>
{
    private const string OrgA = ApiWebApplicationFactory.DefaultOrgId;

    private ConnectorRecord Seed(string label) =>
        SeedInto(OrgA, label);

    private ConnectorRecord SeedInto(string orgId, string label)
    {
        var record = new ConnectorRecord
        {
            ConnectorId = Guid.NewGuid(),
            OrganizationId = orgId,
            ConnectorType = "erp",
            SourceSystem = "odoo",
            AuthMethod = "api_key",
            CredentialRef = $"vault:secret/orqentra/{orgId}/connectors/{label}",
            TransportMode = "polling",
            PollingIntervalSec = 300,
            Enabled = true,
        };
        factory.Services.GetRequiredService<IConnectorRepository>()
            .CreateAsync(record).GetAwaiter().GetResult();
        return record;
    }

    private static async Task<JsonElement> DataOf(HttpResponseMessage resp)
    {
        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
        return doc.RootElement.GetProperty("data").Clone();
    }

    private static OdooBackfillModelResult Model(
        string model, string status, int scanned = 0, int missing = 0,
        int republished = 0, int present = 0, int failed = 0,
        string? error = null, DateTimeOffset? detectedFrom = null) => new()
        {
            Model = model,
            Status = status,
            RecordsScanned = scanned,
            EventsMissing = missing,
            EventsRepublished = republished,
            EventsAlreadyPresent = present,
            FailedRecords = failed,
            Error = error,
            DetectedFrom = detectedFrom,
        };

    private static OdooBackfillResult Result(
        IReadOnlyList<OdooBackfillModelResult> models, string status = "success") => new()
        {
            Mode = "rebuild_missing_events",
            DryRun = false,
            Models = models,
            TotalRecordsScanned = 20,
            TotalEventsMissing = 5,
            TotalEventsRepublished = 4,
            TotalEventsAlreadyPresent = 15,
            TotalFailedRecords = 1,
            Status = status,
            StartedAt = DateTimeOffset.UtcNow.AddSeconds(-5),
            CompletedAt = DateTimeOffset.UtcNow,
            Warnings = [],
        };

    // ── the aggregate is unchanged ────────────────────────────────────────────

    /// <summary>
    /// EMPTY IS A REAL ANSWER, not a missing one. An adapter reporting totals only must still
    /// produce a valid response, and the caller must render the aggregate — so `item_results` is
    /// present and empty rather than absent or null.
    /// </summary>
    [Fact]
    public async Task Backfill_ReportingNoBreakdown_StillReturnsTheAggregate_AndAnEmptyItemList()
    {
        var connector = Seed("bf-empty");
        factory.BackfillService.NextResult = Result([]);
        var client = factory.CreateClientForOrg(OrgA);

        var resp = await client.PostAsJsonAsync(
            $"/v1/connectors/{connector.ConnectorId}/backfill", new { mode = "rebuild_missing" });

        resp.StatusCode.Should().Be(HttpStatusCode.OK);
        var data = await DataOf(resp);

        data.GetProperty("records_scanned").GetInt32().Should().Be(20);
        data.GetProperty("events_published").GetInt32().Should().Be(4);
        data.GetProperty("failed_records").GetInt32().Should().Be(1);

        data.TryGetProperty("item_results", out var items).Should().BeTrue(
            "the field must exist even with nothing in it, so a client never has to distinguish "
            + "'absent' from 'no breakdown'");
        items.ValueKind.Should().Be(JsonValueKind.Array);
        items.GetArrayLength().Should().Be(0);
    }

    // ── the breakdown ─────────────────────────────────────────────────────────

    [Fact]
    public async Task Backfill_ReportingPerModelResults_ExposesThemAsGenericItemResults()
    {
        var connector = Seed("bf-items");
        var from = DateTimeOffset.Parse("2026-08-01T00:00:00Z");
        factory.BackfillService.NextResult = Result(
        [
            Model("sale.order", "success", scanned: 12, missing: 4, republished: 4, present: 8,
                  detectedFrom: from),
            Model("account.move", "partial_success", scanned: 8, missing: 1, republished: 0,
                  present: 7, failed: 1, error: "1 record could not be republished"),
        ]);
        var client = factory.CreateClientForOrg(OrgA);

        var resp = await client.PostAsJsonAsync(
            $"/v1/connectors/{connector.ConnectorId}/backfill", new { mode = "rebuild_missing" });

        var items = (await DataOf(resp)).GetProperty("item_results");
        items.GetArrayLength().Should().Be(2);

        var first = items[0];
        // The Odoo MODEL NAME arrives as the generic KEY. That is the only place it appears.
        first.GetProperty("key").GetString().Should().Be("sale.order");
        first.GetProperty("status").GetString().Should().Be("succeeded");
        first.GetProperty("records_scanned").GetInt32().Should().Be(12);
        first.GetProperty("events_missing").GetInt32().Should().Be(4);
        first.GetProperty("events_published").GetInt32().Should().Be(4);
        first.GetProperty("events_already_present").GetInt32().Should().Be(8);
        first.GetProperty("detected_from").GetDateTimeOffset().Should().Be(from);
        first.GetProperty("error").ValueKind.Should().Be(JsonValueKind.Null);

        var second = items[1];
        second.GetProperty("key").GetString().Should().Be("account.move");
        second.GetProperty("status").GetString().Should().Be("partially_succeeded");
        second.GetProperty("failed_records").GetInt32().Should().Be(1);
        second.GetProperty("error").GetString().Should().Be("1 record could not be republished");
    }

    /// <summary>
    /// Odoo's per-model vocabulary is wider than the framework's: dry_run and cleared both mean
    /// "did what was asked without publishing", which is Skipped generically. Mapping every value
    /// explicitly means a NEW Odoo status cannot silently arrive as "succeeded".
    /// </summary>
    [Theory]
    [InlineData("success", "succeeded")]
    [InlineData("partial_success", "partially_succeeded")]
    [InlineData("failed", "failed")]
    [InlineData("skipped", "skipped")]
    [InlineData("dry_run", "skipped")]
    [InlineData("cleared", "skipped")]
    [InlineData("some_status_added_later", "skipped")]
    public async Task ItemStatus_MapsIntoTheGenericVocabulary(string odooStatus, string expected)
    {
        var connector = Seed($"bf-status-{odooStatus}");
        factory.BackfillService.NextResult = Result([Model("sale.order", odooStatus)]);
        var client = factory.CreateClientForOrg(OrgA);

        var resp = await client.PostAsJsonAsync(
            $"/v1/connectors/{connector.ConnectorId}/backfill", new { mode = "rebuild_missing" });

        var items = (await DataOf(resp)).GetProperty("item_results");
        items[0].GetProperty("status").GetString().Should().Be(expected);
    }

    [Fact]
    public async Task ItemStatus_UsesTheSameVocabularyAsTheOperationStatus()
    {
        var connector = Seed("bf-vocab");
        factory.BackfillService.NextResult = Result([Model("sale.order", "success")]);
        var client = factory.CreateClientForOrg(OrgA);

        var resp = await client.PostAsJsonAsync(
            $"/v1/connectors/{connector.ConnectorId}/backfill", new { mode = "rebuild_missing" });

        var data = await DataOf(resp);
        string[] allowed = ["succeeded", "partially_succeeded", "failed", "skipped"];

        allowed.Should().Contain(data.GetProperty("status").GetString());
        foreach (var item in data.GetProperty("item_results").EnumerateArray())
        {
            allowed.Should().Contain(item.GetProperty("status").GetString(),
                "a row and its total must never speak different vocabularies");
        }
    }

    // ── adapter-agnosticism ───────────────────────────────────────────────────

    /// <summary>
    /// THE LOAD-BEARING CONSTRAINT OF THIS DTO CHANGE. If any member of the generic contract were
    /// named for a source system, "one contract, many adapters" would already be lost — the next
    /// connector would arrive needing its own field.
    /// </summary>
    [Fact]
    public void GenericExecutionContract_NamesNoSourceSystem()
    {
        Type[] generic =
        [
            typeof(ConnectorOperationItemResult),
            typeof(ConnectorOperationItemResultDto),
            typeof(ConnectorBackfillOutcome),
            typeof(ConnectorBackfillResponse),
        ];
        string[] forbidden = ["odoo", "model", "sap", "salesforce", "netsuite", "xmlrpc"];

        foreach (var type in generic)
        {
            foreach (var member in type.GetProperties(BindingFlags.Public | BindingFlags.Instance))
            {
                foreach (var word in forbidden)
                {
                    member.Name.ToLowerInvariant().Should().NotContain(word,
                        $"{type.Name}.{member.Name} would bind the generic contract to one adapter");
                }
            }
        }
    }

    /// <summary>
    /// The same record must be constructible for a source system with nothing to do with Odoo. If
    /// this compiles and round-trips, the shape is genuinely "a logical execution unit" and not
    /// "an Odoo model".
    /// </summary>
    [Fact]
    public void ItemResult_IsUsableByAnUnrelatedAdapter()
    {
        var item = new ConnectorOperationItemResult
        {
            Key = "GeneralLedger.JournalBatch",   // a plausible unit for a different ERP
            Status = ConnectorOperationStatus.Succeeded,
            RecordsScanned = 3,
            EventsPublished = 3,
        };

        var dto = ConnectorOperationItemResultDto.From(item);

        dto.Key.Should().Be("GeneralLedger.JournalBatch");
        dto.Status.Should().Be("succeeded");
        dto.EventsPublished.Should().Be(3);
    }

    [Fact]
    public async Task ItemResults_CarryNoSecretOrConfigurationData()
    {
        var connector = Seed("bf-safe");
        factory.BackfillService.NextResult = Result(
            [Model("sale.order", "failed", failed: 2, error: "connection reset by peer")]);
        var client = factory.CreateClientForOrg(OrgA);

        var resp = await client.PostAsJsonAsync(
            $"/v1/connectors/{connector.ConnectorId}/backfill", new { mode = "rebuild_missing" });

        var raw = await resp.Content.ReadAsStringAsync();
        foreach (var forbidden in new[]
                 { "api_key", "password", "credential_ref", "vault:", "secret/", "_odoo_config" })
        {
            raw.Should().NotContain(forbidden);
        }

        // The item exposes counters, a status, a key and a safe error — nothing else.
        var names = typeof(ConnectorOperationItemResultDto)
            .GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Select(p => p.Name).ToArray();
        names.Should().BeEquivalentTo(
        [
            nameof(ConnectorOperationItemResultDto.Key),
            nameof(ConnectorOperationItemResultDto.Status),
            nameof(ConnectorOperationItemResultDto.RecordsScanned),
            nameof(ConnectorOperationItemResultDto.EventsMissing),
            nameof(ConnectorOperationItemResultDto.EventsPublished),
            nameof(ConnectorOperationItemResultDto.EventsAlreadyPresent),
            nameof(ConnectorOperationItemResultDto.FailedRecords),
            nameof(ConnectorOperationItemResultDto.DetectedFrom),
            nameof(ConnectorOperationItemResultDto.Error),
        ]);
    }

    // ── instance addressing is unchanged by this DTO change ───────────────────

    [Fact]
    public async Task Breakdown_IsReportedForTheAddressedInstance_Only()
    {
        var target = Seed("bf-target");
        var other = Seed("bf-other");
        factory.BackfillService.NextResult = Result([Model("sale.order", "success", scanned: 1)]);
        var client = factory.CreateClientForOrg(OrgA);
        var before = factory.BackfillService.Calls.Count;

        var resp = await client.PostAsJsonAsync(
            $"/v1/connectors/{target.ConnectorId}/backfill", new { mode = "rebuild_missing" });

        var data = await DataOf(resp);
        data.GetProperty("connector_id").GetString().Should().Be(target.ConnectorId.ToString());
        data.GetProperty("connector_id").GetString().Should().NotBe(other.ConnectorId.ToString());

        var call = factory.BackfillService.Calls.Skip(before).Should().ContainSingle().Subject;
        call.ConnectorId.Should().Be(target.ConnectorId);
    }

    /// <summary>The other three operations are untouched by a backfill-only DTO addition.</summary>
    [Theory]
    [InlineData("test-connection")]
    [InlineData("discovery")]
    [InlineData("sync")]
    public async Task OtherOperations_DoNotGainAnItemResultsField(string operation)
    {
        var connector = Seed($"bf-untouched-{operation}");
        var client = factory.CreateClientForOrg(OrgA);

        var resp = await client.PostAsJsonAsync(
            $"/v1/connectors/{connector.ConnectorId}/{operation}", new { });

        resp.StatusCode.Should().Be(HttpStatusCode.OK);
        var data = await DataOf(resp);
        data.TryGetProperty("item_results", out _).Should().BeFalse(
            "item_results belongs to backfill, not to the shared operation envelope");
    }
}
