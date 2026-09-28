using System.Collections.Concurrent;
using OrqentraApi.Connectors.Framework.Dispatch.IngestAuthentication;

namespace OrqentraApi.Tests.Connectors;

/// <summary>
/// ITEM 12, S5a — a token provider for tests whose subject is NOT authentication.
///
/// The dispatcher now obtains a service token before every send. Suites that prove dispatch classification,
/// Odoo claim ownership or Business Central convergence use this to grant a fixed, obviously-fake token for
/// whatever organization they dispatch for, so they keep proving exactly what they proved before. The real
/// provider — canonical-organization refusal, cache, back-off — is proved in
/// <c>Connectors/IngestAuthentication</c>, and the real chain end to end by the S5a harness.
/// </summary>
internal sealed class TestIngestServiceTokens : IIngestServiceTokenProvider
{
    public const string Token = "eyJhbGciOiJSUzI1NiJ9.dGVzdC1vbmx5LXRva2Vu.dGVzdC1zaWduYXR1cmU";

    public ConcurrentQueue<string> Organizations { get; } = new();

    public Task<IngestServiceTokenResult> GetAsync(string organizationId, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        Organizations.Enqueue(organizationId);
        return Task.FromResult(IngestServiceTokenResult.Acquired(
            new IngestServiceToken(Token, organizationId, DateTimeOffset.MaxValue)));
    }
}
