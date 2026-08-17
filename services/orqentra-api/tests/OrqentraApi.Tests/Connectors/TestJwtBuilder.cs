using System.Net.Http.Headers;

namespace OrqentraApi.Tests.Connectors;

/// <summary>
/// Builds REAL RS256 tokens for endpoint tests, signed with the test key that
/// <see cref="ApiWebApplicationFactory"/> configures the host to trust.
///
/// <para>
/// This used to emit unsigned <c>alg:none</c> tokens, which worked only because the API ran with
/// a development signature bypass. Batch C2 deleted that bypass, so tests now go through the same
/// signature and issuer validation as production — meaning a regression in that path fails the
/// suite instead of hiding behind a test-only shortcut.
/// </para>
///
/// <para>
/// The private key never leaves the test process, and the API host is given only the public half.
/// </para>
/// </summary>
public static class TestJwtBuilder
{
    public static string CreateToken(string orgId, string role = "admin", string sub = "test-user")
        => ApiWebApplicationFactory.MintToken(org: orgId, role: role, userId: sub);

    public static void SetOrg(HttpClient client, string orgId, string role = "admin")
        => client.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", CreateToken(orgId, role));
}
