-- V033 — Refresh-token tenant bootstrap index
--
-- WHY THIS TABLE EXISTS
--
-- Every tenant table in this schema carries a FORCED row-level security policy of the form
--     organization_id = current_setting('app.current_organization_id')
-- so nothing is visible until the connection declares which organization it is acting for.
--
-- That is exactly right for resource access, and it is also why orqentra-iam could not be moved
-- off the SUPERUSER/BYPASSRLS role: the refresh flow starts from a bare selector taken out of an
-- HttpOnly cookie. `SessionFamilyRepository.lockToken()` looks the token up BY SELECTOR ALONE —
-- the organization is a column of the row it is trying to read, and the cookie carries no tenant
-- identifier by design. Under RLS that lookup returns zero rows, so refresh, rotation, replay
-- detection and logout all become impossible for a non-BYPASSRLS role. This was proven against a
-- disposable database at migration HEAD before the table was designed.
--
-- This table breaks that circular dependency, and nothing else.
--
--     selector  ->  organization_id
--
-- WHAT IT IS NOT
--
-- It is ROUTING ONLY. A hit here authorizes nothing. It answers one question — "which RLS context
-- must IAM enter before it may read the real row" — and the entire security chain still runs
-- afterwards, unchanged:
--
--     bootstrap organization lookup
--       -> SET app.current_organization_id
--       -> RLS-scoped session_refresh_tokens SELECT ... FOR UPDATE
--       -> Argon2id refresh-secret verification
--       -> session-family validity (revoked / idle / absolute expiry)
--       -> account-active re-check
--       -> current organization_membership re-check
--       -> refresh / replay / logout
--
-- If the real token row does not exist under the resolved organization, or the secret does not
-- verify, the request is denied with the same generic response as every other failure. The
-- bootstrap value is a hint about where to look, never evidence about who the caller is.
--
-- DELIBERATE RLS EXCEPTION
--
-- This table intentionally does NOT have row-level security. It cannot: its whole purpose is to
-- be readable before a tenant context exists. That is safe only because of what it holds — a
-- random selector and an organization id, and nothing else. No user id, no session id, no token
-- hash, no secret, no email, no role, no address, no device data. Knowing that a given random
-- selector belongs to some organization discloses nothing to anyone who does not already hold
-- that selector, and holding the selector alone still authenticates nobody.
--
-- Access is narrowed further at the privilege layer rather than here: orqentra_iam holds NO table
-- privilege on this index at all. Its only access is EXECUTE on
-- resolve_refresh_selector_organization(); writes happen inside the SECURITY DEFINER trigger as a
-- side effect of inserting a token it was already authorised to insert. So the service cannot
-- enumerate the table as a cross-tenant session directory, cannot repoint a selector at another
-- organization, and cannot delete a mapping to defeat replay detection. See
-- infra/docker/postgres/operator/orqentra_iam_grants.sql.

-- Flyway already runs each migration inside its own transaction, so there is no explicit BEGIN
-- here: adding one logs "there is already a transaction in progress" and would be the only
-- migration in this directory to do it.

CREATE TABLE IF NOT EXISTS refresh_token_tenant_index (
    -- Matches session_refresh_tokens.selector, which is text rather than uuid.
    -- The foreign key makes "an index row without a token" structurally impossible, and the
    -- cascade means the mapping dies exactly when the token history it describes dies.
    selector        TEXT PRIMARY KEY
                    REFERENCES session_refresh_tokens (selector) ON DELETE CASCADE,

    organization_id UUID NOT NULL REFERENCES organizations (id),

    created_at      TIMESTAMPTZ NOT NULL DEFAULT now()
);

COMMENT ON TABLE refresh_token_tenant_index IS
    'Routing only: maps a refresh-token selector to the organization whose RLS context must be '
    'entered before the real session_refresh_tokens row can be read. Deliberately has no RLS. '
    'A row here authorizes nothing.';

-- RETENTION
--
-- Entries are NOT removed when a token is consumed. Replay detection depends on it: presenting
-- an already-rotated selector must still resolve to its organization so the consumed row can be
-- loaded under RLS, recognised as reuse, and the whole family revoked. Deleting on consumption
-- would make a replayed token indistinguishable from an unknown one and would silently disable
-- the strongest control in the session model. Retention therefore tracks refresh-token history
-- retention, which the cascade above enforces automatically.

-- ATOMICITY
--
-- The mapping is written by a trigger rather than by application code so that "token committed
-- but mapping missing" cannot happen at all — not merely that it is unlikely if every call site
-- remembers. Both rows are part of the same statement's transaction: if it rolls back, neither
-- survives.
-- SECURITY DEFINER so that orqentra_iam needs NO privilege of any kind on the index — it can
-- neither read it nor write it directly, and reaches it only through this trigger and the
-- resolver below. (It also has to be: ON CONFLICT requires SELECT on the target, which the
-- service is deliberately not granted.) Ownership moves to the same NOLOGIN, non-superuser,
-- non-BYPASSRLS role that owns the resolver, so the definer identity holds no tenant privileges
-- either. The trigger cannot be called directly, and its inputs are the columns of a row RLS has
-- already validated through WITH CHECK.
CREATE OR REPLACE FUNCTION refresh_token_tenant_index_sync()
RETURNS TRIGGER
LANGUAGE plpgsql
SECURITY DEFINER
-- Schema-qualified below and search_path pinned: a SECURITY DEFINER function that resolved its
-- target through a caller-controlled search_path would be a privilege-escalation vector.
SET search_path = pg_catalog
AS $$
BEGIN
    INSERT INTO public.refresh_token_tenant_index (selector, organization_id)
    VALUES (NEW.selector, NEW.organization_id)
    ON CONFLICT (selector) DO NOTHING;
    RETURN NULL;
END;
$$;

DROP TRIGGER IF EXISTS trg_refresh_token_tenant_index ON session_refresh_tokens;
CREATE TRIGGER trg_refresh_token_tenant_index
    AFTER INSERT ON session_refresh_tokens
    FOR EACH ROW
    EXECUTE FUNCTION refresh_token_tenant_index_sync();

-- EXACT-LOOKUP RESOLVER
--
-- SECURITY DEFINER so that orqentra_iam never needs SELECT on the table itself. Without this the
-- service would hold a general cross-tenant session directory it could enumerate; with it, the
-- service can resolve a selector it already possesses and nothing more.
--
-- This is emphatically NOT an RLS bypass: the table it reads has no RLS to bypass, and the
-- function cannot reach any tenant table. Ownership is moved to a dedicated NOLOGIN,
-- non-superuser, non-BYPASSRLS role by the operator grant script, so even the definer identity
-- holds no tenant privileges.
CREATE OR REPLACE FUNCTION resolve_refresh_selector_organization(p_selector TEXT)
RETURNS UUID
LANGUAGE sql
STABLE
SECURITY DEFINER
SET search_path = pg_catalog
AS $$
    SELECT i.organization_id
      FROM public.refresh_token_tenant_index i
     WHERE i.selector = p_selector;
$$;

COMMENT ON FUNCTION resolve_refresh_selector_organization(TEXT) IS
    'Routing only: returns the organization for a refresh-token selector so IAM can enter the '
    'correct RLS context. Returns exactly one column and reads only refresh_token_tenant_index.';

-- No caller gets this by default; the operator script grants EXECUTE to orqentra_iam alone.
REVOKE ALL ON FUNCTION resolve_refresh_selector_organization(TEXT) FROM PUBLIC;

-- BACKFILL
--
-- Existing sessions must survive the cutover. Without this, every refresh token issued before
-- this migration becomes unresolvable the moment IAM stops running as a BYPASSRLS role, which
-- would log every active user out and — worse — make a replayed historical selector look like an
-- unknown one instead of triggering family revocation.
--
-- Only the selector and its organization are copied. No hash, no secret, no session id.
INSERT INTO refresh_token_tenant_index (selector, organization_id, created_at)
SELECT t.selector, t.organization_id, t.issued_at
  FROM session_refresh_tokens t
ON CONFLICT (selector) DO NOTHING;

-- Verify the backfill covered everything. A partial index is worse than none: it would work for
-- most sessions and fail mysteriously for the rest, so refuse to apply rather than leave that.
DO $$
DECLARE
    token_count INTEGER;
    index_count INTEGER;
BEGIN
    SELECT count(*) INTO token_count FROM session_refresh_tokens;
    SELECT count(*) INTO index_count FROM refresh_token_tenant_index;

    IF token_count <> index_count THEN
        RAISE EXCEPTION
            'refresh_token_tenant_index backfill incomplete: % refresh tokens but % index rows',
            token_count, index_count;
    END IF;
END;
$$;
