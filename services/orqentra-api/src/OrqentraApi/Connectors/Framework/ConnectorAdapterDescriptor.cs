namespace OrqentraApi.Connectors.Framework;

/// <summary>
/// Identity and declared capability set of one connector adapter.
///
/// ADAPTER IDENTITY IS <c>connectors.source_system</c>, MATCHED EXACTLY (ORDINAL).
/// This is not a new identity model — it is the one the codebase already dispatches on. Three
/// existing call sites select the Odoo connector with <c>c.SourceSystem == "odoo"</c>
/// (OdooConnectorService, OdooBackfillService, OdooSchedulerService), and the live database holds
/// exactly one connector whose source_system is the literal <c>odoo</c>. Resolution here uses the
/// same ordinal, case-sensitive comparison ON PURPOSE: a looser match (trim/ignore-case) would
/// resolve an adapter for a record those three call sites would then fail to find, which is a worse
/// outcome than refusing outright.
///
/// KNOWN GAP, REPORTED NOT PAPERED OVER: source_system is free text. It has no CHECK constraint in
/// PostgreSQL and only [Required][MinLength(1)] on RegisterConnectorRequest, unlike connector_type,
/// auth_method and transport_mode which all carry [AllowedValues]. So a future registration could
/// store "Odoo" or "odoo " and silently match no adapter. Phase A does not hide that behind string
/// heuristics; the resolver fails explicitly and the gap is recorded for Phase B (constrain
/// source_system at registration against the registered adapter identities).
/// </summary>
public sealed record ConnectorAdapterDescriptor
{
    /// <summary>
    /// Canonical dispatch identity. Must equal the persisted <c>connectors.source_system</c> value
    /// exactly (ordinal). For Odoo this is <c>odoo</c>.
    /// </summary>
    public required string SourceSystem { get; init; }

    /// <summary>
    /// One of the four values the connectors table constrains connector_type to:
    /// erp | collaboration | it_infrastructure | industrial.
    /// </summary>
    public required string ConnectorType { get; init; }

    /// <summary>What this adapter genuinely implements. See <see cref="ConnectorCapabilities"/>.</summary>
    public required ConnectorCapabilities Capabilities { get; init; }

    public bool Supports(ConnectorCapabilities capability) => Capabilities.HasFlag(capability);
}
