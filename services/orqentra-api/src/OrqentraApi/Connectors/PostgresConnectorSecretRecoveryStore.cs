using Npgsql;
using NpgsqlTypes;
using OrqentraApi.Connectors.Framework.Configuration;

namespace OrqentraApi.Connectors;

/// <summary>
/// PostgreSQL-backed recovery leases and discovery reads.
///
/// Runs as the ordinary <c>orqentra_api</c> runtime identity — non-superuser, non-BYPASSRLS. RLS
/// stays enabled and the tenant context is set on the SAME connection that runs the statement,
/// inside the same transaction. Every statement also carries an explicit
/// <c>organization_id = @org_id</c> predicate as defence in depth.
///
/// SEPARATE FROM <see cref="PostgresConnectorRepository"/> ON PURPOSE. A lease owns its connection
/// and transaction for the whole recovery action, including a Vault round-trip; the repository's
/// methods open, use and close a connection each. Mixing the two shapes in one class is how a
/// long-held lock ends up on an ordinary CRUD path by accident.
/// </summary>
public sealed class PostgresConnectorSecretRecoveryStore(IConfiguration config)
    : IConnectorSecretRecoveryStore
{
    private NpgsqlConnection CreateConnection()
    {
        var cs = config.GetConnectionString("Postgres")
            ?? throw new InvalidOperationException(
                "ConnectionStrings:Postgres is not configured. " +
                "Set it via environment variable ConnectionStrings__Postgres.");
        return new NpgsqlConnection(cs);
    }

    private static async Task SetOrgContextAsync(
        NpgsqlConnection conn, NpgsqlTransaction? tx, Guid orgGuid, CancellationToken ct)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        // orgGuid is a PARSED Guid, so its rendering cannot carry SQL. SET takes no parameters.
        cmd.CommandText = $"SET app.current_organization_id = '{orgGuid}'";
        await cmd.ExecuteNonQueryAsync(ct);
    }

    // ── Lease acquisition ─────────────────────────────────────────────────────

    /// <summary>
    /// THE ROW LOCK IS TAKEN WITHOUT THE EPOCH IN THE PREDICATE, AND THAT IS DELIBERATE.
    ///
    /// Adding <c>AND configuration_revision = @expected</c> to the locking SELECT would return zero
    /// rows for a stale precondition, which is indistinguishable from a connector that does not
    /// exist — so the caller would need a SECOND, UNLOCKED read to tell 404 from 412. That second
    /// read reintroduces exactly the time-of-check window this lock exists to remove, and it leaks
    /// cross-tenant existence through the difference between the two paths.
    ///
    /// Locking by (id, organization) and comparing the epoch under the lock is strictly stronger:
    /// the value compared cannot change while it is being compared.
    /// </summary>
    public async Task<IConnectorSecretRecoveryLease> AcquireAsync(
        string organizationId, Guid connectorId, long expectedRevision,
        CancellationToken ct = default)
    {
        if (!Guid.TryParse(organizationId, out var orgGuid))
            return PostgresConnectorSecretRecoveryLease.NotFound();

        var conn = CreateConnection();
        NpgsqlTransaction? tx = null;
        try
        {
            await conn.OpenAsync(ct);
            tx = await conn.BeginTransactionAsync(ct);
            await SetOrgContextAsync(conn, tx, orgGuid, ct);

            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = @"
                SELECT c.id,
                       c.source_system,
                       c.credential_ref,
                       c.configuration_revision,
                       c.verified_configuration_revision,
                       c.pending_secret_mutation_id,
                       c.pending_secret_mutation_started_at,
                       c.pending_secret_mutation_vault_base_version
                  FROM connectors c
                 WHERE c.id = @id AND c.organization_id = @org_id
                   FOR UPDATE";
            cmd.Parameters.AddWithValue("@id", NpgsqlDbType.Uuid, connectorId);
            cmd.Parameters.AddWithValue("@org_id", NpgsqlDbType.Uuid, orgGuid);

            long revision;
            long? verified;
            Guid? pending;
            DateTimeOffset? pendingAt;
            long? baseVersion;
            string sourceSystem;
            string? credentialRef;

            await using (var reader = await cmd.ExecuteReaderAsync(ct))
            {
                if (!await reader.ReadAsync(ct))
                {
                    // No row, no lock taken. Cross-tenant and nonexistent are the same answer.
                    await DisposeQuietlyAsync(tx, conn);
                    return PostgresConnectorSecretRecoveryLease.NotFound();
                }

                var verifiedCol = reader.GetOrdinal("verified_configuration_revision");
                var pendingCol = reader.GetOrdinal("pending_secret_mutation_id");
                var startedCol = reader.GetOrdinal("pending_secret_mutation_started_at");
                var baseCol = reader.GetOrdinal("pending_secret_mutation_vault_base_version");
                var credCol = reader.GetOrdinal("credential_ref");

                revision = reader.GetInt64(reader.GetOrdinal("configuration_revision"));
                verified = reader.IsDBNull(verifiedCol) ? null : reader.GetInt64(verifiedCol);
                pending = reader.IsDBNull(pendingCol) ? null : reader.GetGuid(pendingCol);
                pendingAt = reader.IsDBNull(startedCol)
                    ? null
                    : reader.GetFieldValue<DateTimeOffset>(startedCol);
                baseVersion = reader.IsDBNull(baseCol) ? null : reader.GetInt64(baseCol);
                sourceSystem = reader.GetString(reader.GetOrdinal("source_system"));
                credentialRef = reader.IsDBNull(credCol) ? null : reader.GetString(credCol);
            }

            // Classification happens under the lock, so none of these values can move underneath it.
            var status = revision != expectedRevision
                ? ConnectorRecoveryLeaseStatus.PreconditionStale
                : pending is null
                    ? ConnectorRecoveryLeaseStatus.NothingPending
                    : baseVersion is null
                        ? ConnectorRecoveryLeaseStatus.RecoveryUnavailable
                        : ConnectorRecoveryLeaseStatus.Fenceable;

            var lease = new PostgresConnectorSecretRecoveryLease(
                conn, tx, orgGuid, connectorId, status)
            {
                SourceSystem = sourceSystem,
                ConfigurationRevision = revision,
                IsConfigurationVerified = verified is not null && verified == revision,
                PendingSince = pendingAt,
                PendingOperationId = pending,
                PendingVaultBaseVersion = baseVersion,
                CredentialRef = credentialRef,
            };

            // A lock is only worth holding while recovery might still act. For every terminal
            // read-only classification, release it immediately rather than pinning a pooled
            // connection for the length of an HTTP response.
            if (status is not ConnectorRecoveryLeaseStatus.Fenceable)
                await lease.ReleaseWithoutCommitAsync();

            return lease;
        }
        catch
        {
            await DisposeQuietlyAsync(tx, conn);
            throw;
        }
    }

    private static async Task DisposeQuietlyAsync(NpgsqlTransaction? tx, NpgsqlConnection conn)
    {
        if (tx is not null) await tx.DisposeAsync();
        await conn.DisposeAsync();
    }

    // ── Discovery: PostgreSQL only, never Vault ───────────────────────────────

    public async Task<IReadOnlyList<ConnectorRecoveryStatusSnapshot>> ListPendingAsync(
        string organizationId, int limit, CancellationToken ct = default)
    {
        if (!Guid.TryParse(organizationId, out var orgGuid)) return [];

        await using var conn = CreateConnection();
        await conn.OpenAsync(ct);
        await SetOrgContextAsync(conn, null, orgGuid, ct);

        using var cmd = conn.CreateCommand();
        // pending_secret_mutation_id appears ONLY in the predicate. It is a fencing identity and is
        // never selected, never returned and never rendered.
        cmd.CommandText = @"
            SELECT c.id,
                   c.source_system,
                   c.configuration_revision,
                   c.verified_configuration_revision,
                   c.pending_secret_mutation_started_at,
                   (c.pending_secret_mutation_vault_base_version IS NULL) AS legacy_unfenceable
              FROM connectors c
             WHERE c.organization_id = @org_id
               AND c.pending_secret_mutation_id IS NOT NULL
             ORDER BY c.pending_secret_mutation_started_at ASC NULLS LAST, c.id ASC
             LIMIT @limit";
        cmd.Parameters.AddWithValue("@org_id", NpgsqlDbType.Uuid, orgGuid);
        cmd.Parameters.AddWithValue("@limit", NpgsqlDbType.Integer, Math.Clamp(limit, 1, 200));

        var results = new List<ConnectorRecoveryStatusSnapshot>();
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            var verifiedCol = reader.GetOrdinal("verified_configuration_revision");
            var startedCol = reader.GetOrdinal("pending_secret_mutation_started_at");
            var revision = reader.GetInt64(reader.GetOrdinal("configuration_revision"));
            var verified = reader.IsDBNull(verifiedCol) ? null : (long?)reader.GetInt64(verifiedCol);

            results.Add(new ConnectorRecoveryStatusSnapshot
            {
                ConnectorId = reader.GetGuid(reader.GetOrdinal("id")),
                SourceSystem = reader.GetString(reader.GetOrdinal("source_system")),
                ConfigurationRevision = revision,
                IsConfigurationVerified = verified is not null && verified == revision,
                PendingSince = reader.IsDBNull(startedCol)
                    ? null
                    : reader.GetFieldValue<DateTimeOffset>(startedCol),
                HasPendingMutation = true,
                IsLegacyUnfenceable = reader.GetBoolean(reader.GetOrdinal("legacy_unfenceable")),
            });
        }

        return results;
    }

    public async Task<ConnectorRecoveryStatusSnapshot?> GetStatusAsync(
        string organizationId, Guid connectorId, CancellationToken ct = default)
    {
        if (!Guid.TryParse(organizationId, out var orgGuid)) return null;

        await using var conn = CreateConnection();
        await conn.OpenAsync(ct);
        await SetOrgContextAsync(conn, null, orgGuid, ct);

        using var cmd = conn.CreateCommand();
        cmd.CommandText = @"
            SELECT c.source_system,
                   c.configuration_revision,
                   c.verified_configuration_revision,
                   c.pending_secret_mutation_started_at,
                   (c.pending_secret_mutation_id IS NOT NULL) AS has_pending,
                   (c.pending_secret_mutation_id IS NOT NULL
                    AND c.pending_secret_mutation_vault_base_version IS NULL) AS legacy_unfenceable
              FROM connectors c
             WHERE c.id = @id AND c.organization_id = @org_id";
        cmd.Parameters.AddWithValue("@id", NpgsqlDbType.Uuid, connectorId);
        cmd.Parameters.AddWithValue("@org_id", NpgsqlDbType.Uuid, orgGuid);

        await using var reader = await cmd.ExecuteReaderAsync(ct);
        if (!await reader.ReadAsync(ct)) return null;

        var verifiedCol = reader.GetOrdinal("verified_configuration_revision");
        var startedCol = reader.GetOrdinal("pending_secret_mutation_started_at");
        var revision = reader.GetInt64(reader.GetOrdinal("configuration_revision"));
        var verified = reader.IsDBNull(verifiedCol) ? null : (long?)reader.GetInt64(verifiedCol);

        return new ConnectorRecoveryStatusSnapshot
        {
            ConnectorId = connectorId,
            SourceSystem = reader.GetString(reader.GetOrdinal("source_system")),
            ConfigurationRevision = revision,
            IsConfigurationVerified = verified is not null && verified == revision,
            PendingSince = reader.IsDBNull(startedCol)
                ? null
                : reader.GetFieldValue<DateTimeOffset>(startedCol),
            HasPendingMutation = reader.GetBoolean(reader.GetOrdinal("has_pending")),
            IsLegacyUnfenceable = reader.GetBoolean(reader.GetOrdinal("legacy_unfenceable")),
        };
    }
}

/// <summary>
/// One recovery action's lock. Disposal without <see cref="CommitAsync"/> rolls the transaction
/// back and releases the row — which is exactly what must happen on a crash, and is why crash
/// safety still comes from the persisted marker rather than from this object.
/// </summary>
internal sealed class PostgresConnectorSecretRecoveryLease : IConnectorSecretRecoveryLease
{
    private readonly NpgsqlConnection? _conn;
    private readonly Guid _orgGuid;
    private NpgsqlTransaction? _tx;
    private bool _released;

    internal PostgresConnectorSecretRecoveryLease(
        NpgsqlConnection? conn, NpgsqlTransaction? tx, Guid orgGuid,
        Guid connectorId, ConnectorRecoveryLeaseStatus status)
    {
        _conn = conn;
        _tx = tx;
        _orgGuid = orgGuid;
        ConnectorId = connectorId;
        Status = status;
    }

    internal static PostgresConnectorSecretRecoveryLease NotFound()
        => new(null, null, Guid.Empty, Guid.Empty, ConnectorRecoveryLeaseStatus.NotFound)
        {
            SourceSystem = string.Empty,
        };

    public ConnectorRecoveryLeaseStatus Status { get; }
    public Guid ConnectorId { get; }
    public string SourceSystem { get; init; } = string.Empty;
    public long ConfigurationRevision { get; init; }
    public bool IsConfigurationVerified { get; init; }
    public DateTimeOffset? PendingSince { get; init; }
    public Guid? PendingOperationId { get; init; }
    public long? PendingVaultBaseVersion { get; init; }
    public string? CredentialRef { get; init; }

    public async Task<ConnectorSecretMutationCompletionOutcome> TryCompletePendingMutationAsync(
        CancellationToken ct = default)
    {
        if (_conn is null || _tx is null || _released || PendingOperationId is null)
            return ConnectorSecretMutationCompletionOutcome.NotFound();

        // The SAME owner-and-epoch compare-and-set the ordinary completion path uses. It runs on
        // THIS transaction rather than a fresh connection for a hard reason: a second connection
        // would block on the row lock this lease itself holds, and the recovery would deadlock
        // against itself until the command timeout.
        //
        // Both predicates are kept even though the lock already guarantees them. They cost nothing
        // and they mean this statement is still correct if it is ever executed without the lock.
        using var cmd = _conn.CreateCommand();
        cmd.Transaction = _tx;
        cmd.CommandText = @"
            UPDATE connectors c
               SET pending_secret_mutation_id                 = NULL,
                   pending_secret_mutation_started_at         = NULL,
                   pending_secret_mutation_vault_base_version = NULL
             WHERE c.id                          = @id
               AND c.organization_id             = @org_id
               AND c.configuration_revision      = @mutation_revision
               AND c.pending_secret_mutation_id  = @operation_id
            RETURNING c.configuration_revision";
        cmd.Parameters.AddWithValue("@id", NpgsqlDbType.Uuid, ConnectorId);
        cmd.Parameters.AddWithValue("@org_id", NpgsqlDbType.Uuid, _orgGuid);
        cmd.Parameters.AddWithValue("@mutation_revision", NpgsqlDbType.Bigint, ConfigurationRevision);
        cmd.Parameters.AddWithValue("@operation_id", NpgsqlDbType.Uuid, PendingOperationId.Value);

        var result = await cmd.ExecuteScalarAsync(ct);
        return result is null
            ? ConnectorSecretMutationCompletionOutcome.NotOwned(ConfigurationRevision)
            : ConnectorSecretMutationCompletionOutcome.Succeeded(Convert.ToInt64(result));
    }

    public async Task CommitAsync(CancellationToken ct = default)
    {
        if (_tx is null || _released) return;
        await _tx.CommitAsync(ct);
        _released = true;
    }

    internal async Task ReleaseWithoutCommitAsync()
    {
        if (_tx is null || _released) return;
        try { await _tx.RollbackAsync(); } catch { /* connection already gone */ }
        _released = true;
    }

    public async ValueTask DisposeAsync()
    {
        await ReleaseWithoutCommitAsync();
        if (_tx is not null) { await _tx.DisposeAsync(); _tx = null; }
        if (_conn is not null) await _conn.DisposeAsync();
    }
}
