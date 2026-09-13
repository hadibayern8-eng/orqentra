namespace OrqentraApi.Connectors.Framework.Persistence;

/// <summary>
/// THE FOUR ANSWERS A CLAIM ATTEMPT CAN GIVE. A bool cannot express them, and the difference is not
/// cosmetic: two of them are terminal and two are not.
///
/// A caller that only learned "I did not get it" would have to guess whether the record is finished
/// with (so the stream may move past it) or still being dispatched by somebody else (so the stream
/// must stop). Guessing wrong in the permissive direction advances a checkpoint past a record that is
/// still in flight, and if that dispatch then fails the record is silently skipped forever. That is
/// the defect this enum exists to make unrepresentable.
/// </summary>
public enum ConnectorClaimAcquisitionStatus
{
    /// <summary>This caller owns dispatch responsibility and holds the current ownership token.</summary>
    Acquired,

    /// <summary>TERMINAL. The event already reached the ingest boundary; this is a duplicate.</summary>
    AlreadyDispatched,

    /// <summary>
    /// TERMINAL. The source permanently rejected this exact idempotency key. It is never reclaimed and
    /// never re-dispatched — a new source version produces a NEW key, which is a different row.
    /// </summary>
    PermanentlyFailed,

    /// <summary>
    /// NOT TERMINAL. Another worker holds a live claim. A stream must stop before this record rather
    /// than advance past it.
    /// </summary>
    InFlight,
}

/// <summary>Why a dispatch attempt failed. Closed, because the two have opposite consequences.</summary>
public enum ConnectorClaimFailureClass
{
    /// <summary>Reclaimable: the next run may try this key again.</summary>
    Transient,

    /// <summary>TERMINAL for this key. Never reclaimed, never retried.</summary>
    Permanent,
}

/// <summary>
/// The outcome of one claim attempt.
///
/// <see cref="ClaimToken"/> is non-null if and only if <see cref="Status"/> is
/// <see cref="ConnectorClaimAcquisitionStatus.Acquired"/>, so a caller cannot accidentally present a
/// token for a claim it does not hold.
///
/// THE RETURNED TOKEN IS THE DATABASE'S, NOT THE CALLER'S. A caller supplies a candidate; this carries
/// back the token actually committed, and every later mark must use THIS value. They are equal today,
/// and requiring the round trip is what keeps them equal: if a future statement change ever caused the
/// stored token to differ, marks would silently affect zero rows and every record would look
/// permanently in flight.
/// </summary>
public readonly record struct ConnectorClaimAcquisitionResult
{
    private ConnectorClaimAcquisitionResult(ConnectorClaimAcquisitionStatus status, Guid? claimToken)
    {
        Status = status;
        ClaimToken = claimToken;
    }

    public ConnectorClaimAcquisitionStatus Status { get; }

    public Guid? ClaimToken { get; }

    public bool IsAcquired => Status == ConnectorClaimAcquisitionStatus.Acquired;

    /// <summary>
    /// Both terminal outcomes, as one question — the one a checkpoint actually asks. Deliberately does
    /// NOT include <see cref="ConnectorClaimAcquisitionStatus.Acquired"/>: a record this worker just
    /// claimed is terminal only after it marks a result.
    /// </summary>
    public bool IsTerminal =>
        Status is ConnectorClaimAcquisitionStatus.AlreadyDispatched
               or ConnectorClaimAcquisitionStatus.PermanentlyFailed;

    public static ConnectorClaimAcquisitionResult Acquired(Guid claimToken)
    {
        if (claimToken == Guid.Empty)
        {
            throw new ArgumentException(
                "An acquired claim must carry the ownership token the database committed.",
                nameof(claimToken));
        }

        return new(ConnectorClaimAcquisitionStatus.Acquired, claimToken);
    }

    public static ConnectorClaimAcquisitionResult AlreadyDispatched()
        => new(ConnectorClaimAcquisitionStatus.AlreadyDispatched, null);

    public static ConnectorClaimAcquisitionResult PermanentlyFailed()
        => new(ConnectorClaimAcquisitionStatus.PermanentlyFailed, null);

    public static ConnectorClaimAcquisitionResult InFlight()
        => new(ConnectorClaimAcquisitionStatus.InFlight, null);
}
