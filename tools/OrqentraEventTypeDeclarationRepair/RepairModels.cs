namespace OrqentraTools.EventTypeDeclarationRepair;

public enum RepairMode
{
    /// <summary>The default. Runs every read, validation and fence inside a READ ONLY transaction.</summary>
    DryRun,

    /// <summary>`repair --yes`. Writes event_type_definitions for one row, audited, or refuses.</summary>
    Repair,
}

/// <summary>
/// The operator's expectation of the connector's state, captured from a fresh dry run. The approved
/// declaration was derived from exactly this state; if any part of it moved, the declaration must be
/// re-audited, so the write refuses.
/// </summary>
public sealed record ExpectedState(
    bool SnapshotSupplied,
    Guid? DiscoverySnapshotId,
    long? ConfigurationRevision,
    string? DeclarationSha256)
{
    public static readonly ExpectedState None = new(false, null, null, null);

    public bool IsComplete => SnapshotSupplied && ConfigurationRevision is not null && DeclarationSha256 is not null;
}

public sealed record RepairRequest(
    RepairMode Mode,
    Guid OrganizationId,
    Guid ConnectorId,
    IReadOnlyList<string> EventTypes,
    ExpectedState Expected,
    Guid? ActorUserId);

/// <summary>
/// The connector state the decision is made on. <see cref="DeclarationJson"/> is classifier and CAS input
/// only and is never printed; everything else is a safe fact.
/// </summary>
public sealed class ConnectorRepairState
{
    public required string SourceSystem { get; init; }
    public required string? DeclarationJson { get; init; }
    public required int? ConfigurationSchemaVersion { get; init; }
    public required long ConfigurationRevision { get; init; }
    public required long? VerifiedConfigurationRevision { get; init; }
    public required Guid? PendingSecretMutationId { get; init; }
    public required bool HasLegacySnapshot { get; init; }
    public required Guid? LatestDiscoverySnapshotId { get; init; }
}

public enum RepairOutcome
{
    /// <summary>Dry run: every check and every supplied fence passed; a repair would be applied.</summary>
    Eligible,

    /// <summary>Repair: the declaration was written and audited.</summary>
    Repaired,

    /// <summary>A validation, state or fence check failed. Nothing was written.</summary>
    Refused,

    /// <summary>No connector with that id is visible in that organization.</summary>
    NotFound,
}

public enum FenceResult
{
    NotSupplied,
    Match,
    Mismatch,
}

/// <summary>
/// Everything the tool reports — SAFE FACTS ONLY. No credential reference, configuration, ues_mapping,
/// stored declaration text or unvalidated operator input is ever held here, so formatting or serializing
/// this record cannot leak one.
/// </summary>
public sealed record RepairResult
{
    public required RepairOutcome Outcome { get; init; }
    public required string Reason { get; init; }
    public required Guid ConnectorId { get; init; }
    public required Guid OrganizationId { get; init; }
    public string? SourceSystem { get; init; }
    public string? CurrentStatus { get; init; }
    public string? CurrentDeclarationSha256 { get; init; }

    /// <summary>Echoed only when every requested identifier is a catalog member (a server-owned value).</summary>
    public IReadOnlyList<string>? RequestedEventTypes { get; init; }

    public int RequestedCount { get; init; }
    public bool? CatalogValidationPassed { get; init; }
    public string? OwnershipState { get; init; }
    public long? ConfigurationRevision { get; init; }
    public long? VerifiedConfigurationRevision { get; init; }
    public bool? PendingSecretMutation { get; init; }
    public string? LatestDiscoverySnapshot { get; init; }
    public FenceResult SnapshotFence { get; init; }
    public FenceResult ConfigurationRevisionFence { get; init; }
    public FenceResult DeclarationFence { get; init; }
}

/// <summary>
/// A refusal the tool authored itself (usage, configuration, identity), so its message is safe to print.
/// Anything else is reported by exception type and SQLSTATE only.
/// </summary>
public sealed class RepairConfigurationException(string message) : Exception(message);
