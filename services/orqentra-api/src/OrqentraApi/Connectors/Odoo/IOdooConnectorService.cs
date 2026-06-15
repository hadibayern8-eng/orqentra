using OrqentraApi.Connectors.Models;

namespace OrqentraApi.Connectors.Odoo;

public interface IOdooConnectorService
{
    /// <summary>Returns null when no Odoo connector is registered for the org.</summary>
    Task<ConnectorRecord?> GetConnectorAsync(string organizationId, CancellationToken ct = default);

    /// <summary>
    /// Stores non-secret Odoo config (URL, database, username) in the connector record's
    /// ues_mapping and sets credential_ref to the canonical Vault path.
    /// The API key is kept in OdooSecretStore only — never persisted to the database.
    /// </summary>
    Task<ConnectorRecord> ConfigureAsync(string organizationId, OdooConfigureRequest req, CancellationToken ct = default);

    /// <summary>
    /// Validates connectivity to Odoo.
    /// Returns mock_mode = true when no API key is present in OdooSecretStore (local dev fallback).
    /// </summary>
    Task<OdooTestResult> TestConnectionAsync(string organizationId, CancellationToken ct = default);

    /// <summary>
    /// Fetches sale.order records and dispatches events to orqentra-ingest.
    /// Skips records whose (id, write_date) idempotency key has already been dispatched.
    /// Uses mock data when no API key is present in OdooSecretStore (local dev fallback).
    /// trigger: "manual" (user-initiated) or "scheduled" (background poller).
    /// </summary>
    Task<OdooSyncResult> SyncNowAsync(
        string organizationId, string trigger = "manual", CancellationToken ct = default);

    /// <summary>
    /// Returns the non-secret Odoo config (URL, database, username, api_mode, detected state).
    /// Returns null when the connector has not been configured yet.
    /// api_key is never returned.
    /// </summary>
    Task<OdooConfigResponse?> GetConfigAsync(string organizationId, CancellationToken ct = default);

    /// <summary>Returns up to 20 most recent sync runs for the org's Odoo connector.</summary>
    Task<IReadOnlyList<OdooSyncRun>> GetSyncHistoryAsync(string organizationId, CancellationToken ct = default);
}
