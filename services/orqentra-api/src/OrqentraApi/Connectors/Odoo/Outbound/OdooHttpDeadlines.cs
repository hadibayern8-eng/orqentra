using OrqentraApi.Connectors.Framework.Dispatch;

namespace OrqentraApi.Connectors.Odoo.Outbound;

/// <summary>
/// ITEM 11, O2b — HOW LONG ONE ODOO EXCHANGE MAY TAKE.
///
/// ONE TIMER PER EXCHANGE, AND IT IS NOT HttpClient.Timeout. Both Odoo clients stream with
/// <c>ResponseHeadersRead</c>, and that was measured on this runtime: with a 2-second HttpClient timeout a
/// response whose headers arrive promptly and whose body then stalls was STILL being read 12 seconds later.
/// HttpClient's timeout stops governing at the headers, so every exchange links its own
/// <see cref="System.Threading.CancellationTokenSource"/> to the caller's token and cancels it after the value
/// below — covering DNS, connect, TLS, send, headers and every byte of the body. The named clients are therefore
/// registered with an INFINITE HttpClient.Timeout: two timers would race to classify the same stall.
///
/// NOT OPERATOR-CONFIGURABLE. These are security and availability ceilings, not tuning knobs: nothing binds them
/// from appsettings, environment variables, tenant configuration or a connector row. They are injected only so a
/// test can use millisecond values and still exercise the real production path.
///
/// AN ENCLOSING BUDGET ALWAYS WINS. Where an operation budget exists — O1's 10-minute model budget, Discovery's
/// 5-minute operation budget — the caller passes a token already cancelling at its remaining time, and this
/// deadline links to it. The effective bound is min(category deadline, remaining budget) by construction, and
/// the two reasons stay distinguishable because they are different tokens.
/// </summary>
public sealed record OdooHttpDeadlines(
    TimeSpan Auth,
    TimeSpan Metadata,
    TimeSpan DataPage,
    TimeSpan DiscoveryOperation)
{
    /// <summary>
    /// Production values. Auth is one small round trip; metadata is a <c>fields_get</c>; a data page carries 200
    /// records and may come from a slow self-hosted instance; the discovery operation covers a 46-model catalog
    /// end to end.
    ///
    /// THESE ARE SOURCE-SIDE BOUNDS ONLY (Item 11, O4). The <c>Ingest</c> member is gone: every reachable Odoo
    /// dispatch goes through <see cref="ConnectorRawEventDispatcher"/>, which owns its own deadline, and the
    /// dead legacy client this value used to bound was retired with it.
    /// </summary>
    public static OdooHttpDeadlines Default { get; } = new(
        Auth:               TimeSpan.FromSeconds(15),
        Metadata:           TimeSpan.FromSeconds(30),
        DataPage:           TimeSpan.FromSeconds(60),
        DiscoveryOperation: TimeSpan.FromMinutes(5));
}
