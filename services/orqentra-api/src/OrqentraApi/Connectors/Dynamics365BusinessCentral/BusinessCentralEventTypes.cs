using System.Collections.Frozen;
using OrqentraApi.Connectors.Framework;

namespace OrqentraApi.Connectors.Dynamics365BusinessCentral;

/// <summary>
/// THE event families Business Central execution emits, as production constants.
///
/// ONE DEFINITION, THREE CONSUMERS. The adapter descriptor declares these as its required registration
/// vocabulary, the future sync mapper will stamp them onto the raw events it dispatches, and the
/// idempotency preimage names one of them per record. Before this type existed the only canonical
/// spelling lived in a test fixture, which meant the emitted vocabulary and the declared vocabulary
/// could drift apart without a single test failing.
///
/// FIXED, NOT CONFIGURED. Business Central's two approved v1 streams map to exactly one event family
/// each; there is no data-driven mapping engine and <c>ues_mapping</c> stays unconsumed, so these
/// values are decided in code and proven at registration rather than read from a connector row.
///
/// UPSERT SEMANTICS. Both are "_upserted" because standard-API polling observes current state: it
/// exposes no reliable deletion signal, so a connector that emitted a delete would be inventing one.
/// A status transition is simply another upserted version of the same record.
///
/// CHANGING A VALUE HERE IS A CONTRACT CHANGE, not a rename: registrations already carry the old
/// spelling, dispatch claims are permanent, and downstream classification keys off it.
/// </summary>
public static class BusinessCentralEventTypes
{
    /// <summary>One observed version of a Business Central sales order.</summary>
    public const string SalesOrderUpserted = "sales_order_upserted";

    /// <summary>One observed version of a Business Central item ledger entry.</summary>
    public const string InventoryLedgerEntryUpserted = "inventory_ledger_entry_upserted";

    /// <summary>
    /// The MINIMUM set a Business Central registration must declare. Ordinal by construction: a
    /// case-insensitive set here would silently accept an identifier the emitted events never use.
    /// </summary>
    public static readonly FrozenSet<string> Required =
        new[] { SalesOrderUpserted, InventoryLedgerEntryUpserted }.ToFrozenSet(StringComparer.Ordinal);

    /// <summary>
    /// A sales-order version, with the classification hints the mapper stamps onto it. The identifier is
    /// the constant above; the metadata lives ONLY here — <see cref="BusinessCentralEventMapper"/> reads
    /// every field it emits for this family from this entry.
    /// </summary>
    public static readonly DeclarableEventType SalesOrderUpsertedDefinition =
        new(SalesOrderUpserted, "commercial", "sales_order", "info", []);

    /// <summary>An item-ledger-entry version, with the classification hints the mapper stamps onto it.</summary>
    public static readonly DeclarableEventType InventoryLedgerEntryUpsertedDefinition =
        new(InventoryLedgerEntryUpserted, "inventory", "item_ledger_entry", "info", []);

    /// <summary>
    /// The DECLARABLE catalog — what a Business Central registration may declare. It equals the
    /// <see cref="Required"/> minimum: a connector's two stream toggles decide which of the two families it
    /// actually emits (see <see cref="BusinessCentralProducibleEventTypes"/>), and requiring both keeps every
    /// toggle combination covered — a single-stream connector over-declares, which is safe. There is no optional
    /// extra to declare.
    /// </summary>
    public static readonly IReadOnlyList<DeclarableEventType> Declarable =
        Array.AsReadOnly(new[] { SalesOrderUpsertedDefinition, InventoryLedgerEntryUpsertedDefinition });
}
