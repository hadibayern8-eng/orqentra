namespace OrqentraApi.Connectors.Scheduling;

/// <summary>Where the scheduler's dedicated database identity stands. Never a credential, never a connection.</summary>
public enum SchedulerRuntimeState
{
    /// <summary><c>Odoo:PollingEnabled</c> is false: nothing about the scheduler identity is read, opened or required.</summary>
    Disabled,

    /// <summary>Polling is enabled and the identity has not been verified yet. NOT ready.</summary>
    Pending,

    /// <summary>The dedicated login, its exact SI-1 posture and the four-column fleet read are proven.</summary>
    Verified,

    /// <summary>Polling is enabled but the identity is missing, wrong, unreachable or drifted. Fail closed.</summary>
    Refused,
}

/// <summary>
/// The scheduler's runtime verdict, SHARED READ-ONLY with readiness and the capability endpoint.
///
/// IT HOLDS NO AUTHORITY. No data source, no connection, no connection string, no credential — only a state and a
/// closed reason code. That is why it, and only it, is registered in the container: request code may ask "can the
/// scheduler run?" but can never reach the identity that answers it. Only <c>OdooSchedulerService</c> writes it.
/// </summary>
public sealed class SchedulerRuntimeStatus
{
    private volatile StatusSnapshot _current = new(SchedulerRuntimeState.Disabled, null);

    private sealed record StatusSnapshot(SchedulerRuntimeState State, string? Reason);

    public SchedulerRuntimeState State => _current.State;

    /// <summary>A closed <c>SchedulerReasons</c> code, or null when there is nothing to explain.</summary>
    public string? Reason => _current.Reason;

    /// <summary>
    /// TRUTHFUL POLLING. Scheduled execution for <paramref name="sourceSystem"/> can actually happen in this process:
    /// polling enabled AND the dedicated identity verified AND the source is one a scheduler exists for (Odoo only).
    /// Ordinal and exact, like every other source-system comparison.
    /// </summary>
    public bool IsPollingExecutable(string sourceSystem) =>
        State == SchedulerRuntimeState.Verified
        && string.Equals(sourceSystem, SchedulerDatabaseContract.OdooSourceSystem, StringComparison.Ordinal);

    internal void MarkDisabled() => _current = new(SchedulerRuntimeState.Disabled, null);

    internal void MarkPending() => _current = new(SchedulerRuntimeState.Pending, SchedulerReasons.Pending);

    internal void MarkVerified() => _current = new(SchedulerRuntimeState.Verified, null);

    internal void MarkRefused(string reason) => _current = new(SchedulerRuntimeState.Refused, SchedulerReasons.Sanitize(reason));
}

/// <summary>The closed vocabulary for why the scheduler identity is not usable. Never driver or server text.</summary>
public static class SchedulerReasons
{
    public const string Pending          = "pending";
    public const string NotConfigured    = "not_configured";
    public const string WrongIdentity    = "wrong_identity";
    public const string AuthFailed       = "auth_failed";
    public const string Unreachable      = "unreachable";
    public const string PostureMismatch  = "posture_mismatch";
    public const string QueryFailed      = "query_failed";

    private static readonly HashSet<string> Allowed = new(StringComparer.Ordinal)
    {
        Pending, NotConfigured, WrongIdentity, AuthFailed, Unreachable, PostureMismatch, QueryFailed,
    };

    public static string Sanitize(string? reason) => reason is not null && Allowed.Contains(reason) ? reason : QueryFailed;
}
