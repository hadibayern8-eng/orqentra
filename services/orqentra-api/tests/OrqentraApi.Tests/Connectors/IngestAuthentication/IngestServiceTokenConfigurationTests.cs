using System.Net;
using System.Text.Json;
using FluentAssertions;
using Microsoft.Extensions.Options;
using OrqentraApi.Connectors.Framework.Dispatch.IngestAuthentication;

namespace OrqentraApi.Tests.Connectors.IngestAuthentication;

/// <summary>
/// ITEM 12, S4 — the canonical organization rule, the internal IAM destination rule (frozen D4), the options
/// contract (D3) and the token wrapper's redaction.
/// </summary>
public sealed class IngestServiceTokenConfigurationTests
{
    // ── Canonical organization ────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData("5b1d4a8e-2f6c-4d3a-9e7b-1c2d3e4f5a6b")]
    [InlineData("00000000-0000-0000-0000-000000000001")]
    public void CanonicalLowercaseD_IsAccepted(string value)
        => CanonicalOrganizationId.IsCanonical(value).Should().BeTrue();

    [Theory]
    [InlineData("5B1D4A8E-2F6C-4D3A-9E7B-1C2D3E4F5A6B")]
    [InlineData("5b1d4a8e-2f6c-4d3a-9e7b-1C2d3e4f5a6b")]
    [InlineData("{5b1d4a8e-2f6c-4d3a-9e7b-1c2d3e4f5a6b}")]
    [InlineData("(5b1d4a8e-2f6c-4d3a-9e7b-1c2d3e4f5a6b)")]
    [InlineData("5b1d4a8e2f6c4d3a9e7b1c2d3e4f5a6b")]
    [InlineData(" 5b1d4a8e-2f6c-4d3a-9e7b-1c2d3e4f5a6b")]
    [InlineData("5b1d4a8e-2f6c-4d3a-9e7b-1c2d3e4f5a6b ")]
    [InlineData("5b1d4a8e-2f6c-4d3a-9e7b-1c2d3e4f5a6b\n")]
    [InlineData("5b1d4a8e-2f6c-4d3a-9e7b-1c2d3e4f5a6")]
    [InlineData("5b1d4a8e-2f6c-4d3a-9e7b-1c2d3e4f5a6g")]
    [InlineData("not-a-uuid")]
    [InlineData("")]
    [InlineData(null)]
    public void AnyNonCanonicalRepresentation_IsRefused(string? value)
        => CanonicalOrganizationId.IsCanonical(value).Should().BeFalse();

    // ── Destination ───────────────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData("https://iam.orqentra.example", "https://iam.orqentra.example/v1/auth/service-token")]
    [InlineData("https://iam.orqentra.example/", "https://iam.orqentra.example/v1/auth/service-token")]
    [InlineData("https://iam.orqentra.example:8443", "https://iam.orqentra.example:8443/v1/auth/service-token")]
    [InlineData("http://127.0.0.1:3101", "http://127.0.0.1:3101/v1/auth/service-token")]
    [InlineData("http://localhost:3101", "http://localhost:3101/v1/auth/service-token")]
    [InlineData("http://[::1]:3101", "http://[::1]:3101/v1/auth/service-token")]
    [InlineData("http://orqentra-iam.orqentra-prod.svc.cluster.local",
        "http://orqentra-iam.orqentra-prod.svc.cluster.local/v1/auth/service-token")]
    [InlineData("http://orqentra-iam.staging-2.svc.cluster.local:3000",
        "http://orqentra-iam.staging-2.svc.cluster.local:3000/v1/auth/service-token")]
    public void ApprovedDestinations_ResolveToTheOneEndpoint(string baseUrl, string expected)
        => IamServiceTokenDestination.TryResolveEndpoint(baseUrl)!.ToString().Should().Be(expected);

    [Theory]
    [InlineData("http://iam.orqentra.example")]                               // arbitrary plain HTTP
    [InlineData("http://10.0.0.5:3101")]                                      // private address, plain HTTP
    [InlineData("http://orqentra-ingest.orqentra-prod.svc.cluster.local")]    // sibling k8s service
    [InlineData("http://orqentra-api.orqentra-prod.svc.cluster.local")]       // sibling k8s service
    [InlineData("http://evil.orqentra-iam.orqentra-prod.svc.cluster.local")]  // prefix
    [InlineData("http://orqentra-iam.orqentra-prod.svc.cluster.local.evil.example")]
    [InlineData("http://orqentra-iam.svc.cluster.local")]                     // no namespace
    [InlineData("http://orqentra-iam.a.b.svc.cluster.local")]                 // two labels
    [InlineData("http://orqentra-iam.-bad.svc.cluster.local")]                // invalid label
    [InlineData("http://orqentra-iam.orqentra-prod.svc.cluster.local.")]      // trailing dot
    [InlineData("https://user:pass@iam.orqentra.example")]                    // userinfo
    [InlineData("https://iam.orqentra.example/?next=x")]                      // query
    [InlineData("https://iam.orqentra.example/#frag")]                        // fragment
    [InlineData("https://iam.orqentra.example/v1")]                           // own path
    [InlineData("https://iam.orqentra.example/a/../")]                        // dot-segments
    [InlineData("https://iam.orqentra.example/%2e%2e/")]                      // encoded
    [InlineData("https://iam.orqentra.example\\evil")]                        // backslash
    [InlineData("ftp://iam.orqentra.example")]
    [InlineData("iam.orqentra.example")]                                      // relative
    [InlineData(" https://iam.orqentra.example")]                             // untrimmed
    [InlineData("")]
    [InlineData(null)]
    public void EveryOtherShape_IsRefused(string? baseUrl)
        => IamServiceTokenDestination.TryResolveEndpoint(baseUrl).Should().BeNull();

    [Fact]
    public void TheEndpointPath_IsExactlyTheIamServiceTokenRoute()
        => IamServiceTokenDestination.EndpointPath.Should().Be("/v1/auth/service-token");

    // ── Options ───────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void ValidOptions_PassValidation()
        => new IamServiceTokenOptionsValidator().Validate(null, S4.Options()).Succeeded.Should().BeTrue();

    [Theory]
    [InlineData(null, S4.ClientId, S4.SecretCanary)]
    [InlineData("http://iam.orqentra.example", S4.ClientId, S4.SecretCanary)]
    [InlineData("http://127.0.0.1:3101", null, S4.SecretCanary)]
    [InlineData("http://127.0.0.1:3101", " padded", S4.SecretCanary)]
    [InlineData("http://127.0.0.1:3101", S4.ClientId, null)]
    [InlineData("http://127.0.0.1:3101", S4.ClientId, "too-short")]
    public void InvalidOptions_FailValidation_WithoutEchoingTheSecret(string? baseUrl, string? clientId, string? secret)
    {
        var result = new IamServiceTokenOptionsValidator().Validate(
            null, new IamServiceTokenOptions { BaseUrl = baseUrl, ClientId = clientId, ClientSecret = secret });

        result.Failed.Should().BeTrue();
        result.FailureMessage.Should().NotContain(S4.SecretCanary);
    }

    [Fact]
    public void Options_NeverFormatTheSecret()
    {
        var options = S4.Options();

        options.ToString().Should().NotContain(S4.SecretCanary).And.NotContain(S4.ClientId);
        $"{options}".Should().NotContain(S4.SecretCanary);
        typeof(IamServiceTokenOptions).IsClass.Should().BeTrue();
        typeof(IamServiceTokenOptions).GetMethod("<Clone>$").Should().BeNull("a record would generate a printing ToString");
    }

    // ── Token wrapper ─────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void TheToken_ExposesNoRawValue_AndPrintsNothing()
    {
        var token = new IngestServiceToken(S4.Jws(), S4.OrgA, DateTimeOffset.UnixEpoch.AddHours(1));

        token.ToString().Should().Be("IngestServiceToken [redacted]");
        $"{token}".Should().NotContain(S4.TokenCanary);
        JsonSerializer.Serialize(token).Should().NotContain(S4.TokenCanary);
        IngestServiceTokenResult.Acquired(token).ToString().Should().NotContain(S4.TokenCanary);

        typeof(IngestServiceToken).GetProperties()
            .Select(p => p.Name).Should().BeEquivalentTo(["OrganizationId", "ExpiresAt"]);
        typeof(IngestServiceToken).GetCustomAttributesData()
            .Should().Contain(a => a.AttributeType == typeof(System.Diagnostics.DebuggerDisplayAttribute));
    }

    [Fact]
    public void TheToken_IsUsableOnlyAsABearerHeader()
    {
        var token = new IngestServiceToken(S4.Jws(), S4.OrgA, DateTimeOffset.UnixEpoch);
        using var request = new HttpRequestMessage(HttpMethod.Post, "http://127.0.0.1/");

        token.ApplyTo(request.Headers);

        request.Headers.Authorization!.Scheme.Should().Be("Bearer");
        request.Headers.Authorization.Parameter.Should().Be(S4.Jws());
    }

    [Fact]
    public void TheS5Mapping_IsPinned_TransientVersusEverythingElse()
    {
        var transient = new[]
        {
            IngestServiceTokenFailure.Transport, IngestServiceTokenFailure.Timeout,
            IngestServiceTokenFailure.RateLimited, IngestServiceTokenFailure.Unavailable,
        };
        foreach (var kind in Enum.GetValues<IngestServiceTokenFailure>())
            IngestServiceTokenFailures.IsTransient(kind).Should().Be(transient.Contains(kind), kind.ToString());

        Enum.GetValues<IngestServiceTokenFailure>().Where(IngestServiceTokenFailures.IsCredentialClass)
            .Should().BeEquivalentTo([IngestServiceTokenFailure.CredentialsRejected, IngestServiceTokenFailure.Forbidden]);
    }
}
