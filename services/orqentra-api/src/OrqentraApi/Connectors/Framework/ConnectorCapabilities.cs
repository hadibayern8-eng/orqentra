namespace OrqentraApi.Connectors.Framework;

/// <summary>
/// What a connector adapter actually implements. Source-system independent.
///
/// An adapter declares only what it genuinely supports. Anything not declared fails loudly via
/// <see cref="ConnectorOperationNotSupportedException"/> rather than returning an empty success —
/// a silent no-op would be indistinguishable from "there was nothing to do", which is exactly the
/// failure mode this enum exists to prevent.
///
/// WHY THERE IS NO SEPARATE "FullSync" CAPABILITY
/// The roadmap's illustrative list named FullSync and IncrementalSync as separate capabilities.
/// Repository evidence does not support that split for the one adapter that exists: Odoo exposes a
/// single <c>SyncNowAsync</c> whose incrementality comes from (record id, write_date) idempotency
/// dedup rather than from a distinct full-vs-incremental API, and a full re-ingest is expressed as
/// a BACKFILL in <c>reset_sync_state</c> mode, not as a separate sync entry point. Modelling two
/// sync capabilities would therefore mean declaring one Odoo does not implement. <see cref="Sync"/>
/// is the operation; <see cref="IncrementalSync"/> refines how it behaves.
/// </summary>
[Flags]
public enum ConnectorCapabilities
{
    None = 0,

    /// <summary>Can validate credentials/reachability WITHOUT producing any event.</summary>
    TestConnection = 1 << 0,

    /// <summary>Can enumerate what entities/fields exist on the tenant's source instance.</summary>
    Discovery = 1 << 1,

    /// <summary>Can run a sync cycle that publishes raw events through the ingest boundary.</summary>
    Sync = 1 << 2,

    /// <summary>
    /// Sync only transfers new/changed records rather than everything every time. A refinement of
    /// <see cref="Sync"/>, never declared on its own.
    /// </summary>
    IncrementalSync = 1 << 3,

    /// <summary>Can re-derive or repair previously ingested history.</summary>
    Backfill = 1 << 4,

    /// <summary>
    /// Supports scheduled/timer-driven execution. An EXECUTION capability, not a registration
    /// transport: which transport_mode values an adapter accepts at registration is declared
    /// separately, by <see cref="ConnectorAdapterDescriptor.SupportedTransportModes"/>. A pull-based
    /// adapter with no scheduler accepts transport_mode "polling" without declaring this flag.
    /// </summary>
    Polling = 1 << 5,

    /// <summary>Accepts inbound source-initiated delivery (transport mode "webhook").</summary>
    Webhook = 1 << 6,

    /// <summary>Supports a streaming transport (transport mode "grpc_stream").</summary>
    GrpcStreaming = 1 << 7,
}

/// <summary>
/// The generic execution operations an adapter can expose. Used for reporting which operation an
/// outcome describes, and for precise "not supported" errors.
///
/// Health is deliberately NOT a capability: every connector record carries health state, so gating
/// it behind a flag would create a meaningless check every caller has to write.
/// </summary>
public enum ConnectorOperation
{
    TestConnection,
    Discovery,
    Sync,
    Backfill,
    Health,
}
