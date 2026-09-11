namespace OrqentraApi.Connectors.Odoo;

/// <summary>
/// Ordinary Odoo discovery takes no caller input: it enumerates the whole model catalog against
/// whichever instance the approved configuration names.
///
/// The type exists so the operation contract stays TYPED end to end. The generic operation
/// contracts are closed over a request type, and the alternatives — <c>object</c>, <c>dynamic</c>,
/// a nullable dummy payload, or a dictionary — would each reopen the untyped-payload hazard the
/// connector framework has removed everywhere else, in exchange for saving one empty declaration.
///
/// SOURCE-SPECIFIC ON PURPOSE, NOT A FRAMEWORK UNIT TYPE. A shared <c>ConnectorOperationUnit</c>
/// would be a generalisation from a single use case; if a later operation also turns out to take no
/// input, that is the moment to promote one. A <c>readonly record struct</c> means
/// <c>default(OdooDiscoveryRequest)</c> at the call site with no allocation.
/// </summary>
public readonly record struct OdooDiscoveryRequest;
