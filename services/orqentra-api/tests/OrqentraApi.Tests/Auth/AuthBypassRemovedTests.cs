using System.Net;
using System.Security.Cryptography;
using FluentAssertions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;

namespace OrqentraApi.Tests.Auth;

/// <summary>
/// Proves the development signature bypass is GONE, not merely switched off.
///
/// <para>
/// It previously took two independent guards to keep <c>Auth:BypassSignatureValidation</c> out of
/// Production: a startup check and an environment check inside the authorization handler. Batch C2
/// deleted the feature instead, which is a stronger property than any guard — there is no code
/// path left to reach, so no configuration mistake, no environment misdetection, and no future
/// refactor of a guard can re-enable it.
/// </para>
///
/// <para>
/// These tests assert that property from the outside: a caller sets the old flag, presents the
/// exact token shape the bypass used to accept, and is still refused. They fail loudly if anyone
/// reintroduces the escape hatch.
/// </para>
/// </summary>
public sealed class AuthBypassRemovedTests(ApiWebApplicationFactory factory)
    : IClassFixture<ApiWebApplicationFactory>
{
    /// <summary>
    /// An unsigned token: header declares <c>alg:none</c> and the signature segment is empty.
    /// This is precisely what the removed bypass accepted, so it is the sharpest probe available.
    /// </summary>
    private static string AlgNoneToken()
    {
        static string B64Url(string s) =>
            Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(s))
                .Replace('+', '-').Replace('/', '_').TrimEnd('=');

        var header = B64Url("{\"alg\":\"none\",\"typ\":\"JWT\"}");
        var payload = B64Url(
            $"{{\"sub\":\"attacker\",\"org\":\"{ApiWebApplicationFactory.DefaultOrgId}\"," +
            $"\"role\":\"admin\",\"iss\":\"{ApiWebApplicationFactory.TestIssuer}\"," +
            "\"exp\":9999999999}");

        return $"{header}.{payload}.";
    }

    [Theory]
    [InlineData("true")]
    [InlineData("True")]
    [InlineData("1")]
    public async Task SettingTheOldBypassFlag_HasNoEffect(string flagValue)
    {
        // Development is the test default — the one environment where the bypass used to be
        // permitted. If any remnant survived, this is where it would show.
        using var bypassAttempt = factory.WithWebHostBuilder(b =>
        {
            b.UseEnvironment("Development");
            b.UseSetting("Auth:BypassSignatureValidation", flagValue);
        });

        var response = await bypassAttempt
            .CreateClientWithToken(AlgNoneToken())
            .GetAsync("/v1/connectors");

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized,
            "the bypass no longer exists, so the configuration value is inert");
    }

    [Fact]
    public async Task AlgNoneToken_IsRejectedInDevelopment()
    {
        var response = await factory
            .CreateClientWithToken(AlgNoneToken())
            .GetAsync("/v1/connectors");

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized,
            "an unsigned token must never be accepted in any environment");
    }

    [Fact]
    public async Task TokenSignedByAnUntrustedKey_IsRejectedInDevelopment()
    {
        using var attackerKey = RSA.Create(2048);

        var response = await factory
            .CreateClientWithToken(ApiWebApplicationFactory.MintToken(key: attackerKey))
            .GetAsync("/v1/connectors");

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized,
            "a structurally perfect token signed by the wrong key must fail signature validation");
    }

    // ── Fail-closed startup ──────────────────────────────────────────────────
    // Without a verification key the API cannot distinguish a real token from a forged one. It
    // refuses to boot rather than start up looking healthy while authenticating nobody correctly.

    [Fact]
    public void ApiRefusesToStart_WithoutJwtPublicKey()
    {
        using var noKey = new WebApplicationFactory<Program>()
            .WithWebHostBuilder(b =>
            {
                b.UseSetting("Jwt:PublicKey", "");
                b.UseSetting("Jwt:Issuer", ApiWebApplicationFactory.TestIssuer);
        b.UseSetting("ConnectionStrings:Postgres", ApiWebApplicationFactory.UnusedTestConnectionString);
        // Supplied so the refusal below is provably about the setting under test, and not
        // about a missing ingest destination.
        b.UseSetting("Connectors:IngestBaseUrl", ApiWebApplicationFactory.UnusedTestIngestBaseUrl);
            });

        // CreateClient is what triggers host construction and startup.
        var act = () => { _ = noKey.CreateClient(); };

        act.Should().Throw<Exception>()
            .WithMessage("*Jwt:PublicKey*",
                because: "an API with no verification key must not start at all");
    }

    [Fact]
    public void ApiRefusesToStart_WithoutJwtIssuer()
    {
        using var noIssuer = new WebApplicationFactory<Program>()
            .WithWebHostBuilder(b =>
            {
                b.UseSetting("Jwt:PublicKey",
                    ApiWebApplicationFactory.TestPublicKeyPem);
                b.UseSetting("Jwt:Issuer", "");
                b.UseSetting("ConnectionStrings:Postgres", ApiWebApplicationFactory.UnusedTestConnectionString);
                // Supplied so the refusal below is provably about the setting under test, and not
                // about a missing ingest destination.
                b.UseSetting("Connectors:IngestBaseUrl", ApiWebApplicationFactory.UnusedTestIngestBaseUrl);
            });

        var act = () => { _ = noIssuer.CreateClient(); };

        act.Should().Throw<Exception>()
            .WithMessage("*Jwt:Issuer*",
                because: "an issuer mismatch silently rejects every token, so it must be configured explicitly");
    }

    [Fact]
    public void ApiRefusesToStart_WithMalformedJwtPublicKey()
    {
        using var badKey = new WebApplicationFactory<Program>()
            .WithWebHostBuilder(b =>
            {
                b.UseSetting("Jwt:PublicKey", "-----BEGIN PUBLIC KEY-----\nnot-a-key\n-----END PUBLIC KEY-----");
                b.UseSetting("Jwt:Issuer", ApiWebApplicationFactory.TestIssuer);
        b.UseSetting("ConnectionStrings:Postgres", ApiWebApplicationFactory.UnusedTestConnectionString);
        // Supplied so the refusal below is provably about the setting under test, and not
        // about a missing ingest destination.
        b.UseSetting("Connectors:IngestBaseUrl", ApiWebApplicationFactory.UnusedTestIngestBaseUrl);
            });

        var act = () => { _ = badKey.CreateClient(); };

        act.Should().Throw<Exception>()
            .WithMessage("*PEM*",
                because: "a malformed key must be a boot failure with a clear message, not an opaque 401 per request");
    }

    // ── Fail-closed database identity ────────────────────────────────────────
    // appsettings.Development.json used to carry a WORKING privileged connection string
    // (orqentra_dev, SUPERUSER + BYPASSRLS). Starting the API without scripts/run-api-local.ps1
    // therefore disabled Row-Level Security for the whole process, silently. The value is gone;
    // these tests are what keep it gone.

    [Fact]
    public void ApiRefusesToStart_WithoutAPostgresConnectionString()
    {
        using var noDb = new WebApplicationFactory<Program>()
            .WithWebHostBuilder(b =>
            {
                b.UseEnvironment("Development");
                b.UseSetting("Jwt:PublicKey", ApiWebApplicationFactory.TestPublicKeyPem);
                b.UseSetting("Jwt:Issuer", ApiWebApplicationFactory.TestIssuer);
                b.UseSetting("ConnectionStrings:Postgres", "");
                // Supplied so the refusal below is provably about the setting under test, and not
                // about a missing ingest destination.
                b.UseSetting("Connectors:IngestBaseUrl", ApiWebApplicationFactory.UnusedTestIngestBaseUrl);
            });

        var act = () => { _ = noDb.CreateClient(); };

        act.Should().Throw<Exception>()
            .WithMessage("*ConnectionStrings:Postgres*",
                because: "no committed credential may stand in for the restricted runtime role");
    }

    [Fact]
    public void ApiRefusesToStart_WhenConfiguredWithThePrivilegedSchemaOwner()
    {
        using var privileged = new WebApplicationFactory<Program>()
            .WithWebHostBuilder(b =>
            {
                b.UseEnvironment("Development");
                b.UseSetting("Jwt:PublicKey", ApiWebApplicationFactory.TestPublicKeyPem);
                b.UseSetting("Jwt:Issuer", ApiWebApplicationFactory.TestIssuer);
                b.UseSetting("ConnectionStrings:Postgres",
                    "Host=localhost;Port=5433;Database=orqentra;Username=orqentra_dev;Password=irrelevant;");
                // Supplied so the refusal below is provably about the setting under test, and not
                // about a missing ingest destination.
                b.UseSetting("Connectors:IngestBaseUrl", ApiWebApplicationFactory.UnusedTestIngestBaseUrl);
            });

        var act = () => { _ = privileged.CreateClient(); };

        act.Should().Throw<Exception>()
            .WithMessage("*orqentra_dev*",
                because: "orqentra_dev is SUPERUSER and BYPASSRLS, so running the API as it disables tenant isolation");
    }
}
