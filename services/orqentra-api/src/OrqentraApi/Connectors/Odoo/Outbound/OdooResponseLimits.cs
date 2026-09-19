namespace OrqentraApi.Connectors.Odoo.Outbound;

/// <summary>
/// ITEM 11, O2b — HOW MANY BYTES AN ODOO RESPONSE MAY SPEND.
///
/// An external peer decides how much it sends, so a body is bounded BEFORE it is materialised: a declared
/// over-limit <c>Content-Length</c> is refused without reading a byte, and the stream itself is read into at most
/// limit + 1 bytes so a chunked response that declares no length is caught by what actually arrives. Exactly the
/// limit is accepted; one byte more is not.
///
/// THE CAPS ARE AGAINST RECEIVED BODY BYTES, with automatic decompression deliberately off (O2b adds no content
/// negotiation), so the number here is the number that arrives on the wire.
///
/// NOT OPERATOR-CONFIGURABLE, for the same reason as <see cref="OdooHttpDeadlines"/>: a ceiling somebody can
/// raise from configuration is not a ceiling. Injected only so a test can use byte-sized values.
/// </summary>
public sealed record OdooResponseLimits(int Auth, int Metadata, int DataPage, int IngestFailure)
{
    /// <summary>
    /// Production values. Authentication answers are a few hundred bytes; <c>fields_get</c> metadata for one
    /// heavily customised model is tens to hundreds of KiB; a 200-row projected page is the only body that
    /// legitimately carries business records; an ingest failure body is Orqentra's own short error.
    /// </summary>
    public static OdooResponseLimits Default { get; } = new(
        Auth:          256 * 1024,
        Metadata:        4 * 1024 * 1024,
        DataPage:        8 * 1024 * 1024,
        IngestFailure:  64 * 1024);
}
