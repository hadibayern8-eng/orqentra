using System.Net;
using System.Text;
using FluentAssertions;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Logging.Abstractions;
using OrqentraApi.Connectors.Dynamics365BusinessCentral;
using static OrqentraApi.Tests.Connectors.Dynamics365BusinessCentral.BusinessCentralDiscoveryFixtures;
using static OrqentraApi.Tests.Connectors.Dynamics365BusinessCentral.BusinessCentralS2Fixtures;

namespace OrqentraApi.Tests.Connectors.Dynamics365BusinessCentral;

/// <summary>
/// Business Central S4 — the entity-collection probe, driven through the PRODUCTION guard pipeline against
/// a scripted handler. Every case runs for BOTH approved entities.
///
/// CLASSIFICATION IS BY STATUS: 200 with a valid collection is Accessible, 401/403 AccessDenied, 404
/// NotAvailable, and everything else — transient, protocol or response-contract failure — is Failed,
/// which is not an entity fact.
/// </summary>
[Collection(OrqentraApi.Tests.Connectors.WallClockTimingCollection.Name)]
public sealed class BusinessCentralEntityProbeTests
{
    public static TheoryData<BusinessCentralDiscoveryEntity> Entities => new()
    {
        BusinessCentralDiscoveryEntity.SalesOrders,
        BusinessCentralDiscoveryEntity.ItemLedgerEntries,
    };

    private static (BusinessCentralApiClient Client, RecordingHttpHandler Handler) Build(
        BusinessCentralHttpDeadlines? deadlines = null, List<string>? logs = null)
    {
        var handler = new RecordingHttpHandler();
        var client = new BusinessCentralApiClient(
            new BusinessCentralClientFactory(handler),
            deadlines ?? BusinessCentralHttpDeadlines.Default,
            logs is null
                ? NullLogger<BusinessCentralApiClient>.Instance
                : new DiscoveryCapturingLogger<BusinessCentralApiClient>(logs));
        return (client, handler);
    }

    private static Task<BusinessCentralEntityProbeResult> ProbeAsync(
        BusinessCentralApiClient client, BusinessCentralDiscoveryEntity entity, CancellationToken ct = default)
        => client.ProbeEntityCollectionAsync(
            EnvironmentName, CompanyId, entity, new BusinessCentralAccessToken(AccessToken), ct);

    private static string Key(BusinessCentralDiscoveryEntity entity)
        => entity == BusinessCentralDiscoveryEntity.SalesOrders ? "salesOrders" : "itemLedgerEntries";

    // ── The exact, minimal request ───────────────────────────────────────────

    [Theory]
    [MemberData(nameof(Entities))]
    public async Task TheProbe_IsAnAuthenticatedGet_OfTheCompanyScopedCollection_AskingOnlyForOneId(
        BusinessCentralDiscoveryEntity entity)
    {
        var (client, handler) = Build();
        handler.Respond(HttpStatusCode.OK, EmptyCollectionBody());

        await ProbeAsync(client, entity);

        var request = handler.Requests.Single();
        request.Method.Should().Be(HttpMethod.Get);
        request.Content.Should().BeNull("a probe sends no body");
        request.Headers.Authorization!.Scheme.Should().Be("Bearer");
        request.Headers.Authorization.Parameter.Should().Be(AccessToken);

        var uri = request.RequestUri!;
        uri.Scheme.Should().Be("https");
        uri.Host.Should().Be("api.businesscentral.dynamics.com");
        uri.IsDefaultPort.Should().BeTrue();
        uri.AbsolutePath.Should().Be(
            $"/v2.0/{EnvironmentName}/api/v2.0/companies({CompanyId:D})/{Key(entity)}",
            "the collection is company-scoped, beneath the connector's own validated API prefix");

        var query = QueryHelpers.ParseQuery(uri.Query);
        query.Keys.Should().BeEquivalentTo(["$top", "$select"],
            "exactly two query options: at most one row, and only its id");
        query["$top"].ToString().Should().Be("1");
        query["$select"].ToString().Should().Be("id");
    }

    [Theory]
    [MemberData(nameof(Entities))]
    public async Task TheProbeQuery_CarriesNoExpansionFilterPagingOrBusinessField(BusinessCentralDiscoveryEntity entity)
    {
        var (client, handler) = Build();
        handler.Respond(HttpStatusCode.OK, EmptyCollectionBody());

        await ProbeAsync(client, entity);

        var query = Uri.UnescapeDataString(handler.Requests.Single().RequestUri!.Query);

        foreach (var forbidden in new[]
                 {
                     "$expand", "$count", "$filter", "$orderby", "$skip", "number", "customerName", "itemNumber",
                     "description", "amount", "quantity", "address", "documentNumber", "displayName",
                 })
        {
            query.Should().NotContainEquivalentOf(forbidden,
                "discovery proves readability without requesting {0}", forbidden);
        }
    }

    // ── 200: accessible, whether or not a row exists ─────────────────────────

    [Theory]
    [MemberData(nameof(Entities))]
    public async Task AnEmptyCollection_IsAccessible_NotUnavailable(BusinessCentralDiscoveryEntity entity)
    {
        var (client, handler) = Build();
        handler.Respond(HttpStatusCode.OK, EmptyCollectionBody());

        var result = await ProbeAsync(client, entity);

        result.Access.Should().Be(BusinessCentralEntityAccess.Accessible,
            "a readable collection that currently holds no records is still readable");
        result.Message.Should().BeEmpty();
    }

    [Theory]
    [MemberData(nameof(Entities))]
    public async Task OneRowWithAValidId_IsAccessible(BusinessCentralDiscoveryEntity entity)
    {
        var (client, handler) = Build();
        handler.Respond(HttpStatusCode.OK, OneRowBody());

        (await ProbeAsync(client, entity)).Access.Should().Be(BusinessCentralEntityAccess.Accessible);
    }

    // ── Entity facts ──────────────────────────────────────────────────────────

    [Theory]
    [InlineData(BusinessCentralDiscoveryEntity.SalesOrders, HttpStatusCode.Unauthorized)]
    [InlineData(BusinessCentralDiscoveryEntity.SalesOrders, HttpStatusCode.Forbidden)]
    [InlineData(BusinessCentralDiscoveryEntity.ItemLedgerEntries, HttpStatusCode.Unauthorized)]
    [InlineData(BusinessCentralDiscoveryEntity.ItemLedgerEntries, HttpStatusCode.Forbidden)]
    public async Task A401Or403_IsAccessDenied_WithTheFixedMessage(
        BusinessCentralDiscoveryEntity entity, HttpStatusCode status)
    {
        var (client, handler) = Build();
        handler.Respond(status, ErrorBody());

        var result = await ProbeAsync(client, entity);

        result.Access.Should().Be(BusinessCentralEntityAccess.AccessDenied);
        result.Message.Should().Be(BusinessCentralSourceMessages.EntityAccessDenied);
    }

    [Theory]
    [MemberData(nameof(Entities))]
    public async Task A404_IsNotAvailable_WithTheFixedMessage(BusinessCentralDiscoveryEntity entity)
    {
        var (client, handler) = Build();
        handler.Respond(HttpStatusCode.NotFound, ErrorBody());

        var result = await ProbeAsync(client, entity);

        result.Access.Should().Be(BusinessCentralEntityAccess.NotAvailable);
        result.Message.Should().Be(BusinessCentralSourceMessages.EntityNotAvailable);
    }

    /// <summary>
    /// THE FIXED ACCESS-DENIED MESSAGE. It names the entity's refusal and where to look, and deliberately
    /// does not assert a root cause.
    /// </summary>
    [Fact]
    public void TheAccessDeniedMessage_IsTheApprovedBroadText_AndClaimsNoSingleRootCause()
    {
        BusinessCentralSourceMessages.EntityAccessDenied.Should().Be(
            "Business Central refused access to this entity. Check the app's Business Central permissions " +
            "and access policies.");

        BusinessCentralSourceMessages.EntityAccessDenied.Should().NotContainEquivalentOf("permission set",
            "Microsoft documents more than one way an authenticated app can be refused a resource");
        BusinessCentralSourceMessages.EntityNotAvailable.Should().Be(
            "Business Central does not expose this entity in the configured environment.");
    }

    // ── Failed: not an entity fact ────────────────────────────────────────────

    public static TheoryData<BusinessCentralDiscoveryEntity, HttpStatusCode, string> NonFactStatuses()
    {
        var data = new TheoryData<BusinessCentralDiscoveryEntity, HttpStatusCode, string>();
        foreach (var entity in new[] { BusinessCentralDiscoveryEntity.SalesOrders, BusinessCentralDiscoveryEntity.ItemLedgerEntries })
        {
            data.Add(entity, HttpStatusCode.RequestTimeout, BusinessCentralSourceMessages.BusinessCentralUnavailable);
            data.Add(entity, HttpStatusCode.TooManyRequests, BusinessCentralSourceMessages.BusinessCentralUnavailable);
            data.Add(entity, HttpStatusCode.InternalServerError, BusinessCentralSourceMessages.BusinessCentralUnavailable);
            data.Add(entity, HttpStatusCode.BadGateway, BusinessCentralSourceMessages.BusinessCentralUnavailable);
            data.Add(entity, HttpStatusCode.ServiceUnavailable, BusinessCentralSourceMessages.BusinessCentralUnavailable);
            data.Add(entity, HttpStatusCode.GatewayTimeout, BusinessCentralSourceMessages.BusinessCentralUnavailable);
            data.Add(entity, HttpStatusCode.BadRequest, BusinessCentralSourceMessages.BusinessCentralResponseInvalid);
            data.Add(entity, HttpStatusCode.MethodNotAllowed, BusinessCentralSourceMessages.BusinessCentralResponseInvalid);
            data.Add(entity, HttpStatusCode.Gone, BusinessCentralSourceMessages.BusinessCentralResponseInvalid);
            data.Add(entity, HttpStatusCode.RequestEntityTooLarge, BusinessCentralSourceMessages.BusinessCentralResponseInvalid);
            data.Add(entity, HttpStatusCode.NoContent, BusinessCentralSourceMessages.BusinessCentralResponseInvalid);
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(NonFactStatuses))]
    public async Task EveryNonFactStatus_IsFailed_NotAnAccessibilityFact(
        BusinessCentralDiscoveryEntity entity, HttpStatusCode status, string expectedMessage)
    {
        var (client, handler) = Build();
        handler.Respond(status, ErrorBody());

        var result = await ProbeAsync(client, entity);

        result.Access.Should().Be(BusinessCentralEntityAccess.Failed,
            "{0} is not a durable fact about entity accessibility", status);
        result.Message.Should().Be(expectedMessage);
    }

    [Theory]
    [InlineData(BusinessCentralDiscoveryEntity.SalesOrders, HttpStatusCode.Found)]
    [InlineData(BusinessCentralDiscoveryEntity.ItemLedgerEntries, HttpStatusCode.TemporaryRedirect)]
    public async Task ARedirect_IsFailed_AndItsLocationIsNeverFollowed(
        BusinessCentralDiscoveryEntity entity, HttpStatusCode status)
    {
        var (client, handler) = Build();
        handler.RespondRedirect(status, "https://attacker.invalid/steal");

        var result = await ProbeAsync(client, entity);

        result.Access.Should().Be(BusinessCentralEntityAccess.Failed);
        result.Message.Should().Be(BusinessCentralSourceMessages.UnexpectedRedirect);
        handler.CallCount.Should().Be(1, "the Location is never dereferenced");
    }

    public static TheoryData<BusinessCentralDiscoveryEntity, string> ContractViolations()
    {
        var data = new TheoryData<BusinessCentralDiscoveryEntity, string>();
        foreach (var entity in new[] { BusinessCentralDiscoveryEntity.SalesOrders, BusinessCentralDiscoveryEntity.ItemLedgerEntries })
        {
            data.Add(entity, "not json at all");
            data.Add(entity, """{"@odata.context":"ctx"}""");                    // missing value
            data.Add(entity, """{"value":{"id":"x"}}""");                         // value not an array
            data.Add(entity, """["id"]""");                                       // root not an object
            data.Add(entity, TwoRowBody());                                       // more than one row
            data.Add(entity, """{"value":[{"number":"LEAK-CANARY-SO-1001"}]}""");  // row missing id
            data.Add(entity, """{"value":[{"id":"not-a-guid"}]}""");              // invalid id
            data.Add(entity, """{"value":[{"id":42}]}""");                        // id not a string
            data.Add(entity, """{"value":["just a string"]}""");                  // row not an object
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(ContractViolations))]
    public async Task AResponseOutsideTheMinimalDataContract_IsFailed(BusinessCentralDiscoveryEntity entity, string body)
    {
        var (client, handler) = Build();
        handler.Respond(HttpStatusCode.OK, body);

        var result = await ProbeAsync(client, entity);

        result.Access.Should().Be(BusinessCentralEntityAccess.Failed,
            "a collection that is not zero or one row with a GUID id broke the $top=1&$select=id contract");
        result.Message.Should().Be(BusinessCentralSourceMessages.BusinessCentralResponseInvalid);
    }

    [Theory]
    [MemberData(nameof(Entities))]
    public async Task AnOversizedDeclaredBody_IsFailed(BusinessCentralDiscoveryEntity entity)
    {
        var (client, handler) = Build();
        handler.Respond(HttpStatusCode.OK,
            EmptyCollectionBody() + new string(' ', BusinessCentralEndpointPolicy.ApiResponseMaxBytes));

        var result = await ProbeAsync(client, entity);

        result.Access.Should().Be(BusinessCentralEntityAccess.Failed);
        result.Message.Should().Be(BusinessCentralSourceMessages.BusinessCentralResponseInvalid);
    }

    [Theory]
    [MemberData(nameof(Entities))]
    public async Task AnOversizedLengthlessBody_IsFailed(BusinessCentralDiscoveryEntity entity)
    {
        var (client, handler) = Build();
        handler.RespondWithoutContentLength(HttpStatusCode.OK,
            EmptyCollectionBody() + new string(' ', BusinessCentralEndpointPolicy.ApiResponseMaxBytes));

        var result = await ProbeAsync(client, entity);

        result.Access.Should().Be(BusinessCentralEntityAccess.Failed,
            "the streaming limit+1 read catches a body that declares no length");
    }

    [Theory]
    [MemberData(nameof(Entities))]
    public async Task ATransportFailure_IsFailedAsUnavailable(BusinessCentralDiscoveryEntity entity)
    {
        var (client, handler) = Build();
        handler.RespondTransportFailure();

        var result = await ProbeAsync(client, entity);

        result.Access.Should().Be(BusinessCentralEntityAccess.Failed);
        result.Message.Should().Be(BusinessCentralSourceMessages.BusinessCentralUnavailable);
    }

    [Theory]
    [MemberData(nameof(Entities))]
    public async Task AClientTimeout_IsFailedAsTimedOut(BusinessCentralDiscoveryEntity entity)
    {
        var (client, handler) = Build();
        handler.RespondTimeout();

        var result = await ProbeAsync(client, entity);

        result.Access.Should().Be(BusinessCentralEntityAccess.Failed);
        result.Message.Should().Be(BusinessCentralSourceMessages.BusinessCentralTimedOut);
    }

    // ── One deadline over headers AND body; the caller outranks it ────────────

    [Theory]
    [MemberData(nameof(Entities))]
    public async Task AStalledBody_IsEndedByTheApiDeadline_AsTimedOut(BusinessCentralDiscoveryEntity entity)
    {
        var (client, handler) = Build(new BusinessCentralHttpDeadlines(
            TimeSpan.FromSeconds(30), TimeSpan.FromMilliseconds(200)));
        handler.RespondWithStalledBody();

        var work = ProbeAsync(client, entity);
        (await Task.WhenAny(work, Task.Delay(TimeSpan.FromSeconds(5)))).Should().BeSameAs(work,
            "the connector's own deadline must end a stalled body");

        var result = await work;
        result.Access.Should().Be(BusinessCentralEntityAccess.Failed);
        result.Message.Should().Be(BusinessCentralSourceMessages.BusinessCentralTimedOut);
    }

    [Theory]
    [MemberData(nameof(Entities))]
    public async Task CallerCancellationDuringTheBody_Propagates_AndIsNeverClassified(BusinessCentralDiscoveryEntity entity)
    {
        var (client, handler) = Build(new BusinessCentralHttpDeadlines(
            TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(30)));
        handler.RespondWithStalledBody();

        using var caller = new CancellationTokenSource(TimeSpan.FromMilliseconds(150));
        var act = () => ProbeAsync(client, entity, caller.Token);

        await act.Should().ThrowAsync<OperationCanceledException>(
            "a cancelled caller is not a Business Central timeout and not an accessibility fact");
    }

    [Theory]
    [MemberData(nameof(Entities))]
    public async Task AnAlreadyCancelledCaller_Propagates(BusinessCentralDiscoveryEntity entity)
    {
        var (client, handler) = Build();
        handler.Respond(HttpStatusCode.OK, EmptyCollectionBody());
        using var caller = new CancellationTokenSource();
        await caller.CancelAsync();

        var act = () => ProbeAsync(client, entity, caller.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
    }

    // ── Nothing from a response escapes into a log or a result ────────────────

    [Fact]
    public async Task NoResponseContent_ReachesALogLineOrAResultMessage()
    {
        var logs = new List<string>();
        var results = new List<BusinessCentralEntityProbeResult>();

        foreach (var (status, body) in new (HttpStatusCode, string)[]
                 {
                     (HttpStatusCode.OK, OneRowBody()),
                     (HttpStatusCode.Forbidden, ErrorBody()),
                     (HttpStatusCode.Unauthorized, ErrorBody()),
                     (HttpStatusCode.NotFound, ErrorBody()),
                     (HttpStatusCode.ServiceUnavailable, ErrorBody()),
                     (HttpStatusCode.BadRequest, ErrorBody()),
                     (HttpStatusCode.OK, """{"value":[{"number":"LEAK-CANARY-SO-1001","customerName":"LEAK-CANARY-CUSTOMER-NAME"}]}"""),
                     (HttpStatusCode.OK, "LEAK-CANARY-CUSTOMER-NAME not json"),
                 })
        {
            foreach (var entity in new[] { BusinessCentralDiscoveryEntity.SalesOrders, BusinessCentralDiscoveryEntity.ItemLedgerEntries })
            {
                var (client, handler) = Build(logs: logs);
                handler.Respond(status, body);
                results.Add(await ProbeAsync(client, entity));
            }
        }

        logs.Should().NotBeEmpty("anti-vacuity: the capturing logger must have recorded lines");

        var surfaces = logs.Concat(results.Select(r => r.Message)).ToList();
        foreach (var surface in surfaces)
        {
            foreach (var canary in Canaries)
                surface.Should().NotContain(canary);

            surface.Should().NotContain(AccessToken, "the access token is never logged");
            surface.Should().NotContain(ReturnedRowId.ToString("D"), "a returned id is validated, never logged");
            surface.Should().NotContain(CompanyId.ToString("D"), "no URL or identifier is written to a log");
        }
    }

    [Fact]
    public async Task TheEntityProbe_NeverTouchesTheCompanyProbeResultShape()
    {
        // The two reads are separate: the company probe's own S2 contract is unchanged, and an entity probe
        // returns only the closed entity result.
        var (client, handler) = Build();
        handler.Respond(HttpStatusCode.OK, CompanyBody(CompanyId));

        var company = await client.ProbeCompanyAsync(
            EnvironmentName, CompanyId, new BusinessCentralAccessToken(AccessToken), CancellationToken.None);

        company.Succeeded.Should().BeTrue();
        handler.Requests.Single().RequestUri!.AbsolutePath.Should().EndWith("/companies");
        Encoding.UTF8.GetByteCount(EmptyCollectionBody()).Should().BeLessThan(BusinessCentralEndpointPolicy.ApiResponseMaxBytes);
    }
}
