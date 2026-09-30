namespace OrqentraTools.EventTypeDeclarationPreflight;

/// <summary>
/// The ONE primary status a scanned connector row receives. The declaration order here is NOT the
/// precedence; <see cref="DeclarationClassifier"/> owns that, frozen as:
/// UnknownAdapter, Malformed, LegacyEmpty, LegacyUnknown, LegacyMissingRequired, Valid.
/// </summary>
public enum DeclarationStatus
{
    /// <summary>Structurally usable, every type is in the adapter's catalog, the required minimum is met.</summary>
    Valid,

    /// <summary>A JSON array with no entries: no zero-type contract exists, so this is legacy state.</summary>
    LegacyEmpty,

    /// <summary>At least one declared type is not an exact ordinal member of the adapter's catalog.</summary>
    LegacyUnknown,

    /// <summary>Every type is known, but a type the adapter requires is absent.</summary>
    LegacyMissingRequired,

    /// <summary>Not an array, or an entry is not an object with a non-blank string <c>event_type</c>.</summary>
    Malformed,

    /// <summary>
    /// <c>source_system</c> resolves to no registered adapter, so there is no catalog to judge the
    /// declaration against. Takes precedence over every structural finding.
    /// </summary>
    UnknownAdapter,
}

public static class DeclarationStatusNames
{
    /// <summary>The wire name printed in the report and named in the runbook.</summary>
    public static string ToWireName(this DeclarationStatus status) => status switch
    {
        DeclarationStatus.Valid                 => "VALID",
        DeclarationStatus.LegacyEmpty           => "LEGACY_EMPTY",
        DeclarationStatus.LegacyUnknown         => "LEGACY_UNKNOWN",
        DeclarationStatus.LegacyMissingRequired => "LEGACY_MISSING_REQUIRED",
        DeclarationStatus.Malformed             => "MALFORMED",
        DeclarationStatus.UnknownAdapter        => "UNKNOWN_ADAPTER",
        _ => throw new ArgumentOutOfRangeException(nameof(status), status, null),
    };
}

/// <summary>
/// Counts and a status — deliberately nothing that could carry stored text.
///
/// NULL MEANS NOT APPLICABLE, NEVER ZERO. <see cref="Entries"/> and <see cref="InvalidEntries"/> are
/// null when the top-level value is not an array. <see cref="UnknownTypes"/> and
/// <see cref="MissingRequired"/> need a catalog, so they are also null for UnknownAdapter: reporting 0
/// there would claim a check that was never possible.
/// </summary>
public sealed record DeclarationClassification(
    string JsonType,
    int? Entries,
    int? InvalidEntries,
    int? UnknownTypes,
    int? MissingRequired,
    DeclarationStatus Status);

/// <summary>
/// One stored row exactly as read. A CLASS, not a record, on purpose: a record's generated ToString
/// would print the raw declaration the moment anything formatted this object.
/// </summary>
public sealed class StoredDeclaration(
    Guid connectorId, Guid organizationId, string sourceSystem, bool enabled, string? eventTypeDefinitionsJson)
{
    public Guid ConnectorId { get; } = connectorId;
    public Guid OrganizationId { get; } = organizationId;
    public string SourceSystem { get; } = sourceSystem;
    public bool Enabled { get; } = enabled;

    /// <summary>Classifier input only. Never printed, logged or echoed.</summary>
    public string? EventTypeDefinitionsJson { get; } = eventTypeDefinitionsJson;
}

/// <summary>A classified row: the safe output fields and nothing else.</summary>
public sealed record PreflightRow(
    Guid ConnectorId,
    Guid OrganizationId,
    string SourceSystem,
    bool Enabled,
    DeclarationClassification Classification);

/// <summary>
/// A refusal the tool authored itself, so its message is safe to print. Anything else that fails is
/// reported by exception type only, because a driver message can carry host or role detail.
/// </summary>
public sealed class PreflightConfigurationException(string message) : Exception(message);
