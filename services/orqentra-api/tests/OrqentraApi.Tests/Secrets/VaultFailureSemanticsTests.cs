using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using OrqentraApi.Common;
using OrqentraApi.Filters;
using OrqentraApi.Secrets;

namespace OrqentraApi.Tests.Secrets;

/// <summary>
/// Phase C4 failure semantics:
///   • Vault infrastructure/auth failures  -> HTTP 503 SECRET_STORE_UNAVAILABLE
///   • Invalid credential references       -> HTTP 409 CONNECTOR_CREDENTIAL_CONFIGURATION_INVALID
///   • Bounded Vault request timeout, validated and configurable
///   • No infrastructure detail leaks to the client
///
/// Sentinel values below are synthetic. No real token, secret, key, or connection string is used.
/// </summary>
public sealed class VaultFailureSemanticsTests
{
    // Synthetic sentinels — these must NEVER appear in a client-visible response.
    private const string SentinelToken      = "hvs.SENTINEL-TOKEN-4d91c7ae";
    private const string SentinelSecret     = "SENTINEL-SECRET-VALUE-8b3f21d0";
    private const string SentinelAesKey     = "U0VOVElORUwtQUVTLUtFWS1WQUxVRS0wMDAwMDA=";
    private const string SentinelVaultPath  = "orqentra/development/organizations/11111111-1111-1111-1111-111111111111/connectors/22222222-2222-2222-2222-222222222222";
    private const string SentinelDbPassword = "SENTINEL-DB-PASSWORD-9f4c";
    private const string SentinelConnString = "Host=localhost;Port=5433;Database=orqentra;Username=orqentra_dev;Password=SENTINEL-DB-PASSWORD-9f4c";

    // ── Exception → HTTP mapping ─────────────────────────────────────────────

    private static (int Status, ApiResponse<object> Body) Map(Exception exception)
    {
        var filter = new GlobalExceptionFilter(NullLogger<GlobalExceptionFilter>.Instance);
        var httpContext = new DefaultHttpContext();
        var actionContext = new ActionContext(httpContext, new RouteData(), new ActionDescriptor());
        var context = new ExceptionContext(actionContext, []) { Exception = exception };

        filter.OnException(context);

        var result = context.Result.Should().BeOfType<ObjectResult>().Subject;
        var body   = result.Value.Should().BeAssignableTo<ApiResponse<object>>().Subject;
        return (result.StatusCode!.Value, body);
    }

    [Fact]
    public void VaultSecretStoreException_MapsTo503_WithSafeErrorCode()
    {
        var (status, body) = Map(new VaultSecretStoreException("Vault read failed (HTTP 403): permission denied"));

        status.Should().Be(StatusCodes.Status503ServiceUnavailable);
        body.Errors.Should().ContainSingle();
        body.Errors![0].Code.Should().Be("SECRET_STORE_UNAVAILABLE");
        body.Errors[0].Message.Should().Be("Connector credential service is temporarily unavailable.");
    }

    [Fact]
    public void CredentialReferenceException_MapsTo409_WithSafeErrorCode()
    {
        var (status, body) = Map(new CredentialReferenceException(
            "Credential reference organization does not match the expected organization."));

        status.Should().Be(StatusCodes.Status409Conflict);
        body.Errors.Should().ContainSingle();
        body.Errors![0].Code.Should().Be("CONNECTOR_CREDENTIAL_CONFIGURATION_INVALID");
        body.Errors[0].Message.Should().Be("Connector credential configuration is invalid.");
    }

    [Fact]
    public void VaultFailure_IsNotMappedToGeneric500()
    {
        var (status, _) = Map(new VaultSecretStoreException("Vault unavailable"));
        status.Should().NotBe(StatusCodes.Status500InternalServerError);
    }

    [Fact]
    public void UnrelatedExceptionMappings_AreUnchanged()
    {
        Map(new ValidationException("bad")).Status.Should().Be(StatusCodes.Status422UnprocessableEntity);
        Map(new ArgumentException("bad")).Status.Should().Be(StatusCodes.Status400BadRequest);
        Map(new UnauthorizedAccessException()).Status.Should().Be(StatusCodes.Status401Unauthorized);
        Map(new KeyNotFoundException("nope")).Status.Should().Be(StatusCodes.Status404NotFound);
        Map(new InvalidOperationException("conflict")).Status.Should().Be(StatusCodes.Status409Conflict);
        Map(new JsonException("bad json")).Status.Should().Be(StatusCodes.Status400BadRequest);
        Map(new NotImplementedException()).Status.Should().Be(StatusCodes.Status501NotImplemented);
        Map(new Exception("boom")).Status.Should().Be(StatusCodes.Status500InternalServerError);
    }

    // ── Redaction: no infrastructure/secret detail reaches the client ─────────

    public static IEnumerable<object[]> LeakyExceptions()
    {
        yield return [new VaultSecretStoreException(
            $"Vault read failed (HTTP 403): permission denied for {SentinelVaultPath} using token {SentinelToken}")];
        yield return [new VaultSecretStoreException($"Vault write failed: secret was {SentinelSecret}")];
        yield return [new VaultSecretStoreException($"connection failed: {SentinelConnString}")];
        yield return [new CredentialReferenceException(
            $"Cannot parse credential reference: {SentinelVaultPath} (aes {SentinelAesKey})")];
    }

    [Theory]
    [MemberData(nameof(LeakyExceptions))]
    public void ClientResponse_NeverContainsSensitiveDetail(Exception exception)
    {
        var (_, body) = Map(exception);
        var serialized = JsonSerializer.Serialize(body);

        serialized.Should().NotContain(SentinelToken,      "a Vault token must never reach the client");
        serialized.Should().NotContain(SentinelSecret,     "a secret value must never reach the client");
        serialized.Should().NotContain(SentinelAesKey,     "the AES key must never reach the client");
        serialized.Should().NotContain(SentinelVaultPath,  "the Vault secret path must never reach the client");
        serialized.Should().NotContain(SentinelDbPassword, "a database password must never reach the client");
        serialized.Should().NotContain("Host=localhost",   "a connection string must never reach the client");
        serialized.Should().NotContain("hvs.",             "no Vault token prefix may appear in a response");
    }

    [Fact]
    public void ClientResponse_DoesNotEchoRawExceptionMessageOrStackTrace()
    {
        var (_, body) = Map(new VaultSecretStoreException($"internal detail {SentinelVaultPath}"));
        var serialized = JsonSerializer.Serialize(body);

        serialized.Should().NotContain("internal detail");
        serialized.Should().NotContain("StackTrace");
        serialized.Should().NotContain("at OrqentraApi.");
    }

    [Fact]
    public void ErrorEnvelope_StillCarriesRequestIdentifier()
    {
        var (_, body) = Map(new VaultSecretStoreException("outage"));
        body.Meta.Should().NotBeNull();
        body.Meta.RequestId.Should().NotBeNullOrWhiteSpace(
            "correlation identifiers must survive the new mappings");
    }

    // ── Bounded Vault request timeout ────────────────────────────────────────

    [Fact]
    public void RequestTimeout_DefaultsToTenSeconds()
    {
        new VaultClientOptions().RequestTimeoutSeconds.Should().Be(10);
        new VaultClientOptions().ResolveRequestTimeout().Should().Be(TimeSpan.FromSeconds(10));
    }

    [Theory]
    [InlineData(0)]      // zero
    [InlineData(-1)]     // negative
    [InlineData(-3600)]  // wildly negative
    [InlineData(121)]    // unreasonably long
    [InlineData(100000)]
    public void RequestTimeout_RejectsInvalidValues(int seconds)
    {
        var options = new VaultClientOptions { RequestTimeoutSeconds = seconds };

        var act = () => options.ResolveRequestTimeout();

        act.Should().Throw<InvalidOperationException>()
            .WithMessage("*Vault:RequestTimeoutSeconds*");
    }

    [Theory]
    [InlineData(1)]
    [InlineData(10)]
    [InlineData(30)]
    [InlineData(120)]
    public void RequestTimeout_AcceptsValuesInApprovedRange(int seconds)
    {
        new VaultClientOptions { RequestTimeoutSeconds = seconds }
            .ResolveRequestTimeout().Should().Be(TimeSpan.FromSeconds(seconds));
    }

    [Fact]
    public void RequestTimeout_BindsFromConfiguration_SupportingEnvironmentOverride()
    {
        // Mirrors the Vault__RequestTimeoutSeconds environment override path.
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Vault:Address"]               = "http://127.0.0.1:8210",
                ["Vault:RequestTimeoutSeconds"] = "7",
            })
            .Build();

        var options = new VaultClientOptions();
        config.GetSection("Vault").Bind(options);

        options.RequestTimeoutSeconds.Should().Be(7);
        options.ResolveRequestTimeout().Should().Be(TimeSpan.FromSeconds(7));
    }

    [Fact]
    public void RequestTimeout_IsNotASecretSetting()
    {
        // Guards intent: the timeout is plain operational configuration and must stay committable.
        new VaultClientOptions().RequestTimeoutSeconds.Should().BePositive();
    }
}
