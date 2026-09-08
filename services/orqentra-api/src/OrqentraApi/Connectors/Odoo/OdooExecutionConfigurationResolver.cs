using Microsoft.Extensions.Configuration;
using OrqentraApi.Connectors.Framework.Configuration;
using OrqentraApi.Secrets;

namespace OrqentraApi.Connectors.Odoo;

/// <summary>
/// Where Odoo execution gets its configuration from, and whether it is allowed to run at all.
///
/// ONE implementation of the eligibility rule, sitting BELOW every entry point. There are three
/// ways into Odoo execution — the legacy <c>/v1/connectors/odoo/*</c> routes, the generic
/// <c>/v1/connectors/{id}/*</c> routes through <see cref="OdooConnectorAdapter"/>, and
/// <see cref="OdooSchedulerService"/>, which is neither — so a gate in a controller would leave the
/// scheduler and every future caller uncovered. The three Odoo services consume this exactly where
/// they used to read <c>ues_mapping["_odoo_config"]</c>.
///
/// THREE ENTRY POINTS, NOT ONE WITH A FLAG. <c>Resolve(..., bool allowUnverified)</c> would put the
/// eligibility decision in the caller's hands, which is the one place it must never live.
/// </summary>
public interface IOdooExecutionConfigurationResolver
{
    /// <summary>
    /// What may be ACTED ON: sync, discovery, backfill, scheduler.
    ///
    /// Returns a runnable configuration only for a connector that is operationally eligible —
    /// generic configuration whose current epoch is verified with no marker and a matching schema,
    /// or frozen legacy configuration while legacy still owns execution.
    /// </summary>
    Task<OdooExecutionResolution> ResolveOperationalAsync(
        string organizationId, Guid connectorId, CancellationToken ct = default);

    /// <summary>
    /// What an ORDINARY test-connection should test — which is not always what may be acted on.
    ///
    /// A connector whose configuration changed after activation is operationally blocked, yet the
    /// test is precisely the way out of that state, so it tests the DESIRED configuration and may
    /// verify it. A frozen legacy adoption candidate is the mirror image: it is operationally
    /// RUNNING on legacy, so an ordinary test tests legacy and is NOT permitted to verify anything.
    /// The caller never decides which — <see cref="OdooExecutionResolution.CanVerify"/> does.
    /// </summary>
    Task<OdooExecutionResolution> ResolveDesiredAsync(
        string organizationId, Guid connectorId, CancellationToken ct = default);

    /// <summary>
    /// The generic candidate of a LEGACY_ADOPTION_CANDIDATE, for first activation ONLY.
    ///
    /// Separate from <see cref="ResolveDesiredAsync"/> so that the operation which surrenders
    /// legacy ownership forever is reachable through exactly one method, and every caller of it can
    /// be counted. Any other ownership state is refused.
    /// </summary>
    Task<OdooExecutionResolution> ResolveCandidateForActivationAsync(
        string organizationId, Guid connectorId, CancellationToken ct = default);
}

public enum OdooExecutionResolutionStatus
{
    /// <summary>Run against frozen legacy configuration.</summary>
    LegacyActive,

    /// <summary>Run against generic configuration.</summary>
    GenericActive,

    /// <summary>Generic configuration exists but its current epoch is not verified.</summary>
    BlockedUnverified,

    /// <summary>A pending secret mutation blocks the connector. No Vault contact was made.</summary>
    BlockedRecovery,

    /// <summary>Nothing is configured anywhere.</summary>
    Unconfigured,

    /// <summary>Stored schema is not the provider's current version.</summary>
    SchemaUnsupported,

    /// <summary>Configuration is present but unusable — bad credential reference, missing fields.</summary>
    Invalid,

    /// <summary>Missing, or another tenant's. Deliberately the same answer.</summary>
    NotFound,

    /// <summary>Not in a state this resolution applies to (activation on a non-candidate).</summary>
    NotCandidate,
}

/// <summary>Which store a resolved configuration came from. Never inferred by a caller.</summary>
public enum OdooConfigurationScope { Legacy, Generic }

/// <summary>
/// A runnable Odoo configuration, projected from whichever store owns it.
///
/// Both scopes produce this SAME shape, which is what lets the three Odoo services stop caring
/// where configuration lives. Carries the credential REFERENCE, never a credential value.
/// </summary>
public sealed record OdooRuntimeConfiguration
{
    public required OdooConfigurationScope Scope { get; init; }
    public required string Url { get; init; }
    public required string Database { get; init; }
    public required string Username { get; init; }
    public required string ApiMode { get; init; }
    public string? Timezone { get; init; }
    public string? DateFormat { get; init; }

    /// <summary>
    /// The dialect previously observed for THIS scope and (for generic) THIS revision, or null.
    /// A stale or wrong-scope hint never reaches here — it is filtered during resolution.
    /// </summary>
    public string? DetectedApiMode { get; init; }

    public string? DetectedOdooVersion { get; init; }

    public required CredentialReference CredentialReference { get; init; }

    /// <summary>The epoch this configuration came from; 0 for legacy, which has no epoch.</summary>
    public required long ConfigurationRevision { get; init; }

    /// <summary>The schema version the generic document conforms to; null for legacy.</summary>
    public int? ConfigurationSchemaVersion { get; init; }
}

public sealed record OdooExecutionResolution
{
    public required OdooExecutionResolutionStatus Status { get; init; }
    public OdooRuntimeConfiguration? Configuration { get; init; }

    /// <summary>The full ownership view this resolution was derived from. One row version.</summary>
    public ConnectorOwnershipRow? Ownership { get; init; }

    /// <summary>
    /// Whether a successful external test may record verification for this resolution.
    ///
    /// FALSE for every legacy scope, because legacy configuration has no epoch to verify — and,
    /// for a frozen candidate, because verifying it is the ownership transition and that belongs to
    /// one Manage-gated route.
    /// </summary>
    public bool CanVerify { get; init; }

    /// <summary>Safe, non-secret diagnostic. Never a configuration value.</summary>
    public string? Reason { get; init; }

    public bool IsRunnable => Configuration is not null;
}

/// <summary>
/// Scoped, stateless: the tenant arrives per call and is never cached on the instance.
/// </summary>
public sealed class OdooExecutionConfigurationResolver(
    IConnectorConfigurationRepository configuration,
    IConnectorConfigurationProviderResolver providers,
    IConfiguration appConfiguration) : IOdooExecutionConfigurationResolver
{
    public async Task<OdooExecutionResolution> ResolveOperationalAsync(
        string organizationId, Guid connectorId, CancellationToken ct = default)
    {
        var row = await configuration.GetOwnershipRowAsync(organizationId, connectorId, ct);
        if (row is null) return NotFound();

        switch (row.Ownership)
        {
            case ConnectorOwnershipState.RecoveryRequired:
                // Reported from PostgreSQL alone. Resolving a credential merely to decide that a
                // connector is blocked would contact Vault for a connector nobody may act on.
                return Blocked(OdooExecutionResolutionStatus.BlockedRecovery, row,
                    "A credential change is in flight and its outcome is not yet settled.");

            case ConnectorOwnershipState.GenericActive:
                return ResolveGeneric(row, forOperation: true);

            case ConnectorOwnershipState.GenericUnverifiedUpdate:
                // NEVER a fallback to legacy. The latch proves this connector already surrendered
                // legacy ownership; reverting now would run configuration the operator replaced.
                return Blocked(OdooExecutionResolutionStatus.BlockedUnverified, row,
                    "The configuration changed and has not been verified since.");

            case ConnectorOwnershipState.LegacyAdoptionCandidate:
            case ConnectorOwnershipState.LegacyManaged:
                return ResolveLegacy(row);

            case ConnectorOwnershipState.GenericInitialUnverified:
                // Identical columns to a candidate, opposite meaning: there is no fallback here.
                return Blocked(OdooExecutionResolutionStatus.BlockedUnverified, row,
                    "The configuration has never been verified.");

            case ConnectorOwnershipState.UnconfiguredGeneric:
            default:
                return Blocked(OdooExecutionResolutionStatus.Unconfigured, row,
                    "This connector has no configuration yet.");
        }
    }

    public async Task<OdooExecutionResolution> ResolveDesiredAsync(
        string organizationId, Guid connectorId, CancellationToken ct = default)
    {
        var row = await configuration.GetOwnershipRowAsync(organizationId, connectorId, ct);
        if (row is null) return NotFound();

        switch (row.Ownership)
        {
            case ConnectorOwnershipState.RecoveryRequired:
                return Blocked(OdooExecutionResolutionStatus.BlockedRecovery, row,
                    "A credential change is in flight and its outcome is not yet settled.");

            case ConnectorOwnershipState.GenericActive:
            case ConnectorOwnershipState.GenericUnverifiedUpdate:
            case ConnectorOwnershipState.GenericInitialUnverified:
                // The desired document, verifiable: a successful test here legitimately records
                // verification for the exact epoch it tested.
                return ResolveGeneric(row, forOperation: false);

            case ConnectorOwnershipState.LegacyAdoptionCandidate:
                // TESTS WHAT IS ACTUALLY RUNNING. The candidate is executing on frozen legacy
                // configuration, so an operator asking "does this work?" must be answered about
                // legacy — and must not, by asking, surrender legacy ownership. CanVerify is false.
                return ResolveLegacy(row);

            case ConnectorOwnershipState.LegacyManaged:
                return ResolveLegacy(row);

            case ConnectorOwnershipState.UnconfiguredGeneric:
            default:
                return Blocked(OdooExecutionResolutionStatus.Unconfigured, row,
                    "This connector has no configuration yet.");
        }
    }

    public async Task<OdooExecutionResolution> ResolveCandidateForActivationAsync(
        string organizationId, Guid connectorId, CancellationToken ct = default)
    {
        var row = await configuration.GetOwnershipRowAsync(organizationId, connectorId, ct);
        if (row is null) return NotFound();

        if (row.Ownership != ConnectorOwnershipState.LegacyAdoptionCandidate)
            return new OdooExecutionResolution
            {
                Status = OdooExecutionResolutionStatus.NotCandidate,
                Ownership = row,
                Reason = "This connector is not a legacy adoption candidate.",
            };

        // The generic candidate — the projection of the known-working legacy configuration that
        // activation exists to prove. CanVerify is true: this is the one path that may set the latch.
        return ResolveGeneric(row, forOperation: false);
    }

    // ── Projection ────────────────────────────────────────────────────────────

    private OdooExecutionResolution ResolveGeneric(ConnectorOwnershipRow row, bool forOperation)
    {
        if (!providers.TryResolve(row.SourceSystem, out var provider) || provider is null)
            return Blocked(OdooExecutionResolutionStatus.Invalid, row,
                "No configuration provider is registered for this connector's source system.");

        if (row.ConfigurationSchemaVersion != provider.Definition.SchemaVersion)
            return Blocked(OdooExecutionResolutionStatus.SchemaUnsupported, row,
                "The stored configuration was written for a different schema version.");

        // Belt and braces: the operational callers reach this only through GenericActive, but the
        // binding rule is stated once, here, where it cannot be skipped by a new caller.
        if (forOperation && !row.IsOperationallyEligible(provider.Definition.SchemaVersion))
            return Blocked(OdooExecutionResolutionStatus.BlockedUnverified, row,
                "The current configuration revision is not verified.");

        var credential = TryCredential(row);
        if (credential is null)
            return Blocked(OdooExecutionResolutionStatus.Invalid, row,
                "This connector has no usable credential reference.");

        // PROJECTION ONLY from here. The mapping lives in OdooRuntimeConfigurationProjection so the
        // generic-execution runtime builder shares this exact copy instead of a second one that
        // merely agrees today. Every eligibility decision above stayed here, unchanged.
        //
        // Required by the D1 schema, so a document missing a field never passed validation — but the
        // legacy readers used a raw indexer here and threw KeyNotFoundException deep inside an
        // execution path. A typed refusal is the difference between a diagnosable connector and a
        // 500.
        var configuration = OdooRuntimeConfigurationProjection.FromGeneric(
            row.Configuration, row.GenericRuntimeHint, credential,
            row.ConfigurationRevision, row.ConfigurationSchemaVersion);

        if (configuration is null)
            return Blocked(OdooExecutionResolutionStatus.Invalid, row,
                "The stored configuration is missing a required connection field.");

        return new OdooExecutionResolution
        {
            Status = forOperation
                ? OdooExecutionResolutionStatus.GenericActive
                : OdooExecutionResolutionStatus.GenericActive,
            Ownership = row,
            CanVerify = true,
            Configuration = configuration,
        };
    }

    private OdooExecutionResolution ResolveLegacy(ConnectorOwnershipRow row)
    {
        var snapshot = row.LegacySnapshot;
        if (snapshot is null)
            return Blocked(OdooExecutionResolutionStatus.Unconfigured, row,
                "This connector has no legacy configuration.");

        var credential = TryCredential(row);
        if (credential is null)
            return Blocked(OdooExecutionResolutionStatus.Invalid, row,
                "This connector has no usable credential reference.");

        // PROJECTION ONLY — shared with the generic-execution runtime builder. The backward hint
        // read and every legacy key name live in that one helper.
        var configuration = OdooRuntimeConfigurationProjection.FromLegacy(
            snapshot, row.LegacyRuntimeHint, credential);

        if (configuration is null)
            return Blocked(OdooExecutionResolutionStatus.Invalid, row,
                "The legacy configuration is missing a required connection field.");

        return new OdooExecutionResolution
        {
            Status = OdooExecutionResolutionStatus.LegacyActive,
            Ownership = row,
            // Legacy configuration has no epoch, so there is nothing to verify. For a frozen
            // candidate this is also what stops an ordinary Operate test from activating.
            CanVerify = false,
            Configuration = configuration,
        };
    }

    private CredentialReference? TryCredential(ConnectorOwnershipRow row)
    {
        try
        {
            return CredentialReferenceResolver.TryResolve(
                row.CredentialRef, appConfiguration, row.OrganizationId, row.ConnectorId);
        }
        catch (CredentialReferenceException)
        {
            // A present-but-unusable reference is a real fault, reported as Invalid rather than
            // collapsed into "unconfigured" — those send an operator to different places.
            return null;
        }
    }

    private static OdooExecutionResolution NotFound() =>
        new() { Status = OdooExecutionResolutionStatus.NotFound };

    private static OdooExecutionResolution Blocked(
        OdooExecutionResolutionStatus status, ConnectorOwnershipRow row, string reason)
        => new() { Status = status, Ownership = row, Reason = reason };

    /// <summary>
    /// Keys inside the frozen <c>_odoo_config</c> snapshot.
    ///
    /// Note <c>connector_timezone</c>: the generic schema calls the same concept <c>timezone</c>,
    /// and adoption renames it. Reading legacy through these constants is what keeps that rename in
    /// exactly two places instead of scattered through three services.
    /// </summary>
    internal static class LegacyKeys
    {
        public const string Url = "url";
        public const string Database = "database";
        public const string Username = "username";
        public const string ApiMode = "api_mode";
        public const string Timezone = "connector_timezone";
        public const string DateFormat = "date_format";
        public const string DetectedApiMode = "detected_api_mode";
        public const string DetectedOdooVersion = "detected_odoo_version";
    }
}
