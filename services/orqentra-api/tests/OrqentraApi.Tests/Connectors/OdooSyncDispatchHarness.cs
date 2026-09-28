using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using OrqentraApi.Connectors.Framework.Dispatch;

namespace OrqentraApi.Tests.Connectors;

/// <summary>
/// ITEM 11, O3c — THE DISPATCHER ODOO SYNC NOW TALKS TO, IN TESTS.
///
/// IT BUILDS THE REAL ONE, DELIBERATELY. Every Sync suite already owned an <see cref="IHttpClientFactory"/>
/// whose handler recorded or answered the ingest POST, and before O3c those suites exercised the
/// orchestrator's own HTTP code. Handing that SAME factory to the production
/// <c>ConnectorRawEventDispatcher</c> keeps each suite asserting exactly what it asserted before — what
/// reached ingest, how often, and with what body — while routing it through the boundary that now owns the
/// destination, the deadline, the exact-202 rule and the zero-body-read discipline.
///
/// A HAND-WRITTEN FAKE WOULD HAVE BEEN THE WRONG CHOICE HERE. The whole point of O3c is that the sync
/// orchestrator stopped owning delivery semantics; a stub that re-implemented "202 means accepted" would let
/// the two drift apart silently, and the exact-202 and certainty rules would then be asserted against a copy
/// rather than against the thing production runs. Consumer-hardening tests that need a SPECIFIC result
/// shape — including the contradictory pairs the public type permits but no factory produces — use the
/// scripted dispatcher in the O3c convergence suite instead, which is the only place such values exist.
///
/// WHY THIS IS NOT <c>OdooBackfillDispatchHarness</c>. The two are deliberately separate files. O3b's harness
/// documents a Backfill claim model that is NOT Sync's — dispatch-first, no prior claim — and O3c's fence is
/// that the just-closed O3b path is not reopened. Sharing one harness would have meant editing an O3b test
/// file to generalise wording, for no behavioural gain.
/// </summary>
internal static class OdooSyncDispatchHarness
{
    /// <summary>
    /// An ingest base that is obviously not a real address. Sync suites that previously passed
    /// <c>"http://ingest.invalid"</c> as the orchestrator's <c>ingestBaseUrl</c> now give it to the dispatcher
    /// instead, so the destination stays exactly as unreachable as it was.
    /// </summary>
    internal const string TestIngestBaseUrl = "http://ingest.invalid";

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
