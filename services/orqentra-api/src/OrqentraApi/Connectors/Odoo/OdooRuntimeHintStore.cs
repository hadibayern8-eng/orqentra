using Microsoft.Extensions.Logging;
using OrqentraApi.Connectors.Framework.Configuration;

namespace OrqentraApi.Connectors.Odoo;

/// <summary>
/// The ONE capability a connection tester is allowed to have over persisted configuration: record
/// what the source turned out to be.
///
/// WHY A PORT RATHER THAN THE REPOSITORY. Runtime-hint persistence genuinely belongs to the code
/// that performed the detection — only the source knows it just spoke XML-RPC to Odoo 17. But
/// <c>IConnectorConfigurationRepository</c> also exposes <c>TryMarkConfigurationVerifiedAsync</c>,
/// and a tester holding that interface could certify the epoch it just tested on its own terms —
/// precisely the authority the generic orchestrator keeps. Handing the tester a one-method
/// capability instead of a repository makes the verification CAS unreachable from source-specific
/// code by construction rather than by a rule someone has to remember, and a permanent structural
/// test asserts no tester names the repository at all.
///
/// ALSO THE SINGLE COPY OF THE HINT RULES. Both the connection test and the sync path's client
/// resolution detect a dialect, and both record it here — one implementation rather than two that
/// agree today.
/// </summary>
public interface IOdooRuntimeHintStore
{
    /// <summary>
    /// Records a detected dialect against the configuration that was actually observed.
    ///
    /// Returns false when the write did not apply, which is a normal outcome, not an error: a
    /// generic hint is CAS-bound to the revision it was detected for, so a test against revision 5
    /// that finishes after revision 6 was saved is discarded rather than installing revision 5's
    /// dialect as revision 6's — revision 5 may have pointed at an entirely different endpoint. A
    /// legacy hint applies only while a source-managed fallback may still own execution.
    /// </summary>
    Task<bool> SaveDetectedAsync(
        string organizationId,
        Guid connectorId,
        OdooRuntimeConfiguration runtime,
        string apiMode,
        string? odooVersion,
        CancellationToken ct = default);
}

/// <summary>
/// Delegates to the existing repository primitives unchanged. No new SQL and no new semantics — this
/// type exists to NARROW what source-specific code can reach, and to hold one copy of the
/// generic-versus-legacy hint decision.
/// </summary>
public sealed class OdooRuntimeHintStore(
    IConnectorConfigurationRepository configuration,
    ILogger<OdooRuntimeHintStore> logger) : IOdooRuntimeHintStore
{
    public async Task<bool> SaveDetectedAsync(
        string organizationId,
        Guid connectorId,
        OdooRuntimeConfiguration runtime,
        string apiMode,
        string? odooVersion,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(runtime);

        var hint = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [OdooRuntimeHintKeys.DetectedApiMode] = apiMode,
        };
        if (odooVersion is not null)
            hint[OdooRuntimeHintKeys.DetectedOdooVersion] = odooVersion;

        var stored = runtime.Scope == OdooConfigurationScope.Generic
            // CAS-bound to the revision this detection was observed FOR.
            ? await configuration.TryPatchGenericRuntimeHintAsync(
                  organizationId, connectorId, runtime.ConfigurationRevision, hint, ct)
            // Permitted only while legacy may still own execution — the latch unset, the snapshot
            // present, and no marker held.
            : await configuration.TryPatchLegacyRuntimeHintAsync(
                  organizationId, connectorId, hint, ct);

        if (!stored)
        {
            logger.LogDebug(
                "Odoo runtime hint discarded as stale connector_id={ConnectorId} scope={Scope} revision={Revision}",
                connectorId, runtime.Scope, runtime.ConfigurationRevision);
        }

        return stored;
    }
}
