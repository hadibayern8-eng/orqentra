using System.Collections.Frozen;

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
    ///
    /// When <see cref="DeclarableEventTypes"/> is also set, every required type must be one of its members
    /// — a minimum the adapter does not permit declaring would make every registration impossible.
    /// </summary>
    public IReadOnlySet<string>? RequiredEventTypes
    {
        get => _requiredEventTypes;
        init
        {
            _requiredEventTypes = value;
            AssertRequiredWithinDeclarable();
        }
    }

    /// <summary>
    /// The CLOSED catalog of event types this adapter permits a connector registration to DECLARE, or null
    /// to leave declaration membership unchecked against the adapter.
    ///
    /// A PERMITTED VOCABULARY, NOT A MINIMUM. A registration may declare any SUBSET of it; what it may not do
    /// is declare an identifier outside it. The minimum, where an adapter has one, is
    /// <see cref="RequiredEventTypes"/> — an independent rule. An adapter whose emitted families depend on
    /// per-connector discovery (Odoo) publishes a catalog and NO minimum; an adapter whose families are fixed
    /// for every tenant (Business Central) publishes both.
    ///
    /// ONE PRODUCTION SOURCE. The entries are the same instances the adapter's own mapper stamps onto the
    /// events it emits, so the permitted vocabulary and the emitted vocabulary cannot drift apart. Compared
    /// ORDINALLY: no trimming, no case folding, no Unicode normalization.
    ///
    /// Invariants, enforced at construction: identifiers are unique, and every
    /// <see cref="RequiredEventTypes"/> entry is a member. A malformed catalog is refused, never repaired.
    /// </summary>
    public IReadOnlyList<DeclarableEventType>? DeclarableEventTypes
    {
        get => _declarableEventTypes;
        init
        {
            if (value is not null)
            {
                var seen = new HashSet<string>(StringComparer.Ordinal);
                foreach (var entry in value)
                {
                    if (entry is null)
                    {
                        throw new ConnectorAdapterRegistrationException(
                            $"The declarable event-type catalog for source system '{SourceSystem}' contains a null entry.");
                    }

                    if (!seen.Add(entry.EventType))
                    {
                        throw new ConnectorAdapterRegistrationException(
                            $"The declarable event-type catalog for source system '{SourceSystem}' declares " +
                            $"'{entry.EventType}' more than once. Catalog identifiers must be unique.");
                    }
                }

                _declarableIdentifiers = seen.ToFrozenSet(StringComparer.Ordinal);
            }
            else
            {
                _declarableIdentifiers = null;
            }

            _declarableEventTypes = value;
            AssertRequiredWithinDeclarable();
        }
    }

    private readonly IReadOnlySet<string>? _requiredEventTypes;
    private readonly IReadOnlyList<DeclarableEventType>? _declarableEventTypes;
    private readonly FrozenSet<string>? _declarableIdentifiers;

    /// <summary>
    /// AC-0 — what the registration catalog offers for a NEW connector of this adapter. Catalog metadata only:
    /// registration and update validation never read it (see <see cref="ConnectorRegistrationProfile"/>). Null means the
    /// adapter is not offered by the catalog.
    /// </summary>
    public ConnectorRegistrationProfile? RegistrationProfile { get; init; }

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

    /// <summary>
    /// How many of <paramref name="declaredEventTypes"/> are NOT members of the declarable catalog, compared
    /// ordinally with no normalization. Zero when the adapter publishes no catalog (unchecked).
    ///
    /// Returns a COUNT, never the offending values: those are unconstrained caller input, and the refusal
    /// must not echo them.
    /// </summary>
    public int CountUndeclarableEventTypes(IEnumerable<string> declaredEventTypes)
    {
        ArgumentNullException.ThrowIfNull(declaredEventTypes);

        if (_declarableIdentifiers is null) return 0;

        return declaredEventTypes.Count(declared => declared is null || !_declarableIdentifiers.Contains(declared));
    }

    /// <summary>
    /// The declarable identifiers in a stable ordinal order — server-owned values a refusal may name. Empty
    /// when the adapter publishes no catalog.
    /// </summary>
    public IReadOnlyList<string> DeclarableEventTypeIdentifiers()
        => _declarableIdentifiers is null
            ? []
            : _declarableIdentifiers.Order(StringComparer.Ordinal).ToList();

    private void AssertRequiredWithinDeclarable()
    {
        if (_declarableIdentifiers is null || _requiredEventTypes is null) return;

        var outside = _requiredEventTypes
            .Where(required => !_declarableIdentifiers.Contains(required))
            .Order(StringComparer.Ordinal)
            .ToList();

        if (outside.Count > 0)
        {
            throw new ConnectorAdapterRegistrationException(
                $"Source system '{SourceSystem}' requires event types its declarable catalog does not permit: " +
                $"{string.Join(", ", outside)}. Every required event type must be a catalog member.");
        }
    }

    private static bool Accepts(IReadOnlySet<string>? declared, string value)
        => declared is null || declared.Any(d => string.Equals(d, value, StringComparison.Ordinal));
}
