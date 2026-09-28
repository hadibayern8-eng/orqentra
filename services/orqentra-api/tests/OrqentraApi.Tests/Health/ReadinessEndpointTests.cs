using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using OrqentraApi.Health;
using Xunit;

namespace OrqentraApi.Tests.Health;

/// <summary>Stub probe so readiness can be driven without real infrastructure.</summary>
public sealed class StubReadinessProbe(string name, string status, string? reason) : IReadinessProbe
{
    public string Name { get; } = name;
    public Task<ReadinessCheck> CheckAsync(CancellationToken ct)
        => Task.FromResult(new ReadinessCheck(Name, status, 1, reason));
}

public sealed class HealthTestFactory(params IReadinessProbe[] probes) : WebApplicationFactory<Program>
{
    // The API refuses to start without JWT verification configuration. Health endpoints are
    // anonymous, but they still live inside a host that must boot.
    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseSetting("Jwt:PublicKey",
            ApiWebApplicationFactory.TestPublicKeyPem);
        builder.UseSetting("Jwt:Issuer", ApiWebApplicationFactory.TestIssuer);
        builder.UseSetting("ConnectionStrings:Postgres", ApiWebApplicationFactory.UnusedTestConnectionString);
        // The ingest destination is required configuration with no repository default. It is
        // deliberately unroutable here: this host never dispatches a connector event.
        builder.UseSetting("Connectors:IngestBaseUrl", ApiWebApplicationFactory.UnusedTestIngestBaseUrl);
        ApiWebApplicationFactory.UseTestIamServiceToken(builder);
    }

    protected override IHost CreateHost(IHostBuilder builder)
    {
        builder.ConfigureServices(services =>
        {
            services.RemoveAll<IReadinessProbe>();
            foreach (var p in probes) services.AddSingleton(p);
        });
        return base.CreateHost(builder);
    }
}

public sealed class ReadinessEndpointTests
{
    private static IReadinessProbe Healthy(string n) => new StubReadinessProbe(n, "healthy", null);
    private static IReadinessProbe Failing(string n, string reason) => new StubReadinessProbe(n, "unhealthy", reason);

    // ─── liveness must be independent of every dependency ─────────────────────

    [Fact]
    public async Task Liveness_Stays200_WhenEveryDependencyIsDown()
    {
        using var factory = new HealthTestFactory(
            Failing("postgres", HealthReasons.Unreachable),
            Failing("vault", HealthReasons.Sealed),
            Failing("clickhouse", HealthReasons.Unreachable));
        using var client = factory.CreateClient();

        var response = await client.GetAsync("/health");

        response.StatusCode.Should().Be(HttpStatusCode.OK,
            "liveness answers 'is the process running', not 'are dependencies up'");
        (await response.Content.ReadAsStringAsync()).Should().Contain("healthy");
    }

    [Fact]
    public async Task Liveness_RequiresNoAuthentication()
    {
        using var factory = new HealthTestFactory(Healthy("postgres"));
        using var client = factory.CreateClient();

        (await client.GetAsync("/health")).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    // ─── readiness ────────────────────────────────────────────────────────────

    [Fact]
    public async Task Readiness_Returns200_WhenAllDependenciesHealthy()
    {
        using var factory = new HealthTestFactory(Healthy("postgres"), Healthy("vault"), Healthy("clickhouse"));
        using var client = factory.CreateClient();

        var response = await client.GetAsync("/health/ready");
        response.StatusCode.Should().Be(HttpStatusCode.OK);

        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        doc.RootElement.GetProperty("status").GetString().Should().Be("ready");
    }

    [Theory]
    [InlineData("postgres", HealthReasons.Unreachable)]
    [InlineData("clickhouse", HealthReasons.QueryFailed)]
    [InlineData("vault", HealthReasons.Unreachable)]
    [InlineData("vault", HealthReasons.Sealed)]
    [InlineData("vault", HealthReasons.Uninitialized)]
    public async Task Readiness_Returns503_WhenARequiredDependencyFails(string component, string reason)
    {
        var probes = new[] { "postgres", "vault", "clickhouse" }
            .Select(n => n == component ? Failing(n, reason) : Healthy(n))
            .ToArray();

        using var factory = new HealthTestFactory(probes);
        using var client = factory.CreateClient();

        var response = await client.GetAsync("/health/ready");
        response.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);

        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        doc.RootElement.GetProperty("status").GetString().Should().Be("not_ready");

        var failed = doc.RootElement.GetProperty("checks").EnumerateArray()
            .Single(c => c.GetProperty("name").GetString() == component);
        failed.GetProperty("reason").GetString().Should().Be(reason);
    }

    [Fact]
    public async Task Readiness_ExcludesKafkaAndRedis()
    {
        // The API has no Kafka or Redis client; their outage must not block readiness.
        using var factory = new HealthTestFactory(Healthy("postgres"), Healthy("vault"), Healthy("clickhouse"));
        using var client = factory.CreateClient();

        var body = await (await client.GetAsync("/health/ready")).Content.ReadAsStringAsync();
        var names = JsonDocument.Parse(body).RootElement.GetProperty("checks")
            .EnumerateArray().Select(c => c.GetProperty("name").GetString()).ToList();

        names.Should().BeEquivalentTo(["postgres", "vault", "clickhouse"]);
        names.Should().NotContain("kafka");
        names.Should().NotContain("redis");
    }

    // ─── no leakage ───────────────────────────────────────────────────────────

    [Fact]
    public async Task Readiness_NeverLeaksSecretsOrInfrastructureDetail()
    {
        using var factory = new HealthTestFactory(
            Failing("postgres", HealthReasons.Unreachable),
            Failing("vault", HealthReasons.Sealed),
            Failing("clickhouse", HealthReasons.AuthFailed));
        using var client = factory.CreateClient();

        var body = await (await client.GetAsync("/health/ready")).Content.ReadAsStringAsync();

        foreach (var forbidden in new[]
                 {
                     "Password=", "password", "Host=", "Username=", "hvs.", "Bearer ",
                     "Exception", "StackTrace", "at OrqentraApi", "connection string",
                     "secret/orqentra", "5433", "8210"
                 })
        {
            body.Should().NotContain(forbidden, $"health output must never expose '{forbidden}'");
        }
    }

    [Fact]
    public async Task Readiness_OnlyEmitsKnownSafeReasonCodes()
    {
        using var factory = new HealthTestFactory(
            Failing("postgres", HealthReasons.Unreachable),
            Failing("vault", HealthReasons.Sealed),
            Failing("clickhouse", HealthReasons.Timeout));
        using var client = factory.CreateClient();

        var body = await (await client.GetAsync("/health/ready")).Content.ReadAsStringAsync();
        foreach (var check in JsonDocument.Parse(body).RootElement.GetProperty("checks").EnumerateArray())
        {
            if (check.TryGetProperty("reason", out var r) && r.ValueKind == JsonValueKind.String)
            {
                var reason = r.GetString()!;
                HealthReasons.Sanitize(reason).Should().Be(reason);
            }
        }
    }
}
