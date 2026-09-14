namespace OrqentraApi.Connectors.Framework;

/// <summary>
/// Identity, declared execution capabilities and registration metadata of one connector adapter.
///
/// ADAPTER IDENTITY IS <c>connectors.source_system</c>, MATCHED EXACTLY (ORDINAL).
/// This is not a new identity model — it is the one the codebase already dispatches on. Resolution
/// uses an ordinal, case-sensitive comparison ON PURPOSE: a looser match (trim/ignore-case) would
/// resolve an adapter for a record the source's own services would then fail to find, which is a
/// worse outcome than refusing outright. Since Phase B, registration also refuses any source_system
/// that is not an exact registered identity, so the free-text column cannot acquire a value no adapter
/// owns through the ordinary write path.
///
/// TWO KINDS OF TRUTH, DELIBERATELY KEPT APART.
///
///   <see cref="Capabilities"/>             what the adapter can EXECUTE today. Grows slice by slice
///                                           as operations are implemented, and gates every operation
///                                           through ConnectorAdapterBase.
///   <see cref="SupportedTransportModes"/>  which registration METADATA values describe this
///   <see cref="SupportedAuthMethods"/>      connector truthfully. Fixed by what the source system
///                                           IS, not by which operations have shipped.
///
/// Folding the second into the first is the mistake this split prevents. If transport_mode "polling"
/// required the Polling capability (scheduled execution) or the Sync capability, a connector could not
/// be registered and configured until the slice implementing sync landed — or it would have to declare
/// an unimplemented capability to get past registration. Neither is acceptable. Registration
/// consistency is validated against BOTH, generically, in <c>ConnectorService</c>; there is no
/// source-system branch anywhere on that path.
///
/// NULL MEANS UNCHECKED, NOT EMPTY. An adapter that leaves a registration set null keeps the
/// pre-existing behaviour for that field — only the shared contract vocabulary applies. That is the
/// compatibility default the Odoo adapter uses, so this extension changes no Odoo behaviour.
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
    /// erp | collaboration | it_infrastructure | industrial. Registration requires the client-supplied
    /// connector_type to equal this exactly.
    /// </summary>
    public required string ConnectorType { get; init; }

    /// <summary>What this adapter genuinely implements. See <see cref="ConnectorCapabilities"/>.</summary>
    public required ConnectorCapabilities Capabilities { get; init; }

    /// <summary>
    /// The registration <c>auth_method</c> values that describe this connector truthfully, or null to
    /// leave auth_method unchecked against the adapter. Compared ORDINALLY whatever comparer the set
    /// was built with — see <see cref="AcceptsAuthMethod"/>.
    /// </summary>
    public IReadOnlySet<string>? SupportedAuthMethods { get; init; }

    /// <summary>
    /// The registration <c>transport_mode</c> values that describe how this connector's data arrives,
    /// or null to leave transport_mode unchecked against the adapter.
    ///
    /// NOT AN EXECUTION CAPABILITY. "polling" here means "data is pulled"; it neither requires nor
    /// implies <see cref="ConnectorCapabilities.Polling"/>, which means scheduled execution exists.
    /// </summary>
    public IReadOnlySet<string>? SupportedTransportModes { get; init; }

    /// <summary>
    /// The event types this adapter's own execution will emit, and which a registration must therefore
    /// DECLARE — or null/empty to leave <c>event_type_definitions</c> unchecked against the adapter.
    ///
    /// A MINIMUM SET, NOT A WHITELIST. A registration may declare additional event types; it may not
    /// omit one of these. The connector contract requires an event type to be declared before events of
    /// that type are accepted, and a source whose emitted families are fixed in code is exactly the case
    /// where "declared" can be proven at registration instead of hoped for downstream.
    ///
    /// WHY REGISTRATION AND NOT DISPATCH. An executor may hold no connector or registration repository,
    /// so it cannot legitimately read the declaration at the moment it emits. Enforcing here means a
    /// connector that reaches execution has already been proven to declare what it will emit.
    ///
    /// Compared ORDINALLY, like every other registration set: <c>Sales_Order_Upserted</c> is a different
    /// identifier, not a spelling of <c>sales_order_upserted</c>.
    /// </summary>
    public IReadOnlySet<string>? RequiredEventTypes { get; init; }

    public bool Supports(ConnectorCapabilities capability) => Capabilities.HasFlag(capability);

    /// <summary>
    /// Whether <paramref name="authMethod"/> is acceptable registration metadata for this adapter.
    /// Always ORDINAL: a set constructed case-insensitively must not quietly relax the rule.
    /// </summary>
    public bool AcceptsAuthMethod(string authMethod) => Accepts(SupportedAuthMethods, authMethod);

    /// <summary>
    /// Whether <paramref name="transportMode"/> is acceptable registration metadata for this adapter.
    /// Always ORDINAL.
    /// </summary>
    public bool AcceptsTransportMode(string transportMode) => Accepts(SupportedTransportModes, transportMode);

    /// <summary>
    /// The required event types <paramref name="declaredEventTypes"/> does NOT contain, ordinally, in a
    /// stable ordinal order. Empty when the adapter requires none or the declaration covers them all.
    /// Returns the MISSING ones rather than a boolean so the refusal can name what is absent without
    /// echoing anything the caller submitted.
    /// </summary>
    public IReadOnlyList<string> MissingRequiredEventTypes(IEnumerable<string> declaredEventTypes)
    {
        ArgumentNullException.ThrowIfNull(declaredEventTypes);

        if (RequiredEventTypes is null || RequiredEventTypes.Count == 0) return [];

        var declared = declaredEventTypes.ToHashSet(StringComparer.Ordinal);

        return RequiredEventTypes
            .Where(required => !declared.Contains(required))
            .Order(StringComparer.Ordinal)
            .ToList();
    }

    private static bool Accepts(IReadOnlySet<string>? declared, string value)
        => declared is null || declared.Any(d => string.Equals(d, value, StringComparison.Ordinal));
}
