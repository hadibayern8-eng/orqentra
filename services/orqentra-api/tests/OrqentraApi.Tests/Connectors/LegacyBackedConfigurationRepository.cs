using OrqentraApi.Tests.Connectors.EventTypeCoverage;
using OrqentraApi.Connectors;
using OrqentraApi.Connectors.Framework.Configuration;

namespace OrqentraApi.Tests.Connectors;

/// <summary>
/// A configuration repository backed by the SAME records as the connector repository.
///
/// WHY NOT TWO INDEPENDENT DOUBLES. In production the seven configuration columns and
/// <c>ues_mapping</c> live in one row, and the entire seven-state ownership model turns on reading
/// them from ONE row version. Two doubles that can disagree — a stub holding a revision while the
/// connector record holds a different <c>_odoo_config</c> — would let a test construct a state the
/// database cannot produce, and then prove behaviour about it.
///
/// So the legacy snapshot and the runtime hints are read straight out of the connector record's
/// <c>ues_mapping</c>, and only the columns that genuinely have no home on
/// <see cref="OrqentraApi.Connectors.Models.ConnectorRecord"/> are kept here.
/// </summary>
public sealed class LegacyBackedConfigurationRepository(InMemoryConnectorRepository connectors)
    : IConnectorConfigurationRepository
{
    private sealed class Columns
    {
        public ConnectorConfigurationDocument Document { get; set; } = ConnectorConfigurationDocument.Empty;
        public int? SchemaVersion { get; set; }
        public long Revision { get; set; }
        public long? VerifiedRevision { get; set; }
        public Guid? Pending { get; set; }
        public DateTimeOffset? PendingSince { get; set; }
        public long? BaseVersion { get; set; }
    }

    /// <summary>
    /// CONCURRENT, because concurrent readers really do reach it.
    ///
    /// This was a plain Dictionary, and <see cref="ColumnsFor"/> WRITES to it on a miss — so two
    /// simultaneous <c>GetOwnershipRowAsync</c> calls could corrupt it, throwing
    /// "Operations that change non-concurrent collections must have exclusive access".
    ///
    /// It surfaced when the sync cutover removed the Vault round trip that used to sit between the
    /// eligibility read and the overlap lock: that call had been accidentally serialising the two
    /// concurrent syncs in SyncNow_ConcurrentSyncs_SameConnector just enough to hide the race. The
    /// defect was always here — eligibility has always run BEFORE the lock, so concurrent syncs have
    /// always read ownership concurrently — and the production change only made it visible. Nothing in
    /// production was fixed or weakened for this; the DOUBLE is now thread-safe, as a double standing in
    /// for a real database always should have been.
    /// </summary>
    private readonly System.Collections.Concurrent.ConcurrentDictionary<Guid, Columns> _columns = new();

    private Columns ColumnsFor(Guid id) => _columns.GetOrAdd(id, _ => new Columns());

    /// <summary>Directly seeds configuration columns, for tests that need a specific state.</summary>
    public void SetColumns(
        Guid connectorId, long revision, int? schemaVersion = null,
        long? verifiedRevision = null, Guid? pending = null,
        ConnectorConfigurationDocument? document = null)
    {
        var c = ColumnsFor(connectorId);
        c.Revision = revision;
        c.SchemaVersion = schemaVersion;
        c.VerifiedRevision = verifiedRevision;
        c.Pending = pending;
        c.PendingSince = pending is null ? null : DateTimeOffset.UtcNow;
        if (document is not null) c.Document = document;
    }

    /// <summary>
    /// How many times the ONE ownership read has been performed against this instance.
    ///
    /// Exists so "exactly one ownership row version backs a resolution" and "nothing re-reads after
    /// the gate" are PROVEN rather than asserted from reading the code.
    /// </summary>
    public int OwnershipReads { get; private set; }

    /// <summary>
    /// RUNTIME EVENT-TYPE H1c-F3 — the V042 <c>event_type_fence_generation</c> this double's ownership row reports.
    /// Defaults to the epoch generation 1. A test may set it to null or a non-positive value to model corruption,
    /// or advance it MID-RUN to model a declaration narrowing committed while a run is in flight.
    /// </summary>
    public long? EventTypeFenceGeneration { get; set; } = 1;

    public async Task<ConnectorOwnershipRow?> GetOwnershipRowAsync(
        string organizationId, Guid connectorId, CancellationToken ct = default)
    {
        OwnershipReads++;
        var record = await connectors.FindAsync(connectorId, organizationId, ct);
        if (record is null) return null;

        var c = ColumnsFor(connectorId);

        // Read from the record's own mapping, exactly as the real single-statement read does.
        record.UesMapping.TryGetValue(ReservedConnectorMetadataKeys.OdooConfig, out var snapshot);
        record.UesMapping.TryGetValue(ReservedConnectorMetadataKeys.OdooRuntimeLegacy, out var legacyHint);
        record.UesMapping.TryGetValue(ReservedConnectorMetadataKeys.OdooRuntimeGeneric, out var genericHint);

        return new ConnectorOwnershipRow
        {
            ConnectorId = connectorId,
            OrganizationId = organizationId,
            SourceSystem = record.SourceSystem,
            CredentialRef = record.CredentialRef,
            Configuration = c.Document,
            ConfigurationSchemaVersion = c.SchemaVersion,
            ConfigurationRevision = c.Revision,
            VerifiedConfigurationRevision = c.VerifiedRevision,
            PendingSecretMutationId = c.Pending,
            PendingSecretMutationStartedAt = c.PendingSince,
            LegacySnapshot = snapshot,
            LegacyRuntimeHint = legacyHint,
            GenericRuntimeHint = genericHint,
            // Runtime Event-Type H1b: the record's stored declaration, as the real single-statement read returns it.
            EventTypeDefinitionsJson = CoverageTestSupport.DeclarationJson(record.EventTypeDefinitions),
            EventTypeFenceGeneration = EventTypeFenceGeneration,
            // D-SI-1: the record's own flag, as the real single-statement read returns it.
            Enabled = record.Enabled,
        };
    }

    /// <summary>Reproduces the real CAS predicates faithfully — a double that always accepted
    /// would make every staleness assertion vacuous.</summary>
    public async Task<bool> TryPatchGenericRuntimeHintAsync(
        string organizationId, Guid connectorId, long testedRevision,
        IReadOnlyDictionary<string, string> hint, CancellationToken ct = default)
    {
        var record = await connectors.FindAsync(connectorId, organizationId, ct);
        if (record is null) return false;

        var c = ColumnsFor(connectorId);
        if (c.Revision != testedRevision) return false;
        if (c.Pending is not null) return false;

        record.UesMapping[ReservedConnectorMetadataKeys.OdooRuntimeGeneric] =
            new Dictionary<string, string>(hint, StringComparer.Ordinal)
            {
                [OdooRuntimeHintKeys.ConfigurationRevision] = testedRevision.ToString(),
            };
        return true;
    }

    public async Task<bool> TryPatchLegacyRuntimeHintAsync(
        string organizationId, Guid connectorId,
        IReadOnlyDictionary<string, string> hint, CancellationToken ct = default)
    {
        var record = await connectors.FindAsync(connectorId, organizationId, ct);
        if (record is null) return false;

        var c = ColumnsFor(connectorId);
        if (c.VerifiedRevision is not null) return false;
        if (!record.UesMapping.ContainsKey(ReservedConnectorMetadataKeys.OdooConfig)) return false;
        if (c.Pending is not null) return false;

        record.UesMapping[ReservedConnectorMetadataKeys.OdooRuntimeLegacy] =
            new Dictionary<string, string>(hint, StringComparer.Ordinal);
        return true;
    }

    public async Task<ConnectorConfigurationState?> GetConfigurationStateAsync(
        string organizationId, Guid connectorId, CancellationToken ct = default)
    {
        var row = await GetOwnershipRowAsync(organizationId, connectorId, ct);
        return row is null ? null : new ConnectorConfigurationState
        {
            Configuration = row.Configuration,
            SchemaVersion = row.ConfigurationSchemaVersion,
            Revision = row.ConfigurationRevision,
            VerifiedRevision = row.VerifiedConfigurationRevision,
        };
    }

    public async Task<ConnectorConfigurationSnapshot?> GetConfigurationSnapshotAsync(
        string organizationId, Guid connectorId, CancellationToken ct = default)
    {
        var row = await GetOwnershipRowAsync(organizationId, connectorId, ct);
        return row is null ? null : new ConnectorConfigurationSnapshot
        {
            State = (await GetConfigurationStateAsync(organizationId, connectorId, ct))!,
            HasPendingSecretMutation = row.PendingSecretMutationId is not null,
            PendingSince = row.PendingSecretMutationStartedAt,
        };
    }

    public async Task<ConnectorConfigurationWriteOutcome> TryReplaceConfigurationAsync(
        string organizationId, Guid connectorId, long expectedRevision, int schemaVersion,
        ConnectorConfigurationDocument document, CancellationToken ct = default)
        => await TryReplaceConfigurationAndBeginSecretMutationAsync(
            organizationId, connectorId, expectedRevision, schemaVersion, document,
            secretMutationOperationId: null, vaultBaseVersion: null, ct);

    public async Task<ConnectorConfigurationWriteOutcome>
        TryReplaceConfigurationAndBeginSecretMutationAsync(
            string organizationId, Guid connectorId, long expectedRevision, int schemaVersion,
            ConnectorConfigurationDocument document, Guid? secretMutationOperationId,
            long? vaultBaseVersion, CancellationToken ct = default)
    {
        var record = await connectors.FindAsync(connectorId, organizationId, ct);
        if (record is null) return ConnectorConfigurationWriteOutcome.NotFound();

        var c = ColumnsFor(connectorId);
        if (c.Pending is not null)
            return ConnectorConfigurationWriteOutcome.MutationInProgress(c.Revision);
        if (c.Revision != expectedRevision)
            return ConnectorConfigurationWriteOutcome.Conflict(c.Revision);

        // ONE row image: document, schema, epoch, marker and baseline together.
        c.Document = document;
        c.SchemaVersion = schemaVersion;
        c.Revision = expectedRevision + 1;
        c.Pending = secretMutationOperationId;
        c.PendingSince = secretMutationOperationId is null ? null : DateTimeOffset.UtcNow;
        c.BaseVersion = vaultBaseVersion;
        return ConnectorConfigurationWriteOutcome.Succeeded(expectedRevision, c.Revision);
    }

    public async Task<ConnectorConfigurationWriteOutcome> TryBeginSecretMutationAsync(
        string organizationId, Guid connectorId, long expectedRevision, int expectedSchemaVersion,
        Guid operationId, long vaultBaseVersion, CancellationToken ct = default)
    {
        var record = await connectors.FindAsync(connectorId, organizationId, ct);
        if (record is null) return ConnectorConfigurationWriteOutcome.NotFound();

        var c = ColumnsFor(connectorId);
        if (c.Revision == 0) return ConnectorConfigurationWriteOutcome.NotAdopted(0);
        if (c.Pending is not null)
            return ConnectorConfigurationWriteOutcome.MutationInProgress(c.Revision);
        if (c.Revision != expectedRevision)
            return ConnectorConfigurationWriteOutcome.Conflict(c.Revision);

        c.Revision = expectedRevision + 1;
        c.Pending = operationId;
        c.PendingSince = DateTimeOffset.UtcNow;
        c.BaseVersion = vaultBaseVersion;
        return ConnectorConfigurationWriteOutcome.Succeeded(expectedRevision, c.Revision);
    }

    public Task<ConnectorSecretMutationCompletionOutcome> TryCompleteSecretMutationAsync(
        string organizationId, Guid connectorId, long mutationRevision, Guid operationId,
        CancellationToken ct = default)
    {
        var c = ColumnsFor(connectorId);
        if (c.Pending != operationId || c.Revision != mutationRevision)
            return Task.FromResult(ConnectorSecretMutationCompletionOutcome.NotOwned(ColumnsFor(connectorId).Revision));

        c.Pending = null;
        c.PendingSince = null;
        c.BaseVersion = null;
        return Task.FromResult(ConnectorSecretMutationCompletionOutcome.Succeeded(mutationRevision));
    }

    public Task<ConnectorSecretMutationState?> GetSecretMutationStateAsync(
        string organizationId, Guid connectorId, CancellationToken ct = default)
    {
        var c = ColumnsFor(connectorId);
        return Task.FromResult<ConnectorSecretMutationState?>(new ConnectorSecretMutationState
        {
            Revision = c.Revision,
            PendingOperationId = c.Pending,
            PendingStartedAt = c.PendingSince,
            PendingVaultBaseVersion = c.BaseVersion,
        });
    }

    public async Task<ConnectorVerificationWriteOutcome> TryMarkConfigurationVerifiedAsync(
        string organizationId, Guid connectorId, long expectedRevision, int expectedSchemaVersion,
        CancellationToken ct = default)
    {
        var record = await connectors.FindAsync(connectorId, organizationId, ct);
        if (record is null) return ConnectorVerificationWriteOutcome.NotFound();

        var c = ColumnsFor(connectorId);
        if (c.Pending is not null)
            return ConnectorVerificationWriteOutcome.MutationInProgress(c.Revision);

        // The ONLY assignable value is the epoch that was tested, and only while it is still
        // current with a matching schema — the property the whole stale-test race turns on.
        if (c.Revision != expectedRevision || c.SchemaVersion != expectedSchemaVersion)
            return ConnectorVerificationWriteOutcome.Stale(c.Revision);

        c.VerifiedRevision = expectedRevision;
        return ConnectorVerificationWriteOutcome.Succeeded(expectedRevision);
    }
}
