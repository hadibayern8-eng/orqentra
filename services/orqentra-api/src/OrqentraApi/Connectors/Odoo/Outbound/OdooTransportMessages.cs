namespace OrqentraApi.Connectors.Odoo.Outbound;

/// <summary>
/// ITEM 11, O2b — THE FIXED TEXT O2b ITSELF INTRODUCES.
///
/// A closed set, chosen from a switch, never composed from a value: no URL, host, port, address, vendor body,
/// exception text or credential appears in any of them.
///
/// O2c COMPLETED THE CLEANUP THESE ANTICIPATED and adopted them: the internal failure catalog delegates here
/// rather than authoring a second sentence for the same fact, and the internal transport classifier maps each
/// constant below to a failure kind. O2c also rewrote the
/// dispatch text: naming "ingest" told a tenant which internal service answered, which is an internal-topology
/// disclosure, so the dispatch sentences are now neutral. The constant NAMES stay — they are internal.
/// </summary>
public static class OdooTransportMessages
{
    public const string SourceTimedOut =
        "The Odoo request timed out.";

    public const string SourceResponseTooLarge =
        "The Odoo response exceeded the size this connector will read.";

    public const string SourceResponseUnreadable =
        "The Odoo response could not be read.";

    /// <summary>
    /// A dispatch deadline fired. It is AMBIGUOUS — O2b proved a timeout does not prove non-delivery — so the
    /// sentence says only that no acknowledgement arrived, and it names no internal service.
    /// </summary>
    public const string IngestTimedOut =
        "The platform did not acknowledge the event within the dispatch deadline.";

    /// <summary>Discovery ran out of its own operation budget. It is not a statement about Odoo.</summary>
    public const string DiscoveryBudgetExhausted =
        "Discovery stopped at its time budget; some models were not checked.";
}

/// <summary>
/// A transport bound ended one exchange. It derives from <see cref="HttpRequestException"/> so the existing Odoo
/// clients classify it exactly as they classify an unreachable source, and its message is one of the fixed
/// strings above.
/// </summary>
public sealed class OdooTransportException(string message) : HttpRequestException(message);
