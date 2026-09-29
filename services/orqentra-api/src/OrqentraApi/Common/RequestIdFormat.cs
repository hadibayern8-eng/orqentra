using System.Text.RegularExpressions;

namespace OrqentraApi.Common;

/// <summary>
/// THE ONE CANONICAL REQUEST-ID FORMAT for this service: a bounded, opaque, ASCII token.
///
/// A request id is TRACING METADATA ONLY. It never authenticates, authorizes, names a tenant, a connector,
/// an event or an idempotency identity — it only lets one operation be followed through the logs and the
/// pipeline. See <c>contracts/kafka-message-headers.md</c>.
///
/// WHY THIS SHAPE. UUIDs, <c>req_&lt;uuid&gt;</c> and opaque client trace ids such as <c>my-trace-id-123</c> are
/// all accepted, so the public contract did not narrow to UUID-only. Whitespace, commas and tabs are excluded,
/// so two duplicate header values joined by a proxy (<c>"A, B"</c>) can never pass as one id; non-ASCII is
/// excluded, so the value survives every header and log encoding unchanged; 128 bounds what a caller can push
/// into a Kafka header, a log line or an audit row.
///
/// A VALID VALUE IS NEVER REWRITTEN — no trimming, no case folding. An invalid one is REPLACED by the caller of
/// this type, never rejected: a tracing defect must not fail a request or permanently fail a source event.
///
/// THE SAME RULE, CHARACTER FOR CHARACTER, lives in <c>services/orqentra-ingest/src/events/request-id.ts</c>;
/// a structural test pins the two together.
/// </summary>
public static class RequestIdFormat
{
    /// <summary>The canonical pattern, exactly as written in the contracts.</summary>
    public const string Pattern = "^[A-Za-z0-9._:-]{1,128}$";

    // No IgnoreCase: the class is spelled out, so matching never depends on a culture. In .NET "$" also
    // matches before a trailing "\n", so the end is re-anchored with \z — "abc\n" is not canonical.
    private static readonly Regex Canonical = new(
        Pattern[..^1] + @"\z", RegexOptions.CultureInvariant);

    /// <summary>True only for a value that is already canonical; it is then used verbatim.</summary>
    public static bool IsValid(string? value) => value is not null && Canonical.IsMatch(value);

    /// <summary>A new canonical id for a request that did not bring a valid one.</summary>
    public static string Mint() => Guid.NewGuid().ToString();
}
