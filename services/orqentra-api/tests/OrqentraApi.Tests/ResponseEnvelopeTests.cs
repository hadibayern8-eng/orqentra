using System.Text.Json;
using FluentAssertions;
using OrqentraApi.Common;

namespace OrqentraApi.Tests;

public sealed class ResponseEnvelopeTests
{
    private static readonly ApiMeta SampleMeta = new(
        RequestId: "req-test-001",
        Timestamp: new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero),
        ApiVersion: "1",
        OrganizationId: "org-abc");

    [Fact]
    public void ApiResponse_SerializesToSnakeCasePropertyNames()
    {
        var response = new ApiResponse<object>(
            Data: new { name = "test" },
            Meta: SampleMeta,
            Pagination: null,
            Errors: []);

        var json = JsonSerializer.Serialize(response);

        json.Should().Contain("\"request_id\"");
        json.Should().Contain("\"api_version\"");
        json.Should().Contain("\"organization_id\"");
        json.Should().NotContain("\"RequestId\"");
        json.Should().NotContain("\"ApiVersion\"");
    }

    [Fact]
    public void ApiResponse_NullDataSerializesWithNullDataField()
    {
        var response = new ApiResponse<object>(
            Data: null,
            Meta: SampleMeta,
            Pagination: null,
            Errors: [new ApiError("ERR_CODE", "Something went wrong")]);

        var json = JsonSerializer.Serialize(response);
        using var doc = JsonDocument.Parse(json);

        doc.RootElement.GetProperty("data").ValueKind.Should().Be(JsonValueKind.Null);
        doc.RootElement.GetProperty("errors").GetArrayLength().Should().Be(1);
    }

    [Fact]
    public void ApiResponse_EmptyErrorsSerializesAsEmptyArray()
    {
        var response = new ApiResponse<string>(
            Data: "ok",
            Meta: SampleMeta,
            Pagination: null,
            Errors: []);

        var json = JsonSerializer.Serialize(response);
        using var doc = JsonDocument.Parse(json);

        doc.RootElement.GetProperty("errors").GetArrayLength().Should().Be(0);
    }

    [Fact]
    public void ApiResponse_PaginationNullOmittedWhenNull()
    {
        var response = new ApiResponse<string>(
            Data: "ok",
            Meta: SampleMeta,
            Pagination: null,
            Errors: []);

        var json = JsonSerializer.Serialize(response);
        using var doc = JsonDocument.Parse(json);

        doc.RootElement.GetProperty("pagination").ValueKind.Should().Be(JsonValueKind.Null);
    }

    [Fact]
    public void ApiResponse_PaginationFieldsSerializedCorrectly()
    {
        var pagination = new ApiPagination(Total: 200, Limit: 50, Cursor: "eyJ...", HasMore: true);
        var response = new ApiResponse<string>(
            Data: "list",
            Meta: SampleMeta,
            Pagination: pagination,
            Errors: []);

        var json = JsonSerializer.Serialize(response);
        using var doc = JsonDocument.Parse(json);

        var p = doc.RootElement.GetProperty("pagination");
        p.GetProperty("total").GetInt32().Should().Be(200);
        p.GetProperty("limit").GetInt32().Should().Be(50);
        p.GetProperty("cursor").GetString().Should().Be("eyJ...");
        p.GetProperty("has_more").GetBoolean().Should().BeTrue();
    }

    [Fact]
    public void ApiError_SerializesCodeMessageAndOptionalField()
    {
        var error = new ApiError("VALIDATION_ERROR", "email is invalid", "email");
        var json = JsonSerializer.Serialize(error);
        using var doc = JsonDocument.Parse(json);

        doc.RootElement.GetProperty("code").GetString().Should().Be("VALIDATION_ERROR");
        doc.RootElement.GetProperty("message").GetString().Should().Be("email is invalid");
        doc.RootElement.GetProperty("field").GetString().Should().Be("email");
    }

    [Fact]
    public void ApiMeta_ContainsAllRequiredFields()
    {
        var json = JsonSerializer.Serialize(SampleMeta);
        using var doc = JsonDocument.Parse(json);

        doc.RootElement.GetProperty("request_id").GetString().Should().Be("req-test-001");
        doc.RootElement.GetProperty("api_version").GetString().Should().Be("1");
        doc.RootElement.GetProperty("organization_id").GetString().Should().Be("org-abc");
        doc.RootElement.TryGetProperty("timestamp", out _).Should().BeTrue();
    }
}
