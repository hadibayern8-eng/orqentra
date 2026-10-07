import { randomUUID } from 'crypto';
import type { PoolClient } from 'pg';
import { newCanonicalId } from './canonical-id';
import { EntityType, isEntityType } from './entity-vocabulary';
import { proposalEvidenceFingerprint, subjectEvidenceDigest } from './evidence-digest';
import {
  CandidateRow,
  classifyMatch,
  MatchDecision,
  rankCandidates,
  TRIGRAM_PREFILTER_THRESHOLD,
  uniqueAutoLinkCandidate,
} from './matching-policy';
import { entityNameKey } from './name-key';
import { EntityRegistryFailure } from './registry-errors';
import {
  EntityRegistryResolution,
  ProposalOutcome,
  ReevaluationOutcome,
  RegistryOutcome,
} from './registry-result';
import { CANONICAL_UUID, EntitySubject } from './subject-carrier';

/**
 * BUILD ORDER STEP 13, S13-3 — THE PERSISTENT ENTITY REGISTRY CORE, as `orqentra_resolve`, against frozen V044.
 *
 * NOT MOUNTED. Nothing in the running service imports or constructs this (entity-registry-not-mounted.spec.ts). S13-4
 * owns the mount, the pool, its timeouts and the connection string; this class receives its pool by construction and
 * reads no environment.
 *
 * AUTHORITY. PostgreSQL decides: the alias identity UNIQUE (organization_id, connector_id, source_model, source_id),
 * U1 / U2 / U3 and the transition guard are final. Every operation is ONE transaction on ONE checked-out client with
 * a TRANSACTION-LOCAL tenant context; RLS (FORCE) is the tenant boundary and every statement repeats the organization
 * predicate as defence in depth. Every value is a bound parameter. Every column touched is inside the S13-2 resolver
 * column matrix.
 *
 * FAILURE (D-S13-9). Any connection, BEGIN, tenant-context, statement, row-shape, invariant, COMMIT or ROLLBACK
 * failure throws EntityRegistryFailure after the transaction is rolled back — never "not found", never a canonical.
 * The ONE handled conflict is SQLSTATE 23505 on the alias identity key: rollback, ONE retry from exact lookup, a
 * second loss throws. Proposal inserts use ON CONFLICT DO NOTHING, which absorbs unique violations (U1 / U2 / U3)
 * only — FK, RLS, check and connection errors still throw.
 *
 * At-least-once; exactly-once is NOT claimed.
 */

/** Every statement the core runs, and nothing else. Exported so a test pins the exact text. */
export const ENTITY_REGISTRY_SQL = Object.freeze({
  begin: 'BEGIN',
  commit: 'COMMIT',
  rollback: 'ROLLBACK',
  // `true`: TRANSACTION-LOCAL, so COMMIT / ROLLBACK clears it before the connection returns to the pool.
  setTenant: "SELECT set_config('app.current_organization_id', $1, true) AS organization_id",
  setTrigramThreshold: "SELECT set_config('pg_trgm.similarity_threshold', $1, true) AS threshold",

  // Exact identity → alias + its canonical + (if merged) the one-hop active survivor.
  exactLookup:
    'SELECT a.id AS alias_id, a.subject_evidence_digest, ' +
    'c.id AS canonical_id, c.name AS canonical_name, c.type AS canonical_type, c.status AS canonical_status, ' +
    'c.merged_into_id, s.id AS survivor_id, s.name AS survivor_name, s.type AS survivor_type, ' +
    's.status AS survivor_status ' +
    'FROM public.entity_aliases a ' +
    'JOIN public.entity_canonical c ON c.organization_id = a.organization_id AND c.id = a.canonical_id ' +
    'LEFT JOIN public.entity_canonical s ON s.organization_id = c.organization_id AND s.id = c.merged_into_id ' +
    'WHERE a.organization_id = $1 AND a.connector_id = $2 AND a.source_model = $3 AND a.source_id = $4',

  // One canonical + (if merged) its one-hop active survivor.
  canonical:
    'SELECT c.id AS canonical_id, c.name AS canonical_name, c.type AS canonical_type, c.status AS canonical_status, ' +
    'c.merged_into_id, s.id AS survivor_id, s.name AS survivor_name, s.type AS survivor_type, ' +
    's.status AS survivor_status ' +
    'FROM public.entity_canonical c ' +
    'LEFT JOIN public.entity_canonical s ON s.organization_id = c.organization_id AND s.id = c.merged_into_id ' +
    'WHERE c.organization_id = $1 AND c.id = $2',

  // Bounded pg_trgm RETRIEVAL ONLY (D-S13-12): same organization, same type, active, trigram pre-filter, the subject
  // excluded, deterministic order, LIMIT 50. similarity() orders; it is never returned and never the match score.
  candidates:
    'SELECT c.id, c.name_key FROM public.entity_canonical c ' +
    "WHERE c.organization_id = $1 AND c.type = $2 AND c.status = 'active' AND c.name_key % $3 " +
    'AND c.id IS DISTINCT FROM $4::text ' +
    'ORDER BY similarity(c.name_key, $3) DESC, c.id COLLATE "C" ASC ' +
    'LIMIT 50',

  // Same-source distinctness: does the candidate already hold an alias from the subject's own connector?
  sameConnectorAlias:
    'SELECT EXISTS (SELECT 1 FROM public.entity_aliases a ' +
    'WHERE a.organization_id = $1 AND a.canonical_id = $2 AND a.connector_id = $3) AS present',

  insertCanonical:
    'INSERT INTO public.entity_canonical (id, organization_id, name, name_key, type) VALUES ($1, $2, $3, $4, $5)',

  // founding_canonical_id = canonical_id at insert; a later merge moves canonical_id only.
  insertAlias:
    'INSERT INTO public.entity_aliases (id, canonical_id, founding_canonical_id, organization_id, connector_id, ' +
    'source_system, source_model, source_id, confidence_score, link_method, subject_evidence_digest) ' +
    'VALUES ($1, $2, $2, $3, $4, $5, $6, $7, $8, $9, $10)',

  insertProposal:
    'INSERT INTO public.entity_merge_proposals (organization_id, source_entity_id, target_entity_id, ' +
    'subject_alias_id, confidence_score, proposed_by, evidence_type, evidence_fingerprint, origin) ' +
    "VALUES ($1, $2, $3, $4, $5, 'system', 'name_similarity', $6, $7) " +
    'ON CONFLICT DO NOTHING RETURNING id',

  lockAlias:
    'SELECT a.id, a.canonical_id, a.subject_evidence_digest FROM public.entity_aliases a ' +
    'WHERE a.organization_id = $1 AND a.id = $2 FOR UPDATE',

  lockPendingForAlias:
    'SELECT p.id, p.source_entity_id, p.target_entity_id, p.evidence_fingerprint ' +
    'FROM public.entity_merge_proposals p ' +
    "WHERE p.organization_id = $1 AND p.subject_alias_id = $2 AND p.status = 'pending' FOR UPDATE",

  supersedePending:
    "UPDATE public.entity_merge_proposals SET status = 'superseded', superseded_at = now(), " +
    "superseded_reason = 'evidence_changed' WHERE organization_id = $1 AND id = $2 AND status = 'pending'",

  updateDigest:
    'UPDATE public.entity_aliases SET subject_evidence_digest = $1 ' +
    'WHERE organization_id = $2 AND id = $3 AND subject_evidence_digest = $4',
});

/** The alias identity UNIQUE whose 23505 — and only whose — is the handled concurrency outcome. */
export const ALIAS_IDENTITY_CONSTRAINT = 'entity_aliases_source_identity_key';

/** The one thing the core needs from a pool: a way to check out a single client. */
export interface EntityRegistryPool {
  connect(): Promise<PoolClient>;
}

/** Internal: the loser of the alias identity race. Never escapes `resolve`. */
class AliasIdentityConflict extends Error {}

interface ActiveCanonical {
  readonly id: string;
  readonly name: string;
  readonly type: EntityType;
}

interface ExactHit {
  readonly aliasId: string;
  readonly storedDigest: string;
  readonly active: ActiveCanonical;
}

export interface ExactAliasResolution {
  readonly aliasId: string;
  readonly canonicalId: string;
  readonly canonicalType: EntityType;
  readonly canonicalName: string;
}

interface PendingProposal {
  readonly id: string;
  readonly sourceEntityId: string;
  readonly targetEntityId: string;
  readonly evidenceFingerprint: string;
}

type Row = Record<string, unknown>;

const isString = (v: unknown): v is string => typeof v === 'string';

function shape(condition: boolean): asserts condition {
  if (!condition) throw new EntityRegistryFailure('row_shape');
}

function invalidState(condition: boolean): asserts condition {
  if (!condition) throw new EntityRegistryFailure('invalid_state');
}

/**
 * A canonical row (with its LEFT-JOINed survivor) → the ACTIVE canonical it resolves to. A merged canonical resolves
 * to its `merged_into_id` target, which V044's approval protocol keeps active and exactly one hop away; anything else
 * is an invalid registry state and throws.
 */
function activeCanonical(row: Row): ActiveCanonical {
  shape(isString(row.canonical_id) && isString(row.canonical_name) && isString(row.canonical_status));
  shape(isEntityType(row.canonical_type));
  if (row.canonical_status === 'active') {
    invalidState(row.merged_into_id === null && row.survivor_id === null);
    return { id: row.canonical_id, name: row.canonical_name, type: row.canonical_type };
  }
  invalidState(row.canonical_status === 'merged');
  invalidState(isString(row.survivor_id) && row.survivor_id === row.merged_into_id);
  invalidState(row.survivor_status === 'active');
  shape(isString(row.survivor_name) && isEntityType(row.survivor_type));
  return { id: row.survivor_id as string, name: row.survivor_name, type: row.survivor_type };
}

function assertCanonicalSubject(subject: EntitySubject): void {
  if (
    !CANONICAL_UUID.test(subject?.organizationId ?? '') ||
    !CANONICAL_UUID.test(subject.connectorId ?? '') ||
    !isEntityType(subject.entityType) ||
    !isString(subject.sourceModel) ||
    !isString(subject.sourceId) ||
    !isString(subject.sourceSystem) ||
    !isString(subject.subjectName)
  ) {
    throw new EntityRegistryFailure('subject_not_canonical');
  }
}

async function run(client: PoolClient, text: string, values: readonly unknown[]): Promise<{ rows: Row[]; rowCount: number }> {
  const result = await client.query(text, values as unknown[]);
  return { rows: result.rows as Row[], rowCount: result.rowCount ?? 0 };
}

export class PgEntityRegistry {
  constructor(
    private readonly pool: EntityRegistryPool,
    private readonly generateCanonicalId: () => string = newCanonicalId,
    private readonly generateAliasId: () => string = randomUUID,
  ) {}

  /**
   * Resolve one eligible subject to its persisted canonical (D-S13-4 steps 3–7), committing every registry write
   * before it returns. The caller writes the cache only after this resolves.
   */
  async resolve(subject: EntitySubject): Promise<RegistryOutcome> {
    assertCanonicalSubject(subject);
    const nameKey = entityNameKey(subject.subjectName);

    try {
      return await this.transaction(subject.organizationId, (client) => this.resolveOnce(client, subject, nameKey));
    } catch (error) {
      if (!(error instanceof AliasIdentityConflict)) throw error;
    }
    // The winner's alias is committed: exactly ONE retry, which takes the exact path.
    try {
      return await this.transaction(subject.organizationId, (client) => this.resolveOnce(client, subject, nameKey));
    } catch (error) {
      if (error instanceof AliasIdentityConflict) throw new EntityRegistryFailure('alias_conflict_unresolved', error);
      throw error;
    }
  }

  /**
   * Exact lookup on its own: the alias for (organization, connector, model, source id) and the ACTIVE canonical it
   * resolves to (one hop through `merged_into_id`), or null when no alias exists. A query failure THROWS — it never
   * reads as null.
   */
  async findExact(subject: EntitySubject): Promise<ExactAliasResolution | null> {
    assertCanonicalSubject(subject);
    const hit = await this.transaction(subject.organizationId, (client) => this.exactLookup(client, subject));
    return hit === null
      ? null
      : { aliasId: hit.aliasId, canonicalId: hit.active.id, canonicalType: hit.active.type, canonicalName: hit.active.name };
  }

  /** The bounded pg_trgm candidate retrieval on its own (D-S13-12): at most 50 rows, in database order. */
  async findCandidates(
    organizationId: string,
    entityType: EntityType,
    nameKey: string,
    excludeCanonicalId: string | null = null,
  ): Promise<CandidateRow[]> {
    if (!CANONICAL_UUID.test(organizationId) || !isEntityType(entityType) || !isString(nameKey)) {
      throw new EntityRegistryFailure('subject_not_canonical');
    }
    return this.transaction(organizationId, (client) =>
      this.candidates(client, organizationId, entityType, nameKey, excludeCanonicalId),
    );
  }

  // ── Transactions ───────────────────────────────────────────────────────────────────────────────────────────────

  /**
   * ONE client, ONE transaction: BEGIN → transaction-local tenant → work → COMMIT. Any failure after BEGIN is rolled
   * back on the same client. PESSIMISTIC: the client is destroyed unless COMMIT or ROLLBACK is observed to have ended
   * the transaction — only then is the connection provably free of this tenant's context.
   */
  private async transaction<T>(organizationId: string, work: (client: PoolClient) => Promise<T>): Promise<T> {
    let client: PoolClient;
    try {
      client = await this.pool.connect();
    } catch (error) {
      throw new EntityRegistryFailure('connect', error);
    }

    let destroy = true;
    try {
      try {
        await client.query(ENTITY_REGISTRY_SQL.begin);
      } catch (error) {
        throw new EntityRegistryFailure('begin', error);
      }

      let result: T;
      try {
        await this.setTenant(client, organizationId);
        result = await work(client);
      } catch (error) {
        try {
          await client.query(ENTITY_REGISTRY_SQL.rollback);
        } catch (rollbackError) {
          throw new EntityRegistryFailure('rollback', rollbackError);
        }
        destroy = false;
        if (error instanceof EntityRegistryFailure || error instanceof AliasIdentityConflict) throw error;
        throw new EntityRegistryFailure('statement', error);
      }

      try {
        await client.query(ENTITY_REGISTRY_SQL.commit);
      } catch (error) {
        throw new EntityRegistryFailure('commit', error);
      }
      destroy = false;
      return result;
    } finally {
      client.release(destroy);
    }
  }

  private async setTenant(client: PoolClient, organizationId: string): Promise<void> {
    let rows: Row[];
    try {
      ({ rows } = await run(client, ENTITY_REGISTRY_SQL.setTenant, [organizationId]));
    } catch (error) {
      throw new EntityRegistryFailure('tenant_context', error);
    }
    if (rows.length !== 1 || rows[0].organization_id !== organizationId) {
      throw new EntityRegistryFailure('tenant_context');
    }
  }

  private async resolveOnce(client: PoolClient, subject: EntitySubject, nameKey: string): Promise<RegistryOutcome> {
    const hit = await this.exactLookup(client, subject);
    return hit !== null ? this.onExactHit(client, subject, nameKey, hit) : this.birth(client, subject, nameKey);
  }

  // ── Exact identity ─────────────────────────────────────────────────────────────────────────────────────────────

  private async exactLookup(client: PoolClient, subject: EntitySubject): Promise<ExactHit | null> {
    const { rows } = await run(client, ENTITY_REGISTRY_SQL.exactLookup, [
      subject.organizationId,
      subject.connectorId,
      subject.sourceModel,
      subject.sourceId,
    ]);
    if (rows.length === 0) return null;
    invalidState(rows.length === 1);
    const row = rows[0];
    shape(isString(row.alias_id) && isString(row.subject_evidence_digest));
    return { aliasId: row.alias_id, storedDigest: row.subject_evidence_digest, active: activeCanonical(row) };
  }

  /**
   * An exact hit: the canonical is authoritative. Unchanged evidence → no fuzzy work at all. Changed evidence → the
   * D-S13-17.7 re-evaluation, in this same transaction. Neither ever re-points the alias or changes the event's
   * entity: the status stays `resolved`.
   */
  private async onExactHit(
    client: PoolClient,
    subject: EntitySubject,
    nameKey: string,
    hit: ExactHit,
  ): Promise<RegistryOutcome> {
    const digest = this.digestFor(subject, hit.active.type, nameKey);
    if (digest === hit.storedDigest) {
      return { resolution: this.exact(hit.active, subject, 'exact_db', null, 'none', false), subjectEvidenceDigest: digest };
    }
    return this.reevaluate(client, subject, nameKey, hit.aliasId);
  }

  /**
   * D-S13-17.7 — THE EVIDENCE-CHANGE TRANSACTION, in its frozen order (steps 1 and 10, BEGIN / tenant / COMMIT, are
   * the enclosing transaction):
   *   2. lock the alias row FOR UPDATE (serializes every worker for this alias);
   *   3. re-check the digest — already current → no-op;
   *   4. follow the alias's canonical to the ACTIVE subject;
   *   5. bounded candidates (same type, active, subject excluded) → Jaro-Winkler → the birth classifier;
   *   6. lock this alias's pending proposal FOR UPDATE (at most one, by U3);
   *   7. a pending row not identical to the decision → superseded (evidence_changed), BEFORE any replacement;
   *   8. PROPOSAL → at most one replacement (origin evidence_change, ON CONFLICT DO NOTHING); AUTO-LINK band → nothing,
   *      and NO alias re-point; NEW band → nothing;
   *   9. LAST: the conditional digest update — exactly one row under the lock, or it throws.
   */
  private async reevaluate(
    client: PoolClient,
    subject: EntitySubject,
    nameKey: string,
    aliasId: string,
  ): Promise<RegistryOutcome> {
    const org = subject.organizationId;

    const locked = await run(client, ENTITY_REGISTRY_SQL.lockAlias, [org, aliasId]);
    invalidState(locked.rows.length === 1);
    const aliasRow = locked.rows[0];
    shape(isString(aliasRow.canonical_id) && isString(aliasRow.subject_evidence_digest));
    const storedDigest = aliasRow.subject_evidence_digest;

    const active = await this.loadActiveCanonical(client, org, aliasRow.canonical_id);
    const digest = this.digestFor(subject, active.type, nameKey);

    if (digest === storedDigest) {
      return {
        resolution: this.exact(active, subject, 'exact_db', 'evidence_unchanged', 'none', false),
        subjectEvidenceDigest: digest,
      };
    }

    const decision = await this.decide(client, subject, active.type, nameKey, active.id);
    const fingerprint =
      decision.band === 'proposal'
        ? proposalEvidenceFingerprint(
            org,
            active.type,
            { canonicalId: active.id, nameKey },
            { canonicalId: decision.candidate.id, nameKey: decision.candidate.nameKey },
          )
        : null;

    const pending = await this.lockPending(client, org, aliasId);
    const identical =
      pending !== null &&
      decision.band === 'proposal' &&
      fingerprint === pending.evidenceFingerprint &&
      samePair(pending, active.id, decision.candidate.id);

    let superseded = false;
    if (pending !== null && !identical) {
      const updated = await run(client, ENTITY_REGISTRY_SQL.supersedePending, [org, pending.id]);
      invalidState(updated.rowCount === 1);
      superseded = true;
    }

    let proposal: ProposalOutcome = 'none';
    let outcome: ReevaluationOutcome;
    if (decision.band === 'proposal') {
      if (identical) {
        proposal = 'kept';
        outcome = 'reevaluated_proposal';
      } else {
        const inserted = await this.insertProposal(client, org, active.id, decision.candidate.id, aliasId,
          decision.candidate.score, fingerprint as string, 'evidence_change');
        proposal = inserted ? 'created' : 'suppressed';
        outcome = inserted ? 'reevaluated_proposal' : 'reevaluated_proposal_not_inserted';
      }
    } else {
      outcome = decision.band === 'auto_link' ? 'reevaluated_autolink_band' : 'reevaluated_new_band';
    }

    const written = await run(client, ENTITY_REGISTRY_SQL.updateDigest, [digest, org, aliasId, storedDigest]);
    invalidState(written.rowCount === 1);

    return {
      resolution: this.exact(active, subject, 'exact_db', outcome, proposal, superseded),
      subjectEvidenceDigest: digest,
    };
  }

  // ── Canonical birth / auto-link (exact miss) ─────────────────────────────────────────────────────────────────

  /**
   * D-S13-4 step 6 / D-S13-7 / D-S13-17.8 — one transaction: bounded candidates → classifier → either an alias to the
   * unique eligible candidate (auto-link, no canonical, no proposal), or a NEW canonical + its alias, plus — in the
   * proposal band — exactly one attributed pending proposal (origin canonical_birth). A lost alias identity race
   * rolls ALL of it back (no orphan canonical) and surfaces as AliasIdentityConflict for the single retry.
   */
  private async birth(client: PoolClient, subject: EntitySubject, nameKey: string): Promise<RegistryOutcome> {
    const org = subject.organizationId;
    const decision = await this.decide(client, subject, subject.entityType, nameKey, null);
    const digest = this.digestFor(subject, subject.entityType, nameKey);
    const aliasId = this.generateAliasId();

    if (decision.band === 'auto_link') {
      const target = await this.loadActiveCanonical(client, org, decision.candidate.id);
      await this.insertAlias(client, subject, aliasId, decision.candidate.id, decision.candidate.score, 'auto_linked', digest);
      return {
        resolution: {
          canonicalId: target.id,
          canonicalType: target.type,
          canonicalName: target.name,
          status: 'resolved',
          method: 'fuzzy',
          similarity: decision.candidate.score,
          decision: 'auto_linked',
          proposal: 'none',
          reevaluation: null,
          supersededPendingProposal: false,
          entityTypeDrift: false,
        },
        subjectEvidenceDigest: digest,
      };
    }

    const canonicalId = this.generateCanonicalId();
    await run(client, ENTITY_REGISTRY_SQL.insertCanonical, [canonicalId, org, subject.subjectName, nameKey, subject.entityType]);
    await this.insertAlias(client, subject, aliasId, canonicalId, 1.0, 'created', digest);

    let proposal: ProposalOutcome = 'none';
    if (decision.band === 'proposal') {
      const fingerprint = proposalEvidenceFingerprint(
        org,
        subject.entityType,
        { canonicalId, nameKey },
        { canonicalId: decision.candidate.id, nameKey: decision.candidate.nameKey },
      );
      const inserted = await this.insertProposal(client, org, canonicalId, decision.candidate.id, aliasId,
        decision.candidate.score, fingerprint, 'canonical_birth');
      proposal = inserted ? 'created' : 'suppressed';
    }

    return {
      resolution: {
        canonicalId,
        canonicalType: subject.entityType,
        canonicalName: subject.subjectName,
        status: decision.band === 'proposal' ? 'unresolved' : 'new',
        method: 'proposed',
        decision: decision.band === 'proposal' ? 'created_with_proposal' : 'created',
        proposal,
        reevaluation: null,
        supersededPendingProposal: false,
        entityTypeDrift: false,
      },
      subjectEvidenceDigest: digest,
    };
  }

  // ── Shared steps ─────────────────────────────────────────────────────────────────────────────────────────────

  /** Bounded retrieval → Jaro-Winkler ranking → the one classifier. An empty key never fuzzy-matches. */
  private async decide(
    client: PoolClient,
    subject: EntitySubject,
    entityType: EntityType,
    nameKey: string,
    excludeCanonicalId: string | null,
  ): Promise<MatchDecision> {
    if (nameKey.length === 0) return classifyMatch([], false);
    const candidates = await this.candidates(client, subject.organizationId, entityType, nameKey, excludeCanonicalId);
    const ranked = rankCandidates(nameKey, candidates);
    const unique = uniqueAutoLinkCandidate(ranked);
    const sameConnector =
      unique !== null && (await this.hasSameConnectorAlias(client, subject.organizationId, unique.id, subject.connectorId));
    return classifyMatch(ranked, sameConnector);
  }

  private async candidates(
    client: PoolClient,
    organizationId: string,
    entityType: EntityType,
    nameKey: string,
    excludeCanonicalId: string | null,
  ): Promise<CandidateRow[]> {
    await run(client, ENTITY_REGISTRY_SQL.setTrigramThreshold, [TRIGRAM_PREFILTER_THRESHOLD]);
    const { rows } = await run(client, ENTITY_REGISTRY_SQL.candidates, [
      organizationId,
      entityType,
      nameKey,
      excludeCanonicalId,
    ]);
    return rows.map((row) => {
      shape(isString(row.id) && isString(row.name_key));
      return { id: row.id, nameKey: row.name_key };
    });
  }

  private async hasSameConnectorAlias(
    client: PoolClient,
    organizationId: string,
    canonicalId: string,
    connectorId: string,
  ): Promise<boolean> {
    const { rows } = await run(client, ENTITY_REGISTRY_SQL.sameConnectorAlias, [organizationId, canonicalId, connectorId]);
    shape(rows.length === 1 && typeof rows[0].present === 'boolean');
    return rows[0].present as boolean;
  }

  private async loadActiveCanonical(client: PoolClient, organizationId: string, canonicalId: string): Promise<ActiveCanonical> {
    const { rows } = await run(client, ENTITY_REGISTRY_SQL.canonical, [organizationId, canonicalId]);
    invalidState(rows.length === 1);
    return activeCanonical(rows[0]);
  }

  private async lockPending(client: PoolClient, organizationId: string, aliasId: string): Promise<PendingProposal | null> {
    const { rows } = await run(client, ENTITY_REGISTRY_SQL.lockPendingForAlias, [organizationId, aliasId]);
    if (rows.length === 0) return null;
    invalidState(rows.length === 1);
    const row = rows[0];
    shape(isString(row.id) && isString(row.source_entity_id) && isString(row.target_entity_id) && isString(row.evidence_fingerprint));
    return {
      id: row.id,
      sourceEntityId: row.source_entity_id,
      targetEntityId: row.target_entity_id,
      evidenceFingerprint: row.evidence_fingerprint,
    };
  }

  private async insertAlias(
    client: PoolClient,
    subject: EntitySubject,
    aliasId: string,
    canonicalId: string,
    confidence: number,
    linkMethod: 'created' | 'auto_linked',
    digest: string,
  ): Promise<void> {
    try {
      await run(client, ENTITY_REGISTRY_SQL.insertAlias, [
        aliasId,
        canonicalId,
        subject.organizationId,
        subject.connectorId,
        subject.sourceSystem,
        subject.sourceModel,
        subject.sourceId,
        confidence,
        linkMethod,
        digest,
      ]);
    } catch (error) {
      const e = error as { code?: unknown; constraint?: unknown };
      if (e?.code === '23505' && e.constraint === ALIAS_IDENTITY_CONSTRAINT) throw new AliasIdentityConflict();
      throw error;
    }
  }

  /** true = inserted; false = a unique index (U1 / U2 / U3) suppressed it. Every other failure throws. */
  private async insertProposal(
    client: PoolClient,
    organizationId: string,
    sourceEntityId: string,
    targetEntityId: string,
    subjectAliasId: string,
    score: number,
    fingerprint: string,
    origin: 'canonical_birth' | 'evidence_change',
  ): Promise<boolean> {
    const { rows } = await run(client, ENTITY_REGISTRY_SQL.insertProposal, [
      organizationId,
      sourceEntityId,
      targetEntityId,
      subjectAliasId,
      score,
      fingerprint,
      origin,
    ]);
    shape(rows.length <= 1);
    return rows.length === 1;
  }

  private digestFor(subject: EntitySubject, registryEntityType: EntityType, nameKey: string): string {
    return subjectEvidenceDigest({
      organizationId: subject.organizationId,
      connectorId: subject.connectorId,
      sourceModel: subject.sourceModel,
      sourceId: subject.sourceId,
      registryEntityType,
      nameKey,
    });
  }

  private exact(
    active: ActiveCanonical,
    subject: EntitySubject,
    decision: 'exact_db',
    reevaluation: ReevaluationOutcome | null,
    proposal: ProposalOutcome,
    superseded: boolean,
  ): EntityRegistryResolution {
    return {
      canonicalId: active.id,
      canonicalType: active.type,
      canonicalName: active.name,
      status: 'resolved',
      method: 'exact',
      decision,
      proposal,
      reevaluation,
      supersededPendingProposal: superseded,
      entityTypeDrift: active.type !== subject.entityType,
    };
  }
}

function samePair(pending: PendingProposal, a: string, b: string): boolean {
  return (
    (pending.sourceEntityId === a && pending.targetEntityId === b) ||
    (pending.sourceEntityId === b && pending.targetEntityId === a)
  );
}
