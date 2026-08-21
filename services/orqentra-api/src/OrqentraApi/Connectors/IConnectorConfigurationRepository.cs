using OrqentraApi.Connectors.Framework.Configuration;

namespace OrqentraApi.Connectors;

/// <summary>
/// Persistence for a connector instance's GENERIC configuration state.
///
/// SEPARATE FROM <see cref="IConnectorRepository"/> ON PURPOSE — though the same
/// <c>PostgresConnectorRepository</c> implements both, so the connection and RLS-context code is
/// written once. Two reasons for the split: connector CRUD and configuration compare-and-set are
/// different operations with different semantics (records versus structured outcomes), and every
/// existing IConnectorRepository test double would otherwise be forced to implement configuration
/// persistence it has no interest in.
///
/// EVERY WRITE IS COMPARE-AND-SET, AND EVERY CAS PREDICATE LIVES IN SQL
///
/// There is deliberately no method that stores a caller-chosen epoch. PostgreSQL computes
/// <c>configuration_revision + 1</c> inside the same UPDATE that checks the expected epoch, so the
/// read-then-write race — SELECT the revision, then UPDATE without re-checking it — has no way to
/// be written using this interface.
///
/// TENANCY IS NOT OPTIONAL. Every method takes <c>organizationId</c> as a required parameter, every
/// statement filters on it, and there is no connectorId-only overload. Cross-tenant access is
/// reported as <c>NotFound</c>, never distinguished from a genuinely missing connector.
/// </summary>
public interface IConnectorConfigurationRepository
{
    /// <summary>
    /// Reads the configuration state, or <c>null</c> when the connector does not exist OR belongs
    /// to another organization — indistinguishable by design, matching
    /// <see cref="IConnectorRepository.FindAsync"/>.
    /// </summary>
    Task<ConnectorConfigurationState?> GetConfigurationStateAsync(
        string organizationId,
        Guid connectorId,
        CancellationToken ct = default);

    /// <summary>
    /// Replaces the non-secret configuration document, IF the stored epoch is still
    /// <paramref name="expectedRevision"/>.
    ///
    /// Advances the epoch and leaves <c>verified_configuration_revision</c> untouched, so any prior
    /// verification becomes stale automatically rather than by anyone remembering to invalidate it.
    /// </summary>
    Task<ConnectorConfigurationWriteOutcome> TryReplaceConfigurationAsync(
        string organizationId,
        Guid connectorId,
        long expectedRevision,
        int schemaVersion,
        ConnectorConfigurationDocument document,
        CancellationToken ct = default);

    /// <summary>
    /// Advances the epoch WITHOUT touching the configuration document — the persistence half of a
    /// future secret mutation, where the JSON is byte-for-byte unchanged but the effective
    /// configuration is not.
    ///
    /// D3 will be its first runtime consumer, and the approved ordering is: advance here FIRST, so
    /// prior verification is already stale before Vault can change; then attempt the Vault write. A
    /// failed Vault write therefore consumes an epoch and leaves the connector conservatively
    /// unverified, which is safe. The reverse order can leave a CHANGED credential still marked
    /// verified, which is not.
    ///
    /// Nothing in production calls this yet.
    /// </summary>
    Task<ConnectorConfigurationWriteOutcome> TryAdvanceConfigurationRevisionAsync(
        string organizationId,
        Guid connectorId,
        long expectedRevision,
        int expectedSchemaVersion,
        CancellationToken ct = default);

    /// <summary>
    /// Records that <paramref name="expectedRevision"/> passed verification — IF that epoch is
    /// still the stored one and its schema version still matches.
    ///
    /// The ONLY value this can assign is the epoch that was actually tested. It can never record
    /// "whatever the current revision happens to be", which is exactly the race that makes a slow
    /// test-connection certify a configuration nobody tested.
    /// </summary>
    Task<ConnectorVerificationWriteOutcome> TryMarkConfigurationVerifiedAsync(
        string organizationId,
        Guid connectorId,
        long expectedRevision,
        int expectedSchemaVersion,
        CancellationToken ct = default);
}
