-- =====================================================================================================
-- OPERATOR SCRIPT — bootstrap of the orqentra_resolve role (Build Order Step 13, S13-2)
-- =====================================================================================================
--
-- Run as the database owner / migration identity (any order relative to V044; the grants need V044):
--     psql -U <owner> -d <database> -v ON_ERROR_STOP=1 -f orqentra_resolve_bootstrap.sql
--
-- WHAT THIS ROLE IS FOR. The future entity resolver (S13-3/S13-4) persists canonical entities, aliases and merge
-- proposals, tenant by tenant, under FORCE row level security. That authority must never be acquired by orqentra_api
-- or any other runtime role. It belongs to this dedicated role — LOGIN (S13-5 gives it a password), NOSUPERUSER,
-- NOBYPASSRLS, NOCREATEDB, NOCREATEROLE, NOREPLICATION, NOINHERIT, no membership, owning nothing. Its privileges come
-- only from orqentra_resolve_grants.sql (the column matrix below); its proposal transitions are further limited by
-- V044's transition guard to pending → superseded (evidence_changed).
--
-- ORDER:
--     1. this script                      creates / asserts the role (needs no V044)
--     2. Flyway V044                      the entity schema (needs no role: the guard compares role names)
--     3. orqentra_resolve_grants.sql      normalizes the exact column matrix (refuses without V044 / V045; S12-G3
--                                         adds SELECT on three organization_graph_routing columns)
--
-- WHAT THIS SCRIPT DOES — AND ONLY THIS:
--   1. creates the role when it is absent, with exactly
--        LOGIN NOSUPERUSER NOBYPASSRLS NOCREATEDB NOCREATEROLE NOREPLICATION NOINHERIT   (no password)
--   2. when it already exists, REFUSES every dangerous or privilege-adding drift (it never repairs it):
--        NOLOGIN, SUPERUSER, BYPASSRLS, CREATEDB, CREATEROLE, REPLICATION, any membership in either direction,
--        ownership of any object, or any explicit privilege outside the approved resolver surface
--        (CONNECT on this database, USAGE on schema public, the column matrix below);
--      the ONE normalized drift is INHERIT -> NOINHERIT, which only removes privilege (there are no memberships).
--
-- A PASSWORD IS TOLERATED, NEVER READ. S13-2 sets none; S13-5 owns the credential. This script never sets, reads,
-- compares or prints a password.
--
-- WHAT IT DELIBERATELY DOES NOT DO: grant anything, create a table, function, trigger or policy, transfer ownership,
-- or touch any other role. Every statement runs in ONE transaction: a refusal changes nothing.
--
-- It is idempotent: a second run against a correct role changes nothing.
-- It creates a role, so it must run as a superuser / the migration identity; anything else fails closed.
-- =====================================================================================================

\set ON_ERROR_STOP on

BEGIN;

DO $$
DECLARE
    r pg_roles%ROWTYPE;
    resolve_oid oid;
BEGIN
    SELECT * INTO r FROM pg_catalog.pg_roles WHERE rolname = 'orqentra_resolve';

    IF NOT FOUND THEN
        CREATE ROLE orqentra_resolve
            LOGIN NOSUPERUSER NOBYPASSRLS NOCREATEDB NOCREATEROLE NOREPLICATION NOINHERIT;
        RETURN;
    END IF;

    resolve_oid := r.oid;

    IF NOT r.rolcanlogin THEN RAISE EXCEPTION 'orqentra_resolve lacks LOGIN: refusing. The approved resolver identity is a LOGIN role; granting LOGIN to an existing role is a deliberate manual decision, never a silent repair.'; END IF;
    IF r.rolsuper       THEN RAISE EXCEPTION 'orqentra_resolve is SUPERUSER: refusing. The resolver identity must never be privileged.'; END IF;
    IF r.rolbypassrls   THEN RAISE EXCEPTION 'orqentra_resolve has BYPASSRLS: refusing. The resolver is tenant-scoped under FORCE row level security.'; END IF;
    IF r.rolcreatedb    THEN RAISE EXCEPTION 'orqentra_resolve has CREATEDB: refusing.'; END IF;
    IF r.rolcreaterole  THEN RAISE EXCEPTION 'orqentra_resolve has CREATEROLE: refusing.'; END IF;
    IF r.rolreplication THEN RAISE EXCEPTION 'orqentra_resolve has REPLICATION: refusing.'; END IF;

    IF EXISTS (SELECT 1 FROM pg_catalog.pg_auth_members WHERE member = resolve_oid OR roleid = resolve_oid) THEN
        RAISE EXCEPTION 'orqentra_resolve has a role membership (as member or as granted role): refusing. '
                        'Membership could lend or borrow privileges; the resolver identity has none.';
    END IF;

    IF EXISTS (SELECT 1 FROM pg_catalog.pg_class     WHERE relowner = resolve_oid)
       OR EXISTS (SELECT 1 FROM pg_catalog.pg_namespace WHERE nspowner = resolve_oid)
       OR EXISTS (SELECT 1 FROM pg_catalog.pg_database  WHERE datdba   = resolve_oid)
       OR EXISTS (SELECT 1 FROM pg_catalog.pg_type      WHERE typowner = resolve_oid)
       OR EXISTS (SELECT 1 FROM pg_catalog.pg_proc      WHERE proowner = resolve_oid) THEN
        RAISE EXCEPTION 'orqentra_resolve owns an object: refusing. The resolver identity owns nothing.';
    END IF;

    -- Explicit privileges: only the approved resolver surface (what orqentra_resolve_grants.sql grants).
    IF EXISTS (SELECT 1 FROM pg_catalog.pg_class c, LATERAL pg_catalog.aclexplode(c.relacl) a
                WHERE a.grantee = resolve_oid)
       OR EXISTS (
            SELECT 1
              FROM pg_catalog.pg_attribute att
              JOIN pg_catalog.pg_class c ON c.oid = att.attrelid
              JOIN pg_catalog.pg_namespace n ON n.oid = c.relnamespace,
                   LATERAL pg_catalog.aclexplode(att.attacl) a
             WHERE a.grantee = resolve_oid
               AND NOT EXISTS (
                SELECT 1 FROM
-- BEGIN RESOLVER COLUMN MATRIX
-- orqentra_resolve_bootstrap.sql and orqentra_resolve_grants.sql carry this block byte-for-byte; a permanent test
-- compares the two copies. (table, column, privilege) — and nothing else.
(VALUES
    ('entity_canonical', 'id', 'SELECT'),
    ('entity_canonical', 'organization_id', 'SELECT'),
    ('entity_canonical', 'name', 'SELECT'),
    ('entity_canonical', 'name_key', 'SELECT'),
    ('entity_canonical', 'type', 'SELECT'),
    ('entity_canonical', 'status', 'SELECT'),
    ('entity_canonical', 'merged_into_id', 'SELECT'),
    ('entity_canonical', 'id', 'INSERT'),
    ('entity_canonical', 'organization_id', 'INSERT'),
    ('entity_canonical', 'name', 'INSERT'),
    ('entity_canonical', 'name_key', 'INSERT'),
    ('entity_canonical', 'type', 'INSERT'),
    ('entity_aliases', 'id', 'SELECT'),
    ('entity_aliases', 'canonical_id', 'SELECT'),
    ('entity_aliases', 'organization_id', 'SELECT'),
    ('entity_aliases', 'connector_id', 'SELECT'),
    ('entity_aliases', 'source_model', 'SELECT'),
    ('entity_aliases', 'source_id', 'SELECT'),
    ('entity_aliases', 'subject_evidence_digest', 'SELECT'),
    ('entity_aliases', 'id', 'INSERT'),
    ('entity_aliases', 'canonical_id', 'INSERT'),
    ('entity_aliases', 'founding_canonical_id', 'INSERT'),
    ('entity_aliases', 'organization_id', 'INSERT'),
    ('entity_aliases', 'connector_id', 'INSERT'),
    ('entity_aliases', 'source_system', 'INSERT'),
    ('entity_aliases', 'source_model', 'INSERT'),
    ('entity_aliases', 'source_id', 'INSERT'),
    ('entity_aliases', 'confidence_score', 'INSERT'),
    ('entity_aliases', 'link_method', 'INSERT'),
    ('entity_aliases', 'subject_evidence_digest', 'INSERT'),
    ('entity_aliases', 'subject_evidence_digest', 'UPDATE'),
    ('entity_merge_proposals', 'id', 'SELECT'),
    ('entity_merge_proposals', 'organization_id', 'SELECT'),
    ('entity_merge_proposals', 'source_entity_id', 'SELECT'),
    ('entity_merge_proposals', 'target_entity_id', 'SELECT'),
    ('entity_merge_proposals', 'subject_alias_id', 'SELECT'),
    ('entity_merge_proposals', 'evidence_fingerprint', 'SELECT'),
    ('entity_merge_proposals', 'status', 'SELECT'),
    ('entity_merge_proposals', 'organization_id', 'INSERT'),
    ('entity_merge_proposals', 'source_entity_id', 'INSERT'),
    ('entity_merge_proposals', 'target_entity_id', 'INSERT'),
    ('entity_merge_proposals', 'subject_alias_id', 'INSERT'),
    ('entity_merge_proposals', 'confidence_score', 'INSERT'),
    ('entity_merge_proposals', 'proposed_by', 'INSERT'),
    ('entity_merge_proposals', 'evidence_type', 'INSERT'),
    ('entity_merge_proposals', 'evidence_fingerprint', 'INSERT'),
    ('entity_merge_proposals', 'origin', 'INSERT'),
    ('entity_merge_proposals', 'status', 'UPDATE'),
    ('entity_merge_proposals', 'superseded_at', 'UPDATE'),
    ('entity_merge_proposals', 'superseded_reason', 'UPDATE'),
    ('organization_graph_routing', 'organization_id', 'SELECT'),
    ('organization_graph_routing', 'effective_engine', 'SELECT'),
    ('organization_graph_routing', 'routing_state', 'SELECT')
) AS matrix (tbl, col, priv)
-- END RESOLVER COLUMN MATRIX
                 WHERE n.nspname = 'public' AND matrix.tbl = c.relname AND matrix.col = att.attname
                   AND matrix.priv = a.privilege_type))
       OR EXISTS (SELECT 1 FROM pg_catalog.pg_namespace n, LATERAL pg_catalog.aclexplode(n.nspacl) a
                   WHERE a.grantee = resolve_oid AND NOT (n.nspname = 'public' AND a.privilege_type = 'USAGE'))
       OR EXISTS (SELECT 1 FROM pg_catalog.pg_database d, LATERAL pg_catalog.aclexplode(d.datacl) a
                   WHERE a.grantee = resolve_oid
                     AND NOT (d.datname = current_database() AND a.privilege_type = 'CONNECT'))
       OR EXISTS (SELECT 1 FROM pg_catalog.pg_proc p, LATERAL pg_catalog.aclexplode(p.proacl) a
                   WHERE a.grantee = resolve_oid)
       OR EXISTS (SELECT 1 FROM pg_catalog.pg_default_acl WHERE defaclrole = resolve_oid)
       OR EXISTS (SELECT 1 FROM pg_catalog.pg_default_acl da, LATERAL pg_catalog.aclexplode(da.defaclacl) a
                   WHERE a.grantee = resolve_oid) THEN
        RAISE EXCEPTION 'orqentra_resolve holds an explicit privilege outside the approved resolver surface: refusing.';
    END IF;

    -- The one normalized drift: INHERIT only ever adds privilege through memberships, and there are none.
    IF r.rolinherit THEN
        ALTER ROLE orqentra_resolve NOINHERIT;
    END IF;
END
$$;

-- Final posture assertion (the role exists now in either branch).
DO $$
DECLARE
    r pg_roles%ROWTYPE;
BEGIN
    SELECT * INTO r FROM pg_catalog.pg_roles WHERE rolname = 'orqentra_resolve';
    IF NOT FOUND
       OR NOT r.rolcanlogin OR r.rolsuper OR r.rolbypassrls OR r.rolcreatedb OR r.rolcreaterole OR r.rolreplication
       OR r.rolinherit THEN
        RAISE EXCEPTION 'orqentra_resolve does not have the exact posture '
                        'LOGIN NOSUPERUSER NOBYPASSRLS NOCREATEDB NOCREATEROLE NOREPLICATION NOINHERIT.';
    END IF;
    IF EXISTS (SELECT 1 FROM pg_catalog.pg_auth_members WHERE member = r.oid OR roleid = r.oid) THEN
        RAISE EXCEPTION 'orqentra_resolve has a role membership.';
    END IF;
END
$$;

COMMIT;
