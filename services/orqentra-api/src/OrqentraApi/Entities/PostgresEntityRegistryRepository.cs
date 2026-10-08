using System.Data;
using Npgsql;
using NpgsqlTypes;

namespace OrqentraApi.Entities;

/// <summary>
/// The entity registry over PostgreSQL as the least-privilege <c>orqentra_api</c> role (Build Order Step 13, S13-6).
///
/// TENANCY. Every operation runs in ONE transaction whose first statement is
/// <c>set_config('app.current_organization_id', org, true)</c> — transaction-local, so a pooled connection never
/// carries a tenant past its request. The organization comes only from the validated token; FORCE RLS on all three
/// entity tables is the boundary, and the explicit <c>organization_id</c> predicates are defence in depth.
///
/// AUTHORITY (frozen S13-2 grant, docs/03 D-S13-17.6). Reads use only granted columns — the alias evidence digest and
/// the proposal evidence fingerprint are not granted at all. Writes are exactly: <c>entity_aliases.canonical_id</c>,
/// <c>entity_canonical (status, merged_into_id, merged_at)</c>, and the proposal review / supersede columns; the V044
/// transition guard independently binds <c>orqentra_api</c> to pending → approved | rejected | superseded
/// (<c>entity_merged</c>). This class never names the resolver's supersede reason and never inserts or deletes.
///
/// NO CACHE, NO KAFKA, NO REDIS. PostgreSQL is the authority for every read and decision; the resolver validates
/// cached canonical liveness against PostgreSQL itself, so a merge needs no cache delete. Stored events are never
/// rewritten: a merge is forward-only.
/// </summary>
public sealed class PostgresEntityRegistryRepository(IConfiguration config) : IEntityRegistryRepository
{
    /// <summary>Deadlock and serialization failure: the loser of a race, answered as 409 after rollback (D-S13-17.9).</summary>
    private static readonly IReadOnlySet<string> RaceLostStates = new HashSet<string>(StringComparer.Ordinal)
        { PostgresErrorCodes.DeadlockDetected, PostgresErrorCodes.SerializationFailure };

    private NpgsqlConnection CreateConnection()
        => new(config.GetConnectionString("Postgres")
               ?? throw new EntityRegistryIntegrityException("ConnectionStrings:Postgres is not configured."));

    // ── Reads ──────────────────────────────────────────────────────────────────────────────────────────────

    private const string AliasCountSql =
        "(SELECT count(*) FROM entity_aliases a WHERE a.organization_id = {0}.organization_id AND a.canonical_id = {0}.id)";

    private const string SourceSystemsSql =
        "ARRAY(SELECT DISTINCT a.source_system COLLATE \"C\" FROM entity_aliases a " +
        "WHERE a.organization_id = {0}.organization_id AND a.canonical_id = {0}.id ORDER BY 1)";

    public async Task<EntityPage> ListEntitiesAsync(Guid organizationId, EntityListQuery query, CancellationToken ct)
    {
        await using var conn = CreateConnection();
        await conn.OpenAsync(ct);
        await using var tx = await BeginReadAsync(conn, organizationId, ct);

        await using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = $@"
            SELECT c.id, c.name, c.type, c.status, c.created_at,
                   {string.Format(AliasCountSql, "c")} AS alias_count,
                   {string.Format(SourceSystemsSql, "c")} AS source_systems
              FROM entity_canonical c
             WHERE c.organization_id = @org
               AND c.status = @status
               AND (@type IS NULL OR c.type = @type)
               AND (@pattern IS NULL OR c.name_key LIKE @pattern ESCAPE '\')
               AND (@after_created IS NULL
                    OR c.created_at < @after_created
                    OR (c.created_at = @after_created AND c.id COLLATE ""C"" < @after_id COLLATE ""C""))
             ORDER BY c.created_at DESC, c.id COLLATE ""C"" DESC
             LIMIT @take";
        cmd.Parameters.AddWithValue("org", NpgsqlDbType.Uuid, organizationId);
        cmd.Parameters.AddWithValue("status", NpgsqlDbType.Text, query.Status);
        cmd.Parameters.AddWithValue("type", NpgsqlDbType.Text, (object?)query.Type ?? DBNull.Value);
        cmd.Parameters.AddWithValue("pattern", NpgsqlDbType.Text,
            query.SearchKey is null ? DBNull.Value : "%" + EscapeLike(query.SearchKey) + "%");
        AddAfter(cmd, query.After, NpgsqlDbType.Text);
        cmd.Parameters.AddWithValue("take", NpgsqlDbType.Integer, query.Limit + 1);

        var items = new List<EntityListItem>(query.Limit + 1);
        await using (var reader = await cmd.ExecuteReaderAsync(ct))
        {
            while (await reader.ReadAsync(ct))
            {
                items.Add(new EntityListItem(
                    Id: reader.GetString(0), Name: reader.GetString(1), Type: reader.GetString(2),
                    Status: reader.GetString(3), CreatedAt: Utc(reader, 4), AliasCount: reader.GetInt64(5),
                    SourceSystems: reader.GetFieldValue<string[]>(6)));
            }
        }
        await tx.CommitAsync(ct);

        var hasMore = items.Count > query.Limit;
        if (hasMore) items.RemoveAt(items.Count - 1);
        var next = hasMore ? new EntityRegistryCursor(EntityCursorKind.Entity, items[^1].CreatedAt, items[^1].Id) : null;
        return new EntityPage(items, next);
    }

    public async Task<EntityDetail?> GetEntityAsync(Guid organizationId, string entityId, CancellationToken ct)
    {
        await using var conn = CreateConnection();
        await conn.OpenAsync(ct);
        await using var tx = await BeginReadAsync(conn, organizationId, ct);

        string name, type, status;
        string? mergedIntoId;
        DateTimeOffset? mergedAt;
        DateTimeOffset createdAt;
        await using (var cmd = conn.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText = @"
                SELECT name, type, status, merged_into_id, merged_at, created_at
                  FROM entity_canonical
                 WHERE organization_id = @org AND id = @id";
            cmd.Parameters.AddWithValue("org", NpgsqlDbType.Uuid, organizationId);
            cmd.Parameters.AddWithValue("id", NpgsqlDbType.Text, entityId);
            await using var reader = await cmd.ExecuteReaderAsync(ct);
            if (!await reader.ReadAsync(ct)) return null; // unknown and foreign are the same: no tenant-visible row
            name = reader.GetString(0);
            type = reader.GetString(1);
            status = reader.GetString(2);
            mergedIntoId = reader.IsDBNull(3) ? null : reader.GetString(3);
            mergedAt = reader.IsDBNull(4) ? null : Utc(reader, 4);
            createdAt = Utc(reader, 5);
        }

        // The aliases of the entity AND of everything merged into it (docs/03 D-S13-8: a late alias committed to a
        // canonical retired meanwhile is shown under its survivor). One hop is complete: approval keeps every retired id
        // exactly one hop from an active one.
        const string members = @"
            WITH members AS (
                SELECT @id::text AS id
                UNION ALL
                SELECT m.id FROM entity_canonical m WHERE m.organization_id = @org AND m.merged_into_id = @id)";

        var aliases = new List<EntityAlias>();
        await using (var cmd = conn.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText = members + @"
                SELECT a.connector_id, a.source_system, a.source_model, a.source_id, a.link_method,
                       a.confidence_score, a.created_at
                  FROM entity_aliases a
                  JOIN members ON a.canonical_id = members.id
                 WHERE a.organization_id = @org
                 ORDER BY a.created_at, a.id
                 LIMIT @take";
            cmd.Parameters.AddWithValue("org", NpgsqlDbType.Uuid, organizationId);
            cmd.Parameters.AddWithValue("id", NpgsqlDbType.Text, entityId);
            cmd.Parameters.AddWithValue("take", NpgsqlDbType.Integer, EntityPaging.MaxDetailAliases + 1);
            await using var reader = await cmd.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                aliases.Add(new EntityAlias(
                    ConnectorId: reader.GetGuid(0), SourceSystem: reader.GetString(1), SourceModel: reader.GetString(2),
                    SourceId: reader.GetString(3), LinkMethod: reader.GetString(4),
                    ConfidenceScore: reader.GetDouble(5), CreatedAt: Utc(reader, 6)));
            }
        }

        long aliasCount, pendingCount;
        await using (var cmd = conn.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText = members + @"
                SELECT (SELECT count(*) FROM entity_aliases a JOIN members ON a.canonical_id = members.id
                         WHERE a.organization_id = @org),
                       (SELECT count(*) FROM entity_merge_proposals p
                         WHERE p.organization_id = @org AND p.status = 'pending'
                           AND (p.source_entity_id = @id OR p.target_entity_id = @id))";
            cmd.Parameters.AddWithValue("org", NpgsqlDbType.Uuid, organizationId);
            cmd.Parameters.AddWithValue("id", NpgsqlDbType.Text, entityId);
            await using var reader = await cmd.ExecuteReaderAsync(ct);
            await reader.ReadAsync(ct);
            aliasCount = reader.GetInt64(0);
            pendingCount = reader.GetInt64(1);
        }
        await tx.CommitAsync(ct);

        var truncated = aliases.Count > EntityPaging.MaxDetailAliases;
        if (truncated) aliases.RemoveAt(aliases.Count - 1);
        return new EntityDetail(entityId, name, type, status, mergedIntoId, mergedAt, createdAt, aliases, aliasCount,
            truncated, pendingCount);
    }

    public async Task<ProposalPage> ListProposalsAsync(Guid organizationId, ProposalListQuery query, CancellationToken ct)
    {
        await using var conn = CreateConnection();
        await conn.OpenAsync(ct);
        await using var tx = await BeginReadAsync(conn, organizationId, ct);

        await using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = $@"
            SELECT p.id, p.status, p.origin, p.confidence_score, p.evidence_type, p.created_at,
                   p.reviewed_at, p.reviewed_by, p.superseded_at, p.superseded_reason,
                   s.id, s.name, s.type, s.status, {string.Format(AliasCountSql, "s")}, {string.Format(SourceSystemsSql, "s")},
                   t.id, t.name, t.type, t.status, {string.Format(AliasCountSql, "t")}, {string.Format(SourceSystemsSql, "t")}
              FROM entity_merge_proposals p
              JOIN entity_canonical s ON s.organization_id = p.organization_id AND s.id = p.source_entity_id
              JOIN entity_canonical t ON t.organization_id = p.organization_id AND t.id = p.target_entity_id
             WHERE p.organization_id = @org
               AND p.status = @status
               AND (@after_created IS NULL
                    OR p.created_at < @after_created
                    OR (p.created_at = @after_created AND p.id < @after_id))
             ORDER BY p.created_at DESC, p.id DESC
             LIMIT @take";
        cmd.Parameters.AddWithValue("org", NpgsqlDbType.Uuid, organizationId);
        cmd.Parameters.AddWithValue("status", NpgsqlDbType.Text, query.Status);
        AddAfter(cmd, query.After, NpgsqlDbType.Uuid);
        cmd.Parameters.AddWithValue("take", NpgsqlDbType.Integer, query.Limit + 1);

        var items = new List<MergeProposal>(query.Limit + 1);
        await using (var reader = await cmd.ExecuteReaderAsync(ct))
        {
            while (await reader.ReadAsync(ct))
            {
                var status = reader.GetString(1);
                var source = Summary(reader, 10);
                var target = Summary(reader, 16);
                items.Add(new MergeProposal(
                    Id: reader.GetGuid(0), Status: status, Origin: reader.GetString(2),
                    ConfidenceScore: reader.GetDouble(3), EvidenceType: reader.GetString(4), CreatedAt: Utc(reader, 5),
                    ReviewedAt: reader.IsDBNull(6) ? null : Utc(reader, 6),
                    ReviewedBy: reader.IsDBNull(7) ? null : reader.GetGuid(7),
                    SupersededAt: reader.IsDBNull(8) ? null : Utc(reader, 8),
                    SupersededReason: reader.IsDBNull(9) ? null : reader.GetString(9),
                    // A pending proposal whose pair is no longer mergeable (an entity retired since, or a type mismatch):
                    // shown flagged; approving it is 409, rejecting it is allowed (docs/03 D-S13-8).
                    Stale: status == "pending" && !IsMergeable(source.Status, target.Status, source.Type, target.Type),
                    Source: source, Target: target));
            }
        }
        await tx.CommitAsync(ct);

        var hasMore = items.Count > query.Limit;
        if (hasMore) items.RemoveAt(items.Count - 1);
        var next = hasMore
            ? new EntityRegistryCursor(EntityCursorKind.Proposal, items[^1].CreatedAt, items[^1].Id.ToString())
            : null;
        return new ProposalPage(items, next);
    }

    // ── Decisions ──────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// Approval: the merge transaction (docs/03 D-S13-8, lock order D-S13-17.9), in ONE transaction as orqentra_api.
    ///
    ///   1. read the proposal WITHOUT a lock to learn its attributed alias (unknown / foreign → NotFound)
    ///   2. lock that alias FOR UPDATE         — the resolver's own first lock, so the two cannot interleave
    ///   3. lock the proposal FOR UPDATE; it must still be pending (else Conflict)
    ///   4. lock both canonicals FOR UPDATE in id order; both active and of one type (else Conflict)
    ///   5. move the retired (source) canonical's aliases to the survivor (target): canonical_id ONLY
    ///   6. lock the other pending proposals touching the retired canonical, in id order
    ///   7. take ONE decision timestamp — after every lock, so no row this transaction could see was created after it
    ///   8. re-point canonicals already merged into the retired one to the survivor (one hop, merged_at untouched)
    ///   9. retire the source: merged, merged_into_id = target, merged_at
    ///  10. approve the proposal: reviewed_by = the token's subject, reviewed_at
    ///  11. supersede the step-6 siblings: superseded_reason = entity_merged (never review metadata)
    ///  12. the audit record, then COMMIT
    ///
    /// THE TARGET SURVIVES, always: the direction is the one the proposal recorded; no request input can choose it.
    /// Any failure rolls everything back. A deadlock or serialization failure is a lost race: rollback, Conflict.
    /// </summary>
    public Task<ProposalDecision> ApproveAsync(
        Guid organizationId, Guid proposalId, EntityReviewActor actor, CancellationToken ct)
        => DecideAsync(organizationId, proposalId, async (conn, tx) =>
        {
            // 1.
            Guid subjectAliasId;
            await using (var cmd = Command(conn, tx, @"
                SELECT subject_alias_id FROM entity_merge_proposals WHERE organization_id = @org AND id = @id"))
            {
                cmd.Parameters.AddWithValue("org", NpgsqlDbType.Uuid, organizationId);
                cmd.Parameters.AddWithValue("id", NpgsqlDbType.Uuid, proposalId);
                var found = await cmd.ExecuteScalarAsync(ct);
                if (found is not Guid alias) return new ProposalDecision(ProposalDecisionStatus.NotFound, proposalId);
                subjectAliasId = alias;
            }

            // 2.
            await using (var cmd = Command(conn, tx, @"
                SELECT 1 FROM entity_aliases WHERE organization_id = @org AND id = @alias FOR UPDATE"))
            {
                cmd.Parameters.AddWithValue("org", NpgsqlDbType.Uuid, organizationId);
                cmd.Parameters.AddWithValue("alias", NpgsqlDbType.Uuid, subjectAliasId);
                await cmd.ExecuteScalarAsync(ct);
            }

            // 3.
            var locked = await LockProposalAsync(conn, tx, organizationId, proposalId, ct);
            if (locked is null) return new ProposalDecision(ProposalDecisionStatus.NotFound, proposalId);
            var (status, sourceId, targetId, confidence) = locked.Value;
            if (status != "pending") return new ProposalDecision(ProposalDecisionStatus.Conflict, proposalId);

            // 4.
            var canonicals = new Dictionary<string, (string Status, string Type)>(StringComparer.Ordinal);
            await using (var cmd = Command(conn, tx, @"
                SELECT id, status, type FROM entity_canonical
                 WHERE organization_id = @org AND id IN (@source, @target)
                 ORDER BY id COLLATE ""C""
                   FOR UPDATE"))
            {
                cmd.Parameters.AddWithValue("org", NpgsqlDbType.Uuid, organizationId);
                cmd.Parameters.AddWithValue("source", NpgsqlDbType.Text, sourceId);
                cmd.Parameters.AddWithValue("target", NpgsqlDbType.Text, targetId);
                await using var reader = await cmd.ExecuteReaderAsync(ct);
                while (await reader.ReadAsync(ct)) canonicals[reader.GetString(0)] = (reader.GetString(1), reader.GetString(2));
            }
            if (!canonicals.TryGetValue(sourceId, out var source) || !canonicals.TryGetValue(targetId, out var target)
                || !IsMergeable(source.Status, target.Status, source.Type, target.Type))
                return new ProposalDecision(ProposalDecisionStatus.Conflict, proposalId);

            // 5.
            int aliasesMoved;
            await using (var cmd = Command(conn, tx, @"
                UPDATE entity_aliases SET canonical_id = @target
                 WHERE organization_id = @org AND canonical_id = @source"))
            {
                cmd.Parameters.AddWithValue("org", NpgsqlDbType.Uuid, organizationId);
                cmd.Parameters.AddWithValue("source", NpgsqlDbType.Text, sourceId);
                cmd.Parameters.AddWithValue("target", NpgsqlDbType.Text, targetId);
                aliasesMoved = await cmd.ExecuteNonQueryAsync(ct);
            }

            // 6.
            var siblings = new List<Guid>();
            await using (var cmd = Command(conn, tx, @"
                SELECT id FROM entity_merge_proposals
                 WHERE organization_id = @org AND status = 'pending' AND id <> @id
                   AND (source_entity_id = @retired OR target_entity_id = @retired)
                 ORDER BY id
                   FOR UPDATE"))
            {
                cmd.Parameters.AddWithValue("org", NpgsqlDbType.Uuid, organizationId);
                cmd.Parameters.AddWithValue("id", NpgsqlDbType.Uuid, proposalId);
                cmd.Parameters.AddWithValue("retired", NpgsqlDbType.Text, sourceId);
                await using var reader = await cmd.ExecuteReaderAsync(ct);
                while (await reader.ReadAsync(ct)) siblings.Add(reader.GetGuid(0));
            }

            // 7.
            var decidedAt = await DecisionTimeAsync(conn, tx, ct);

            // 8.
            await using (var cmd = Command(conn, tx, @"
                UPDATE entity_canonical SET merged_into_id = @target
                 WHERE organization_id = @org AND status = 'merged' AND merged_into_id = @retired"))
            {
                cmd.Parameters.AddWithValue("org", NpgsqlDbType.Uuid, organizationId);
                cmd.Parameters.AddWithValue("retired", NpgsqlDbType.Text, sourceId);
                cmd.Parameters.AddWithValue("target", NpgsqlDbType.Text, targetId);
                await cmd.ExecuteNonQueryAsync(ct);
            }

            // 9.
            await using (var cmd = Command(conn, tx, @"
                UPDATE entity_canonical SET status = 'merged', merged_into_id = @target, merged_at = @decided
                 WHERE organization_id = @org AND id = @retired AND status = 'active'"))
            {
                cmd.Parameters.AddWithValue("org", NpgsqlDbType.Uuid, organizationId);
                cmd.Parameters.AddWithValue("retired", NpgsqlDbType.Text, sourceId);
                cmd.Parameters.AddWithValue("target", NpgsqlDbType.Text, targetId);
                cmd.Parameters.AddWithValue("decided", NpgsqlDbType.TimestampTz, decidedAt);
                ExpectOne(await cmd.ExecuteNonQueryAsync(ct), "retire the merged canonical");
            }

            // 10.
            await FinalizeProposalAsync(conn, tx, organizationId, proposalId, "approved", actor, decidedAt, ct);

            // 11.
            var superseded = 0;
            if (siblings.Count > 0)
            {
                await using var cmd = Command(conn, tx, @"
                    UPDATE entity_merge_proposals
                       SET status = 'superseded', superseded_at = @decided, superseded_reason = 'entity_merged'
                     WHERE organization_id = @org AND id = ANY(@ids) AND status = 'pending'");
                cmd.Parameters.AddWithValue("org", NpgsqlDbType.Uuid, organizationId);
                cmd.Parameters.AddWithValue("ids", NpgsqlDbType.Array | NpgsqlDbType.Uuid, siblings.ToArray());
                cmd.Parameters.AddWithValue("decided", NpgsqlDbType.TimestampTz, decidedAt);
                superseded = await cmd.ExecuteNonQueryAsync(ct);
                if (superseded != siblings.Count)
                    throw new EntityRegistryIntegrityException("A locked sibling proposal was not pending at supersession.");
            }

            // 12.
            await EntityMergeAuditWriter.WriteApprovedAsync(conn, tx, organizationId, proposalId, actor,
                survivorEntityId: targetId, retiredEntityId: sourceId, aliasesMoved, superseded, confidence, ct);

            return new ProposalDecision(ProposalDecisionStatus.Approved, proposalId, SurvivorEntityId: targetId,
                RetiredEntityId: sourceId);
        }, ct);

    /// <summary>
    /// Rejection: lock the proposal, require pending, record the operator review, audit — one transaction. No canonical,
    /// alias, evidence or attribution is touched. Rejecting a stale pending proposal is always allowed.
    /// </summary>
    public Task<ProposalDecision> RejectAsync(
        Guid organizationId, Guid proposalId, EntityReviewActor actor, CancellationToken ct)
        => DecideAsync(organizationId, proposalId, async (conn, tx) =>
        {
            var locked = await LockProposalAsync(conn, tx, organizationId, proposalId, ct);
            if (locked is null) return new ProposalDecision(ProposalDecisionStatus.NotFound, proposalId);
            var (status, sourceId, targetId, confidence) = locked.Value;
            if (status != "pending") return new ProposalDecision(ProposalDecisionStatus.Conflict, proposalId);

            var decidedAt = await DecisionTimeAsync(conn, tx, ct);
            await FinalizeProposalAsync(conn, tx, organizationId, proposalId, "rejected", actor, decidedAt, ct);
            await EntityMergeAuditWriter.WriteRejectedAsync(conn, tx, organizationId, proposalId, actor,
                sourceId, targetId, confidence, ct);
            return new ProposalDecision(ProposalDecisionStatus.Rejected, proposalId);
        }, ct);

    /// <summary>
    /// One decision transaction: tenant context first; commit only an Approved / Rejected outcome; every other outcome
    /// and every exception rolls back. A lost race (deadlock / serialization failure) is Conflict, never a 500.
    /// </summary>
    private async Task<ProposalDecision> DecideAsync(
        Guid organizationId, Guid proposalId,
        Func<NpgsqlConnection, NpgsqlTransaction, Task<ProposalDecision>> decide, CancellationToken ct)
    {
        await using var conn = CreateConnection();
        await conn.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        try
        {
            await SetTenantAsync(conn, tx, organizationId, ct);
            var decision = await decide(conn, tx);
            if (decision.Status is ProposalDecisionStatus.Approved or ProposalDecisionStatus.Rejected)
                await tx.CommitAsync(ct);
            else
                await tx.RollbackAsync(ct);
            return decision;
        }
        catch (PostgresException pe) when (RaceLostStates.Contains(pe.SqlState))
        {
            await SafeRollbackAsync(tx);
            return new ProposalDecision(ProposalDecisionStatus.Conflict, proposalId);
        }
        catch
        {
            await SafeRollbackAsync(tx);
            throw;
        }
    }

    private static async Task<(string Status, string SourceId, string TargetId, double Confidence)?> LockProposalAsync(
        NpgsqlConnection conn, NpgsqlTransaction tx, Guid organizationId, Guid proposalId, CancellationToken ct)
    {
        await using var cmd = Command(conn, tx, @"
            SELECT status, source_entity_id, target_entity_id, confidence_score
              FROM entity_merge_proposals
             WHERE organization_id = @org AND id = @id
               FOR UPDATE");
        cmd.Parameters.AddWithValue("org", NpgsqlDbType.Uuid, organizationId);
        cmd.Parameters.AddWithValue("id", NpgsqlDbType.Uuid, proposalId);
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        if (!await reader.ReadAsync(ct)) return null;
        return (reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.GetDouble(3));
    }

    private static async Task FinalizeProposalAsync(
        NpgsqlConnection conn, NpgsqlTransaction tx, Guid organizationId, Guid proposalId, string finalStatus,
        EntityReviewActor actor, DateTime decidedAt, CancellationToken ct)
    {
        await using var cmd = Command(conn, tx, @"
            UPDATE entity_merge_proposals
               SET status = @final, reviewed_by = @reviewer, reviewed_at = @decided
             WHERE organization_id = @org AND id = @id AND status = 'pending'");
        cmd.Parameters.AddWithValue("final", NpgsqlDbType.Text, finalStatus);
        cmd.Parameters.AddWithValue("reviewer", NpgsqlDbType.Uuid, actor.UserId);
        cmd.Parameters.AddWithValue("decided", NpgsqlDbType.TimestampTz, decidedAt);
        cmd.Parameters.AddWithValue("org", NpgsqlDbType.Uuid, organizationId);
        cmd.Parameters.AddWithValue("id", NpgsqlDbType.Uuid, proposalId);
        ExpectOne(await cmd.ExecuteNonQueryAsync(ct), "finalize the locked pending proposal");
    }

    /// <summary>
    /// The one decision timestamp of a transaction, taken AFTER every lock: a row this transaction can see was committed
    /// before it, so no decision is ever stamped earlier than the creation of a row it decides (the V044 guard refuses that).
    /// </summary>
    private static async Task<DateTime> DecisionTimeAsync(NpgsqlConnection conn, NpgsqlTransaction tx, CancellationToken ct)
    {
        await using var cmd = Command(conn, tx, "SELECT clock_timestamp()");
        return (DateTime)(await cmd.ExecuteScalarAsync(ct))!;
    }

    // ── helpers ────────────────────────────────────────────────────────────────────────────────────────────

    private static bool IsMergeable(string sourceStatus, string targetStatus, string sourceType, string targetType)
        => sourceStatus == "active" && targetStatus == "active" && string.Equals(sourceType, targetType, StringComparison.Ordinal);

    private static async Task<NpgsqlTransaction> BeginReadAsync(NpgsqlConnection conn, Guid organizationId, CancellationToken ct)
    {
        var tx = await conn.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        await using (var ro = Command(conn, tx, "SET TRANSACTION READ ONLY")) await ro.ExecuteNonQueryAsync(ct);
        await SetTenantAsync(conn, tx, organizationId, ct);
        return tx;
    }

    /// <summary>Transaction-local tenant context (is_local = true): discarded at commit or rollback.</summary>
    private static async Task SetTenantAsync(NpgsqlConnection conn, NpgsqlTransaction tx, Guid organizationId, CancellationToken ct)
    {
        await using var cmd = Command(conn, tx, "SELECT set_config('app.current_organization_id', @org, true)");
        cmd.Parameters.AddWithValue("org", NpgsqlDbType.Text, organizationId.ToString());
        await cmd.ExecuteNonQueryAsync(ct);
    }

    private static NpgsqlCommand Command(NpgsqlConnection conn, NpgsqlTransaction tx, string sql)
    {
        var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = sql;
        return cmd;
    }

    private static void AddAfter(NpgsqlCommand cmd, EntityRegistryCursor? after, NpgsqlDbType idType)
    {
        cmd.Parameters.AddWithValue("after_created", NpgsqlDbType.TimestampTz,
            after is null ? DBNull.Value : after.CreatedAt.UtcDateTime);
        cmd.Parameters.AddWithValue("after_id", idType,
            after is null ? DBNull.Value : idType == NpgsqlDbType.Uuid ? Guid.Parse(after.Id) : after.Id);
    }

    private static EntitySummary Summary(NpgsqlDataReader reader, int at)
        => new(reader.GetString(at), reader.GetString(at + 1), reader.GetString(at + 2), reader.GetString(at + 3),
            reader.GetInt64(at + 4), reader.GetFieldValue<string[]>(at + 5));

    private static DateTimeOffset Utc(NpgsqlDataReader reader, int ordinal)
        => new(DateTime.SpecifyKind(reader.GetDateTime(ordinal), DateTimeKind.Utc));

    /// <summary>LIKE metacharacters are matched literally: the search text is data, never a pattern.</summary>
    private static string EscapeLike(string value)
        => value.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_");

    private static void ExpectOne(int rows, string what)
    {
        if (rows != 1) throw new EntityRegistryIntegrityException($"Expected exactly one row to {what}; got {rows}.");
    }

    private static async Task SafeRollbackAsync(NpgsqlTransaction tx)
    {
        try { await tx.RollbackAsync(CancellationToken.None); } catch { /* the connection may already be broken */ }
    }
}
