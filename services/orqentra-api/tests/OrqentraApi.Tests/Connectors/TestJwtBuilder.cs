using System.Net.Http.Headers;
using System.Text;

namespace OrqentraApi.Tests.Connectors;

/// <summary>
/// Builds minimal unsigned JWTs for Development-mode tests.
/// The app's Development JWT placeholder (SignatureValidator) accepts any well-formed token.
/// These tokens must NEVER be used outside of test environments.
/// </summary>
public static class TestJwtBuilder
{
    public static string CreateToken(string orgId, string role = "admin", string sub = "test-user")
    {
        var header  = Base64UrlEncode("""{"alg":"none","typ":"JWT"}""");
        var payload = Base64UrlEncode(
            $"{{\"sub\":\"{sub}\",\"org\":\"{orgId}\",\"role\":\"{role}\",\"iat\":1000,\"exp\":9999999999}}");
        return $"{header}.{payload}.";
    }

    public static void SetOrg(HttpClient client, string orgId, string role = "admin")
        => client.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", CreateToken(orgId, role));

    private static string Base64UrlEncode(string input)
        => Convert.ToBase64String(Encoding.UTF8.GetBytes(input))
            .Replace('+', '-').Replace('/', '_').TrimEnd('=');
}
