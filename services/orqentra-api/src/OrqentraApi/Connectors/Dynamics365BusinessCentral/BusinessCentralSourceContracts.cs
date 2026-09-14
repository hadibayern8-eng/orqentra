using System.Text;

namespace OrqentraApi.Connectors.Dynamics365BusinessCentral;

/// <summary>
/// An OAuth access token, alive only for the operation that acquired it.
///
/// A STRUCT WITH A REDACTING <c>ToString</c>. A record would print its value the moment anything
/// interpolated it into a log line, an exception or a test assertion message — the leak this whole
/// slice is built to prevent, arriving through the most ordinary code there is.
///
/// There is no cache, no expiry field and no clock: the token is used milliseconds after issue and
/// then discarded, so nothing here needs to reason about lifetime. Two test connections acquire two
/// tokens, which is what the "never cached beyond the current request" rule requires.
/// </summary>
public readonly struct BusinessCentralAccessToken(string value)
{
    public string Value { get; } = value;

    public bool HasValue => !string.IsNullOrEmpty(Value);

    public override string ToString() => "[redacted access token]";
}

/// <summary>
/// What one Microsoft call proved, in the only vocabulary the caller needs: did it work, and what may
/// an operator safely be told.
///
/// The message is ALWAYS a server-authored constant from <see cref="BusinessCentralSourceMessages"/>.
/// Microsoft's own <c>error_description</c>, trace id, correlation id and response body never reach
/// it — Microsoft documents that field as human-readable and explicitly says never to react to it,
/// and it is exactly the kind of remote text that must not enter a health row or an API response.
/// </summary>
public readonly record struct BusinessCentralSourceResult(bool Succeeded, string Message)
{
    public static BusinessCentralSourceResult Ok() => new(true, string.Empty);
    public static BusinessCentralSourceResult Fail(string message) => new(false, message);
}

/// <summary>The token result: a source outcome plus, on success, the operation-local token.</summary>
public readonly record struct BusinessCentralTokenResult(
    BusinessCentralSourceResult Outcome, BusinessCentralAccessToken Token)
{
    public bool Succeeded => Outcome.Succeeded;
    public string Message => Outcome.Message;

    public static BusinessCentralTokenResult Ok(BusinessCentralAccessToken token)
        => new(BusinessCentralSourceResult.Ok(), token);

    public static BusinessCentralTokenResult Fail(string message)
        => new(BusinessCentralSourceResult.Fail(message), default);
}

/// <summary>
/// THE CLOSED SET OF BUSINESS CENTRAL ENTITIES DISCOVERY MAY PROBE — the two S0-approved v1 streams.
///
/// An enum, not a string, so an entity segment can never arrive from a request, a database column, the
/// connector configuration or a persisted snapshot: the only values that exist are the ones declared
/// here, and <see cref="BusinessCentralEndpointPolicy.EntitySourceKey"/> maps each to its fixed path
/// segment. Adding a member is a scope decision, and a structural test pins this exact set.
/// </summary>
public enum BusinessCentralDiscoveryEntity
{
    SalesOrders,
    ItemLedgerEntries,
}

/// <summary>What one entity collection probe established.</summary>
public enum BusinessCentralEntityAccess
{
    /// <summary>HTTP 200, a valid collection, and <c>$select=id</c> accepted.</summary>
    Accessible,

    /// <summary>HTTP 401 or 403 — a durable accessibility fact about this entity.</summary>
    AccessDenied,

    /// <summary>HTTP 404 — the endpoint reported the entity absent.</summary>
    NotAvailable,

    /// <summary>
    /// NOT an entity fact: a transient, protocol or response-contract failure. Discovery as a whole fails
    /// and nothing is persisted, because recording it as "inaccessible" would turn a temporary outage into
    /// durable false configuration information.
    /// </summary>
    Failed,
}

/// <summary>
/// One entity probe's result. <see cref="Message"/> is ALWAYS a constant from
/// <see cref="BusinessCentralSourceMessages"/> or empty — never a vendor body, a vendor error code, a
/// returned id or anything else the response carried.
/// </summary>
public readonly record struct BusinessCentralEntityProbeResult(BusinessCentralEntityAccess Access, string Message)
{
    public static BusinessCentralEntityProbeResult Accessible()
        => new(BusinessCentralEntityAccess.Accessible, string.Empty);

    public static BusinessCentralEntityProbeResult AccessDenied()
        => new(BusinessCentralEntityAccess.AccessDenied, BusinessCentralSourceMessages.EntityAccessDenied);

    public static BusinessCentralEntityProbeResult NotAvailable()
        => new(BusinessCentralEntityAccess.NotAvailable, BusinessCentralSourceMessages.EntityNotAvailable);

    public static BusinessCentralEntityProbeResult Fail(string message)
        => new(BusinessCentralEntityAccess.Failed, message);
}

/// <summary>
/// Business Central discovery's request: it has no inputs. Discovery always probes the closed entity set
/// against the already-approved configuration, and the configuration's sync toggles deliberately do not
/// narrow it — they select what S5 will sync, not what the source exposes.
/// </summary>
public readonly record struct BusinessCentralDiscoveryRequest;

/// <summary>
/// Every operator-facing sentence this connector can produce. FIXED SERVER-AUTHORED TEXT.
///
/// They are constants so that a test can assert the exact string a caller receives, and so that no
/// code path can be tempted to interpolate a vendor message, a URL, an id or a credential into one.
/// They are persisted verbatim into <c>last_error</c>, so they must stay safe to display.
/// </summary>
public static class BusinessCentralSourceMessages
{
    public const string MissingClientSecret =
        "The Business Central client secret is missing from the secret store. " +
        "Reconfigure the connector with a valid client secret.";

    public const string CredentialsRejected =
        "Microsoft Entra rejected the connector's client credentials.";

    public const string ApplicationNotAuthorized =
        "The app registration is not authorized in this Microsoft Entra tenant.";

    public const string TokenRequestRefused =
        "Microsoft Entra refused the token request for this connector's configuration.";

    public const string IdentityUnavailable =
        "Microsoft Entra is unavailable or is throttling requests. Try again shortly.";

    public const string IdentityTimedOut =
        "The Microsoft Entra token request timed out.";

    public const string TokenResponseInvalid =
        "The Microsoft Entra token response could not be interpreted.";

    /// <summary>
    /// The diagnosis Microsoft's own documentation makes unavoidable: a token can be issued
    /// correctly and Business Central still refuse the call, because the app must ALSO be registered
    /// on the Business Central "Microsoft Entra applications" page with State = Enabled and permission
    /// sets assigned. Saying so turns an opaque 401 into an actionable instruction.
    /// </summary>
    public const string BusinessCentralRefused =
        "Business Central refused the request. Confirm the app registration is enabled in Business " +
        "Central with the required permission sets assigned.";

    public const string CompanyNotResolved =
        "Business Central could not resolve the configured environment or company.";

    public const string BusinessCentralUnavailable =
        "Business Central is temporarily unavailable or is throttling requests. Try again shortly.";

    public const string BusinessCentralTimedOut =
        "The Business Central request timed out.";

    public const string BusinessCentralResponseInvalid =
        "The Business Central response could not be interpreted.";

    public const string UnexpectedRedirect =
        "Business Central returned an unexpected redirect, which this connector does not follow.";

    public const string Connected =
        "Connected to Business Central and resolved the configured company.";

    // ── Discovery (S4) ────────────────────────────────────────────────────────

    /// <summary>
    /// A 401 or 403 on ONE entity collection after the same token read the company. Deliberately does
    /// not name a root cause: Microsoft documents several ways an authenticated application can be
    /// refused a resource, so claiming a missing permission set would be a guess presented as a fact.
    /// </summary>
    public const string EntityAccessDenied =
        "Business Central refused access to this entity. Check the app's Business Central permissions " +
        "and access policies.";

    /// <summary>A 404 on ONE entity collection after the same token resolved the company.</summary>
    public const string EntityNotAvailable =
        "Business Central does not expose this entity in the configured environment.";

    public const string DiscoveryCompleted =
        "Discovered entity accessibility for the configured Business Central company.";

    // ── Sync (S5) ─────────────────────────────────────────────────────────────

    /// <summary>
    /// A returned record lacked a usable <c>id</c> or <c>lastModifiedDateTime</c>. Those two fields ARE
    /// the cursor and the idempotency key, so this invalidates the algorithm rather than one record: the
    /// stream stops and the checkpoint does not move past it.
    /// </summary>
    public const string SourceRecordIdentityInvalid =
        "Business Central returned a record without a usable id or modification timestamp.";

    /// <summary>A row outside the operation's own bounded window — the extraction boundary was violated.</summary>
    public const string SourceRecordOutsideWindow =
        "Business Central returned a record outside the requested modification window.";

    /// <summary>
    /// The response contradicted the ordering the checkpoint algorithm depends on. Trusting it would
    /// mean advancing a watermark past records that had not been seen.
    /// </summary>
    public const string SourceOrderViolated =
        "Business Central returned records out of the requested modification order.";

    /// <summary>A continuation link that failed the connector's origin, path or query policy.</summary>
    public const string ContinuationRefused =
        "Business Central returned a continuation link this connector will not follow.";

    public const string PageLimitReached =
        "Business Central returned more pages than one sync may follow. The next sync continues.";

    public const string OperationBudgetExhausted =
        "The sync reached its time budget before completing. The next sync continues from the checkpoint.";

    /// <summary>A selected business value arrived unusable and was recorded as absent. Never echoes it.</summary>
    public const string DegradedSourceValues =
        "Some optional Business Central values could not be interpreted and were recorded as absent.";

    public const string SyncCompleted = "Synchronized the configured Business Central streams.";

    public const string SyncNoStreamsEnabled =
        "No Business Central sync stream is enabled for this connector.";

    /// <summary>A stream ended because another run owns records it would have dispatched.</summary>
    public const string StreamContended =
        "Another sync is currently dispatching records for this stream. The next sync continues.";

    /// <summary>The checkpoint moved under this run — a concurrent sync won the compare-and-set.</summary>
    public const string CheckpointContended =
        "Another sync advanced this stream's checkpoint first. Nothing was overwritten.";

    // ── Verification warnings, Business Central's own copies ──────────────────
    // Deliberately local rather than shared with Odoo: see the adapter's projection note.

    public const string VerificationStaleWarning =
        "The connection test succeeded, but the configuration changed while the test was running, " +
        "so this result does not certify the current configuration. Test again.";

    public const string VerificationBlockedWarning =
        "The connection test succeeded, but a credential change is in progress, so this result does " +
        "not certify the configuration. Test again once it completes.";

    public const string VerificationConnectorMissingWarning =
        "The connection test succeeded, but the connector was not available when the result was " +
        "recorded, so nothing was certified.";
}

/// <summary>
/// The single per-operation deadline for one vendor exchange — headers AND body.
///
/// WHY THIS EXISTS RATHER THAN HttpClient.Timeout. Both clients send with
/// <c>HttpCompletionOption.ResponseHeadersRead</c>, and under that option HttpClient's own timeout
/// stops once the response HEADERS arrive: a server that answers promptly and then stalls the body
/// would hold an interactive request open indefinitely. A linked CancellationTokenSource covers the
/// send, the header wait and every byte of the body read, which is the deadline the operator actually
/// expects.
///
/// ONE TIMER, NOT TWO. The named clients are registered with an INFINITE HttpClient.Timeout on
/// purpose: two independent timers would race to classify the same stall, and one of them would not
/// know whether the caller had cancelled.
///
/// Injected rather than hard-coded so tests can use millisecond values and still exercise the real
/// production path — the deadline behaviour is proven, not simulated.
/// </summary>
public sealed record BusinessCentralHttpDeadlines(TimeSpan Token, TimeSpan Api)
{
    /// <summary>
    /// One SYNC page request — headers and body. Longer than the interactive probes because a page
    /// carries up to 200 business records, and still far inside Business Central's own documented
    /// server-side operation limits, which the connector must never rely on as its own timeout.
    /// </summary>
    public TimeSpan SyncPage { get; init; } = TimeSpan.FromSeconds(60);

    /// <summary>Production values: 10s for the token exchange, 15s for the company probe, 60s per sync page.</summary>
    public static BusinessCentralHttpDeadlines Default { get; } =
        new(TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(15));
}

/// <summary>
/// Bounded reading of a VENDOR-CONTROLLED response body.
///
/// A remote peer decides how many bytes it sends, so <c>ReadAsStringAsync</c> on a response nobody
/// capped is an unbounded allocation driven by someone else — the pattern the Odoo client still uses
/// and which this connector deliberately does not inherit.
///
/// THIS IS THE SIZE AUTHORITY. <c>HttpClient.MaxResponseContentBufferSize</c> is NOT: it bounds the
/// buffering HttpClient itself performs under <c>ResponseContentRead</c>, and these clients stream
/// under <c>ResponseHeadersRead</c>, so it would never see a byte of this body. It is therefore not
/// set on either named client, so nothing can imply a protection that does not apply.
///
/// Two bounds, and the second is the one that matters: a DECLARED Content-Length over the limit is
/// refused before a byte is read, and the stream itself is read into a buffer of exactly limit+1 so a
/// chunked response, or one that simply lies about its length, is caught by what actually arrives.
/// Exactly <c>limit</c> bytes is ACCEPTED; one more is refused.
///
/// The caller passes its OPERATION DEADLINE token here, so a stalled body is bounded by the same
/// clock as the request that started it.
/// </summary>
public static class BusinessCentralResponseReader
{
    /// <summary>Returns the body, or null when it exceeds <paramref name="maxBytes"/>.</summary>
    public static async Task<string?> ReadBoundedAsync(
        HttpResponseMessage response, int maxBytes, CancellationToken ct)
    {
        if (response.Content.Headers.ContentLength is { } declared && declared > maxBytes) return null;

        await using var stream = await response.Content.ReadAsStreamAsync(ct);

        var buffer = new byte[maxBytes + 1];
        var total = 0;

        while (total < buffer.Length)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(total, buffer.Length - total), ct);
            if (read == 0) break;
            total += read;
        }

        return total > maxBytes ? null : Encoding.UTF8.GetString(buffer, 0, total);
    }
}
