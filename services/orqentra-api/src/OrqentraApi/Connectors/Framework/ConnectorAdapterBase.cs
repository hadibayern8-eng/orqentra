namespace OrqentraApi.Connectors.Framework;

/// <summary>
/// Base for connector adapters. Handles the parts every adapter would otherwise re-implement
/// (and eventually get subtly wrong): argument guards, capability enforcement, and explicit
/// failure for anything unsupported.
///
/// WHY A TEMPLATE METHOD RATHER THAN A PLAIN INTERFACE
/// Each public operation checks the declared capability first, then calls a protected *CoreAsync
/// that derived adapters override. That makes the two possible declaration/implementation drifts
/// both loud instead of silent:
///
///   - capability NOT declared, method overridden  -> the public method throws before reaching the
///     override, so an undeclared capability can never be exercised by accident;
///   - capability declared, method NOT overridden  -> the base *CoreAsync throws a wiring error
///     naming the operation, rather than the adapter advertising something that does nothing.
///
/// A future adapter that does not support, say, backfill simply does not override BackfillCoreAsync
/// and does not declare the flag. It writes no meaningless code, and callers get a precise error.
/// </summary>
public abstract class ConnectorAdapterBase : IConnectorAdapter
{
    public abstract ConnectorAdapterDescriptor Descriptor { get; }

    public Task<ConnectorTestOutcome> TestConnectionAsync(
        ConnectorExecutionContext context, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        EnsureCapability(ConnectorCapabilities.TestConnection, ConnectorOperation.TestConnection);
        return TestConnectionCoreAsync(context, ct);
    }

    public Task<ConnectorDiscoveryOutcome> DiscoverAsync(
        ConnectorExecutionContext context, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        EnsureCapability(ConnectorCapabilities.Discovery, ConnectorOperation.Discovery);
        return DiscoverCoreAsync(context, ct);
    }

    public Task<ConnectorSyncOutcome> SyncAsync(
        ConnectorExecutionContext context, ConnectorSyncRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(request);
        EnsureCapability(ConnectorCapabilities.Sync, ConnectorOperation.Sync);
        return SyncCoreAsync(context, request, ct);
    }

    public Task<ConnectorBackfillOutcome> BackfillAsync(
        ConnectorExecutionContext context, ConnectorBackfillRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(request);
        EnsureCapability(ConnectorCapabilities.Backfill, ConnectorOperation.Backfill);
        return BackfillCoreAsync(context, request, ct);
    }

    public Task<ConnectorHealthSnapshot> GetHealthAsync(
        ConnectorExecutionContext context, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        // Not capability-gated: every connector has health. See IConnectorAdapter.
        return GetHealthCoreAsync(context, ct);
    }

    protected virtual Task<ConnectorTestOutcome> TestConnectionCoreAsync(
        ConnectorExecutionContext context, CancellationToken ct)
        => throw NotImplemented(ConnectorOperation.TestConnection);

    protected virtual Task<ConnectorDiscoveryOutcome> DiscoverCoreAsync(
        ConnectorExecutionContext context, CancellationToken ct)
        => throw NotImplemented(ConnectorOperation.Discovery);

    protected virtual Task<ConnectorSyncOutcome> SyncCoreAsync(
        ConnectorExecutionContext context, ConnectorSyncRequest request, CancellationToken ct)
        => throw NotImplemented(ConnectorOperation.Sync);

    protected virtual Task<ConnectorBackfillOutcome> BackfillCoreAsync(
        ConnectorExecutionContext context, ConnectorBackfillRequest request, CancellationToken ct)
        => throw NotImplemented(ConnectorOperation.Backfill);

    protected virtual Task<ConnectorHealthSnapshot> GetHealthCoreAsync(
        ConnectorExecutionContext context, CancellationToken ct)
        => throw NotImplemented(ConnectorOperation.Health);

    /// <summary>Throws unless the adapter declared <paramref name="capability"/>.</summary>
    protected void EnsureCapability(ConnectorCapabilities capability, ConnectorOperation operation)
    {
        if (!Descriptor.Supports(capability))
        {
            throw new ConnectorOperationNotSupportedException(Descriptor.SourceSystem, operation);
        }
    }

    /// <summary>
    /// Declared-but-unimplemented. A wiring bug in the adapter itself, reported as such so it is
    /// not mistaken for "this source system cannot do that".
    /// </summary>
    private ConnectorOperationNotSupportedException NotImplemented(ConnectorOperation operation)
        => new(Descriptor.SourceSystem, operation,
            $"Connector adapter '{Descriptor.SourceSystem}' declares the {operation} capability but " +
            $"does not implement it. Override {operation}CoreAsync or stop declaring the capability.");
}
