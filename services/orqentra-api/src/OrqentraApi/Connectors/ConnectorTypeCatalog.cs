using OrqentraApi.Connectors.Dto;
using OrqentraApi.Connectors.Framework;

namespace OrqentraApi.Connectors;

/// <summary>
/// AC-0 — THE CONNECTOR REGISTRATION CATALOG: the registered adapter types a tenant may add, with the server-owned
/// choices and defaults a valid registration needs.
///
/// DERIVED, NEVER LISTED. The entries come from the production adapter registry (<see cref="IConnectorAdapterResolver"/>)
/// — the same registry <c>POST /v1/connectors</c> validates against — and from each adapter's own descriptor and
/// registration profile. There is no controller list of source systems, no event-type array and no second copy of any
/// default. An adapter without a profile is simply not offered.
///
/// PURE METADATA. It reads no database, enumerates no connector, touches no Vault, source system, scheduler or Kafka, and
/// does not vary by tenant. Order is ordinal by <c>source_system</c> (the registry's identities, already ordinal), never
/// DI enumeration order.
/// </summary>
public sealed class ConnectorTypeCatalog(IConnectorAdapterResolver adapters)
{
    public IReadOnlyList<ConnectorTypeResponse> List()
    {
        var entries = new List<ConnectorTypeResponse>();
        foreach (var sourceSystem in adapters.RegisteredIdentities.Order(StringComparer.Ordinal))
        {
            if (!adapters.TryResolve(sourceSystem, out var adapter) || adapter is null) continue;
            var descriptor = adapter.Descriptor;
            if (descriptor.RegistrationProfile is not { } profile) continue;

            // A profile that would produce a REJECTED registration is a composition fault: fail closed, never serve it.
            profile.AssertConsistentWith(descriptor);
            entries.Add(ConnectorTypeResponse.From(descriptor, profile));
        }
        return entries;
    }
}
