namespace OrqentraApi.Connectors.Odoo.Outbound;

/// <summary>
/// ITEM 11, O2b — THE FIXED TEXT O2b ITSELF INTRODUCES.
///
/// A closed set, chosen from a switch, never composed from a value: no URL, host, port, address, vendor body,
/// exception text or credential appears in any of them. The BROADER error-surface cleanup — the URL-bearing
/// diagnostic and the raw <c>ex.Message</c> paths that predate this slice — stays O2c's work; O2b only promises
/// that what O2b adds leaks nothing.
/// </summary>
public static class OdooTransportMessages
{
    public const string SourceTimedOut =
        "The Odoo request timed out.";

    public const string SourceResponseTooLarge =
        "The Odoo response exceeded the size this connector will read.";

    public const string SourceResponseUnreadable =
        "The Odoo response could not be read.";

    public const string IngestTimedOut =
        "Dispatching the record to ingest timed out.";

    public const string IngestResponseTooLarge =
        "The ingest response exceeded the size this connector will read.";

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
