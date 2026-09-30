namespace OrqentraApi.Connectors.Framework;

/// <summary>
/// ONE event type an adapter permits a connector registration to declare, with the registration-default
/// metadata that adapter's own mapper stamps onto the events of that type.
///
/// ADAPTER-OWNED, IMMUTABLE, TENANT-FREE. An instance describes what the adapter's CODE can emit — never a
/// connector, an organization, a credential or anything observed at runtime. Instances are declared once,
/// in the adapter's canonical catalog, and that catalog is consumed by the adapter's REAL mapper: the
/// identifier and metadata an event carries are read from the same instance the registration vocabulary
/// is read from, so the two cannot drift.
///
/// THE DEFAULTS ARE REGISTRATION METADATA, NOT RUNTIME CLASSIFICATION. <see cref="DefaultCategory"/>,
/// <see cref="DefaultSubcategory"/> and <see cref="DefaultSeverity"/> equal what the mapper already emits
/// as <c>_category</c> / <c>_subcategory</c> / <c>_preliminary_severity</c>. <see cref="DefaultAiTags"/> is
/// registration metadata only: a mapper that emits no tags keeps emitting none.
///
/// Registration checks ONLY <see cref="EventType"/> membership (ordinal). A registration's own default_*
/// values stay caller-configurable and are never required to equal these.
/// </summary>
public sealed record DeclarableEventType
{
    public DeclarableEventType(
        string eventType,
        string defaultCategory,
        string defaultSubcategory,
        string defaultSeverity,
        IReadOnlyList<string> defaultAiTags)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(eventType);
        ArgumentException.ThrowIfNullOrWhiteSpace(defaultCategory);
        ArgumentException.ThrowIfNullOrWhiteSpace(defaultSubcategory);
        ArgumentException.ThrowIfNullOrWhiteSpace(defaultSeverity);
        ArgumentNullException.ThrowIfNull(defaultAiTags);

        EventType = eventType;
        DefaultCategory = defaultCategory;
        DefaultSubcategory = defaultSubcategory;
        DefaultSeverity = defaultSeverity;
        // A private copy behind a read-only view: the caller's list cannot mutate the catalog afterwards.
        DefaultAiTags = Array.AsReadOnly(defaultAiTags.ToArray());
    }

    /// <summary>The identifier stamped as <c>payload._source_event_type</c>. Matched ORDINALLY everywhere.</summary>
    public string EventType { get; }

    public string DefaultCategory { get; }

    public string DefaultSubcategory { get; }

    /// <summary>One of the contract severities: critical | high | warning | info.</summary>
    public string DefaultSeverity { get; }

    public IReadOnlyList<string> DefaultAiTags { get; }
}
