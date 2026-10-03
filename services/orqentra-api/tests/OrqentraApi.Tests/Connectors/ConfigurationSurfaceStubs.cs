using OrqentraApi.Tests.Connectors.EventTypeCoverage;
using OrqentraApi.Connectors;
using OrqentraApi.Connectors.Framework.Configuration;

namespace OrqentraApi.Tests.Connectors;

/// <summary>
/// An in-memory configuration repository for the D4 HTTP surface tests.
///
/// It models the CAS predicates FAITHFULLY — the epoch check, the pending-marker check, and the
/// one-statement combination of document, schema version, epoch and marker. The real SQL is what
/// actually enforces them and the real-PostgreSQL suite proves that separately; this exists so the
/// HTTP contract and the orchestration ORDER can be driven deterministically without a database.
///
/// The one thing it must never do is be MORE permissive than the SQL, because a test that passes
/// here and would fail against PostgreSQL is worse than no test.
/// </summary>
public sealed class StubConfigurationRepository : IConnectorConfigurationRepository
{
    public sealed class Row
    {
        public required Guid ConnectorId { get; init; }
        public required string OrganizationId { get; init; }
        public ConnectorConfigurationDocument Document { get; set; } = ConnectorConfigurationDocument.Empty;
        public int? SchemaVersion { get; set; }
        public long Revision { get; set; }
        public long? VerifiedRevision { get; set; }
        public Guid? Pending { get; set; }
        public DateTimeOffset? PendingSince { get; set; }
        public long? BaseVersion { get; set; }

        /// <summary>
        /// The adapter identity this row describes. REQUIRED, and deliberately not defaulted.
        ///
        /// It defaulted to "odoo" in an earlier draft, and that quietly broke sixteen tests: the
        /// suite seeds source_system onto the CONNECTOR record, production reads it from the
        /// ownership row, and the double happily claimed a different one. A test double must not be
        /// able to say connector.SourceSystem = "d4test" while ownershipRow.SourceSystem = "odoo" —
        /// that is a state the database cannot produce.
        ///
        /// Missing identity now fails loudly rather than defaulting to a real adapter.
        /// </summary>
        public required string SourceSystem { get; set; }

        public string? CredentialRef { get; set; }

        /// <summary>
        /// The frozen legacy snapshot. NULL and EMPTY are DIFFERENT here, exactly as in the real
        /// row: absence is what separates "never legacy" from "legacy connector".
        /// </summary>
        public Dictionary<string, string>? LegacySnapshot { get; set; }

        public Dictionary<string, string>? LegacyHint { get; set; }
        public Dictionary<string, string>? GenericHint { get; set; }
    }

    public List<Row> Rows { get; } = [];

    /// <summary>
    /// When attached, connector IDENTITY (source system, credential reference) is read from the
    /// connector record instead of from the stub row.
    ///
    /// In production these are columns of ONE row, so a fixture that mutates only one half is
    /// describing a state PostgreSQL cannot hold. That divergence broke sixteen tests once and hid
    /// a seventeenth behind a plausible-looking assertion, so the double now removes the whole
    /// class of error rather than relying on every fixture to update both sides.
    /// </summary>
    public InMemoryConnectorRepository? Connectors { get; set; }

    /// <summary>Runtime-hint patches that were ACCEPTED. Refused ones are not recorded.</summary>
    public List<(string Key, long? Revision)> AcceptedHintPatches { get; } = [];

    /// <summary>How many times the combined write was called. Pins "one request, one statement".</summary>
    public int CombinedWrites { get; private set; }

    /// <summary>Set to make marker release fail, modelling the applied-but-still-blocked state.</summary>
    public bool FailCompletion { get; set; }

    /// <summary>Clears the counters between tests on a shared host.</summary>
    public void ResetCounters() => CombinedWrites = 0;

    private Row? Find(string org, Guid id)
        => Rows.FirstOrDefault(r => r.ConnectorId == id && r.OrganizationId == org);

    /// <summary>
    /// RUNTIME EVENT-TYPE H1c-F3 — the V042 <c>event_type_fence_generation</c> this double's ownership row reports.
    /// Defaults to the epoch generation 1. A test may set it to null or a non-positive value to model corruption,
    /// or advance it MID-RUN to model a declaration narrowing committed while a run is in flight.
    /// </summary>
    public long? EventTypeFenceGeneration { get; set; } = 1;

    public Task<ConnectorOwnershipRow?> GetOwnershipRowAsync(
        string org, Guid id, CancellationToken ct = default)
    {
        var row = Find(org, id);
        if (row is null) return Task.FromResult<ConnectorOwnershipRow?>(null);

        var record = Connectors?.FindAsync(id, org).GetAwaiter().GetResult();

        return Task.FromResult<ConnectorOwnershipRow?>(new ConnectorOwnershipRow
        {
            ConnectorId = id,
            OrganizationId = org,
            SourceSystem = record?.SourceSystem ?? row.SourceSystem,
            CredentialRef = record is not null ? record.CredentialRef : row.CredentialRef,
            Configuration = row.Document,
            ConfigurationSchemaVersion = row.SchemaVersion,
            ConfigurationRevision = row.Revision,
            VerifiedConfigurationRevision = row.VerifiedRevision,
            PendingSecretMutationId = row.Pending,
            PendingSecretMutationStartedAt = row.PendingSince,
            LegacySnapshot = row.LegacySnapshot,
            LegacyRuntimeHint = row.LegacyHint,
            GenericRuntimeHint = row.GenericHint,
            // Runtime Event-Type H1b: the record's stored declaration, as the real single-statement read returns it.
            EventTypeDefinitionsJson = CoverageTestSupport.DeclarationJson(record?.EventTypeDefinitions),
            EventTypeFenceGeneration = EventTypeFenceGeneration,
            // D-SI-1: the record's own flag, as the real single-statement read returns it (a stub row with no record is
            // an enabled connector, as every row created through the API starts).
            Enabled = record?.Enabled ?? true,
        });
    }

    /// <summary>
    /// The CAS predicates are reproduced FAITHFULLY, not approximated. A double that accepted every
    /// patch would make the staleness tests vacuous — they would pass against a double that cannot
    /// refuse anything.
    /// </summary>
    public Task<bool> TryPatchGenericRuntimeHintAsync(
        string org, Guid id, long testedRevision,
        IReadOnlyDictionary<string, string> hint, CancellationToken ct = default)
    {
        var row = Find(org, id);
        if (row is null) return Task.FromResult(false);
        if (row.Revision != testedRevision) return Task.FromResult(false);
        if (row.Pending is not null) return Task.FromResult(false);

        row.GenericHint = new Dictionary<string, string>(hint, StringComparer.Ordinal)
        {
            [OdooRuntimeHintKeys.ConfigurationRevision] = testedRevision.ToString(),
        };
        AcceptedHintPatches.Add((ReservedConnectorMetadataKeys.OdooRuntimeGeneric, testedRevision));
        return Task.FromResult(true);
    }

    public Task<bool> TryPatchLegacyRuntimeHintAsync(
        string org, Guid id,
        IReadOnlyDictionary<string, string> hint, CancellationToken ct = default)
    {
        var row = Find(org, id);
        if (row is null) return Task.FromResult(false);
        if (row.VerifiedRevision is not null) return Task.FromResult(false);
        if (row.LegacySnapshot is null) return Task.FromResult(false);
        if (row.Pending is not null) return Task.FromResult(false);

        row.LegacyHint = new Dictionary<string, string>(hint, StringComparer.Ordinal);
        AcceptedHintPatches.Add((ReservedConnectorMetadataKeys.OdooRuntimeLegacy, null));
        return Task.FromResult(true);
    }

    public Task<ConnectorConfigurationState?> GetConfigurationStateAsync(
        string org, Guid id, CancellationToken ct = default)
    {
        var row = Find(org, id);
        return Task.FromResult(row is null ? null : StateOf(row));
    }

    public Task<ConnectorConfigurationSnapshot?> GetConfigurationSnapshotAsync(
        string org, Guid id, CancellationToken ct = default)
    {
        var row = Find(org, id);
        return Task.FromResult(row is null
            ? null
            : new ConnectorConfigurationSnapshot
            {
                State = StateOf(row),
                HasPendingSecretMutation = row.Pending is not null,
                PendingSince = row.PendingSince,
            });
    }

    public Task<ConnectorSecretMutationState?> GetSecretMutationStateAsync(
        string org, Guid id, CancellationToken ct = default)
    {
        var row = Find(org, id);
        return Task.FromResult(row is null
            ? null
            : new ConnectorSecretMutationState
            {
                Revision = row.Revision,
                PendingOperationId = row.Pending,
                PendingStartedAt = row.PendingSince,
                PendingVaultBaseVersion = row.BaseVersion,
            });
    }

    public Task<ConnectorConfigurationWriteOutcome> TryReplaceConfigurationAsync(
        string org, Guid id, long expected, int schema,
        ConnectorConfigurationDocument document, CancellationToken ct = default)
        => TryReplaceConfigurationAndBeginSecretMutationAsync(
            org, id, expected, schema, document, null, null, ct);

    public Task<ConnectorConfigurationWriteOutcome> TryReplaceConfigurationAndBeginSecretMutationAsync(
        string org, Guid id, long expected, int schema, ConnectorConfigurationDocument document,
        Guid? operationId, long? vaultBaseVersion, CancellationToken ct = default)
    {
        CombinedWrites++;

        var row = Find(org, id);
        if (row is null) return Task.FromResult(ConnectorConfigurationWriteOutcome.NotFound());
        if (row.Revision != expected)
            return Task.FromResult(ConnectorConfigurationWriteOutcome.Conflict(row.Revision));
        if (row.Pending is not null)
            return Task.FromResult(ConnectorConfigurationWriteOutcome.MutationInProgress(row.Revision));

        var previous = row.Revision;

        // ONE epoch, whether or not a marker travels with it. Advancing twice here would let a
        // defect that produces N -> N+2 pass the HTTP tests.
        row.Revision++;
        row.SchemaVersion = schema;
        row.Document = document;

        if (operationId is not null)
        {
            row.Pending = operationId;
            row.PendingSince = DateTimeOffset.UtcNow;
            row.BaseVersion = vaultBaseVersion;
        }

        return Task.FromResult(ConnectorConfigurationWriteOutcome.Succeeded(previous, row.Revision));
    }

    public Task<ConnectorConfigurationWriteOutcome> TryBeginSecretMutationAsync(
        string org, Guid id, long expected, int schema, Guid operationId, long vaultBaseVersion,
        CancellationToken ct = default)
    {
        var row = Find(org, id);
        if (row is null) return Task.FromResult(ConnectorConfigurationWriteOutcome.NotFound());
        if (row.Revision != expected)
            return Task.FromResult(ConnectorConfigurationWriteOutcome.Conflict(row.Revision));
        if (row.Pending is not null)
            return Task.FromResult(ConnectorConfigurationWriteOutcome.MutationInProgress(row.Revision));
        if (row.Revision == 0)
            return Task.FromResult(ConnectorConfigurationWriteOutcome.NotAdopted(row.Revision));
        if (row.SchemaVersion != schema)
            return Task.FromResult(ConnectorConfigurationWriteOutcome.Conflict(row.Revision));

        var previous = row.Revision;
        row.Revision++;
        row.Pending = operationId;
        row.PendingSince = DateTimeOffset.UtcNow;
        row.BaseVersion = vaultBaseVersion;
        return Task.FromResult(ConnectorConfigurationWriteOutcome.Succeeded(previous, row.Revision));
    }

    public Task<ConnectorSecretMutationCompletionOutcome> TryCompleteSecretMutationAsync(
        string org, Guid id, long mutationRevision, Guid operationId, CancellationToken ct = default)
    {
        var row = Find(org, id);
        if (row is null) return Task.FromResult(ConnectorSecretMutationCompletionOutcome.NotFound());

        if (FailCompletion || row.Revision != mutationRevision || row.Pending != operationId)
            return Task.FromResult(ConnectorSecretMutationCompletionOutcome.NotOwned(row.Revision));

        row.Pending = null;
        row.PendingSince = null;
        row.BaseVersion = null;
        return Task.FromResult(ConnectorSecretMutationCompletionOutcome.Succeeded(row.Revision));
    }

    public Task<ConnectorVerificationWriteOutcome> TryMarkConfigurationVerifiedAsync(
        string org, Guid id, long expectedRevision, int expectedSchemaVersion,
        CancellationToken ct = default)
    {
        var row = Find(org, id);
        if (row is null) return Task.FromResult(ConnectorVerificationWriteOutcome.NotFound());
        if (row.Pending is not null)
            return Task.FromResult(ConnectorVerificationWriteOutcome.MutationInProgress(row.Revision));
        if (row.Revision != expectedRevision || row.SchemaVersion != expectedSchemaVersion)
            return Task.FromResult(ConnectorVerificationWriteOutcome.Stale(row.Revision));

        row.VerifiedRevision = expectedRevision;
        return Task.FromResult(ConnectorVerificationWriteOutcome.Succeeded(expectedRevision));
    }

    private static ConnectorConfigurationState StateOf(Row row)
        => new()
        {
            Configuration = row.Document,
            SchemaVersion = row.SchemaVersion,
            Revision = row.Revision,
            VerifiedRevision = row.VerifiedRevision,
        };
}

/// <summary>
/// Captures configuration audit calls without a database, and can fail the mandatory pre-action
/// write so the fail-closed path is drivable.
///
/// It also RECORDS EVERY PAYLOAD as text, which is what lets the disclosure tests assert that no
/// secret value, credential reference or Vault coordinate ever reaches an audit row.
/// </summary>
public sealed class StubConfigurationAudit : IConnectorConfigurationAudit
{
    public List<string> Actions { get; } = [];
    public List<string> Serialised { get; } = [];

    public Exception? FailRequestedWith { get; set; }
    public Exception? FailCompletedWith { get; set; }

    public int RequestedCount => Actions.Count(a => a == "requested");
    public int CompletedCount => Actions.Count(a => a == "completed");

    public Task WriteRequestedAsync(
        string organizationId, Guid connectorId, ConnectorConfigurationActor actor,
        string sourceSystem, long expectedRevision, int schemaVersion,
        IReadOnlyList<string> changedValueKeys,
        IReadOnlyList<ConnectorSecretAuditOperation> secretOperations, CancellationToken ct)
    {
        if (FailRequestedWith is not null) throw FailRequestedWith;

        Actions.Add("requested");
        Serialised.Add(
            $"org={organizationId} connector={connectorId} actor={actor.UserId} " +
            $"source={sourceSystem} expected={expectedRevision} schema={schemaVersion} " +
            $"values=[{string.Join(",", changedValueKeys)}] " +
            $"secrets=[{string.Join(",", secretOperations.Select(o => o.Key + ":" + o.Operation))}] " +
            $"request={actor.RequestId}");
        return Task.CompletedTask;
    }

    public Task WriteCompletedBestEffortAsync(
        string organizationId, Guid connectorId, ConnectorConfigurationActor actor,
        long expectedRevision, long? resultingRevision, string outcome, bool configurationApplied,
        string secretApplicationStatus, bool? markerCleared, CancellationToken ct)
    {
        // Deliberately THROWS. A stub that quietly returned would make the "an audit failure does
        // not turn applied work into a client failure" test vacuous - it would be asserting that
        // nothing happened rather than that the service absorbed something.
        if (FailCompletedWith is not null) throw FailCompletedWith;

        Actions.Add("completed");
        Serialised.Add(
            $"org={organizationId} connector={connectorId} actor={actor.UserId} " +
            $"expected={expectedRevision} revision={resultingRevision} outcome={outcome} " +
            $"applied={configurationApplied} secret={secretApplicationStatus} " +
            $"marker_cleared={markerCleared} request={actor.RequestId}");
        return Task.CompletedTask;
    }
}
