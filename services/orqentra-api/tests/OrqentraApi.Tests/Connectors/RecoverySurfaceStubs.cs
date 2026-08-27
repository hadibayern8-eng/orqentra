using OrqentraApi.Connectors.Framework.Configuration;
using OrqentraApi.Secrets;

namespace OrqentraApi.Tests.Connectors;

/// <summary>
/// An in-memory recovery store for the HTTP surface tests, modelling the two properties the
/// PostgreSQL implementation provides: classification of the recovery state, and exclusion of other
/// writers while a lease is held. Cross-tenant rows are simply invisible, which is what RLS plus the
/// explicit organization predicate produce against the real database.
/// </summary>
public sealed class StubRecoveryStore : IConnectorSecretRecoveryStore
{
    public sealed class Row
    {
        public required Guid ConnectorId { get; init; }
        public required string OrganizationId { get; init; }
        public string SourceSystem { get; init; } = "odoo";
        public long Revision { get; set; }
        public bool Verified { get; set; }
        public Guid? Pending { get; set; }
        public long? BaseVersion { get; set; }
        public DateTimeOffset? PendingSince { get; set; }
        public string? CredentialRef { get; init; }
    }

    public List<Row> Rows { get; } = [];

    /// <summary>
    /// Makes the marker release fail while everything before it succeeds — the state where Vault
    /// holds a fence that PostgreSQL never recorded. The connector stays blocked, and the caller
    /// must not describe it as recovered.
    /// </summary>
    public bool FailCompletion { get; set; }

    public int AcquireCalls { get; private set; }
    public int ListCalls { get; private set; }
    public int StatusCalls { get; private set; }

    private readonly SemaphoreSlim _lock = new(1, 1);

    private Row? Find(string org, Guid id)
        => Rows.FirstOrDefault(r => r.ConnectorId == id && r.OrganizationId == org);

    public async Task<IConnectorSecretRecoveryLease> AcquireAsync(
        string organizationId, Guid connectorId, long expectedRevision, CancellationToken ct = default)
    {
        AcquireCalls++;
        var row = Find(organizationId, connectorId);
        if (row is null)
            return new StubLease(null, null, ConnectorRecoveryLeaseStatus.NotFound, false);

        await _lock.WaitAsync(ct);

        var status = row.Revision != expectedRevision
            ? ConnectorRecoveryLeaseStatus.PreconditionStale
            : row.Pending is null
                ? ConnectorRecoveryLeaseStatus.NothingPending
                : row.BaseVersion is null
                    ? ConnectorRecoveryLeaseStatus.RecoveryUnavailable
                    : ConnectorRecoveryLeaseStatus.Fenceable;

        if (status is not ConnectorRecoveryLeaseStatus.Fenceable)
        {
            _lock.Release();
            return new StubLease(null, row, status, FailCompletion);
        }

        return new StubLease(_lock, row, status, FailCompletion);
    }

    public Task<IReadOnlyList<ConnectorRecoveryStatusSnapshot>> ListPendingAsync(
        string organizationId, int limit, CancellationToken ct = default)
    {
        ListCalls++;
        return Task.FromResult<IReadOnlyList<ConnectorRecoveryStatusSnapshot>>(
            Rows.Where(r => r.OrganizationId == organizationId && r.Pending is not null)
                .OrderBy(r => r.PendingSince)
                .Take(limit)
                .Select(Snapshot)
                .ToList());
    }

    public Task<ConnectorRecoveryStatusSnapshot?> GetStatusAsync(
        string organizationId, Guid connectorId, CancellationToken ct = default)
    {
        StatusCalls++;
        var row = Find(organizationId, connectorId);
        return Task.FromResult(row is null ? null : Snapshot(row));
    }

    private static ConnectorRecoveryStatusSnapshot Snapshot(Row r) => new()
    {
        ConnectorId = r.ConnectorId,
        SourceSystem = r.SourceSystem,
        ConfigurationRevision = r.Revision,
        IsConfigurationVerified = r.Verified,
        PendingSince = r.PendingSince,
        HasPendingMutation = r.Pending is not null,
        IsLegacyUnfenceable = r.Pending is not null && r.BaseVersion is null,
    };

    private sealed class StubLease(
        SemaphoreSlim? held, Row? row, ConnectorRecoveryLeaseStatus status, bool failCompletion)
        : IConnectorSecretRecoveryLease
    {
        private SemaphoreSlim? _held = held;

        public ConnectorRecoveryLeaseStatus Status => status;
        public Guid ConnectorId => row?.ConnectorId ?? Guid.Empty;
        public string SourceSystem => row?.SourceSystem ?? string.Empty;
        public long ConfigurationRevision => row?.Revision ?? 0;
        public bool IsConfigurationVerified => row?.Verified ?? false;
        public DateTimeOffset? PendingSince => row?.PendingSince;
        public Guid? PendingOperationId => row?.Pending;
        public long? PendingVaultBaseVersion => row?.BaseVersion;
        public string? CredentialRef => row?.CredentialRef;

        public Task<ConnectorSecretMutationCompletionOutcome> TryCompletePendingMutationAsync(
            CancellationToken ct = default)
        {
            if (row is null || row.Pending is null)
                return Task.FromResult(ConnectorSecretMutationCompletionOutcome.NotFound());

            if (failCompletion)
                return Task.FromResult(
                    ConnectorSecretMutationCompletionOutcome.NotOwned(row.Revision));

            row.Pending = null;
            row.BaseVersion = null;
            row.PendingSince = null;
            return Task.FromResult(
                ConnectorSecretMutationCompletionOutcome.Succeeded(row.Revision));
        }

        public Task CommitAsync(CancellationToken ct = default) => Task.CompletedTask;

        public ValueTask DisposeAsync()
        {
            if (_held is not null) { _held.Release(); _held = null; }
            return ValueTask.CompletedTask;
        }
    }
}

/// <summary>
/// A scriptable coordination store. Counts every call so a test can prove that a read path contacted
/// Vault zero times — the assertion that keeps status and discovery cheap.
/// </summary>
public sealed class StubCoordinationStore : IConnectorSecretCoordinationStore
{
    public int BaselineReads { get; private set; }
    public int Fences { get; private set; }
    public int Applies { get; private set; }
    public int TokenReads { get; private set; }

    public int TotalVaultCalls => BaselineReads + Fences + Applies + TokenReads;

    public ConnectorSecretPathState State { get; set; } = ConnectorSecretPathState.Active;
    public long Version { get; set; } = 3;
    public string? CoordinationToken { get; set; }

    public Exception? ThrowOnBaseline { get; set; }
    public Exception? ThrowOnFence { get; set; }

    /// <summary>
    /// Fails the CAS-bound mutation itself. D4 needs this to drive the two outcomes that must never
    /// be confused: a DEFINITE rejection, where the marker may be released, and an UNKNOWN outcome,
    /// where it must not be.
    /// </summary>
    public Exception? ThrowOnApply { get; set; }

    public Task<ConnectorSecretMutationBaseline> ReadMutationBaselineAsync(
        CredentialReference reference, CancellationToken ct = default)
    {
        BaselineReads++;
        if (ThrowOnBaseline is not null) throw ThrowOnBaseline;
        return Task.FromResult(new ConnectorSecretMutationBaseline
        { State = State, Version = Version });
    }

    public Task ApplyConditionalSecretChangesAsync(
        CredentialReference reference, ConnectorSecretMutationBaseline baseline,
        IReadOnlyList<SecretFieldChange> changes, string coordinationToken,
        CancellationToken ct = default)
    {
        Applies++;
        if (ThrowOnApply is not null) throw ThrowOnApply;
        AppliedChanges.AddRange(changes);
        Version = baseline.Version + 1;
        CoordinationToken = coordinationToken;
        return Task.CompletedTask;
    }

    /// <summary>Every change that reached the store. Used to prove Retain never travels.</summary>
    public List<SecretFieldChange> AppliedChanges { get; } = [];

    /// <summary>Returns the stub to its initial state, for suites that share one host.</summary>
    public void ResetForReuse()
    {
        BaselineReads = 0; Fences = 0; Applies = 0; TokenReads = 0;
        State = ConnectorSecretPathState.Active;
        Version = 3;
        CoordinationToken = null;
        ThrowOnBaseline = null; ThrowOnFence = null; ThrowOnApply = null;
        AppliedChanges.Clear();
    }

    public Task FenceAsync(
        CredentialReference reference, ConnectorSecretMutationBaseline baseline,
        string fenceToken, CancellationToken ct = default)
    {
        Fences++;
        if (ThrowOnFence is not null) throw ThrowOnFence;
        Version = baseline.Version + 1;
        State = ConnectorSecretPathState.Active;
        CoordinationToken = fenceToken;
        return Task.CompletedTask;
    }

    public Task<string?> ReadCoordinationTokenAsync(
        CredentialReference reference, CancellationToken ct = default)
    {
        TokenReads++;
        return Task.FromResult(CoordinationToken);
    }
}

/// <summary>Captures audit calls without a database, and can fail either write.</summary>
public sealed class StubRecoveryAudit : IConnectorSecretRecoveryAudit
{
    public List<string> Actions { get; } = [];
    public List<string> Serialised { get; } = [];
    public Exception? FailRequestedWith { get; set; }

    public Task WriteRequestedAsync(
        string organizationId, Guid connectorId, string? actorUserId, string sourceSystem,
        long configurationRevision, DateTimeOffset? pendingSince, string requestId,
        CancellationToken ct)
    {
        if (FailRequestedWith is not null) throw FailRequestedWith;
        Actions.Add(ConnectorSecretRecoveryAuditWriter.RequestedAction);
        Serialised.Add(string.Join("|",
            ConnectorSecretRecoveryAuditWriter.RequestedAction, organizationId, connectorId,
            actorUserId, sourceSystem, configurationRevision, pendingSince, requestId));
        return Task.CompletedTask;
    }

    public Task WriteCompletedBestEffortAsync(
        string organizationId, Guid connectorId, string? actorUserId,
        long configurationRevision, string outcome, bool markerCleared, string requestId,
        CancellationToken ct)
    {
        Actions.Add(ConnectorSecretRecoveryAuditWriter.CompletedAction);
        Serialised.Add(string.Join("|",
            ConnectorSecretRecoveryAuditWriter.CompletedAction, organizationId, connectorId,
            actorUserId, configurationRevision, outcome, markerCleared, requestId));
        return Task.CompletedTask;
    }
}
