using System.Text.Json;
using Microsoft.Extensions.Logging;
using Npgsql;
using NpgsqlTypes;
using OrqentraApi.Connectors;
using OrqentraApi.Connectors.Framework.Configuration;
using OrqentraApi.Connectors.Odoo;

namespace OrqentraTools.LegacySnapshotCleanup;

public enum LegacySnapshotCleanupOutcome
{
    /// <summary>The snapshot was present and has been removed.</summary>
    Removed,

    /// <summary>The connector is eligible and the snapshot is already gone. Nothing was written.</summary>
    AlreadyClean,

    /// <summary>The connector is not eligible. Nothing was written.</summary>
    Refused,

    /// <summary>No such connector in that organization.</summary>
    NotFound,
}

/// <summary>
/// What happened, in terms an operator can act on. Carries no configuration values and no
/// credential material — only the coordinates and the durable numbers the decision was made from.
/// </summary>
public sealed record LegacySnapshotCleanupResult
{
    public required LegacySnapshotCleanupOutcome Outcome { get; init; }
    public required string Reason { get; init; }
    public ConnectorOwnershipState? Ownership { get; init; }
    public long? ConfigurationRevision { get; init; }
    public long? VerifiedConfigurationRevision { get; init; }
    public int? ConfigurationSchemaVersion { get; init; }
    public bool PendingSecretMutation { get; init; }
    public bool HadSnapshot { get; init; }

    /// <summary>Reserved ues_mapping keys remaining afterwards. NAMES only, never contents.</summary>
    public IReadOnlyList<string> RemainingMappingKeys { get; init; } = Array.Empty<string>();
}

/// <summary>
/// Removes the frozen <c>ues_mapping['_odoo_config']</c> snapshot from ONE exact connector.
///
/// WHY THIS EXISTS
///   D5-C adopted and activated the real Odoo connector, and deliberately KEPT the legacy snapshot
///   so a one-release deployment rollback stayed possible. D6 closes that window. Under
///   GENERIC_ACTIVE nothing reads the snapshot — execution resolves through the generic document —
///   so removing it changes no behaviour. It does destroy the rollback material, which is why this
///   is a deliberate, gated, audited operation rather than a line in a migration.
///
/// WHY IT IS NOT A MIGRATION AND NOT AN API
///   A migration would strip the key from EVERY connector, including the LEGACY_MANAGED and
///   LEGACY_ADOPTION_CANDIDATE rows that still execute from it — those connectors would simply
///   stop working. And an end-user API for a one-time deployment cleanup would outlive the cleanup.
///   This is an operator tool, matching the existing connector_secrets migration utility.
///
/// WHAT IT NEVER DOES
///   It never contacts Vault. It never reads, rotates or references a credential. It never touches
///   <c>credential_ref</c>, the revisions, the verification latch, or any ues_mapping key other
///   than the one reserved snapshot. It holds a row lock and re-decides under it, so a connector
///   that changes state concurrently is refused rather than raced.
/// </summary>
public sealed class LegacySnapshotCleaner(string connectionString, ILogger logger)
{
    private const string SnapshotKey = ReservedConnectorMetadataKeys.OdooConfig;
    private const string AuditAction = "connector.legacy_snapshot.removed";

    /// <summary>The schema version a GENERIC_ACTIVE Odoo document must currently conform to.</summary>
    private const int OdooSchemaVersion = OdooConfigurationProvider.CurrentSchemaVersion;

    /// <summary>READ-ONLY. Reports what a cleanup would decide, and writes nothing.</summary>
    public async Task<LegacySnapshotCleanupResult> PreflightAsync(
        Guid organizationId, Guid connectorId, CancellationToken ct = default)
    {
        await using var conn = new NpgsqlConnection(connectionString);
        await conn.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);

        var snapshot = await ReadAsync(conn, tx, organizationId, connectorId, forUpdate: false, ct);
        await tx.RollbackAsync(ct);

        if (snapshot is null)
            return new LegacySnapshotCleanupResult
            {
                Outcome = LegacySnapshotCleanupOutcome.NotFound,
                Reason  = "No connector with that id exists in that organization.",
            };

        var (row, keys) = snapshot.Value;
        var verdict = Evaluate(row);
        return Describe(verdict.outcome, verdict.reason, row, keys);
    }

    /// <summary>
    /// Removes the snapshot if — and only if — the connector is eligible under a row lock.
    ///
    /// The audit row is written INSIDE the same transaction. A failure to record the removal
    /// therefore rolls the removal back: an irreversible deletion of rollback material must not
    /// survive without a record that it happened.
    /// </summary>
    public async Task<LegacySnapshotCleanupResult> CleanAsync(
        Guid organizationId, Guid connectorId, string? actorUserId, string requestId,
        CancellationToken ct = default)
    {
        await using var conn = new NpgsqlConnection(connectionString);
        await conn.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);

        // audit_log is RLS-FORCED. Scoped to this transaction so a pooled connection cannot carry
        // the setting to whatever runs next.
        await using (var rls = conn.CreateCommand())
        {
            rls.Transaction = tx;
            rls.CommandText = "SELECT set_config('app.current_organization_id', @org, true)";
            rls.Parameters.AddWithValue("org", organizationId.ToString());
            await rls.ExecuteNonQueryAsync(ct);
        }

        // FOR UPDATE, then decide. Reading without the lock would let the connector enter a secret
        // mutation, or be adopted, between the decision and the write.
        var snapshot = await ReadAsync(conn, tx, organizationId, connectorId, forUpdate: true, ct);
        if (snapshot is null)
        {
            await tx.RollbackAsync(ct);
            return new LegacySnapshotCleanupResult
            {
                Outcome = LegacySnapshotCleanupOutcome.NotFound,
                Reason  = "No connector with that id exists in that organization.",
            };
        }

        var (row, keysBefore) = snapshot.Value;
        var (outcome, reason) = Evaluate(row);

        if (outcome != LegacySnapshotCleanupOutcome.Removed)
        {
            // Includes ALREADY_CLEAN. Nothing is written for a no-op: an audit row for a deletion
            // that did not happen is misleading history.
            await tx.RollbackAsync(ct);
            return Describe(outcome, reason, row, keysBefore);
        }

        // The eligibility clauses are repeated as WRITE predicates. Under the row lock they cannot
        // fail, and that is the point: if the lock is ever weakened, the write refuses rather than
        // silently acting on state that moved.
        int affected;
        await using (var del = conn.CreateCommand())
        {
            del.Transaction = tx;
            del.CommandText = @"
                UPDATE connectors
                   SET ues_mapping = ues_mapping - @key
                 WHERE id = @id
                   AND organization_id = @org
                   AND ues_mapping ? @key
                   AND pending_secret_mutation_id IS NULL
                   AND verified_configuration_revision IS NOT NULL
                   AND verified_configuration_revision = configuration_revision
                   AND configuration_schema_version = @schema";
            del.Parameters.AddWithValue("@id",     NpgsqlDbType.Uuid,    connectorId);
            del.Parameters.AddWithValue("@org",    NpgsqlDbType.Uuid,    organizationId);
            del.Parameters.AddWithValue("@key",    NpgsqlDbType.Text,    SnapshotKey);
            del.Parameters.AddWithValue("@schema", NpgsqlDbType.Integer, OdooSchemaVersion);
            affected = await del.ExecuteNonQueryAsync(ct);
        }

        if (affected != 1)
        {
            await tx.RollbackAsync(ct);
            return Describe(
                LegacySnapshotCleanupOutcome.Refused,
                "The connector changed state while the cleanup was deciding; nothing was removed.",
                row, keysBefore);
        }

        await WriteAuditAsync(conn, tx, organizationId, connectorId, actorUserId, requestId, row, ct);

        var keysAfter = await ReadMappingKeysAsync(conn, tx, organizationId, connectorId, ct);
        await tx.CommitAsync(ct);

        logger.LogInformation(
            "Legacy snapshot removed connector_id={ConnectorId} org={OrgId} revision={Revision}",
            connectorId, organizationId, row.ConfigurationRevision);

        return Describe(LegacySnapshotCleanupOutcome.Removed,
            "The frozen legacy snapshot was removed.", row, keysAfter);
    }

    /// <summary>
    /// THE GATE. Reuses the framework's own derivation rather than restating it: ownership comes
    /// from <see cref="ConnectorOwnershipRow.Ownership"/> and eligibility from
    /// <see cref="ConnectorOwnershipRow.IsOperationallyEligible"/>, so this tool cannot drift from
    /// the rule the API executes under.
    /// </summary>
    private static (LegacySnapshotCleanupOutcome outcome, string reason) Evaluate(
        ConnectorOwnershipRow row)
    {
        if (row.Ownership != ConnectorOwnershipState.GenericActive)
            return (LegacySnapshotCleanupOutcome.Refused,
                $"Ownership is {row.Ownership}, not GenericActive. Only a connector whose generic " +
                "configuration is verified and current may have its legacy snapshot removed — the " +
                "other states either still execute from it or may yet need to.");

        if (!row.IsOperationallyEligible(OdooSchemaVersion))
            return (LegacySnapshotCleanupOutcome.Refused,
                "The connector is not operationally eligible: a pending secret mutation, an " +
                "unverified current revision, or a stored document written for a different schema " +
                "version.");

        if (!row.HasLegacySnapshot)
            return (LegacySnapshotCleanupOutcome.AlreadyClean,
                "The connector is eligible and carries no legacy snapshot. Nothing to do.");

        return (LegacySnapshotCleanupOutcome.Removed, "Eligible.");
    }

    private static LegacySnapshotCleanupResult Describe(
        LegacySnapshotCleanupOutcome outcome, string reason,
        ConnectorOwnershipRow row, IReadOnlyList<string> keys)
        => new()
        {
            Outcome                       = outcome,
            Reason                        = reason,
            Ownership                     = row.Ownership,
            ConfigurationRevision         = row.ConfigurationRevision,
            VerifiedConfigurationRevision = row.VerifiedConfigurationRevision,
            ConfigurationSchemaVersion    = row.ConfigurationSchemaVersion,
            PendingSecretMutation         = row.PendingSecretMutationId is not null,
            HadSnapshot                   = row.HasLegacySnapshot,
            RemainingMappingKeys          = keys,
        };

    private static async Task<(ConnectorOwnershipRow row, IReadOnlyList<string> keys)?> ReadAsync(
        NpgsqlConnection conn, NpgsqlTransaction tx,
        Guid organizationId, Guid connectorId, bool forUpdate, CancellationToken ct)
    {
        await using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = @"
            SELECT source_system,
                   credential_ref,
                   configuration_schema_version,
                   configuration_revision,
                   verified_configuration_revision,
                   pending_secret_mutation_id,
                   (ues_mapping ? @key)                      AS has_snapshot,
                   COALESCE(
                     (SELECT array_agg(k ORDER BY k) FROM jsonb_object_keys(ues_mapping) AS k),
                     ARRAY[]::text[])                        AS mapping_keys
              FROM connectors
             WHERE id = @id AND organization_id = @org" + (forUpdate ? " FOR UPDATE" : "");
        cmd.Parameters.AddWithValue("@id",  NpgsqlDbType.Uuid, connectorId);
        cmd.Parameters.AddWithValue("@org", NpgsqlDbType.Uuid, organizationId);
        cmd.Parameters.AddWithValue("@key", NpgsqlDbType.Text, SnapshotKey);

        await using var reader = await cmd.ExecuteReaderAsync(ct);
        if (!await reader.ReadAsync(ct)) return null;

        var hasSnapshot = reader.GetBoolean(reader.GetOrdinal("has_snapshot"));

        var row = new ConnectorOwnershipRow
        {
            ConnectorId    = connectorId,
            OrganizationId = organizationId.ToString(),
            SourceSystem   = reader.GetString(reader.GetOrdinal("source_system")),
            CredentialRef  = reader.IsDBNull(reader.GetOrdinal("credential_ref"))
                ? null : reader.GetString(reader.GetOrdinal("credential_ref")),

            // Not read. Ownership and eligibility derive from the durable numbers, the marker and
            // the snapshot's PRESENCE — never from the document's contents — and this tool has no
            // business loading a tenant's configuration values to delete a metadata key.
            Configuration = ConnectorConfigurationDocument.Empty,

            ConfigurationSchemaVersion = reader.IsDBNull(reader.GetOrdinal("configuration_schema_version"))
                ? null : reader.GetInt32(reader.GetOrdinal("configuration_schema_version")),
            ConfigurationRevision = reader.GetInt64(reader.GetOrdinal("configuration_revision")),
            VerifiedConfigurationRevision = reader.IsDBNull(reader.GetOrdinal("verified_configuration_revision"))
                ? null : reader.GetInt64(reader.GetOrdinal("verified_configuration_revision")),
            PendingSecretMutationId = reader.IsDBNull(reader.GetOrdinal("pending_secret_mutation_id"))
                ? null : reader.GetGuid(reader.GetOrdinal("pending_secret_mutation_id")),
            PendingSecretMutationStartedAt = null,

            // PRESENCE is the whole signal. An empty marker dictionary is deliberate: the contents
            // are never needed here, and loading them would put frozen configuration in memory.
            LegacySnapshot = hasSnapshot
                ? new Dictionary<string, string>(StringComparer.Ordinal)
                : null,
            LegacyRuntimeHint  = null,
            GenericRuntimeHint = null,
        };

        var keys = (string[])reader.GetValue(reader.GetOrdinal("mapping_keys"));
        return (row, keys);
    }

    private static async Task<IReadOnlyList<string>> ReadMappingKeysAsync(
        NpgsqlConnection conn, NpgsqlTransaction tx,
        Guid organizationId, Guid connectorId, CancellationToken ct)
    {
        await using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = @"
            SELECT COALESCE(
                     (SELECT array_agg(k ORDER BY k) FROM jsonb_object_keys(ues_mapping) AS k),
                     ARRAY[]::text[])
              FROM connectors WHERE id = @id AND organization_id = @org";
        cmd.Parameters.AddWithValue("@id",  NpgsqlDbType.Uuid, connectorId);
        cmd.Parameters.AddWithValue("@org", NpgsqlDbType.Uuid, organizationId);
        return (string[])(await cmd.ExecuteScalarAsync(ct))!;
    }

    /// <summary>
    /// The mandatory record, through the existing audit_log infrastructure — no new table, no
    /// migration, no additional grant.
    ///
    /// SAFE FACTS ONLY. The removed key's NAME, the revision it was removed at, and who asked.
    /// Never the snapshot contents, never a credential reference, never a Vault path: an audit row
    /// outlives the thing it describes and is read by more people.
    /// </summary>
    private static async Task WriteAuditAsync(
        NpgsqlConnection conn, NpgsqlTransaction tx,
        Guid organizationId, Guid connectorId, string? actorUserId, string requestId,
        ConnectorOwnershipRow row, CancellationToken ct)
    {
        await using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = @"
            INSERT INTO audit_log
                (organization_id, actor_user_id, action, resource_type, resource_id, changes)
            VALUES
                (@org, @actor, @action, 'connector', @resource, @changes::jsonb)";
        cmd.Parameters.AddWithValue("@org", NpgsqlDbType.Uuid, organizationId);
        cmd.Parameters.Add(new NpgsqlParameter("@actor", NpgsqlDbType.Uuid)
        {
            Value = Guid.TryParse(actorUserId, out var actor) ? actor : (object)DBNull.Value,
        });
        cmd.Parameters.AddWithValue("@action",   AuditAction);
        cmd.Parameters.AddWithValue("@resource", connectorId.ToString());
        cmd.Parameters.AddWithValue("@changes", JsonSerializer.Serialize(new
        {
            removed_reserved_key   = SnapshotKey,
            configuration_revision = row.ConfigurationRevision,
            verified_configuration_revision = row.VerifiedConfigurationRevision,
            configuration_schema_version    = row.ConfigurationSchemaVersion,
            ownership_state = row.Ownership.ToString(),
            rollback_window = "closed",
            request_id      = requestId,
        }));

        // FAIL CLOSED, and check the ROW COUNT rather than trusting the absence of an exception.
        // An RLS policy that filters the row out, or a rule that swallows the insert, both return
        // zero affected rows without throwing - and committing then would delete irreversible
        // rollback material with no record that it happened.
        var written = await cmd.ExecuteNonQueryAsync(ct);
        if (written != 1)
            throw new InvalidOperationException(
                "The mandatory legacy-snapshot audit row was not written; the removal has been " +
                "rolled back. An irreversible deletion must not outlive its record.");
    }
}
