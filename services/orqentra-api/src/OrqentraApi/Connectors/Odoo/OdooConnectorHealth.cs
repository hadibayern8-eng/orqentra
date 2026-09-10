using OrqentraApi.Connectors.Models;

namespace OrqentraApi.Connectors.Odoo;

/// <summary>
/// The single copy of Odoo's health write.
///
/// Extracted so the connection tester and the sync path share one implementation rather than two
/// that agree today. Behaviour is unchanged from what both performed before the extraction.
///
/// HEALTH IS NOT VERIFICATION. It answers "did Odoo answer us just now", and nothing here reads or
/// writes <c>verified_configuration_revision</c>, <c>configuration_revision</c> or the pending
/// marker. Execution eligibility never reads health, and a verification outcome never changes it:
/// coupling them would make health flap on a benign concurrent configuration edit and would let a
/// health record influence whether a connector may run.
/// </summary>
internal static class OdooConnectorHealth
{
    public static Task ApplyAsync(
        IConnectorRepository repository,
        ConnectorRecord connector,
        string status,
        CancellationToken ct,
        string? errorMessage = null)
    {
        connector.Health.HealthStatus = status;
        if (errorMessage is not null)
        {
            connector.Health.LastError = new ConnectorLastError(errorMessage, DateTimeOffset.UtcNow);
        }
        else if (status == "healthy")
        {
            // LastError represents the CURRENT unresolved problem, not a history log. A successful
            // operation resolves it, so it must be cleared — otherwise a healthy connector keeps
            // showing a stale error badge forever. Historical failures are preserved separately in
            // odoo_sync_runs.error_message and the audit log.
            connector.Health.LastError = null;
        }
        connector.UpdatedAt = DateTimeOffset.UtcNow;
        return repository.UpdateAsync(connector, ct);
    }
}
