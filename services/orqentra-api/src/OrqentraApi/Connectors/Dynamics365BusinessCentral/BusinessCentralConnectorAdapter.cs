using System.Collections.Frozen;
using OrqentraApi.Connectors.Framework;

namespace OrqentraApi.Connectors.Dynamics365BusinessCentral;

/// <summary>
/// The Microsoft Dynamics 365 Business Central adapter — S1: identity and registration metadata only.
///
/// CAPABILITIES: NONE, AND THAT IS THE TRUTH. No operation is implemented yet, so none is declared.
/// <see cref="ConnectorAdapterBase"/> therefore refuses test-connection, discovery, sync and backfill
/// with <see cref="ConnectorOperationNotSupportedException"/> before any override could run — there are
/// no overrides — and the capabilities route reports an empty list. Each capability is declared only in
/// the slice that actually implements it.
///
/// REGISTRATION METADATA IS SEPARATE FROM CAPABILITIES. Business Central authenticates with Microsoft
/// Entra OAuth 2.0 and its data arrives by pull, so registration accepts exactly auth_method
/// <c>oauth2</c> and transport_mode <c>polling</c> — while the Polling CAPABILITY (scheduled execution)
/// and the Sync capability both stay undeclared, because neither exists for this connector yet.
///
/// NO DEPENDENCIES AT ALL. The adapter holds no service, no repository, no secret store and no HTTP
/// client, so it cannot reach Vault, the database or the network. Scoped like every other adapter.
/// </summary>
public sealed class BusinessCentralConnectorAdapter : ConnectorAdapterBase
{
    public override ConnectorAdapterDescriptor Descriptor { get; } = new()
    {
        SourceSystem = BusinessCentralSourceIdentity.SourceSystem,
        ConnectorType = "erp",
        Capabilities = ConnectorCapabilities.None,
        SupportedAuthMethods = new[] { "oauth2" }.ToFrozenSet(StringComparer.Ordinal),
        SupportedTransportModes = new[] { "polling" }.ToFrozenSet(StringComparer.Ordinal),
    };
}
