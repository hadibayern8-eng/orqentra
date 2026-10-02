using System.Net;
using FluentAssertions;
using OrqentraApi.Connectors.Dynamics365BusinessCentral;
using static OrqentraApi.Tests.Connectors.Dynamics365BusinessCentral.BusinessCentralSyncFixtures;
using static OrqentraApi.Tests.Connectors.Dynamics365BusinessCentral.BusinessCentralS2Fixtures;

namespace OrqentraApi.Tests.Connectors.Dynamics365BusinessCentral;

/// <summary>
/// Business Central S5 — the BOUNDED source retry, proven without a suite that actually sleeps.
///
/// The retried set is narrow on purpose and follows Microsoft's own guidance: 429 and 503 are the
/// documented cool-off cases and 502 is documented as a temporary data-plane failure. 504 is explicitly
/// NOT retried — Microsoft says to split the request, which server-driven paging already does — and 408
/// is another timeout signal with no cool-off guidance. Retrying either would only burn the tenant's
/// request budget while the same call fails again.
/// </summary>
[Collection(OrqentraApi.Tests.Connectors.WallClockTimingCollection.Name)]
public sealed class BusinessCentralSyncRetryTests
{
    private static (BusinessCentralApiClient Client, RecordingHttpHandler Http, RecordingDelay Delay) Build(
        BusinessCentralSourceRetryPolicy? policy = null)
    {
        var http = new RecordingHttpHandler();
        var delay = new RecordingDelay();
        var client = new BusinessCentralApiClient(
            new BusinessCentralClientFactory(http),
            BusinessCentralHttpDeadlines.Default,
            new DiscoveryCapturingLogger<BusinessCentralApiClient>([]),
            BusinessCentralSyncLimits.Default,
            policy ?? BusinessCentralSourceRetryPolicy.Default,
            delay);

        return (client, http, delay);
    }

    private static Task<BusinessCentralPageResponse> FetchAsync(BusinessCentralApiClient client)
        => client.FetchSyncPageAsync(
            BusinessCentralSyncQueryPolicy.InitialPath(
                EnvironmentName, CompanyId, BusinessCentralSyncStream.SalesOrders,
                DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow),
            EnvironmentName,
            new BusinessCentralAccessToken(AccessToken),
            CancellationToken.None);

    [Theory]
    [InlineData(429)]
    [InlineData(502)]
    [InlineData(503)]
    public async Task ARetryableStatus_IsRetriedUpToTheAttemptCeiling(int status)
    {
        var (client, http, delay) = Build();
        for (var i = 0; i < 5; i++) http.Respond((HttpStatusCode)status, "{}");

        var result = await FetchAsync(client);

        result.Succeeded.Should().BeFalse();
        http.CallCount.Should().Be(3, "three attempts total: the original plus two retries");
        delay.Waits.Should().HaveCount(2);
    }

    [Theory]
    [InlineData(429)]
    [InlineData(502)]
    [InlineData(503)]
    public async Task ARetryThatSucceeds_ReturnsThePage(int status)
    {
        var (client, http, delay) = Build();
        http.Respond((HttpStatusCode)status, "{}");
        http.Respond(HttpStatusCode.OK, SalesOrderBody());

        var result = await FetchAsync(client);

        result.Succeeded.Should().BeTrue();
        http.CallCount.Should().Be(2);
        delay.Waits.Should().ContainSingle();
    }

    [Theory]
    [InlineData(400)]
    [InlineData(401)]
    [InlineData(403)]
    [InlineData(404)]
    [InlineData(405)]
    [InlineData(408)]
    [InlineData(413)]
    [InlineData(500)]
    [InlineData(504)]
    public async Task ANonRetryableStatus_IsAnsweredOnTheFirstAttempt(int status)
    {
        var (client, http, delay) = Build();
        for (var i = 0; i < 3; i++) http.Respond((HttpStatusCode)status, "{}");

        var result = await FetchAsync(client);

        result.Succeeded.Should().BeFalse();
        http.CallCount.Should().Be(1, "504 is split, not repeated; 408 and the rest end the stream");
        delay.Waits.Should().BeEmpty();
    }

    [Fact]
    public async Task TheFallbackDelays_AreTwoThenEightSeconds_WithBoundedJitter()
    {
        var (client, http, delay) = Build();
        for (var i = 0; i < 3; i++) http.Respond(HttpStatusCode.ServiceUnavailable, "{}");

        await FetchAsync(client);

        delay.Waits.Should().HaveCount(2);
        delay.Waits[0].Should().BeGreaterThan(TimeSpan.FromSeconds(1.6)).And.BeLessThan(TimeSpan.FromSeconds(2.4));
        delay.Waits[1].Should().BeGreaterThan(TimeSpan.FromSeconds(6.4)).And.BeLessThan(TimeSpan.FromSeconds(9.6));
    }

    [Fact]
    public async Task AValidRetryAfterWithinTheCeiling_IsHonoured()
    {
        var (client, http, delay) = Build();
        http.RespondWithRetryAfter(HttpStatusCode.ServiceUnavailable, TimeSpan.FromSeconds(9));
        http.Respond(HttpStatusCode.OK, SalesOrderBody());

        await FetchAsync(client);

        delay.Waits.Should().ContainSingle().Which.Should().Be(TimeSpan.FromSeconds(9),
            "a service asking for a specific cool-off is obeyed exactly, not jittered");
    }

    [Fact]
    public async Task ARetryAfterBeyondTheCeiling_EndsTheRequest_RatherThanRetryingEarly()
    {
        var (client, http, delay) = Build();
        http.RespondWithRetryAfter(HttpStatusCode.ServiceUnavailable, TimeSpan.FromMinutes(5));
        http.Respond(HttpStatusCode.OK, SalesOrderBody());

        var result = await FetchAsync(client);

        result.Succeeded.Should().BeFalse();
        http.CallCount.Should().Be(1, "clamping the wait down would ignore a service asking for more room");
        delay.Waits.Should().BeEmpty();
    }

    [Fact]
    public async Task AnUnusableRetryAfter_FallsBackToTheSchedule()
    {
        var (client, http, delay) = Build();
        http.RespondWithRetryAfter(HttpStatusCode.TooManyRequests, TimeSpan.FromSeconds(-30));
        http.Respond(HttpStatusCode.OK, SalesOrderBody());

        await FetchAsync(client);

        delay.Waits.Should().ContainSingle().Which
            .Should().BeGreaterThan(TimeSpan.FromSeconds(1.6)).And.BeLessThan(TimeSpan.FromSeconds(2.4));
    }

    [Fact]
    public async Task TheTotalDeliberateSleep_StaysWithinTheRequestBudget()
    {
        var (client, http, delay) = Build();
        for (var i = 0; i < 3; i++) http.Respond(HttpStatusCode.BadGateway, "{}");

        await FetchAsync(client);

        delay.Waits.Aggregate(TimeSpan.Zero, (a, b) => a + b)
            .Should().BeLessThanOrEqualTo(BusinessCentralSourceRetryPolicy.Default.MaxTotalDelay);
    }

    [Fact]
    public async Task CallerCancellation_InterruptsTheWait_AndIsNeverClassified()
    {
        var http = new RecordingHttpHandler();
        var client = new BusinessCentralApiClient(
            new BusinessCentralClientFactory(http),
            BusinessCentralHttpDeadlines.Default,
            new DiscoveryCapturingLogger<BusinessCentralApiClient>([]),
            BusinessCentralSyncLimits.Default,
            BusinessCentralSourceRetryPolicy.Default,
            new CancellingDelay());

        http.Respond(HttpStatusCode.ServiceUnavailable, "{}");
        http.Respond(HttpStatusCode.OK, SalesOrderBody());

        var act = () => client.FetchSyncPageAsync(
            BusinessCentralSyncQueryPolicy.InitialPath(
                EnvironmentName, CompanyId, BusinessCentralSyncStream.SalesOrders,
                DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow),
            EnvironmentName, new BusinessCentralAccessToken(AccessToken), CancellationToken.None);

        await act.Should().ThrowAsync<OperationCanceledException>();
        http.CallCount.Should().Be(1, "the second attempt never leaves the process");
    }

    private sealed class CancellingDelay : IBusinessCentralDelay
    {
        public Task WaitAsync(TimeSpan delay, CancellationToken ct) => throw new OperationCanceledException();
    }
}
