namespace OrqentraApi.Connectors.Odoo;

/// <summary>
/// Configuration for the automatic Odoo background polling scheduler.
/// Bound from the "Odoo" configuration section.
///
/// Safe defaults: polling is disabled and mock polling is disabled.
/// To enable automatic polling in local development, set:
///   Odoo:PollingEnabled = true
///   Odoo:EnableMockPolling = true  (only if no real Odoo credentials are configured)
/// </summary>
public sealed class OdooPollingOptions
{
    /// <summary>Enables the background scheduler. Default: false.</summary>
    public bool PollingEnabled { get; set; } = false;

    /// <summary>How often to poll each enabled Odoo connector. Default: 5 minutes.</summary>
    public int PollingIntervalMinutes { get; set; } = 5;

    /// <summary>
    /// When true, the scheduler runs mock syncs for connectors that have no real API key.
    /// Intended for local development only. Default: false.
    /// </summary>
    public bool EnableMockPolling { get; set; } = false;
}
