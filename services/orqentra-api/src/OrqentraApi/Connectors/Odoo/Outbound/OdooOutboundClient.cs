namespace OrqentraApi.Connectors.Odoo.Outbound;

/// <summary>
/// The one named HTTP client every Odoo source call uses. Named in one place so the registration, the three
/// protocol clients and the composition tests cannot drift apart — before O2a the name existed only as a string
/// literal in the clients, matched nothing in the composition root, and silently produced a default client.
/// </summary>
public static class OdooOutboundClient
{
    public const string Name = "odoo";
}
