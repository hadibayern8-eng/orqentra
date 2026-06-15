using System.ComponentModel.DataAnnotations;
using System.Net;
using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace OrqentraApi.Tests;

/// <summary>
/// Integration tests using WebApplicationFactory.
/// Each test hits a route on TestControllers that deliberately throws a specific exception,
/// and asserts the GlobalExceptionFilter maps it to the right status code and error envelope.
/// </summary>
public sealed class GlobalExceptionFilterTests(ApiWebApplicationFactory factory)
    : IClassFixture<ApiWebApplicationFactory>
{
    private readonly HttpClient _client = factory.CreateClient();

    [Theory]
    [InlineData("/test-exceptions/validation", (int)HttpStatusCode.UnprocessableEntity, "VALIDATION_ERROR")]
    [InlineData("/test-exceptions/argument", (int)HttpStatusCode.BadRequest, "BAD_REQUEST")]
    [InlineData("/test-exceptions/unauthorized", (int)HttpStatusCode.Unauthorized, "UNAUTHORIZED")]
    [InlineData("/test-exceptions/not-found", (int)HttpStatusCode.NotFound, "NOT_FOUND")]
    [InlineData("/test-exceptions/conflict", (int)HttpStatusCode.Conflict, "CONFLICT")]
    [InlineData("/test-exceptions/not-implemented", (int)HttpStatusCode.NotImplemented, "NOT_IMPLEMENTED")]
    [InlineData("/test-exceptions/unhandled", (int)HttpStatusCode.InternalServerError, "INTERNAL_ERROR")]
    public async Task Returns_CorrectStatusAndErrorCode(string path, int expectedStatus, string expectedCode)
    {
        var response = await _client.GetAsync(path);

        ((int)response.StatusCode).Should().Be(expectedStatus);

        var body = await response.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(body);
        var root = doc.RootElement;

        root.TryGetProperty("errors", out var errors).Should().BeTrue();
        errors.GetArrayLength().Should().BeGreaterThan(0);
        errors[0].GetProperty("code").GetString().Should().Be(expectedCode);
    }

    [Fact]
    public async Task ErrorEnvelope_AlwaysContainsMetaWithRequestId()
    {
        var response = await _client.GetAsync("/test-exceptions/unhandled");

        var body = await response.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(body);

        doc.RootElement.TryGetProperty("meta", out var meta).Should().BeTrue();
        meta.TryGetProperty("request_id", out var rid).Should().BeTrue();
        rid.GetString().Should().NotBeNullOrEmpty();
    }

    [Fact]
    public async Task ErrorEnvelope_DataIsNull()
    {
        var response = await _client.GetAsync("/test-exceptions/not-found");

        var body = await response.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(body);

        doc.RootElement.GetProperty("data").ValueKind.Should().Be(JsonValueKind.Null);
    }
}
