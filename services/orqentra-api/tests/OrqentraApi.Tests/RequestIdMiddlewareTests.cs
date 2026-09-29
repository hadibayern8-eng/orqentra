using System.Net.Http.Headers;
using System.Text.Json;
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

    // ── Request-id hygiene: one canonical inbound value is honoured verbatim; anything else is replaced ──

    private static async Task<(string Header, string Body)> SendWith(HttpClient client, params string[] values)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "/");
        if (values.Length > 0)
            request.Headers.TryAddWithoutValidation("X-Request-ID", values).Should().BeTrue();

        var response = await client.SendAsync(request);
        return (response.Headers.GetValues("X-Request-ID").Single(), await response.Content.ReadAsStringAsync());
    }

    [Theory]
    [InlineData("my-trace-id-123")]
    [InlineData("3f1d2c4e-1111-4222-8333-944455556666")]
    [InlineData("req_3f1d2c4e-1111-4222-8333-944455556666")]
    [InlineData("MiXeD.Case:Id_42")]
    public async Task OneCanonicalValue_IsPreservedExactly_InTheItemAndTheResponseHeader(string id)
    {
        var (header, item) = await SendWith(BuildClient(), id);

        header.Should().Be(id);
        item.Should().Be(id);
    }

    [Fact]
    public async Task ExactlyOneHundredTwentyEightCharacters_IsPreserved()
    {
        var id = new string('a', 128);
        (await SendWith(BuildClient(), id)).Header.Should().Be(id);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(" padded ")]
    [InlineData("a\tb")]
    [InlineData("café")]
    [InlineData("A, B")]
    [InlineData("A,B")]
    [InlineData("a/b")]
    public async Task AnInvalidValue_IsReplacedByAMintedGuid_NeverEchoed(string invalid)
    {
        var (header, item) = await SendWith(BuildClient(), invalid);

        Guid.TryParse(header, out _).Should().BeTrue("an invalid inbound id is replaced by a minted GUID");
        header.Should().NotBe(invalid);
        item.Should().Be(header, "the replacement is the ONE id this request carries everywhere");
    }

    [Fact]
    public async Task OneHundredTwentyNineCharacters_IsReplaced()
    {
        var tooLong = new string('a', 129);
        var (header, _) = await SendWith(BuildClient(), tooLong);

        Guid.TryParse(header, out _).Should().BeTrue();
    }

    [Fact]
    public async Task TwoInboundValues_AreReplaced_NeverFirstWins()
    {
        var (header, item) = await SendWith(BuildClient(), "req-first", "req-second");

        Guid.TryParse(header, out _).Should().BeTrue("several values are never resolved by picking one");
        header.Should().NotBe("req-first").And.NotBe("req-second");
        item.Should().Be(header);
    }

    [Theory]
    [InlineData("req-valid-envelope")]
    [InlineData("A, B")]
    public async Task TheResponseEnvelopeMetaRequestId_EqualsTheResponseHeader(string inbound)
    {
        var client = new TestServer(new WebHostBuilder().Configure(app =>
        {
            app.UseMiddleware<RequestIdMiddleware>();
            app.Run(ctx => ctx.Response.WriteAsync(JsonSerializer.Serialize(ResponseHelper.Ok("x", ctx))));
        })).CreateClient();

        var (header, body) = await SendWith(client, inbound);

        using var doc = JsonDocument.Parse(body);
        doc.RootElement.GetProperty("meta").GetProperty("request_id").GetString().Should().Be(header);
        RequestIdFormat.IsValid(header).Should().BeTrue();
    }
}
