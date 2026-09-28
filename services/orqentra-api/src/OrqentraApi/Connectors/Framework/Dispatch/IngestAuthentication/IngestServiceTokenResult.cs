namespace OrqentraApi.Connectors.Framework.Dispatch.IngestAuthentication;

/// <summary>
/// ITEM 12, S4 — WHY A SERVICE TOKEN COULD NOT BE ACQUIRED. A CLOSED, INTERNAL classification.
///
/// It carries no HTTP body, no exception, no URI and no credential. It is NOT a
/// <see cref="ConnectorDispatchResult"/>: S4 does not map it, and nothing here can represent acceptance.
/// S5 maps it, before any ingest send, per <see cref="IngestServiceTokenFailures.IsTransient"/>:
/// transient kinds → <c>TransientFailed + DefinitelyNotSent</c>; every other kind → a protocol/configuration
/// failure proven before the send (<c>ProtocolFailedBeforeSend</c>). Caller cancellation is never a kind —
/// it propagates as an <see cref="OperationCanceledException"/>.
/// </summary>
public enum IngestServiceTokenFailure
{
    // ── Transport / IAM availability (transient) ──────────────────────────────────────────────────
    /// <summary>DNS, connect, reset or any other transport-level failure reaching IAM.</summary>
    Transport = 1,
    /// <summary>The acquisition's own deadline elapsed (headers or body).</summary>
    Timeout,
    /// <summary>HTTP 429.</summary>
    RateLimited,
    /// <summary>HTTP 5xx, including 503 (IAM's Redis-unavailable answer).</summary>
    Unavailable,

    // ── Credential / protocol / configuration (not transient) ─────────────────────────────────────
    /// <summary>HTTP 400.</summary>
    BadRequest,
    /// <summary>HTTP 401 — the shared service-principal credential was refused.</summary>
    CredentialsRejected,
    /// <summary>HTTP 403 — treated as a credential-class failure.</summary>
    Forbidden,
    /// <summary>HTTP 404 — typically an IAM with no service principal configured.</summary>
    NotFound,
    /// <summary>Any 3xx. Never followed.</summary>
    Redirected,
    /// <summary>A 2xx other than 200, or any other status not classified above.</summary>
    UnexpectedStatus,
    /// <summary>A 200 whose body is not exactly <c>{ accessToken, expiresIn }</c> with a usable token.</summary>
    MalformedResponse,
    /// <summary><c>expiresIn</c> outside IAM's 120–900 second contract.</summary>
    InvalidExpiry,
    /// <summary>The success body exceeded the response cap.</summary>
    ResponseTooLarge,
    /// <summary>The organization id is not canonical; IAM was never contacted.</summary>
    NonCanonicalOrganization,
    /// <summary>Required configuration is missing or invalid; IAM was never contacted.</summary>
    ConfigurationInvalid,
    /// <summary>Refused locally during the process-wide credential back-off; IAM was never contacted.</summary>
    CredentialBackoff,
}

/// <summary>The S5 mapping rule, stated once in code so it can be pinned by a test.</summary>
public static class IngestServiceTokenFailures
{
    /// <summary>True for the transport / IAM-availability kinds; false for every other kind.</summary>
    public static bool IsTransient(IngestServiceTokenFailure failure) => failure is
        IngestServiceTokenFailure.Transport or IngestServiceTokenFailure.Timeout
        or IngestServiceTokenFailure.RateLimited or IngestServiceTokenFailure.Unavailable;

    /// <summary>True for the two statuses that start the process-wide credential back-off.</summary>
    public static bool IsCredentialClass(IngestServiceTokenFailure failure) => failure is
        IngestServiceTokenFailure.CredentialsRejected or IngestServiceTokenFailure.Forbidden;
}

/// <summary>
/// The outcome of one acquisition: a token, or a closed failure kind. Never both, never neither, and never
/// an acceptance of anything — a token is permission to TRY a dispatch, not evidence that one happened.
/// </summary>
public sealed class IngestServiceTokenResult
{
    private IngestServiceTokenResult(IngestServiceToken? token, IngestServiceTokenFailure? failure)
    {
        Token = token;
        Failure = failure;
    }

    public IngestServiceToken? Token { get; }

    public IngestServiceTokenFailure? Failure { get; }

    public bool Succeeded => Token is not null;

    public static IngestServiceTokenResult Acquired(IngestServiceToken token)
        => new(token ?? throw new ArgumentNullException(nameof(token)), null);

    public static IngestServiceTokenResult Failed(IngestServiceTokenFailure failure)
        => new(null, failure);

    public override string ToString()
        => Succeeded ? "IngestServiceTokenResult { Acquired }" : $"IngestServiceTokenResult {{ Failed: {Failure} }}";
}
