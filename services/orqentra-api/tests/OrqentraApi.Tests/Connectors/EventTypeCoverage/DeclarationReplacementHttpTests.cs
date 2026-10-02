using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using OrqentraApi.Connectors.Framework.EventTypeCoverage;
using OrqentraApi.Connectors.Models;

namespace OrqentraApi.Tests.Connectors.EventTypeCoverage;

/// <summary>
/// RUNTIME EVENT-TYPE H1c — THE PUT THROUGH THE REAL HTTP PIPELINE: authentication, the controller's actor (JWT
/// <c>sub</c> + the request id the response echoes), the 422-first order, and the two 409 envelopes. The guard itself
/// is a scripted double here (its behaviour is proved by ConnectorDeclarationReplacementServiceTests and on real
/// PostgreSQL by DeclarationReplacementRlsTests); this file proves the wiring a unit test cannot see.
/// </summary>
public sealed class DeclarationReplacementHttpTests
{
    private const string UserId = "0b1e0000-0000-4000-8000-0000000000e1";

    [Fact]
    public async Task APutWithADeclaration_ReachesTheGuard_WithTheTokenSubjectAndTheEchoedRequestId()
    {
        var (factory, guard) = Host();
        using var _ = factory;
        var (client, id) = await RegisterAsync(factory);

        var resp = await client.PutAsJsonAsync($"/v1/connectors/{id}", new
        {
            event_type_definitions = CoverageTestSupport.SaleOrderFallbackDefinitions(),
            version = "9.1",
        });

        resp.StatusCode.Should().Be(HttpStatusCode.OK);
        var call = guard.Calls.Should().ContainSingle().Subject;
        call.Actor.UserId.Should().Be(UserId);
        call.Actor.RequestId.Should().NotBeNullOrEmpty()
            .And.Be(resp.Headers.GetValues("X-Request-ID").Single(), "the audit's request_id is the one the client sees");
        call.Fields.Version.Should().Be("9.1");

        var body = await resp.Content.ReadAsStringAsync();
        body.Should().NotContainAny("fence", "generation", "sha256");
    }

    [Fact]
    public async Task AnUnderCoveringPut_Is409CoverageIncomplete_InTheEstablishedEnvelope()
    {
        var (factory, guard) = Host();
        using var _ = factory;
        var (client, id) = await RegisterAsync(factory);
        guard.Throw = () => new ConnectorDeclarationCoverageIncompleteException(EventTypeCoverageAuthority.Evaluate(
            StrictEventTypeDeclaration.Parse(CoverageTestSupport.DeclarationJson("sale_order_created")),
            ProducibleEventTypes.Determined(["sale_order_created", "sale_order_confirmed", "sale_order_cancelled"])));

        var resp = await client.PutAsJsonAsync($"/v1/connectors/{id}", new
        {
            event_type_definitions = CoverageTestSupport.SaleOrderFallbackDefinitions(),
        });

        resp.StatusCode.Should().Be(HttpStatusCode.Conflict);
        var error = await FirstErrorAsync(resp);
        error.Code.Should().Be("CONNECTOR_EVENT_TYPE_COVERAGE_INCOMPLETE");
        error.Message.Should().Contain("missing_types").And.EndWith("Missing event types: sale_order_cancelled, sale_order_confirmed.");
    }

    [Fact]
    public async Task AStaleDeclarationWriter_IsTheExisting409Conflict()
    {
        var (factory, guard) = Host();
        using var _ = factory;
        var (client, id) = await RegisterAsync(factory);
        guard.Throw = () => new ConnectorDeclarationConflictException();

        var resp = await client.PutAsJsonAsync($"/v1/connectors/{id}", new
        {
            event_type_definitions = CoverageTestSupport.SaleOrderFallbackDefinitions(),
        });

        resp.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await FirstErrorAsync(resp)).Code.Should().Be("CONFLICT");
    }

    [Fact]
    public async Task The422Validation_StillAnswers422_BeforeTheGuard_WithoutEchoingTheSubmittedValue()
    {
        var (factory, guard) = Host();
        using var _ = factory;
        var (client, id) = await RegisterAsync(factory);
        const string Unsafe = "<script>h1c-unsafe-event-type</script>";

        var resp = await client.PutAsJsonAsync($"/v1/connectors/{id}", new
        {
            event_type_definitions = new[]
            {
                new { event_type = Unsafe, default_category = "commercial", default_subcategory = "sales", default_severity = "info" },
            },
        });

        resp.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        (await FirstErrorAsync(resp)).Code.Should().Be("VALIDATION_ERROR");
        (await resp.Content.ReadAsStringAsync()).Should().NotContain("h1c-unsafe-event-type");
        guard.Calls.Should().BeEmpty();
    }

    [Fact]
    public async Task APutWithoutADeclaration_NeverReachesTheGuard()
    {
        var (factory, guard) = Host();
        using var _ = factory;
        var (client, id) = await RegisterAsync(factory);

        var resp = await client.PutAsJsonAsync($"/v1/connectors/{id}", new { version = "9.2" });

        resp.StatusCode.Should().Be(HttpStatusCode.OK);
        guard.Calls.Should().BeEmpty();
    }

    // ── helpers ─────────────────────────────────────────────────────────────────────────────────────────

    private static (ApiWebApplicationFactory Factory, ScriptedGuard Guard) Host()
    {
        var guard = new ScriptedGuard();
        var factory = new ApiWebApplicationFactory
        {
            TestOverrides = services =>
            {
                services.RemoveAll<IConnectorDeclarationReplacement>();
                services.AddSingleton<IConnectorDeclarationReplacement>(guard);
            },
        };
        factory.Services.CreateScope().ServiceProvider.GetRequiredService<IConnectorDeclarationReplacement>()
            .Should().BeSameAs(guard, "the scripted guard must be the one this host resolves, or the test proves nothing");
        return (factory, guard);
    }

    private static async Task<(System.Net.Http.HttpClient Client, Guid Id)> RegisterAsync(ApiWebApplicationFactory factory)
    {
        var client = factory.CreateClientWithToken(ApiWebApplicationFactory.MintToken(Guid.NewGuid().ToString(), userId: UserId));
        var created = await client.PostAsJsonAsync("/v1/connectors", ConnectorTestData.ValidPollingRequest("odoo"));
        created.StatusCode.Should().Be(HttpStatusCode.Created);
        using var doc = JsonDocument.Parse(await created.Content.ReadAsStringAsync());
        return (client, doc.RootElement.GetProperty("data").GetProperty("connector_id").GetGuid());
    }

    private static async Task<(string Code, string Message)> FirstErrorAsync(System.Net.Http.HttpResponseMessage resp)
    {
        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
        var error = doc.RootElement.GetProperty("errors")[0];
        return (error.GetProperty("code").GetString()!, error.GetProperty("message").GetString()!);
    }

    private sealed class ScriptedGuard : IConnectorDeclarationReplacement
    {
        public List<(IReadOnlyList<EventTypeDefinition> Candidate, ConnectorSuppliedFieldUpdate Fields, ConnectorDeclarationActor Actor)> Calls { get; } = [];
        public Func<Exception>? Throw { get; set; }

        public Task<ConnectorDeclarationReplacementOutcome> ReplaceAsync(
            string organizationId, Guid connectorId, IReadOnlyList<EventTypeDefinition> candidate,
            ConnectorSuppliedFieldUpdate otherFields, ConnectorDeclarationActor actor, CancellationToken ct = default)
        {
            Calls.Add((candidate, otherFields, actor));
            if (Throw is not null) throw Throw();
            return Task.FromResult(new ConnectorDeclarationReplacementOutcome(ConnectorDeclarationReplacementStatus.Replaced, 1, 1));
        }
    }
}
