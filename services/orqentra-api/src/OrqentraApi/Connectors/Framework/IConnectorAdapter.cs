namespace OrqentraApi.Connectors.Framework;

/// <summary>
/// The generic execution surface every connector implements, regardless of source system.
///
/// This is an EXECUTION contract, not a persistence or transport contract. It says what a connector
/// can be asked to do and what comes back; it says nothing about how the adapter stores state, what
/// HTTP/RPC dialect the source speaks, or how records map to the Universal Event Schema.
///
/// INVARIANTS EVERY IMPLEMENTATION MUST PRESERVE
///   1. Tenant scope. Every operation runs under <see cref="ConnectorExecutionContext"/> and must
///      scope all reads/writes to its OrganizationId. No adapter may offer an all-tenant path.
///   2. Credentials via reference only. Resolve secrets through connectors.credential_ref ->
///      ISecretStore (Vault). Never accept, return, or log plaintext credentials.
///   3. The ingest boundary is not negotiable. Events reach the platform by being published to the
///      orqentra-ingest raw-event API. An adapter must not produce to Kafka directly, must not
///      write to ClickHouse, and must not bypass UES validation.
///   4. Honest capabilities. Declare only what is implemented; unsupported operations throw
///      <see cref="ConnectorOperationNotSupportedException"/> rather than returning empty success.
///
/// Implement by deriving from <see cref="ConnectorAdapterBase"/>, which enforces (4) for you.
/// </summary>
public interface IConnectorAdapter
{
    /// <summary>Identity and declared capabilities. Must be stable for the lifetime of the process.</summary>
    ConnectorAdapterDescriptor Descriptor { get; }

    /// <summary>Validates credentials/reachability. Must not produce events.</summary>
    Task<ConnectorTestOutcome> TestConnectionAsync(
        ConnectorExecutionContext context, CancellationToken ct = default);

    /// <summary>Enumerates what exists on the tenant's source instance.</summary>
    Task<ConnectorDiscoveryOutcome> DiscoverAsync(
        ConnectorExecutionContext context, CancellationToken ct = default);

    /// <summary>Runs a sync cycle, publishing raw events through the ingest boundary.</summary>
    Task<ConnectorSyncOutcome> SyncAsync(
        ConnectorExecutionContext context, ConnectorSyncRequest request, CancellationToken ct = default);

    /// <summary>Re-derives or repairs previously ingested history.</summary>
    Task<ConnectorBackfillOutcome> BackfillAsync(
        ConnectorExecutionContext context, ConnectorBackfillRequest request, CancellationToken ct = default);

    /// <summary>
    /// Current health of the tenant's connector. Not capability-gated — every connector has health.
    /// </summary>
    Task<ConnectorHealthSnapshot> GetHealthAsync(
        ConnectorExecutionContext context, CancellationToken ct = default);
}
