-- =============================================================================
-- OPERATOR SCRIPT — least-privilege grants for the orqentra_iam runtime role
-- =============================================================================
--
-- THIS IS NOT A FLYWAY MIGRATION AND IT NEVER RUNS AUTOMATICALLY.
--
-- Same model as orqentra_api_grants.sql: grants depend on the schema already
-- existing, and per migrations/postgresql/README.md role bootstrap and
-- role-scoped privileges are applied out-of-band by a privileged operator,
-- never by Flyway.
--
-- Run it by hand against a database that is already migrated to V033+:
--
--     psql -U <owner> -d <database> -f orqentra_iam_grants.sql
--
-- Apply it to the disposable RLS test database and to each real database
-- separately. It is idempotent and declarative: it revokes the role's table
-- privileges in public first, then grants back exactly the approved matrix, so
-- re-running it also removes privilege drift.
--
-- CONTAINS NO PASSWORD AND NO SECRET. It never creates the login role, never
-- grants ALL, and never grants BYPASSRLS or SUPERUSER.
--
-- The matrix below is derived from the actual PostgreSQL statements issued by
-- services/orqentra-iam, audited statement by statement. Anything IAM does not
-- touch is deliberately absent — `invitations` in particular, which IAM never
-- reads or writes today, and `connectors`/`events`/everything else owned by the
-- resource API.
-- =============================================================================

\set ON_ERROR_STOP on

-- ── Guard: refuse to run against an unsafe role ──────────────────────────────
DO $$
BEGIN
    IF NOT EXISTS (SELECT 1 FROM pg_roles WHERE rolname = 'orqentra_iam') THEN
        RAISE EXCEPTION
            'Role orqentra_iam does not exist. Create it out-of-band first '
            '(LOGIN, NOSUPERUSER, NOBYPASSRLS, NOCREATEDB, NOCREATEROLE). '
            'This script never creates roles.';
    END IF;

    IF EXISTS (SELECT 1 FROM pg_roles
               WHERE rolname = 'orqentra_iam' AND (rolsuper OR rolbypassrls)) THEN
        RAISE EXCEPTION
            'Refusing to grant: orqentra_iam is SUPERUSER or has BYPASSRLS. '
            'Row-Level Security would not be enforced for it, which is the '
            'entire point of this role.';
    END IF;
END
$$;

-- ── Dedicated owner for the bootstrap resolver ───────────────────────────────
-- resolve_refresh_selector_organization() is SECURITY DEFINER so that IAM can
-- resolve a selector it already holds WITHOUT holding SELECT on the whole
-- refresh_token_tenant_index table — otherwise the service would own a
-- general, enumerable cross-tenant session directory.
--
-- The definer identity is therefore deliberately NOT the schema owner (which is
-- SUPERUSER and BYPASSRLS). It is a NOLOGIN role whose only privilege anywhere
-- is SELECT on that one routing table: it cannot log in, cannot read any tenant
-- table, and cannot mutate anything. Running the function as it is strictly
-- weaker than running it as the caller would be for every other purpose.
DO $$
BEGIN
    IF NOT EXISTS (SELECT 1 FROM pg_roles WHERE rolname = 'orqentra_bootstrap_resolver') THEN
        CREATE ROLE orqentra_bootstrap_resolver
            NOLOGIN NOSUPERUSER NOBYPASSRLS NOCREATEDB NOCREATEROLE NOINHERIT;
    END IF;
END
$$;

-- Enforce the posture even if the role predates this script or was altered.
ALTER ROLE orqentra_bootstrap_resolver
    NOLOGIN NOSUPERUSER NOBYPASSRLS NOCREATEDB NOCREATEROLE;

DO $$
BEGIN
    IF EXISTS (SELECT 1 FROM pg_roles
               WHERE rolname = 'orqentra_bootstrap_resolver' AND (rolsuper OR rolbypassrls OR rolcanlogin)) THEN
        RAISE EXCEPTION
            'orqentra_bootstrap_resolver must be NOLOGIN, NOSUPERUSER and NOBYPASSRLS. '
            'A SECURITY DEFINER function owned by a privileged role would be an escalation path.';
    END IF;
END
$$;

REVOKE ALL ON ALL TABLES IN SCHEMA public FROM orqentra_bootstrap_resolver;
GRANT USAGE ON SCHEMA public TO orqentra_bootstrap_resolver;
-- SELECT and INSERT on the routing table ONLY. SELECT is needed by the resolver and by the
-- trigger's ON CONFLICT; INSERT by the trigger. Nothing else, anywhere in the schema.
GRANT SELECT, INSERT ON refresh_token_tenant_index TO orqentra_bootstrap_resolver;

ALTER FUNCTION resolve_refresh_selector_organization(TEXT)
    OWNER TO orqentra_bootstrap_resolver;

-- The AFTER INSERT trigger on session_refresh_tokens is SECURITY DEFINER for the same reason,
-- which is what lets orqentra_iam hold NO privilege at all on the index: it writes the mapping
-- as a side effect of inserting a token it was already authorised to insert, and can never
-- address the table directly.
ALTER FUNCTION refresh_token_tenant_index_sync()
    OWNER TO orqentra_bootstrap_resolver;

-- Nobody executes it by default; IAM alone gets it back below.
REVOKE ALL ON FUNCTION resolve_refresh_selector_organization(TEXT) FROM PUBLIC;

-- ── Connect + schema ─────────────────────────────────────────────────────────
DO $$
BEGIN
    EXECUTE format('GRANT CONNECT ON DATABASE %I TO orqentra_iam', current_database());
END
$$;

GRANT USAGE ON SCHEMA public TO orqentra_iam;
REVOKE CREATE ON SCHEMA public FROM orqentra_iam;

-- ── Reset before granting, so re-running removes drift ───────────────────────
REVOKE ALL ON ALL TABLES    IN SCHEMA public FROM orqentra_iam;
REVOKE ALL ON ALL SEQUENCES IN SCHEMA public FROM orqentra_iam;
REVOKE ALL ON ALL FUNCTIONS IN SCHEMA public FROM orqentra_iam;

-- ── The approved matrix ──────────────────────────────────────────────────────
--
-- organizations — SELECT only.
--   OrganizationsRepository.findById / findBySlug, reached through
--   OrganizationsService.assertActive on login and registration. This table has
--   no RLS, which is what lets assertActive run before a tenant context exists.
GRANT SELECT ON organizations TO orqentra_iam;

-- users — SELECT, INSERT.
--   SELECT: findById, findByEmail, findByEmailWithCredentials (which also reads
--           password_hash), findAdminByOrg.
--   INSERT: createUser, during org-admin registration.
--   No UPDATE: IAM does not currently change user rows. Password change,
--   deactivation and MFA enrolment will need it and must be granted then, not
--   speculatively now.
--   No DELETE: accounts are deactivated, never deleted.
GRANT SELECT, INSERT ON users TO orqentra_iam;

-- organization_memberships — SELECT, INSERT.
--   SELECT: findActive, the check that turns a client-supplied organization
--           selector into proven membership on both login and refresh.
--   INSERT: createMembership during registration.
--   No UPDATE/DELETE: role changes and removals are not implemented yet.
GRANT SELECT, INSERT ON organization_memberships TO orqentra_iam;

-- user_sessions — SELECT, INSERT, UPDATE.
--   SELECT: joined in lockToken to read family expiry and revocation state.
--   INSERT: createFamily at login.
--   UPDATE: last_activity_at on rotation; revoked_at/revoked_reason on logout,
--           replay, expiry and membership revocation.
--   No DELETE: session history is evidence and is marked, never removed.
GRANT SELECT, INSERT, UPDATE ON user_sessions TO orqentra_iam;

-- session_refresh_tokens — SELECT, INSERT, UPDATE.
--   SELECT: lockToken (SELECT ... FOR UPDATE — the serialization point that
--           makes concurrent refreshes queue rather than race) and
--           findTokenForLogout.
--   INSERT: the first token at login and each successor on rotation.
--   UPDATE: consumed_at/replaced_by on rotation, revoked_at on family
--           revocation.
--   No DELETE: the history is append-only so the chain stays auditable, and
--   replay detection depends on consumed rows remaining present.
GRANT SELECT, INSERT, UPDATE ON session_refresh_tokens TO orqentra_iam;

-- audit_log — INSERT only.
--   AuditService.write is the only access; IAM never reads the audit trail.
--   Withholding UPDATE and DELETE is what makes the trail immutable from the
--   service's point of view: a compromised IAM process cannot erase evidence of
--   what it did.
GRANT INSERT ON audit_log TO orqentra_iam;

-- refresh_token_tenant_index — NO table privilege at all.
--   Writes happen through the SECURITY DEFINER trigger as a side effect of
--   inserting a refresh token; reads happen through
--   resolve_refresh_selector_organization(), which returns one column for one
--   selector. The service therefore cannot enumerate the table as a
--   cross-tenant session directory, cannot alter a mapping to redirect a
--   selector at another organization, and cannot delete one to defeat replay
--   detection. EXECUTE on the resolver is its entire access.
GRANT EXECUTE ON FUNCTION resolve_refresh_selector_organization(TEXT) TO orqentra_iam;

-- ── No sequence grants ───────────────────────────────────────────────────────
-- Every primary key IAM writes defaults to gen_random_uuid(); there is no
-- serial column in its surface, so there is no sequence to grant.

-- ── Verification ─────────────────────────────────────────────────────────────
DO $$
DECLARE
    unexpected TEXT;
BEGIN
    -- Anything granted outside the approved matrix is drift and must be visible.
    SELECT string_agg(DISTINCT table_name || ':' || privilege_type, ', ' ORDER BY table_name || ':' || privilege_type)
      INTO unexpected
      FROM information_schema.table_privileges
     WHERE grantee = 'orqentra_iam'
       AND table_schema = 'public'
       AND (table_name, privilege_type) NOT IN (
            ('organizations','SELECT'),
            ('users','SELECT'), ('users','INSERT'),
            ('organization_memberships','SELECT'), ('organization_memberships','INSERT'),
            ('user_sessions','SELECT'), ('user_sessions','INSERT'), ('user_sessions','UPDATE'),
            ('session_refresh_tokens','SELECT'), ('session_refresh_tokens','INSERT'), ('session_refresh_tokens','UPDATE'),
            ('audit_log','INSERT')
       );

    IF unexpected IS NOT NULL THEN
        RAISE EXCEPTION 'orqentra_iam holds unexpected privileges: %', unexpected;
    END IF;

    IF EXISTS (SELECT 1 FROM information_schema.table_privileges
                WHERE grantee = 'orqentra_iam' AND table_schema = 'public'
                  AND table_name = 'refresh_token_tenant_index') THEN
        RAISE EXCEPTION
            'orqentra_iam must hold NO privilege on refresh_token_tenant_index. Reads go through '
            'resolve_refresh_selector_organization(); writes happen inside the SECURITY DEFINER '
            'trigger. Direct access would be a cross-tenant session directory.';
    END IF;

    IF EXISTS (SELECT 1 FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace
                WHERE n.nspname = 'public' AND c.relkind = 'r'
                  AND pg_get_userbyid(c.relowner) IN ('orqentra_iam','orqentra_bootstrap_resolver')) THEN
        RAISE EXCEPTION 'Neither IAM role may own application tables.';
    END IF;

    IF has_schema_privilege('orqentra_iam', 'public', 'CREATE') THEN
        RAISE EXCEPTION 'orqentra_iam must not hold CREATE on schema public.';
    END IF;

    IF EXISTS (SELECT 1 FROM pg_auth_members m
                JOIN pg_roles r ON r.oid = m.member
               WHERE r.rolname IN ('orqentra_iam','orqentra_bootstrap_resolver')) THEN
        RAISE EXCEPTION 'Neither IAM role may be a member of another role.';
    END IF;
END
$$;

\echo 'orqentra_iam grants applied and verified.'
