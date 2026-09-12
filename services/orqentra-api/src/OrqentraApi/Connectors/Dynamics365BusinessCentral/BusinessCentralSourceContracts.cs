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
    /// <summary>Production values: 10s for the token exchange, 15s for the company probe.</summary>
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
