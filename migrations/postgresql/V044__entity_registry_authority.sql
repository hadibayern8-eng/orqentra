-- V044 — Entity registry database authority (Build Order Step 13, S13-2)
--
-- WHAT THIS IS. The schema half of the Step 13 entity registry design (docs/03_BACKEND_RULES.md → "Build Order Step
-- 13", D-S13-1 … D-S13-17; docs/04_DATABASE_SCHEMA.md → "Step 13"). It hardens the three V008 / V009 / V010 tables so
-- that a future resolver (S13-3/4) and a future merge-review API (S13-6) can persist canonical entities, aliases and
-- merge proposals safely. NOTHING READS OR WRITES THESE TABLES YET: no runtime path exists, and no runtime role is
-- granted anything here.
--
--   entity_canonical        approved type vocabulary (D-S13-2), name_key, status / merged_into_id / merged_at,
--                           ent_<uuid> id format, (organization_id, id) composite key, tenant-safe self merge FK,
--                           pg_trgm candidate index (D-S13-12) and the (organization_id, type, status) support index
--   entity_aliases          exact source identity UNIQUE (organization_id, connector_id, source_model, source_id),
--                           founding_canonical_id, link_method, subject_evidence_digest, (organization_id, id) key,
--                           tenant-safe composite FKs to the canonical (current and founding) and to the connector
--   entity_merge_proposals  subject_alias_id attribution, evidence_type / evidence_fingerprint / origin, superseded_at /
--                           superseded_reason, the four-status consistency CHECK, tenant-safe composite FKs,
--                           U1 / U2 / U3, and the role-aware transition guard trigger
--
-- NOT A DATA MIGRATION. No writer of these tables has ever existed, and this migration REFUSES unless all three are
-- empty — before it changes anything. It never converts, deletes or infers rows.
--
-- THE EMPTY CHECK MUST SEE EVERY TENANT. All three tables FORCE row level security (V016), so an identity subject to
-- RLS would see zero rows without a tenant context and the check would pass vacuously. The migration therefore refuses
-- any identity that is neither SUPERUSER nor BYPASSRLS. The repository migration identity (orqentra_dev, docs/04) is
-- both.
--
-- pg_trgm (D-S13-12, APPROVED) is CANDIDATE RETRIEVAL / BOUNDING ONLY. The final match score is Jaro-Winkler, computed
-- by the resolver, never by PostgreSQL. The extension is trusted on PostgreSQL 16; the container init script may
-- already have created it, so it is created IF NOT EXISTS (the V001 extension precedent) and then asserted present in
-- schema public, fail closed.
--
-- THE TRANSITION GUARD is SECURITY INVOKER (never DEFINER), runs with search_path = pg_catalog, and binds each proposal
-- transition to the CALLING runtime role (current_user). Runtime roles are NOINHERIT with no memberships, so they
-- cannot SET ROLE to one another:
--
--   orqentra_resolve   pending → superseded (superseded_reason = 'evidence_changed') only
--   orqentra_api       pending → approved | rejected; pending → superseded (superseded_reason = 'entity_merged')
--   every other role   refused (including the owner and superusers)
--
-- A terminal row (approved / rejected / superseded) can never be updated again, and the organization, pair, attribution,
-- evidence, score, origin, evidence type, proposer and creation time can never change. The role names are compared as
-- literals: the roles need not exist for this migration to run, and they are created and granted only by operator
-- scripts (infra/docker/postgres/operator/orqentra_resolve_bootstrap.sql, orqentra_resolve_grants.sql,
-- orqentra_api_grants.sql), never here.
--
-- ROW LEVEL SECURITY IS UNCHANGED: the V016 tenant_isolation policies and ENABLE / FORCE stay exactly as they are.
-- NO ROLE, NO GRANT, NO REVOKE, NO POLICY, NO SECURITY DEFINER, NO DML.
--
-- Flyway runs each migration in its own transaction; no explicit BEGIN appears here. A failure anywhere — including
-- the empty-table refusal — rolls the whole migration back. Apart from the extension, no statement carries
-- IF [NOT] EXISTS: anything pre-existing under these names is drift.

SET LOCAL lock_timeout = '5s';


-- ─────────────────────────────────────────────────────────────────────────────
-- 1. Authority and the empty-table refusal — before any change
-- ─────────────────────────────────────────────────────────────────────────────

DO $$
BEGIN
    IF NOT (SELECT r.rolsuper OR r.rolbypassrls FROM pg_catalog.pg_roles r WHERE r.rolname = current_user) THEN
        RAISE EXCEPTION 'V044 must run as the migration identity (SUPERUSER or BYPASSRLS): the entity tables FORCE row '
                        'level security, so any other identity would see no rows and the empty-table check would be vacuous.';
    END IF;
END
$$;

DO $$
BEGIN
    IF EXISTS (SELECT 1 FROM public.entity_canonical) THEN
        RAISE EXCEPTION 'V044 refuses: entity_canonical is not empty. V044 is not a data migration; it never converts '
                        'or deletes existing entity rows.';
    END IF;
    IF EXISTS (SELECT 1 FROM public.entity_aliases) THEN
        RAISE EXCEPTION 'V044 refuses: entity_aliases is not empty. V044 is not a data migration; it never converts '
                        'or deletes existing entity rows.';
    END IF;
    IF EXISTS (SELECT 1 FROM public.entity_merge_proposals) THEN
        RAISE EXCEPTION 'V044 refuses: entity_merge_proposals is not empty. V044 is not a data migration; it never '
                        'converts or deletes existing entity rows.';
    END IF;
END
$$;


-- ─────────────────────────────────────────────────────────────────────────────
-- 2. pg_trgm — candidate retrieval / bounding only (D-S13-12)
-- ─────────────────────────────────────────────────────────────────────────────

CREATE EXTENSION IF NOT EXISTS pg_trgm;

DO $$
BEGIN
    IF NOT EXISTS (SELECT 1 FROM pg_catalog.pg_extension e
                    WHERE e.extname = 'pg_trgm' AND e.extnamespace = 'public'::regnamespace) THEN
        RAISE EXCEPTION 'V044 requires the pg_trgm extension installed in schema public (for gin_trgm_ops).';
    END IF;
END
$$;


-- ─────────────────────────────────────────────────────────────────────────────
-- 3. entity_canonical
-- ─────────────────────────────────────────────────────────────────────────────
--
-- name_key is the resolver's normalized name (computed in TypeScript, never in SQL). status is exactly
-- active | merged: an active row carries no merge metadata, a merged row carries both, and never names itself.

ALTER TABLE public.entity_canonical
    DROP CONSTRAINT entity_canonical_type_check;

ALTER TABLE public.entity_canonical
    ADD COLUMN name_key       TEXT        NOT NULL,
    ADD COLUMN status         TEXT        NOT NULL DEFAULT 'active',
    ADD COLUMN merged_into_id TEXT        NULL,
    ADD COLUMN merged_at      TIMESTAMPTZ NULL,
    ADD CONSTRAINT entity_canonical_type_check CHECK (type IN (
        'equipment', 'team', 'location', 'system', 'person', 'party', 'product')),
    ADD CONSTRAINT entity_canonical_id_format_check CHECK (
        id ~ '^ent_[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$'),
    ADD CONSTRAINT entity_canonical_status_check CHECK (status IN ('active', 'merged')),
    ADD CONSTRAINT entity_canonical_lifecycle_check CHECK (
        (status = 'active' AND merged_into_id IS NULL AND merged_at IS NULL)
        OR (status = 'merged' AND merged_into_id IS NOT NULL AND merged_at IS NOT NULL)),
    ADD CONSTRAINT entity_canonical_not_self_merged_check CHECK (merged_into_id IS NULL OR merged_into_id <> id),
    ADD CONSTRAINT entity_canonical_organization_id_id_key UNIQUE (organization_id, id);

ALTER TABLE public.entity_canonical
    ADD CONSTRAINT entity_canonical_merged_into_fkey
        FOREIGN KEY (organization_id, merged_into_id)
        REFERENCES public.entity_canonical (organization_id, id)
        ON DELETE NO ACTION ON UPDATE NO ACTION;

CREATE INDEX entity_canonical_name_key_trgm_idx
    ON public.entity_canonical USING gin (name_key gin_trgm_ops);

CREATE INDEX entity_canonical_candidate_idx
    ON public.entity_canonical (organization_id, type, status);


-- ─────────────────────────────────────────────────────────────────────────────
-- 4. entity_aliases
-- ─────────────────────────────────────────────────────────────────────────────
--
-- The exact source identity is (organization_id, connector_id, source_model, source_id) — source_system is not
-- instance-unique (V038 multi-instance invariant) and Odoo record ids are per model, so the V009 key is retired.
-- canonical_id may move to a merge survivor later; founding_canonical_id never moves (no runtime role is ever granted
-- UPDATE on it). subject_evidence_digest is the per-alias last-evaluated evidence marker: v<policy>:<sha256 hex>.

ALTER TABLE public.entity_aliases
    DROP CONSTRAINT uq_entity_alias_source,
    DROP CONSTRAINT entity_aliases_canonical_id_fkey;

DROP INDEX public.idx_entity_aliases_source;

ALTER TABLE public.entity_aliases
    ADD COLUMN connector_id            UUID NOT NULL,
    ADD COLUMN source_model            TEXT NOT NULL,
    ADD COLUMN founding_canonical_id   TEXT NOT NULL,
    ADD COLUMN link_method             TEXT NOT NULL,
    ADD COLUMN subject_evidence_digest TEXT NOT NULL,
    ADD CONSTRAINT entity_aliases_source_model_check CHECK (char_length(source_model) BETWEEN 1 AND 128),
    ADD CONSTRAINT entity_aliases_source_id_check CHECK (char_length(source_id) BETWEEN 1 AND 256),
    ADD CONSTRAINT entity_aliases_link_method_check CHECK (link_method IN ('created', 'auto_linked')),
    ADD CONSTRAINT entity_aliases_subject_evidence_digest_check CHECK (
        subject_evidence_digest ~ '^v[1-9][0-9]*:[0-9a-f]{64}$'),
    ADD CONSTRAINT entity_aliases_organization_id_id_key UNIQUE (organization_id, id),
    ADD CONSTRAINT entity_aliases_source_identity_key
        UNIQUE (organization_id, connector_id, source_model, source_id);

ALTER TABLE public.entity_aliases
    ADD CONSTRAINT entity_aliases_canonical_fkey
        FOREIGN KEY (organization_id, canonical_id)
        REFERENCES public.entity_canonical (organization_id, id)
        ON DELETE NO ACTION ON UPDATE NO ACTION,
    ADD CONSTRAINT entity_aliases_founding_canonical_fkey
        FOREIGN KEY (organization_id, founding_canonical_id)
        REFERENCES public.entity_canonical (organization_id, id)
        ON DELETE NO ACTION ON UPDATE NO ACTION,
    ADD CONSTRAINT entity_aliases_connector_fkey
        FOREIGN KEY (organization_id, connector_id)
        REFERENCES public.connectors (organization_id, id)
        ON DELETE NO ACTION ON UPDATE NO ACTION;


-- ─────────────────────────────────────────────────────────────────────────────
-- 5. entity_merge_proposals
-- ─────────────────────────────────────────────────────────────────────────────
--
-- subject_alias_id names the alias whose evidence produced the proposal; it survives merges (an alias row moves its
-- canonical_id, never its id). evidence_fingerprint is v<policy>:<sha256 hex> of the versioned, tenant- and pair-bound
-- evidence tuple — never raw evidence. Review metadata belongs to approved / rejected only; supersede metadata to
-- superseded only.

ALTER TABLE public.entity_merge_proposals
    DROP CONSTRAINT entity_merge_proposals_source_entity_id_fkey,
    DROP CONSTRAINT entity_merge_proposals_target_entity_id_fkey,
    DROP CONSTRAINT entity_merge_proposals_status_check;

ALTER TABLE public.entity_merge_proposals
    ADD COLUMN subject_alias_id     UUID        NOT NULL,
    ADD COLUMN evidence_type        TEXT        NOT NULL DEFAULT 'name_similarity',
    ADD COLUMN evidence_fingerprint TEXT        NOT NULL,
    ADD COLUMN origin               TEXT        NOT NULL,
    ADD COLUMN superseded_at        TIMESTAMPTZ NULL,
    ADD COLUMN superseded_reason    TEXT        NULL,
    ADD CONSTRAINT entity_merge_proposals_status_check CHECK (
        status IN ('pending', 'approved', 'rejected', 'superseded')),
    ADD CONSTRAINT entity_merge_proposals_evidence_type_check CHECK (evidence_type IN ('name_similarity')),
    ADD CONSTRAINT entity_merge_proposals_evidence_fingerprint_check CHECK (
        evidence_fingerprint ~ '^v[1-9][0-9]*:[0-9a-f]{64}$'),
    ADD CONSTRAINT entity_merge_proposals_origin_check CHECK (origin IN ('canonical_birth', 'evidence_change')),
    ADD CONSTRAINT entity_merge_proposals_superseded_reason_check CHECK (
        superseded_reason IS NULL OR superseded_reason IN ('evidence_changed', 'entity_merged')),
    ADD CONSTRAINT entity_merge_proposals_lifecycle_check CHECK (
        (status = 'pending'
            AND reviewed_by IS NULL AND reviewed_at IS NULL AND superseded_at IS NULL AND superseded_reason IS NULL)
        OR (status IN ('approved', 'rejected')
            AND reviewed_by IS NOT NULL AND reviewed_at IS NOT NULL AND superseded_at IS NULL AND superseded_reason IS NULL)
        OR (status = 'superseded'
            AND reviewed_by IS NULL AND reviewed_at IS NULL AND superseded_at IS NOT NULL AND superseded_reason IS NOT NULL));

ALTER TABLE public.entity_merge_proposals
    ADD CONSTRAINT entity_merge_proposals_source_fkey
        FOREIGN KEY (organization_id, source_entity_id)
        REFERENCES public.entity_canonical (organization_id, id)
        ON DELETE NO ACTION ON UPDATE NO ACTION,
    ADD CONSTRAINT entity_merge_proposals_target_fkey
        FOREIGN KEY (organization_id, target_entity_id)
        REFERENCES public.entity_canonical (organization_id, id)
        ON DELETE NO ACTION ON UPDATE NO ACTION,
    ADD CONSTRAINT entity_merge_proposals_subject_alias_fkey
        FOREIGN KEY (organization_id, subject_alias_id)
        REFERENCES public.entity_aliases (organization_id, id)
        ON DELETE NO ACTION ON UPDATE NO ACTION;

-- U1 — one historical row per unordered canonical pair and effective evidence, across ALL statuses.
CREATE UNIQUE INDEX entity_merge_proposals_evidence_key
    ON public.entity_merge_proposals (
        organization_id,
        LEAST(source_entity_id COLLATE "C", target_entity_id COLLATE "C"),
        GREATEST(source_entity_id COLLATE "C", target_entity_id COLLATE "C"),
        evidence_fingerprint);

-- U2 — at most one pending proposal per unordered canonical pair.
CREATE UNIQUE INDEX entity_merge_proposals_pending_pair_key
    ON public.entity_merge_proposals (
        organization_id,
        LEAST(source_entity_id COLLATE "C", target_entity_id COLLATE "C"),
        GREATEST(source_entity_id COLLATE "C", target_entity_id COLLATE "C"))
    WHERE status = 'pending';

-- U3 — at most one pending proposal per triggering alias.
CREATE UNIQUE INDEX entity_merge_proposals_pending_alias_key
    ON public.entity_merge_proposals (organization_id, subject_alias_id)
    WHERE status = 'pending';


-- ─────────────────────────────────────────────────────────────────────────────
-- 6. The role-aware transition guard
-- ─────────────────────────────────────────────────────────────────────────────

CREATE FUNCTION public.entity_merge_proposal_guard_transition()
RETURNS TRIGGER
LANGUAGE plpgsql
SECURITY INVOKER
SET search_path = pg_catalog
AS $fn$
BEGIN
    IF OLD.status <> 'pending' THEN
        RAISE EXCEPTION 'a % entity merge proposal is terminal and immutable', OLD.status
            USING ERRCODE = 'check_violation';
    END IF;

    IF NEW.id IS DISTINCT FROM OLD.id
       OR NEW.organization_id IS DISTINCT FROM OLD.organization_id
       OR NEW.source_entity_id IS DISTINCT FROM OLD.source_entity_id
       OR NEW.target_entity_id IS DISTINCT FROM OLD.target_entity_id
       OR NEW.subject_alias_id IS DISTINCT FROM OLD.subject_alias_id
       OR NEW.evidence_fingerprint IS DISTINCT FROM OLD.evidence_fingerprint
       OR NEW.confidence_score IS DISTINCT FROM OLD.confidence_score
       OR NEW.origin IS DISTINCT FROM OLD.origin
       OR NEW.evidence_type IS DISTINCT FROM OLD.evidence_type
       OR NEW.proposed_by IS DISTINCT FROM OLD.proposed_by
       OR NEW.created_at IS DISTINCT FROM OLD.created_at THEN
        RAISE EXCEPTION 'an entity merge proposal''s identity, pair, attribution and evidence cannot change'
            USING ERRCODE = 'check_violation';
    END IF;

    IF NEW.status = 'pending' THEN
        RAISE EXCEPTION 'a pending entity merge proposal can only move to a terminal status'
            USING ERRCODE = 'check_violation';
    END IF;

    IF current_user = 'orqentra_resolve' THEN
        IF NOT (NEW.status = 'superseded' AND NEW.superseded_reason = 'evidence_changed'
                AND NEW.reviewed_by IS NULL AND NEW.reviewed_at IS NULL) THEN
            RAISE EXCEPTION 'orqentra_resolve may only supersede a pending proposal because its evidence changed'
                USING ERRCODE = 'insufficient_privilege';
        END IF;
    ELSIF current_user = 'orqentra_api' THEN
        IF NOT ((NEW.status IN ('approved', 'rejected')
                 AND NEW.superseded_at IS NULL AND NEW.superseded_reason IS NULL)
                OR (NEW.status = 'superseded' AND NEW.superseded_reason = 'entity_merged'
                    AND NEW.reviewed_by IS NULL AND NEW.reviewed_at IS NULL)) THEN
            RAISE EXCEPTION 'orqentra_api may only approve, reject, or supersede a pending proposal because an entity merged'
                USING ERRCODE = 'insufficient_privilege';
        END IF;
    ELSE
        RAISE EXCEPTION 'role % may not change the status of an entity merge proposal', current_user
            USING ERRCODE = 'insufficient_privilege';
    END IF;

    IF (NEW.reviewed_at IS NOT NULL AND NEW.reviewed_at < OLD.created_at)
       OR (NEW.superseded_at IS NOT NULL AND NEW.superseded_at < OLD.created_at) THEN
        RAISE EXCEPTION 'an entity merge proposal cannot be decided before it was created'
            USING ERRCODE = 'check_violation';
    END IF;

    RETURN NEW;
END
$fn$;

REVOKE ALL ON FUNCTION public.entity_merge_proposal_guard_transition() FROM PUBLIC;

CREATE TRIGGER entity_merge_proposal_guard_transition
    BEFORE UPDATE ON public.entity_merge_proposals
    FOR EACH ROW EXECUTE FUNCTION public.entity_merge_proposal_guard_transition();


-- ─────────────────────────────────────────────────────────────────────────────
-- 7. Documentation in the catalog
-- ─────────────────────────────────────────────────────────────────────────────

COMMENT ON COLUMN public.entity_canonical.name_key IS
    'Resolver-normalized name (company-name normalizer, computed in TypeScript). pg_trgm candidate retrieval only; '
    'the final match score is Jaro-Winkler in the resolver.';
COMMENT ON COLUMN public.entity_aliases.founding_canonical_id IS
    'The canonical this alias was first linked to. Immutable history: a merge moves canonical_id, never this.';
COMMENT ON COLUMN public.entity_aliases.subject_evidence_digest IS
    'v<matching policy>:<sha256 hex> of the subject evidence already evaluated for this alias. An evaluation marker, '
    'never identity, never raw evidence.';
COMMENT ON COLUMN public.entity_merge_proposals.subject_alias_id IS
    'The alias whose evidence produced this proposal. Survives merges.';
COMMENT ON COLUMN public.entity_merge_proposals.evidence_fingerprint IS
    'v<matching policy>:<sha256 hex> of the versioned, tenant- and unordered-pair-bound evidence tuple. Never raw evidence; '
    'never exposed by the API.';
COMMENT ON FUNCTION public.entity_merge_proposal_guard_transition() IS
    'S13-2 transition guard: orqentra_resolve may only supersede (evidence_changed); orqentra_api may approve, reject or '
    'supersede (entity_merged); every other role and every terminal row is refused.';
