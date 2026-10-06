using System.Text.Json;
using System.Text.Json.Nodes;
using OrqentraApi.Connectors.Framework;

namespace OrqentraApi.Connectors.Odoo.Adapters;

/// <summary>
/// BUILD ORDER STEP 13, S13-1 — THE ENTITY SUBJECT OF ONE ODOO SOURCE MODEL: catalog metadata, exactly like
/// <see cref="IOdooModelSyncAdapter.EmittableEventTypes"/>.
///
/// KEYED BY SOURCE MODEL, NEVER BY EVENT TYPE. <c>res.partner</c> emits three event types for the same record; its
/// entity class must not flip with them, so the descriptor lives on the model's adapter and not on a catalog entry.
///
/// THE ENTITY TYPE IS AN ADAPTER ASSERTION FROM THE APPROVED VOCABULARY ONLY. The constructor refuses any literal
/// outside <see cref="EntitySubjectTypes.Approved"/>; nothing at runtime — vendor data, configuration, the event type,
/// <c>source_system</c> or a display label — can supply or change it.
///
/// <see cref="NameField"/> names the Odoo field whose plain value is the subject's display name. It is transported
/// verbatim: no normalization happens here (the future resolver owns that), and no fallback ever replaces a
/// missing value.
/// </summary>
public sealed record OdooEntitySubject
{
    /// <summary>The adapter-owned payload carrier for the entity class.</summary>
    public const string EntityTypeCarrier = "_source_entity_type";

    /// <summary>The adapter-owned payload carrier for the subject's plain display name.</summary>
    public const string EntityNameCarrier = "_source_entity_name";

    public OdooEntitySubject(string entityType, string nameField)
    {
        if (entityType is null || !EntitySubjectTypes.Approved.Contains(entityType))
            throw new ArgumentException(
                "An entity subject type must be one of the approved entity vocabulary literals.", nameof(entityType));
        ArgumentException.ThrowIfNullOrWhiteSpace(nameField);

        EntityType = entityType;
        NameField = nameField;
    }

    public string EntityType { get; }

    public string NameField { get; }

    // The SAME options the sync orchestrator and the backfill executor serialize an envelope with, so a stamped
    // envelope re-serializes to identical bytes for every property it already had.
    private static readonly JsonSerializerOptions EnvelopeOptions = new(JsonSerializerDefaults.Web);

    /// <summary>
    /// The usable subject name, or null. ONLY a string with at least one non-whitespace character counts. Odoo sends
    /// <c>False</c> for an empty char field, and <see cref="OdooRecordReader.GetStr"/> would turn that into the text
    /// "false" — an invented name — so this reader never goes through it. Missing, null, boolean, numeric and blank
    /// values are all unusable. A usable value is returned verbatim, untrimmed.
    /// </summary>
    internal static string? ReadUsableName(IReadOnlyDictionary<string, object?> record, string field)
        => record.TryGetValue(field, out var value) && value is string s && !string.IsNullOrWhiteSpace(s) ? s : null;

    /// <summary>
    /// THE ONE FINAL STAMPING STEP, run by <see cref="OdooAdapterBase.MapRecord"/> after the model's own mapper.
    ///
    /// <list type="bullet">
    ///   <item>No subject (every model but the catalog's eligible ones): the mapped event is returned AS IS — the same
    ///   object, never re-serialized, so its bytes and its idempotency preimage are exactly what they were.</item>
    ///   <item>Subject: any value the model's own mapper left under either reserved key is removed first. Then, with no
    ///   usable name, neither carrier is written (the two carriers are a PAIR: both valid or both absent); the
    ///   untouched object is returned when nothing had to be removed.</item>
    ///   <item>Otherwise both carriers are written into the envelope's <c>payload</c> object, with the type taken ONLY
    ///   from this descriptor and the name ONLY from the record's catalog-named field.</item>
    /// </list>
    ///
    /// Ineligible models are deliberately not re-serialized to look for reserved keys: every Odoo mapper builds its
    /// envelope from named fields and never copies vendor keys into it (proved fleet-wide by
    /// OdooEntitySubjectContractTests), so the check could only cost bytes it is required to preserve.
    ///
    /// A mapped event that is not the envelope shape this connector guarantees is returned unchanged rather than
    /// partially stamped; the dispatch path already classifies such a shape as a mapping fault.
    /// </summary>
    internal static AdapterEvent Stamp(
        AdapterEvent mapped, OdooEntitySubject? subject, IReadOnlyDictionary<string, object?> record)
    {
        if (subject is null) return mapped;

        if (JsonSerializer.SerializeToNode(mapped.Payload, EnvelopeOptions) is not JsonObject envelope
            || envelope["payload"] is not JsonObject payload)
            return mapped;

        // Whatever a model's own mapper left under the reserved keys is never trusted: it is removed first.
        var hadReserved = payload.Remove(EntityTypeCarrier) | payload.Remove(EntityNameCarrier);

        var name = ReadUsableName(record, subject.NameField);
        if (name is null)
            // No usable name: neither carrier. The untouched object is returned unless reserved keys had to go.
            return hadReserved ? mapped with { Payload = envelope } : mapped;

        payload[EntityTypeCarrier] = subject.EntityType;
        payload[EntityNameCarrier] = name;

        return mapped with { Payload = envelope };
    }
}
