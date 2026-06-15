using System.Net.Http.Headers;
using FluentAssertions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using OrqentraApi.Common;
using OrqentraApi.Middleware;

namespace OrqentraApi.Tests;

public sealed class RequestIdMiddlewareTests
{
    private static HttpClient BuildClient(Action<IApplicationBuilder>? configure = null)
    {
        var builder = new WebHostBuilder()
            .Configure(app =>
            {
                app.UseMiddleware<RequestIdMiddleware>();
                configure?.Invoke(app);
                app.Run(ctx =>
                {
                    var id = ctx.Items[RequestIdMiddlewareKeys.RequestId] as string ?? "missing";
                    return ctx.Response.WriteAsync(id);
                });
            });

        var server = new TestServer(builder);
        return server.CreateClient();
    }

    [Fact]
    public async Task GeneratesUuidRequestId_WhenHeaderAbsent()
    {
        var client = BuildClient();

        var response = await client.GetAsync("/");

        response.Headers.TryGetValues("X-Request-ID", out var values).Should().BeTrue();
        var id = values!.First();
        Guid.TryParse(id, out _).Should().BeTrue("generated ID should be a valid UUID");
    }

    [Fact]
    public async Task PropagatgesExistingRequestId_WhenHeaderPresent()
    {
        var client = BuildClient();
        const string existing = "my-trace-id-123";
        client.DefaultRequestHeaders.Add("X-Request-ID", existing);

        var response = await client.GetAsync("/");

        response.Headers.TryGetValues("X-Request-ID", out var values).Should().BeTrue();
        values!.First().Should().Be(existing);
    }

    [Fact]
    public async Task SetsRequestIdInHttpContextItems()
    {
        var client = BuildClient();

        var body = await (await client.GetAsync("/")).Content.ReadAsStringAsync();

        Guid.TryParse(body, out _).Should().BeTrue("HttpContext.Items[RequestId] should be the UUID written as response body");
    }

    [Fact]
    public async Task SetsResponseHeader_MatchingContextItem()
    {
        var client = BuildClient();

        var response = await client.GetAsync("/");
        var headerValue = response.Headers.GetValues("X-Request-ID").First();
        var bodyValue = await response.Content.ReadAsStringAsync();

        headerValue.Should().Be(bodyValue);
    }

    [Fact]
    public async Task GeneratesDifferentIds_ForEachRequest()
    {
        var client = BuildClient();

        var id1 = (await client.GetAsync("/")).Headers.GetValues("X-Request-ID").First();
        var id2 = (await client.GetAsync("/")).Headers.GetValues("X-Request-ID").First();

        id1.Should().NotBe(id2);
    }
}
