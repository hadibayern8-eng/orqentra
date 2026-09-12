namespace OrqentraApi.Connectors.Dynamics365BusinessCentral;

/// <summary>
/// THE canonical adapter identity of the Microsoft Dynamics 365 Business Central connector.
///
/// ONE CONSTANT, REFERENCED EVERYWHERE. The adapter descriptor, the configuration provider and the
/// runtime-configuration builder all read this value; none of them re-types the literal. Every
/// registry in the framework matches it EXACTLY and ORDINALLY against <c>connectors.source_system</c>
/// — no trimming, no case folding, no aliasing — so "Dynamics365BusinessCentral",
/// "dynamics365" and "business_central" are unsupported identities, not spellings of this one.
///
/// PRODUCT-SPECIFIC ON PURPOSE. "Dynamics 365" is a product family whose members have different
/// APIs and semantics. Finance, Supply Chain Management and Sales connectors will receive their own
/// identities; this one names Business Central and nothing else, which is also why no
/// <c>api_surface</c> configuration field exists.
///
/// No database CHECK constrains this value and no migration introduced it: an identity becomes valid
/// the moment its adapter is registered, and not before.
/// </summary>
public static class BusinessCentralSourceIdentity
{
    public const string SourceSystem = "dynamics365_business_central";
}
