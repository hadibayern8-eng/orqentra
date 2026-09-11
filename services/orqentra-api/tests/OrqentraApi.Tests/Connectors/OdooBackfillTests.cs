using OrqentraApi.Connectors.Framework;
﻿using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using FluentAssertions;
using OrqentraApi.Connectors.Odoo;

namespace OrqentraApi.Tests.Connectors;

/// <summary>
/// Integration tests for POST /v1/connectors/odoo/backfill.
/// Uses InMemoryOdooBackfillService — no real Odoo, ClickHouse, or Postgres calls.
/// Validates endpoint routing, request parsing, response shape, and error handling.
/// </summary>
public sealed class OdooBackfillTests(ApiWebApplicationFactory factory)
    : IClassFixture<ApiWebApplicationFactory>
{
    private HttpClient AuthedClient(string orgId) => factory.CreateClientForOrg(orgId);

    // The target organization comes from the client's token, not the URL.
    private static async Task<HttpResponseMessage> PostBackfillAsync(
        HttpClient client, OdooBackfillRequest request)
    {
        var json    = JsonSerializer.Serialize(request);
        var content = new StringContent(json, Encoding.UTF8, "application/json");
        return await client.PostAsync("/v1/connectors/odoo/backfill", content);
    }

    // ── Routing and basic happy path ──────────────────────────────────────────

    [Fact]
    public async Task Backfill_Returns200_WithDefaultResult()
    {
        var orgId  = $"{Guid.NewGuid()}";
        var client = AuthedClient(orgId);

        var resp = await PostBackfillAsync(client, new OdooBackfillRequest
        {
            Mode   = "rebuild_missing_events",
            DryRun = false,
        });

        resp.StatusCode.Should().Be(HttpStatusCode.OK);
        var body = await resp.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(body);
        var data = doc.RootElement.GetProperty("data");

        data.GetProperty("mode").GetString().Should().Be("rebuild_missing_events");
        data.GetProperty("dry_run").GetBoolean().Should().BeFalse();
        data.GetProperty("status").GetString().Should().Be("success");
        data.GetProperty("total_records_scanned").GetInt32().Should().Be(3);
        data.GetProperty("total_events_missing").GetInt32().Should().Be(3);
        data.GetProperty("total_events_republished").GetInt32().Should().Be(3);
    }

    [Fact]
    public async Task Backfill_CallsServiceWithCorrectOrgId()
    {
        var orgId  = $"{Guid.NewGuid()}";
        var client = AuthedClient(orgId);

        await PostBackfillAsync(client, new OdooBackfillRequest());

        factory.BackfillService.Calls.Should().ContainSingle(c => c.OrgId == orgId);
    }

    [Fact]
    public async Task Backfill_DryRun_ReturnsZeroRepublished()
    {
        var orgId  = $"{Guid.NewGuid()}";
        var client = AuthedClient(orgId);

        var resp = await PostBackfillAsync(client, new OdooBackfillRequest
        {
            Mode   = "rebuild_missing_events",
            DryRun = true,
        });

        resp.StatusCode.Should().Be(HttpStatusCode.OK);
        var body = await resp.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(body);
        var data = doc.RootElement.GetProperty("data");

        data.GetProperty("dry_run").GetBoolean().Should().BeTrue();
        data.GetProperty("total_events_republished").GetInt32().Should().Be(0);
        data.GetProperty("status").GetString().Should().Be("dry_run");
    }

    // ── Mode variants ─────────────────────────────────────────────────────────

    [Fact]
    public async Task Backfill_ForceRepublish_PassesModeToService()
    {
        var orgId  = $"{Guid.NewGuid()}";
        var client = AuthedClient(orgId);

        await PostBackfillAsync(client, new OdooBackfillRequest
        {
            Mode = "force_republish",
        });

        factory.BackfillService.Calls.Last().Request.Mode.Should().Be(ConnectorBackfillMode.ForceRepublish);
    }

    [Fact]
    public async Task Backfill_ResetSyncState_PassesModeToService()
    {
        var orgId  = $"{Guid.NewGuid()}";
        var client = AuthedClient(orgId);

        await PostBackfillAsync(client, new OdooBackfillRequest
        {
            Mode = "reset_sync_state",
        });

        factory.BackfillService.Calls.Last().Request.Mode.Should().Be(ConnectorBackfillMode.ResetSyncState);
    }

    // ── Model selection ───────────────────────────────────────────────────────

    [Fact]
    public async Task Backfill_SpecificModels_PassedToService()
    {
        var orgId  = $"{Guid.NewGuid()}";
        var client = AuthedClient(orgId);

        await PostBackfillAsync(client, new OdooBackfillRequest
        {
            Mode   = "rebuild_missing_events",
            Models = ["sale.order", "account.move"],
        });

        var call = factory.BackfillService.Calls.Last();
        call.Request.Entities.Should().BeEquivalentTo(["sale.order", "account.move"]);
    }

    // ── Date range ────────────────────────────────────────────────────────────

    [Fact]
    public async Task Backfill_DateRange_PassedToService()
    {
        var orgId  = $"{Guid.NewGuid()}";
        var client = AuthedClient(orgId);

        await PostBackfillAsync(client, new OdooBackfillRequest
        {
            Mode = "rebuild_missing_events",
            From = "2026-01-01",
            To   = "2026-06-01",
        });

        var call = factory.BackfillService.Calls.Last();
        // The legacy DTO still posts ISO-8601 DATE TEXT; the controller parses it exactly once and
        // everything past that boundary carries typed dates.
        call.Request.From.Should().Be(DateTimeOffset.Parse("2026-01-01"));
        call.Request.To.Should().Be(DateTimeOffset.Parse("2026-06-01"));
    }

    // ── Error handling ────────────────────────────────────────────────────────

    [Fact]
    public async Task Backfill_InvalidMode_Returns400()
    {
        var orgId  = $"{Guid.NewGuid()}";
        var client = AuthedClient(orgId);

        factory.BackfillService.NextException =
            new ArgumentException("Unknown backfill mode 'invalid_mode'.");

        var resp = await PostBackfillAsync(client, new OdooBackfillRequest
        {
            Mode = "invalid_mode",
        });

        resp.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var body = await resp.Content.ReadAsStringAsync();
        body.Should().Contain("INVALID_MODE");
    }

    [Fact]
    public async Task Backfill_ConnectorNotFound_Returns404()
    {
        var orgId  = $"{Guid.NewGuid()}";
        var client = AuthedClient(orgId);

        factory.BackfillService.NextException =
            new KeyNotFoundException("No Odoo connector registered for organization.");

        var resp = await PostBackfillAsync(client, new OdooBackfillRequest());

        resp.StatusCode.Should().Be(HttpStatusCode.NotFound);
        var body = await resp.Content.ReadAsStringAsync();
        body.Should().Contain("NOT_FOUND");
    }

    [Fact]
    public async Task Backfill_NotConfigured_Returns400()
    {
        var orgId  = $"{Guid.NewGuid()}";
        var client = AuthedClient(orgId);

        factory.BackfillService.NextException =
            new InvalidOperationException("Odoo connector is not configured with credentials.");

        var resp = await PostBackfillAsync(client, new OdooBackfillRequest());

        resp.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var body = await resp.Content.ReadAsStringAsync();
        body.Should().Contain("BACKFILL_FAILED");
    }

    // ── Tenant isolation ──────────────────────────────────────────────────────

    [Fact]
    public async Task Backfill_Returns401_WhenUnauthenticated()
    {
        // No token, so no organization — and backfill republishes events, so it must be refused
        // before the service is reached at all.
        var json    = JsonSerializer.Serialize(new OdooBackfillRequest());
        var content = new StringContent(json, Encoding.UTF8, "application/json");

        var resp = await factory.CreateClient()
            .PostAsync("/v1/connectors/odoo/backfill", content);

        resp.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        factory.BackfillService.Calls.Should().NotContain(c => string.IsNullOrEmpty(c.OrgId),
            "the backfill service must never be invoked without a tenant");
    }

    // ── Response shape ────────────────────────────────────────────────────────

    [Fact]
    public async Task Backfill_ResponseContainsPerModelResults()
    {
        var orgId  = $"{Guid.NewGuid()}";
        var client = AuthedClient(orgId);

        var resp = await PostBackfillAsync(client, new OdooBackfillRequest());

        resp.StatusCode.Should().Be(HttpStatusCode.OK);
        var body = await resp.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(body);
        var models = doc.RootElement.GetProperty("data").GetProperty("models");

        models.GetArrayLength().Should().BeGreaterThan(0);
        var first = models[0];
        first.GetProperty("model").GetString().Should().Be("sale.order");
        first.GetProperty("records_scanned").GetInt32().Should().BeGreaterThanOrEqualTo(0);
        first.GetProperty("status").GetString().Should().NotBeNullOrEmpty();
    }

    [Fact]
    public async Task Backfill_ResponseContainsTimestamps()
    {
        var orgId  = $"{Guid.NewGuid()}";
        var client = AuthedClient(orgId);

        var resp = await PostBackfillAsync(client, new OdooBackfillRequest());

        var body = await resp.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(body);
        var data = doc.RootElement.GetProperty("data");

        data.TryGetProperty("started_at",   out _).Should().BeTrue();
        data.TryGetProperty("completed_at", out _).Should().BeTrue();
    }

    [Fact]
    public async Task Backfill_ResponseContainsWarningsArray()
    {
        var orgId  = $"{Guid.NewGuid()}";
        var client = AuthedClient(orgId);

        var resp = await PostBackfillAsync(client, new OdooBackfillRequest());

        var body = await resp.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(body);
        var data = doc.RootElement.GetProperty("data");

        data.TryGetProperty("warnings", out var warnProp).Should().BeTrue();
        warnProp.ValueKind.Should().Be(JsonValueKind.Array);
    }

    // ── force_republish confirmation guard ────────────────────────────────────

    [Fact]
    public async Task Backfill_ForceRepublish_WithoutConfirmation_Returns400()
    {
        var orgId  = $"{Guid.NewGuid()}";
        var client = AuthedClient(orgId);

        // Service throws ArgumentException when confirm_force_republish is missing.
        factory.BackfillService.NextException =
            new ArgumentException(
                "force_republish requires confirm_force_republish = true.");

        var resp = await PostBackfillAsync(client, new OdooBackfillRequest
        {
            Mode                  = "force_republish",
            ConfirmForceRepublish = false,
        });

        resp.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var body = await resp.Content.ReadAsStringAsync();
        body.Should().Contain("INVALID_MODE");
    }

    [Fact]
    public async Task Backfill_ForceRepublish_WithConfirmation_CallsService()
    {
        var orgId  = $"{Guid.NewGuid()}";
        var client = AuthedClient(orgId);

        var resp = await PostBackfillAsync(client, new OdooBackfillRequest
        {
            Mode                  = "force_republish",
            ConfirmForceRepublish = true,
        });

        resp.StatusCode.Should().Be(HttpStatusCode.OK);
        var call = factory.BackfillService.Calls.Last();
        call.Request.Mode.Should().Be(ConnectorBackfillMode.ForceRepublish);
        call.Request.ConfirmForceRepublish.Should().BeTrue();
    }

    // ── Error capture shape ───────────────────────────────────────────────────

    [Fact]
    public async Task Backfill_ModelResultWithFailures_ResponseContainsErrorAndFailedRecordIds()
    {
        var orgId  = $"{Guid.NewGuid()}";
        var client = AuthedClient(orgId);

        // Inject a result that includes an error and failed_record_ids on a model.
        factory.BackfillService.NextResult = new OdooBackfillResult
        {
            Mode                      = "rebuild_missing_events",
            DryRun                    = false,
            TotalRecordsScanned       = 5,
            TotalEventsMissing        = 5,
            TotalEventsRepublished    = 3,
            TotalEventsAlreadyPresent = 0,
            TotalFailedRecords        = 2,
            Status                    = "partial_success",
            StartedAt                 = DateTimeOffset.UtcNow.AddSeconds(-2),
            CompletedAt               = DateTimeOffset.UtcNow,
            Warnings                  = [],
            Models                    =
            [
                new OdooBackfillModelResult
                {
                    Model                = "sale.order",
                    RecordsScanned       = 5,
                    EventsMissing        = 5,
                    EventsRepublished    = 3,
                    EventsAlreadyPresent = 0,
                    FailedRecords        = 2,
                    Status               = "partial_success",
                    Error                = "Ingest rejected record 1042: HTTP 422 — validation error",
                    FailedRecordIds      = ["1042", "1043"],
                },
            ],
        };

        var resp = await PostBackfillAsync(client, new OdooBackfillRequest
        {
            Mode = "rebuild_missing_events",
        });

        resp.StatusCode.Should().Be(HttpStatusCode.OK);
        var body = await resp.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(body);
        var model = doc.RootElement.GetProperty("data").GetProperty("models")[0];

        model.GetProperty("failed_records").GetInt32().Should().Be(2);
        model.TryGetProperty("error", out var errProp).Should().BeTrue();
        errProp.GetString().Should().Contain("1042");

        model.TryGetProperty("failed_record_ids", out var fidsProp).Should().BeTrue();
        fidsProp.ValueKind.Should().Be(JsonValueKind.Array);
        fidsProp.GetArrayLength().Should().Be(2);
    }
}
