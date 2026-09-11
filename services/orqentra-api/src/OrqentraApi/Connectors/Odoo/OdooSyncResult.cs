using OrqentraApi.Connectors.Framework.Execution;
using System.Text.Json.Serialization;
using OrqentraApi.Connectors.Odoo.Adapters;

namespace OrqentraApi.Connectors.Odoo;

public sealed record OdooSyncResult(
    [property: JsonPropertyName("sync_run_id")]        Guid                   SyncRunId,
    [property: JsonPropertyName("events_dispatched")]  int                    EventsDispatched,
    [property: JsonPropertyName("sync_mode")]          string                 SyncMode,
    [property: JsonPropertyName("status")]             string                 Status,
    [property: JsonPropertyName("completed_at")]       DateTimeOffset         CompletedAt,
    [property: JsonPropertyName("records_fetched")]    int                    RecordsFetched = 0,
    [property: JsonPropertyName("duplicates_skipped")] int                    DuplicatesSkipped = 0,
    [property: JsonPropertyName("failed_records")]     int                    FailedRecords = 0,
    [property: JsonPropertyName("error")]              string?                Error = null,
    [property: JsonPropertyName("skipped_fields")]     IReadOnlyList<string>? SkippedFields = null,
    [property: JsonPropertyName("models")]             IReadOnlyList<OdooModelSyncResult>?  Models = null,
    [property: JsonPropertyName("skipped_models")]     IReadOnlyList<OdooSkippedModelResult>? SkippedModels = null,
    [property: JsonPropertyName("warnings")]           IReadOnlyList<string>? Warnings = null,

    /// <summary>
    /// WHY execution was refused by connector STATE, or null when it was not.
    ///
    /// Machine-readable and stable, because a caller must be able to branch on it without parsing
    /// prose. <see cref="Error"/> stays the human-readable half and carries no internal exception
    /// text.
    ///
    /// Null on every successful run. Non-null ONLY together with
    /// <c>sync_mode = "blocked"</c> and <c>status = "skipped"</c>.
    /// </summary>
    [property: JsonPropertyName("blocked_reason")]     string?                BlockedReason = null
);

/// <summary>
/// The closed set of reasons connector STATE can refuse execution.
///
/// THESE ARE NOT FAILURES AND THEY ARE NOT MOCK MODE. Before D5 an unconfigured connector silently
/// ran a mock sync, which meant "we could not run this for real" and "we ran this for real" were
/// reported identically. Each value here names a distinct operator action, which is the whole point
/// of not collapsing them into one label.
/// </summary>
public static class OdooBlockedReason
{
    /// <summary>State 7. Nothing is configured anywhere.</summary>
    public const string Unconfigured = "unconfigured";

    /// <summary>States 3 and 5. Configuration exists; the current epoch is not verified.</summary>
    public const string NotVerified = "not_verified";

    /// <summary>State 1. A secret mutation is pending; no Vault contact was made.</summary>
    public const string RecoveryRequired = "recovery_required";

    /// <summary>Stored schema version is not the provider's current one.</summary>
    public const string SchemaUnsupported = "schema_unsupported";

    /// <summary>A credential reference is present but unusable, or its secret is absent.</summary>
    public const string CredentialInvalid = "credential_invalid";

    /// <summary>
    /// Maps a GENERIC blocked reason onto the same stable Odoo wire value.
    ///
    /// The generic enum members correspond 1:1 to these five literals, which is why the sync cutover
    /// changes no wire value: a connector blocked as NotVerified reported "not_verified" through the
    /// old resolver and reports "not_verified" through the gate. Exhaustive rather than defaulted, so a
    /// new generic reason is a compile-time decision instead of silently surfacing as "unconfigured".
    ///
    /// A null reason cannot occur on a blocked run — the orchestrator always supplies one — but it is
    /// mapped rather than thrown, because a reporting projection must not be able to fail a sync that
    /// already completed its decision.
    /// </summary>
    public static string From(ConnectorExecutionBlockedReason? reason) => reason switch
    {
        ConnectorExecutionBlockedReason.RecoveryRequired  => RecoveryRequired,
        ConnectorExecutionBlockedReason.NotVerified       => NotVerified,
        ConnectorExecutionBlockedReason.SchemaUnsupported => SchemaUnsupported,
        ConnectorExecutionBlockedReason.CredentialInvalid => CredentialInvalid,
        ConnectorExecutionBlockedReason.Unconfigured      => Unconfigured,
        _                                                => Unconfigured,
    };

    /// <summary>Maps a resolver outcome to its stable reason. One place, no scattered literals.</summary>
    public static string From(OdooExecutionResolutionStatus status) => status switch
    {
        OdooExecutionResolutionStatus.BlockedRecovery   => RecoveryRequired,
        OdooExecutionResolutionStatus.BlockedUnverified => NotVerified,
        OdooExecutionResolutionStatus.SchemaUnsupported => SchemaUnsupported,
        OdooExecutionResolutionStatus.Invalid           => CredentialInvalid,
        OdooExecutionResolutionStatus.Unconfigured      => Unconfigured,
        // NotFound and NotCandidate never reach a sync result: the first throws at the connector
        // lookup, the second is an adoption-surface answer.
        _ => Unconfigured,
    };
}
