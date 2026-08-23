using System.Text.Json.Serialization;
using OrqentraApi.Connectors.Framework.Configuration;

namespace OrqentraApi.Connectors.Dto;

/// <summary>
/// What an operator may see about a connector's recovery state.
///
/// WHAT IS ABSENT IS THE DESIGN. The pending operation id, the stored Vault base version, the
/// observed Vault version, the coordination token, the credential reference, the Vault path and the
/// names of the secret fields a mutation was changing are all excluded — not because they are hard
/// to render, but because each is either a fencing coordinate or a pointer into secret storage, and
/// none of them is needed to decide whether to press Recover.
/// </summary>
public sealed class ConnectorRecoveryStatusResponse
{
    [JsonPropertyName("connector_id")]
    public string ConnectorId { get; init; } = string.Empty;

    [JsonPropertyName("source_system")]
    public string SourceSystem { get; init; } = string.Empty;

    /// <summary>True when a secret mutation is pending and the connector is blocked.</summary>
    [JsonPropertyName("recovery_required")]
    public bool RecoveryRequired { get; init; }

    /// <summary>
    /// When the pending mutation began. DIAGNOSTIC ONLY — age is not evidence that anything is safe
    /// to clear, and nothing in the recovery decision reads it.
    /// </summary>
    [JsonPropertyName("pending_since")]
    public DateTimeOffset? PendingSince { get; init; }

    /// <summary>Orqentra's configuration epoch. Not a Vault version, and never derived from one.</summary>
    [JsonPropertyName("configuration_revision")]
    public long ConfigurationRevision { get; init; }

    [JsonPropertyName("configuration_verified")]
    public bool ConfigurationVerified { get; init; }

    /// <summary><c>NotPending</c> | <c>Fenceable</c> | <c>RecoveryUnavailable</c>.</summary>
    [JsonPropertyName("classification")]
    public string Classification { get; init; } = RecoveryClassification.NotPending;

    public static ConnectorRecoveryStatusResponse From(ConnectorRecoveryStatusSnapshot s)
        => new()
        {
            ConnectorId = s.ConnectorId.ToString(),
            SourceSystem = s.SourceSystem,
            RecoveryRequired = s.HasPendingMutation,
            PendingSince = s.PendingSince,
            ConfigurationRevision = s.ConfigurationRevision,
            ConfigurationVerified = s.IsConfigurationVerified,
            Classification = !s.HasPendingMutation
                ? RecoveryClassification.NotPending
                : s.IsLegacyUnfenceable
                    ? RecoveryClassification.RecoveryUnavailable
                    : RecoveryClassification.Fenceable,
        };
}

/// <summary>
/// The sanitised vocabulary an operator sees. <c>RecoveryUnavailable</c> says an operator cannot fix
/// this connector through the API without saying anything about Vault versions or lineage.
/// </summary>
public static class RecoveryClassification
{
    public const string NotPending = "NotPending";
    public const string Fenceable = "Fenceable";
    public const string RecoveryUnavailable = "RecoveryUnavailable";
}

/// <summary>
/// The outcome of an attempted recovery.
///
/// <c>next_action</c> exists because the correct follow-up is easy to get wrong. After a successful
/// fence the credential material is STABLE — recovery changed no secret. What is stale is the
/// verification, so the next step is a fresh test-connection, NOT another secret mutation. Telling
/// an operator to mutate the credential again would be telling them to change a working secret for
/// no reason.
/// </summary>
public sealed class ConnectorRecoveryOutcomeResponse
{
    [JsonPropertyName("connector_id")]
    public string ConnectorId { get; init; } = string.Empty;

    [JsonPropertyName("source_system")]
    public string SourceSystem { get; init; } = string.Empty;

    [JsonPropertyName("configuration_revision")]
    public long ConfigurationRevision { get; init; }

    /// <summary>
    /// <c>MutationObservedLanded</c>, <c>MutationFenced</c> or <c>VaultAdvanceObserved</c>. Named
    /// after what was actually observed; <c>VaultAdvanceObserved</c> deliberately does not claim to
    /// know who advanced the version, only that a stale request can no longer apply.
    /// </summary>
    [JsonPropertyName("outcome")]
    public string Outcome { get; init; } = string.Empty;

    [JsonPropertyName("recovery_required")]
    public bool RecoveryRequired { get; init; }

    [JsonPropertyName("configuration_verified")]
    public bool ConfigurationVerified { get; init; }

    [JsonPropertyName("next_action")]
    public string NextAction { get; init; } = string.Empty;

    public const string VerificationGuidance =
        "The connector is unblocked and its stored credential is unchanged. Run a test-connection " +
        "to verify the current configuration.";
}
