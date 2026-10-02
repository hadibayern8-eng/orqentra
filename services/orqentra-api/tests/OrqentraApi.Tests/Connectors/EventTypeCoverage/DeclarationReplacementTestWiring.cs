using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using OrqentraApi.Connectors;
using OrqentraApi.Connectors.Dynamics365BusinessCentral;
using OrqentraApi.Connectors.Framework.EventTypeCoverage;
using OrqentraApi.Connectors.Models;
using OrqentraApi.Connectors.Odoo;

namespace OrqentraApi.Tests.Connectors.EventTypeCoverage;

/// <summary>
/// An IN-MEMORY stand-in for the H1c declaration replacement, for the pre-H1c in-memory suites that edit a declaration
/// as part of ordinary connector behaviour (identity, multi-instance, reserved metadata, lifecycle). It applies the
/// candidate and the supplied fields exactly like the SQL path (reserved ues_mapping entries carried forward) and
/// nothing else. It does NOT prove coverage, the CAS, the audit or the transaction: the real
/// <see cref="ConnectorDeclarationReplacementService"/> is unit-tested in ConnectorDeclarationReplacementServiceTests and
/// proved on real PostgreSQL by the H1c harness spec.
/// </summary>
public sealed class InMemoryConnectorDeclarationReplacement(IConnectorRepository repository) : IConnectorDeclarationReplacement
{
    public int Calls { get; private set; }

    public async Task<ConnectorDeclarationReplacementOutcome> ReplaceAsync(
        string organizationId,
        Guid connectorId,
        IReadOnlyList<EventTypeDefinition> candidate,
        ConnectorSuppliedFieldUpdate otherFields,
        ConnectorDeclarationActor actor,
        CancellationToken ct = default)
    {
        Calls++;
        var record = await repository.FindAsync(connectorId, organizationId, ct)
            ?? throw new KeyNotFoundException($"Connector {connectorId} not found");

        record.EventTypeDefinitions = [.. candidate];
        if (otherFields.AuthMethod is not null) record.AuthMethod = otherFields.AuthMethod;
        if (otherFields.TransportMode is not null) record.TransportMode = otherFields.TransportMode;
        if (otherFields.PollingIntervalSec is not null) record.PollingIntervalSec = otherFields.PollingIntervalSec;
        if (otherFields.UesMapping is not null)
        {
            var merged = new Dictionary<string, Dictionary<string, string>>(otherFields.UesMapping, StringComparer.Ordinal);
            foreach (var key in ReservedConnectorMetadataKeys.All)
                if (record.UesMapping.TryGetValue(key, out var serverOwned)) merged[key] = serverOwned;
            record.UesMapping = merged;
        }
        if (otherFields.RetryPolicy is not null) record.RetryPolicy = otherFields.RetryPolicy;
        if (otherFields.RateLimitPolicy is not null) record.RateLimitPolicy = otherFields.RateLimitPolicy;
        if (otherFields.Version is not null) record.Version = otherFields.Version;
        if (otherFields.BackfillSupported is not null) record.BackfillSupported = otherFields.BackfillSupported;
        if (otherFields.IncrementalSyncSupported is not null) record.IncrementalSyncSupported = otherFields.IncrementalSyncSupported;
        if (otherFields.DataRetentionPolicy is not null) record.DataRetentionPolicy = otherFields.DataRetentionPolicy;
        if (otherFields.SyncLogRetentionDays is not null) record.SyncLogRetentionDays = otherFields.SyncLogRetentionDays;
        record.UpdatedAt = DateTimeOffset.UtcNow;
        await repository.UpdateAsync(record, ct);
        return new ConnectorDeclarationReplacementOutcome(ConnectorDeclarationReplacementStatus.Replaced, null, null);
    }
}

/// <summary>The REAL replacement service composed over a real PostgreSQL repository (for the live RLS suites).</summary>
public static class DeclarationReplacementTestWiring
{
    public static IConnectorDeclarationReplacement ForPostgres(PostgresConnectorRepository repository, IConfiguration configuration)
        => new ConnectorDeclarationReplacementService(
            repository,
            new ConnectorCurrentPlanCoverageSourceResolver(
            [
                new OdooCurrentPlanCoverageSource(new PostgresOdooDiscoveryRepository(configuration)),
                new BusinessCentralCurrentPlanCoverageSource(),
            ]),
            repository,
            NullLogger<ConnectorDeclarationReplacementService>.Instance);
}
