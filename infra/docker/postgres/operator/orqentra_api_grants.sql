-- =============================================================================
-- OPERATOR SCRIPT — least-privilege grants for the orqentra_api runtime role
-- =============================================================================
--
-- THIS IS NOT A FLYWAY MIGRATION AND IT NEVER RUNS AUTOMATICALLY.
--
-- It does not live in migrations/postgresql/ and it is not in the sibling
-- init/ directory (which the Postgres container auto-executes on first
-- creation). Grants depend on the schema already existing, and per
-- migrations/postgresql/README.md role bootstrap and role-scoped privileges
-- are applied out-of-band by a privileged operator, never by Flyway.
--
-- Run it by hand against a database that is already migrated:
--
--     psql -U <owner> -d <database> -f orqentra_api_grants.sql
--
-- Apply it to the disposable RLS test database and to each real database
-- separately. It is idempotent and declarative: it revokes the role's table
-- privileges in public first, then grants back exactly the approved matrix, so
-- re-running it also removes privilege drift.
--
-- CONTAINS NO PASSWORD AND NO SECRET. It never creates a role, never changes
-- ownership, never grants ALL, and never grants BYPASSRLS or SUPERUSER.
--
-- The privilege matrix below is derived from, and must stay equal to, the
-- actual PostgreSQL statements issued by services/orqentra-api. Tables the API
-- never touches are deliberately absent: granting them would be privilege the
-- runtime cannot justify.
-- =============================================================================

\set ON_ERROR_STOP on

-- ── Guard: refuse to run against an unsafe role ──────────────────────────────
-- A runtime role that is SUPERUSER or has BYPASSRLS is not subject to RLS, so
-- granting it table privileges would create a silent cross-tenant read path.
-- Fail loudly instead of quietly hardening nothing.
DO $$
BEGIN
    IF NOT EXISTS (SELECT 1 FROM pg_roles WHERE rolname = 'orqentra_api') THEN
        RAISE EXCEPTION
            'Role orqentra_api does not exist. Create it out-of-band first '
            '(LOGIN, NOSUPERUSER, NOBYPASSRLS, NOCREATEDB, NOCREATEROLE). '
            'This script never creates roles.';
    END IF;

    IF EXISTS (SELECT 1 FROM pg_roles
               WHERE rolname = 'orqentra_api' AND (rolsuper OR rolbypassrls)) THEN
        RAISE EXCEPTION
            'Refusing to grant: orqentra_api is SUPERUSER or has BYPASSRLS. '
            'Row-Level Security would not be enforced for it.';
    END IF;
END
$$;

-- ── Connect + schema ─────────────────────────────────────────────────────────
-- USAGE lets the role resolve objects in public. CREATE is explicitly revoked:
-- the runtime must never create objects.
DO $$
BEGIN
    EXECUTE format('GRANT CONNECT ON DATABASE %I TO orqentra_api', current_database());
END
$$;

GRANT USAGE  ON SCHEMA public TO orqentra_api;
REVOKE CREATE ON SCHEMA public FROM orqentra_api;

-- ── Reset table/sequence privileges so the matrix below is authoritative ─────
REVOKE ALL ON ALL TABLES    IN SCHEMA public FROM orqentra_api;
REVOKE ALL ON ALL SEQUENCES IN SCHEMA public FROM orqentra_api;

-- ── Approved privilege matrix ────────────────────────────────────────────────
-- Tenant/organization metadata. organizations is UPDATEd by
-- PostgresOrganizationRepository (PATCH /v1/organizations/me/settings).
GRANT SELECT, UPDATE ON organizations            TO orqentra_api;

-- Read-only identity views. orqentra-iam is the sole writer of these tables;
-- the API must never write identity, membership, or invitation rows.
GRANT SELECT         ON users                    TO orqentra_api;
GRANT SELECT         ON organization_memberships TO orqentra_api;
GRANT SELECT         ON invitations              TO orqentra_api;

-- Connector registry. No DELETE: connectors are disabled, never hard-deleted.
GRANT SELECT, INSERT, UPDATE ON connectors       TO orqentra_api;

-- Odoo sync history and state.
-- odoo_sync_runs / odoo_synced_records / odoo_discovery_snapshots need SELECT
-- both for reads and because their INSERTs use RETURNING, which requires SELECT
-- on the returned columns.
GRANT SELECT, INSERT, UPDATE         ON odoo_sync_runs           TO orqentra_api;
-- odoo_synced_records keeps DELETE: reset_sync_state deletes a model's claims.
GRANT SELECT, INSERT, UPDATE, DELETE ON odoo_synced_records      TO orqentra_api;
-- odoo_model_sync_state has NO DELETE (Item 11, O1a / V039). Its version column is
-- an ownership generation, and that only holds if a row is never deleted and
-- re-inserted: a worker holding version 1 of a deleted row could otherwise commit
-- against a brand-new version 1. Reset writes a tombstone instead of deleting.
GRANT SELECT, INSERT, UPDATE         ON odoo_model_sync_state    TO orqentra_api;
GRANT SELECT, INSERT                 ON odoo_discovery_snapshots TO orqentra_api;

-- odoo_sync_run_models is written by one statement, SaveModelRunsAsync's
-- INSERT ... ON CONFLICT (sync_run_id, model_name) DO UPDATE. It has no RETURNING,
-- but ON CONFLICT DO UPDATE requires SELECT on the conflict target, so SELECT is
-- load-bearing. Without it every per-model write is refused (42501) and the
-- version-fenced model-state write that follows is never reached: the defect that
-- stood from the 2026-08-17 runtime-role cutover until Item 11 O1a corrected it.
-- The API has no read path on this table; RLS remains the tenant boundary for
-- SELECT. No DELETE: the API never deletes run history.
GRANT SELECT, INSERT, UPDATE         ON odoo_sync_run_models     TO orqentra_api;

-- Generic (source-neutral) connector execution persistence, V038.
--
-- SELECT is load-bearing, not convenience: RETURNING requires SELECT on every
-- returned column, and INSERT ... ON CONFLICT DO UPDATE requires SELECT on the
-- conflict target and on every column its conditional assignments read.
--
-- NO DELETE on any of the four. Runs, checkpoints, dispatch claims and
-- discovery snapshots are operational and audit-like evidence; claim retention
-- is deferred debt with no proven-safe pruning rule, so no deletion mechanism
-- exists at all. TRUNCATE is likewise never granted - it is not filtered by RLS
-- and would erase every tenant's rows at once. The REVOKE ALL above is what
-- keeps both absent; they are listed here so the omission reads as deliberate.
--
-- REFERENCES is not granted either: foreign keys are created by the migration
-- owner, and the runtime never creates a constraint.
GRANT SELECT, INSERT, UPDATE ON connector_sync_runs           TO orqentra_api;
GRANT SELECT, INSERT, UPDATE ON connector_sync_checkpoints    TO orqentra_api;
GRANT SELECT, INSERT, UPDATE ON connector_dispatch_claims     TO orqentra_api;

-- Append-only: no UPDATE and no DELETE. A persisted discovery snapshot is a
-- point-in-time fact; correcting one means appending a newer one.
GRANT SELECT, INSERT         ON connector_discovery_snapshots TO orqentra_api;

-- audit_log is append-only and immutable. INSERT only: no SELECT, no UPDATE,
-- no DELETE. The API writes audit entries and never reads or alters them.
GRANT INSERT ON audit_log TO orqentra_api;

-- The only BIGSERIAL sequence the runtime advances.
GRANT USAGE ON SEQUENCE odoo_sync_run_models_id_seq TO orqentra_api;

-- ── Entity registry (Build Order Step 13, S13-2) ─────────────────────────────
-- THE ONE DELIBERATE EXCEPTION to "no pre-grant for anticipated work", explicitly
-- authorized by S13-2: the exact column authority the APPROVED S13-6 entity /
-- merge-review design needs (docs/03 D-S13-8 / D-S13-17, docs/05 "Step 13"), and
-- nothing more. No orqentra-api code path uses it until S13-6.
--
--   reads        entity / alias / proposal columns for list, detail and the
--                proposal queue — but NEVER entity_aliases.subject_evidence_digest
--                or entity_merge_proposals.evidence_fingerprint (never exposed)
--   merge        UPDATE entity_canonical (status, merged_into_id, merged_at)
--                UPDATE entity_aliases (canonical_id)        - also the row lock
--                UPDATE entity_merge_proposals (status, reviewed_by, reviewed_at,
--                                               superseded_at, superseded_reason)
--   never        INSERT or DELETE on any entity table (the resolver creates
--                entities; nothing deletes them), founding_canonical_id, or any
--                identity / evidence column
--
-- V044's transition guard is the second, independent boundary: for orqentra_api
-- it permits only pending -> approved | rejected and pending -> superseded
-- (entity_merged), never the resolver's evidence_changed.
--
-- CONDITIONAL ON V044. Earlier schemas lack these columns, and several disposable
-- harnesses apply this script to a V042 / V043 database: there the section grants
-- nothing (a NOTICE says so). With V044 present, a missing column fails the script.
DO $$
BEGIN
    IF NOT EXISTS (SELECT 1 FROM pg_attribute
                    WHERE attrelid = to_regclass('public.entity_merge_proposals')
                      AND attname = 'subject_alias_id' AND attnum > 0 AND NOT attisdropped) THEN
        RAISE NOTICE 'V044 is not applied: orqentra_api receives no entity registry privilege.';
        RETURN;
    END IF;
    IF NOT EXISTS (SELECT 1 FROM pg_trigger
                    WHERE tgrelid = 'public.entity_merge_proposals'::regclass
                      AND tgname = 'entity_merge_proposal_guard_transition' AND NOT tgisinternal) THEN
        RAISE EXCEPTION 'Refusing to grant entity authority: the V044 transition guard is absent.';
    END IF;

    GRANT SELECT (id, organization_id, name, name_key, type, department, criticality, status, merged_into_id,
                  merged_at, created_at, updated_at)
        ON TABLE public.entity_canonical TO orqentra_api;
    GRANT UPDATE (status, merged_into_id, merged_at)
        ON TABLE public.entity_canonical TO orqentra_api;

    GRANT SELECT (id, canonical_id, founding_canonical_id, organization_id, connector_id, source_system,
                  source_model, source_id, confidence_score, link_method, created_at)
        ON TABLE public.entity_aliases TO orqentra_api;
    GRANT UPDATE (canonical_id)
        ON TABLE public.entity_aliases TO orqentra_api;

    GRANT SELECT (id, organization_id, source_entity_id, target_entity_id, subject_alias_id, confidence_score,
                  status, proposed_by, reviewed_by, reviewed_at, created_at, evidence_type, origin, superseded_at,
                  superseded_reason)
        ON TABLE public.entity_merge_proposals TO orqentra_api;
    GRANT UPDATE (status, reviewed_by, reviewed_at, superseded_at, superseded_reason)
        ON TABLE public.entity_merge_proposals TO orqentra_api;

    IF has_table_privilege('orqentra_api', 'public.entity_canonical', 'INSERT')
       OR has_table_privilege('orqentra_api', 'public.entity_aliases', 'INSERT')
       OR has_table_privilege('orqentra_api', 'public.entity_merge_proposals', 'INSERT')
       OR has_any_column_privilege('orqentra_api', 'public.entity_canonical', 'INSERT')
       OR has_any_column_privilege('orqentra_api', 'public.entity_aliases', 'INSERT')
       OR has_any_column_privilege('orqentra_api', 'public.entity_merge_proposals', 'INSERT')
       OR has_table_privilege('orqentra_api', 'public.entity_canonical', 'DELETE')
       OR has_table_privilege('orqentra_api', 'public.entity_aliases', 'DELETE')
       OR has_table_privilege('orqentra_api', 'public.entity_merge_proposals', 'DELETE')
       OR has_column_privilege('orqentra_api', 'public.entity_aliases', 'subject_evidence_digest', 'SELECT')
       OR has_column_privilege('orqentra_api', 'public.entity_merge_proposals', 'evidence_fingerprint', 'SELECT')
       OR has_column_privilege('orqentra_api', 'public.entity_aliases', 'founding_canonical_id', 'UPDATE') THEN
        RAISE EXCEPTION 'orqentra_api entity authority exceeds the approved S13-6 column matrix.';
    END IF;
END
$$;

-- ── Deliberately NOT granted ─────────────────────────────────────────────────
--   user_sessions          identity/session writes belong to orqentra-iam
--   tenant_plans, org_quotas, alert_rules, forecast_models, incident_reports
--                          no orqentra-api code path reads or writes these
--   entity tables before V044, and any entity INSERT / DELETE at all
--                          (see the entity registry section above)
--   connector_secrets      dropped by V031 (Vault Phase D); credentials live
--                          only in Vault and must never return to PostgreSQL
--
-- Adding a table here requires a corresponding, reviewed code path. Do not
-- pre-grant for anticipated work (the entity section above is the one
-- explicitly authorized exception).

-- ── Verification ─────────────────────────────────────────────────────────────
\echo ''
\echo '=== role posture (must be f / f) ==='
SELECT rolname, rolsuper, rolbypassrls, rolcreatedb, rolcreaterole, rolcanlogin
FROM pg_roles WHERE rolname = 'orqentra_api';

\echo ''
\echo '=== effective table privileges ==='
SELECT table_name,
       string_agg(DISTINCT privilege_type, ',' ORDER BY privilege_type) AS privileges
FROM information_schema.role_table_grants
WHERE grantee = 'orqentra_api' AND table_schema = 'public'
GROUP BY table_name
ORDER BY table_name;

\echo ''
\echo '=== schema privileges (usage must be t, create must be f) ==='
SELECT has_schema_privilege('orqentra_api', 'public', 'USAGE')  AS schema_usage,
       has_schema_privilege('orqentra_api', 'public', 'CREATE') AS schema_create;

\echo ''
\echo '=== role memberships (must be empty) ==='
SELECT r.rolname AS member_of
FROM pg_auth_members m
JOIN pg_roles r ON r.oid = m.roleid
WHERE m.member = (SELECT oid FROM pg_roles WHERE rolname = 'orqentra_api');

\echo ''
\echo '=== tables owned by orqentra_api (must be empty) ==='
SELECT c.relname
FROM pg_class c
JOIN pg_namespace n ON n.oid = c.relnamespace
WHERE n.nspname = 'public' AND c.relkind = 'r'
  AND c.relowner = (SELECT oid FROM pg_roles WHERE rolname = 'orqentra_api');
