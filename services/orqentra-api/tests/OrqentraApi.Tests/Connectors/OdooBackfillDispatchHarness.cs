using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using OrqentraApi.Connectors.Framework.Dispatch;

namespace OrqentraApi.Tests.Connectors;

/// <summary>
/// ITEM 11, O3b — THE DISPATCHER ODOO BACKFILL NOW TALKS TO, IN TESTS.
///
/// IT BUILDS THE REAL ONE, DELIBERATELY. Every Backfill suite already owned an
/// <see cref="IHttpClientFactory"/> whose handler recorded or answered the ingest POST, and before O3b
/// those suites exercised Backfill's own HTTP code. Handing that SAME factory to the production
/// <c>ConnectorRawEventDispatcher</c> keeps each suite asserting exactly what it asserted before — what
/// reached ingest, how often, and with what body — while routing it through the boundary that now owns
/// the destination, the deadline, the exact-202 rule and the zero-body-read discipline.
///
/// A HAND-WRITTEN FAKE WOULD HAVE BEEN THE WRONG CHOICE HERE. The whole point of O3b is that Backfill
/// stopped owning delivery semantics; a stub that re-implemented "202 means accepted" would let the two
/// drift apart silently, and the exact-202 and certainty rules would then be asserted against a copy
/// rather than against the thing production runs. Consumer-hardening tests that need a SPECIFIC result
/// shape - including contradictory pairs the public type permits but no factory produces - use
/// <c>ScriptedDispatcher</c> in the O3b suite instead, which is the only place such values exist.
/// </summary>
internal static class OdooBackfillDispatchHarness
{
    /// <summary>
    /// An ingest base that is obviously not a real address. Tests that care about the destination pass
    /// their own sentinel; the rest only need the dispatcher to have a validated one.
    /// </summary>
    internal const string TestIngestBaseUrl = "http://ingest.test.invalid:3001";

    /// <summary>
    /// The production dispatcher over a suite's existing ingest client factory.
    /// <paramref name="deadline"/> is injected only where a suite drives a millisecond bound; production
    /// composition passes nothing and gets <c>ConnectorRawEventDispatcher.DispatchDeadline</c>.
    /// </summary>
    internal static IConnectorRawEventDispatcher Real(
        IHttpClientFactory clients,
        string ingestBaseUrl = TestIngestBaseUrl,
        TimeSpan? deadline = null)
        => new ConnectorRawEventDispatcher(
            clients,
            Options.Create(new ConnectorIngestOptions { IngestBaseUrl = ingestBaseUrl }),
            new TestIngestServiceTokens(),
            NullLogger<ConnectorRawEventDispatcher>.Instance,
            deadline);
}
