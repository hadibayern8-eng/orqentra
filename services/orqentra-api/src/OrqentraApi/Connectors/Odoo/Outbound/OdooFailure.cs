namespace OrqentraApi.Connectors.Odoo.Outbound;

/// <summary>
/// ITEM 11, O2c — WHY AN ODOO OPERATION FAILED, AS A CLOSED SET.
///
/// Every value has a CURRENT PRODUCER in this connector; none was added speculatively. The kind is the
/// classification, and <see cref="OdooFailureMessages"/> is the only thing that turns it into a sentence, so a
/// caller can branch on meaning without a vendor string ever existing to branch on.
///
/// THIS ENUM IS INTERNAL, AND SAYS SO IN THE ACCESSIBILITY RATHER THAN ONLY IN A COMMENT. It is never
/// serialized onto a public DTO, never persisted as a column, and never added to the API contract — O2c
/// changes the CONTENT of existing message fields and nothing else. It is a structured log property and a
/// switch input, and `OrqentraApi` is the only assembly that has any business naming it: the two tools that
/// reference this assembly use `OrqentraApi.Secrets` and `OrqentraApi.Connectors` and nothing from here.
///
/// A NAMESPACE IS NOT AN ACCESSIBILITY BOUNDARY. `Connectors.Odoo` and `Connectors.Odoo.Outbound` are the same
/// assembly, so consumption across them never required `public`.
/// </summary>
internal enum OdooFailureKind
{
    /// <summary>The configured connector's secret is absent from the secret store. Nothing was dialled.</summary>
    CredentialMissing,

    /// <summary>Odoo refused the credentials themselves: wrong database, user or key.</summary>
    AuthenticationRejected,

    /// <summary>Odoo authenticated the user and refused the operation.</summary>
    AccessDenied,

    /// <summary>Odoo authenticated the user and refused to read one model.</summary>
    ModelAccessDenied,

    /// <summary>The model does not exist, is not installed, or exposes no fields.</summary>
    ModelNotAvailable,

    /// <summary>The instance could not be reached: DNS, connect, TLS or the socket.</summary>
    SourceUnreachable,

    /// <summary>Our own O2b deadline for this exchange fired.</summary>
    SourceTimedOut,

    /// <summary>Odoo answered, and refused the request for a reason this connector does not classify further.</summary>
    SourceRequestRefused,

    /// <summary>The answer exceeded the O2b byte ceiling for its category and was not read.</summary>
    ResponseTooLarge,

    /// <summary>The answer was read and could not be interpreted: bad XML, bad JSON, or an unexpected shape.</summary>
    ResponseMalformed,

    /// <summary>The O2a outbound destination policy refused the request before it left the process.</summary>
    DestinationRefused,

    /// <summary>
    /// The platform did not acknowledge the dispatched event. AMBIGUOUS BY CONSTRUCTION — it never asserts the
    /// event was not delivered, because O2b proved a received status cannot prove that.
    /// </summary>
    IngestNotAcknowledged,

    /// <summary>A record could not be turned into an event, so it was not dispatched.</summary>
    MappingFailed,

    /// <summary>Orqentra could not record the model's own position, so the model was stopped.</summary>
    StateWriteFailed,

    /// <summary>Nothing above matched. It reports as a generic failure and never as a specific one.</summary>
    Unclassified,
}

/// <summary>
/// THE ONE CATALOG OF ODOO FAILURE TEXT. Fixed, connector-authored sentences — chosen from a switch, never
/// composed from a value. No URL, host, port, address, database, username, credential reference, vendor prose,
/// exception prose, record datum or internal service name appears in any of them.
///
/// It DELEGATES rather than duplicates: O2b's transport text and O2a's refusal text are already fixed and
/// already correct, and a second sentence for the same fact is how two catalogs start.
///
/// The sentences that name configuration deliberately name the FIELD TYPES ("database, username, and API key")
/// and never their values, because an operator who has to fix a credential needs to know which fields to look
/// at, and knowing that does not require being told what is currently stored in them.
///
/// INTERNAL. The catalog is an implementation detail of this connector, not an API. A test asserts its content
/// by reflection rather than asking it to be visible.
/// </summary>
internal static class OdooFailureMessages
{
    public const string CredentialMissing =
        "Odoo connector credential is missing from the secret store. " +
        "Reconfigure the connector with a valid API key.";

    public const string AuthenticationRejected =
        "Odoo rejected the connector credentials. " +
        "Check the configured database, username, and API key.";

    public const string AccessDenied =
        "The Odoo user does not have permission for this operation.";

    public const string ModelAccessDenied =
        "The Odoo user does not have read permission for this model.";

    public const string ModelNotAvailable =
        "This model is not available in the connected Odoo instance.";

    public const string SourceUnreachable =
        "Odoo could not be reached. Check that the instance is running and reachable.";

    public const string SourceRequestRefused =
        "Odoo refused the request.";

    /// <summary>
    /// NEUTRAL BY REQUIREMENT. A tenant-facing failure must not become an oracle for Orqentra's internal
    /// topology, so it names neither the ingest service, nor the broker, nor the framework, nor any internal
    /// host. It also must not imply proven non-delivery: "did not acknowledge" is the whole of what is known.
    /// </summary>
    public const string IngestNotAcknowledged =
        "The platform did not acknowledge the event.";

    public const string MappingFailed =
        "The record could not be mapped to an event and was not dispatched.";

    public const string StateWriteFailed =
        "The model's source position could not be recorded; the model was stopped.";

    public const string Unclassified =
        "The Odoo operation did not complete.";

    /// <summary>
    /// The only conversion from a kind to a sentence. Exhaustive over the enum: a new kind without a sentence
    /// is a compile-time-visible omission here rather than a silent empty message at a sink.
    /// </summary>
    internal static string For(OdooFailureKind kind) => kind switch
    {
        OdooFailureKind.CredentialMissing      => CredentialMissing,
        OdooFailureKind.AuthenticationRejected => AuthenticationRejected,
        OdooFailureKind.AccessDenied           => AccessDenied,
        OdooFailureKind.ModelAccessDenied      => ModelAccessDenied,
        OdooFailureKind.ModelNotAvailable      => ModelNotAvailable,
        OdooFailureKind.SourceUnreachable      => SourceUnreachable,
        OdooFailureKind.SourceTimedOut         => OdooTransportMessages.SourceTimedOut,
        OdooFailureKind.SourceRequestRefused   => SourceRequestRefused,
        OdooFailureKind.ResponseTooLarge       => OdooTransportMessages.SourceResponseTooLarge,
        OdooFailureKind.ResponseMalformed      => OdooTransportMessages.SourceResponseUnreadable,
        OdooFailureKind.DestinationRefused     => OdooOutboundMessages.NotPermitted,
        OdooFailureKind.IngestNotAcknowledged  => IngestNotAcknowledged,
        OdooFailureKind.MappingFailed          => MappingFailed,
        OdooFailureKind.StateWriteFailed       => StateWriteFailed,
        _                                      => Unclassified,
    };
}

/// <summary>
/// ONE CLASSIFIED ODOO FAILURE: a kind and the fixed sentence that kind means.
///
/// A CLASS, DELIBERATELY NOT A RECORD. A record would hand every caller a <c>with { Message = … }</c> that
/// rewrites the sentence, which is precisely the escape hatch this type exists to remove. The constructor is
/// private and takes no caller-supplied text, so the ONLY strings reachable through
/// <see cref="Message"/> are the ones in <see cref="OdooFailureMessages"/>, <see cref="OdooTransportMessages"/>
/// and <see cref="OdooOutboundMessages"/> — all compile-time constants of this repository.
///
/// IT CARRIES NO DETAIL FIELD. No <c>Details</c> string, no <c>Dictionary&lt;string, object&gt;</c>, no
/// inner exception, no status property. Raw vendor and source detail is read where it arrives, classified in
/// the same expression, and dropped — so there is no field for it to survive in, and "not collected" is a
/// structural property rather than a convention. Values a log line legitimately needs, such as an HTTP status
/// integer, are already in scope at the log call site and are passed there directly.
///
/// INTERNAL, for the same reason as the kind it carries.
/// </summary>
internal sealed class OdooFailure
{
    private OdooFailure(OdooFailureKind kind, string message)
    {
        Kind    = kind;
        Message = message;
    }

    internal OdooFailureKind Kind { get; }

    /// <summary>The fixed sentence. Safe to log, to persist and to show an operator, by construction.</summary>
    internal string Message { get; }

    internal static OdooFailure Of(OdooFailureKind kind) => new(kind, OdooFailureMessages.For(kind));

    /// <summary>
    /// An O2a refusal keeps its own already-fixed sentence, because those six texts are more specific than
    /// "not permitted" and every one of them is already free of host, port, address and target.
    /// </summary>
    internal static OdooFailure Refused(OdooDestinationRefusal refusal) =>
        new(OdooFailureKind.DestinationRefused, OdooOutboundMessages.For(refusal));

    /// <summary>
    /// THE ONE EXCEPTION CLASSIFIER FOR THE ODOO DOMAIN.
    ///
    /// It reads the exception's TYPE and, for our own transport exception, the identity of a message this
    /// repository authored. It never reads, copies or inspects the text of a vendor- or framework-authored
    /// exception — a parser exception is not safe merely because .NET produced it: an
    /// <see cref="System.Xml.XmlException"/> names the construct, line and column of attacker-supplied content,
    /// and an <see cref="System.Text.Json.JsonException"/> can quote the document.
    ///
    /// The ordering matters: both of O2c's specific exception types derive from
    /// <see cref="HttpRequestException"/>, so they are matched before it.
    /// </summary>
    internal static OdooFailure FromException(Exception ex) => ex switch
    {
        OdooOutboundRefusedException refused => Refused(refused.Refusal),
        OdooTransportException transport     => Of(TransportKind(transport.Message)),
        OdooXmlRpcFaultException fault       => Of(KindOf(fault.FaultClass)),
        System.Text.Json.JsonException       => Of(OdooFailureKind.ResponseMalformed),
        System.Xml.XmlException              => Of(OdooFailureKind.ResponseMalformed),
        HttpRequestException                 => Of(OdooFailureKind.SourceUnreachable),
        _                                    => Of(OdooFailureKind.Unclassified),
    };

    /// <summary>An XML-RPC fault class, already stripped of its vendor text by the parser.</summary>
    internal static OdooFailureKind KindOf(OdooXmlRpcFaultClass faultClass) => faultClass switch
    {
        OdooXmlRpcFaultClass.ModelNotFound => OdooFailureKind.ModelNotAvailable,
        OdooXmlRpcFaultClass.AccessDenied  => OdooFailureKind.AccessDenied,
        _                                  => OdooFailureKind.SourceRequestRefused,
    };

    /// <summary>
    /// O2b's transport exception carries one of a closed set of constants this repository owns, so matching on
    /// the string is matching on OUR OWN identity, not on vendor text.
    ///
    /// PRIVATE. It has exactly one caller, three lines above, and a test reaches it the way production does —
    /// through <see cref="FromException"/> over a real <see cref="OdooTransportException"/>. Widening a
    /// production helper to make an assertion easier widens the assembly's API surface for nobody's benefit.
    /// </summary>
    private static OdooFailureKind TransportKind(string message) =>
        message == OdooTransportMessages.SourceResponseTooLarge  ? OdooFailureKind.ResponseTooLarge  :
        message == OdooTransportMessages.SourceResponseUnreadable ? OdooFailureKind.ResponseMalformed :
        message == OdooTransportMessages.IngestTimedOut           ? OdooFailureKind.IngestNotAcknowledged :
        message == OdooTransportMessages.SourceTimedOut           ? OdooFailureKind.SourceTimedOut :
                                                                    OdooFailureKind.Unclassified;
}
