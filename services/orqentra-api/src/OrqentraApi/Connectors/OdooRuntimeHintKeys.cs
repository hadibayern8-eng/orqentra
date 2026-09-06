namespace OrqentraApi.Connectors;

/// <summary>
/// The shape of the two reserved runtime-hint subtrees in <c>ues_mapping</c>.
///
/// These live beside <see cref="ReservedConnectorMetadataKeys"/> rather than in the Odoo namespace
/// because they describe the CONTRACT of a reserved metadata entry — the repository primitive that
/// patches them must know the revision stamp's key, and the persistence layer has no business
/// importing the Odoo domain to find out.
///
/// EVERY VALUE IS A STRING, including the revision. <c>ConnectorRecord.UesMapping</c> is
/// <c>Dictionary&lt;string, Dictionary&lt;string,string&gt;&gt;</c>, so a numeric JSON value would
/// break deserialization of the whole connector row — not just this subtree.
/// </summary>
public static class OdooRuntimeHintKeys
{
    /// <summary>
    /// The exact <c>configuration_revision</c> this detection was observed for. Present ONLY in the
    /// generic hint: the legacy hint describes a configuration that has no epoch.
    ///
    /// A consumer uses the generic hint only when this equals the connector's current revision.
    /// </summary>
    public const string ConfigurationRevision = "configuration_revision";

    /// <summary>The Odoo API dialect that authenticated successfully.</summary>
    public const string DetectedApiMode = "detected_api_mode";

    /// <summary>The Odoo product version reported during that authentication.</summary>
    public const string DetectedOdooVersion = "detected_odoo_version";
}
