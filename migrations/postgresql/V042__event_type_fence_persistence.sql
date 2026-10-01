-- V042 — Event-type fence persistence (Runtime Event-Type H1c-F2)
--
-- WHAT THIS IS. The persistent half of the event-type fencing protocol designed in H1c-F1 (docs/06 → "Runtime
-- Event-Type H1c-F1"). Every connector gets a monotonic fencing generation, and every generation keeps the exact
-- declaration it was opened with:
--
--   connectors.event_type_fence_generation          BIGINT NOT NULL DEFAULT 1, CHECK (>= 1)
--   connector_event_type_declaration_generations    one row per (organization, connector, generation)
--
-- The database maintains both, from triggers on connectors, for EVERY writer — the API, the repair tool, raw or
-- privileged SQL, and any future writer. No application code writes the history, and no writer may choose a
-- generation: a write that sets event_type_fence_generation itself is refused.
--
-- PERSISTENCE ONLY. Nothing reads the generation or the history yet: the API (F3), ingest (F4) and validate (F5)
-- consume them in later, separately authorized slices. No runtime role receives any grant here.
--
-- CLASSIFICATION of a declaration change (effective set = the distinct event_type identifiers, ordinal — no trim,
-- no case folding, no aliasing, no Unicode normalization; usable exactly as H1a StrictEventTypeDeclaration and
-- validate's parseStoredDeclaration define it):
--
--   stored JSON text unchanged                     no generation change, no history write (even if unusable)
--   both usable, new set ⊇ old set               generation kept; the CURRENT history row is rewritten in place
--     (reorder, duplicates, key order, widening)   to the new declaration and its hash
--   anything else — a removed type, add+remove,    generation + 1: the current row is superseded (frozen) and
--     or either side unusable                      a new current row opens. Malformed is never "safe widening".
--
-- THE TRIGGER OWNER. The two connector triggers run SECURITY DEFINER as orqentra_event_type_fence — NOLOGIN,
-- NOSUPERUSER, NOBYPASSRLS, NOINHERIT, no memberships — never as the SUPERUSER + BYPASSRLS migration identity. That
-- role is an OPERATOR PREREQUISITE (infra/docker/postgres/operator/orqentra_event_type_fence_grants.sql, H1c-F2a):
-- this migration never creates it, refuses without it, and transfers function ownership to it before any trigger
-- exists. The role holds exactly USAGE on public and SELECT, INSERT, UPDATE on the history table — no connectors
-- privilege (a BEFORE trigger sets NEW columns without one), no DELETE, no CREATE.
--
-- WHO MAY RUN THIS. Transferring a function to another role requires, in PostgreSQL 16, either SUPERUSER or the
-- ability to SET ROLE to the new owner (plus that owner's CREATE on the schema). The prerequisite contract forbids
-- any membership in the fence role, so only the superuser migration identity (orqentra_dev, docs/04) can run V042;
-- anything else is refused below, before any object is created. No temporary privilege is granted.
--
-- TENANT CONTEXT. The history is RLS-forced and its writer does not bypass RLS. The record trigger INHERITS the
-- caller's app.current_organization_id and refuses a context that differs from the connector's organization. Only
-- when no context is set — which a connectors write can reach only for a role that bypasses connectors' forced RLS,
-- i.e. a superuser or BYPASSRLS operator who can already write any row — does it set the context, transaction-
-- locally, to the organization of the row just written, and it restores the prior value before returning. Trigger
-- functions cannot be called directly, so no caller can choose that organization.
--
-- Flyway runs each migration in its own transaction; no explicit BEGIN appears here. A failure anywhere rolls the
-- whole migration back. No statement carries IF [NOT] EXISTS: anything pre-existing under these names is drift.

SET LOCAL lock_timeout = '5s';


-- ─────────────────────────────────────────────────────────────────────────────
-- 1. Prerequisite: the fence owner role, asserted (never created, never repaired)
-- ─────────────────────────────────────────────────────────────────────────────
--
-- Embedded byte-for-byte from orqentra_event_type_fence_grants.sql; a permanent test compares the two copies.

-- BEGIN EVENT-TYPE FENCE ROLE POSTURE CONTRACT
-- V042 (H1c-F2) embeds this block byte-for-byte and refuses to run unless it passes. A permanent test compares the
-- two copies.
DO $$
DECLARE
    r pg_roles%ROWTYPE;
BEGIN
    SELECT * INTO r FROM pg_catalog.pg_roles WHERE rolname = 'orqentra_event_type_fence';
    IF NOT FOUND THEN
        RAISE EXCEPTION 'Prerequisite role orqentra_event_type_fence does not exist. Run infra/docker/postgres/operator/orqentra_event_type_fence_grants.sql first.';
    END IF;
    IF r.rolcanlogin OR r.rolsuper OR r.rolbypassrls OR r.rolcreatedb OR r.rolcreaterole OR r.rolreplication OR r.rolinherit THEN
        RAISE EXCEPTION 'Prerequisite role orqentra_event_type_fence does not have the exact posture '
                        'NOLOGIN NOSUPERUSER NOBYPASSRLS NOCREATEDB NOCREATEROLE NOREPLICATION NOINHERIT.';
    END IF;
    IF EXISTS (SELECT 1 FROM pg_catalog.pg_auth_members WHERE member = r.oid OR roleid = r.oid) THEN
        RAISE EXCEPTION 'Prerequisite role orqentra_event_type_fence has a role membership.';
    END IF;
END
$$;
-- END EVENT-TYPE FENCE ROLE POSTURE CONTRACT

-- The migration authority: only a superuser can transfer ownership to a role it holds no membership in.
DO $$
BEGIN
    IF NOT (SELECT r.rolsuper FROM pg_catalog.pg_roles r WHERE r.rolname = current_user) THEN
        RAISE EXCEPTION 'V042 must run as the superuser migration identity: transferring the fence functions to '
                        'orqentra_event_type_fence would otherwise need a membership in it, which its posture contract forbids.';
    END IF;
END
$$;


-- ─────────────────────────────────────────────────────────────────────────────
-- 2. connectors.event_type_fence_generation
-- ─────────────────────────────────────────────────────────────────────────────
--
-- A constant default: no table rewrite. Every existing connector starts at generation 1 — V042 is the fencing
-- epoch, and no earlier history is inferred.

ALTER TABLE public.connectors
    ADD COLUMN event_type_fence_generation BIGINT NOT NULL DEFAULT 1,
    ADD CONSTRAINT connectors_event_type_fence_generation_check CHECK (event_type_fence_generation >= 1);


-- ─────────────────────────────────────────────────────────────────────────────
-- 3. connector_event_type_declaration_generations
-- ─────────────────────────────────────────────────────────────────────────────
--
-- Tenant-bound through the V038 composite key connectors_organization_id_id_key (organization_id, id): a history row
-- can only ever name a connector of its own organization. ON DELETE NO ACTION, as for every V038 child of
-- connectors — connectors are disabled, never hard-deleted.
--
-- declaration_sha256 is evidence only (lowercase hex SHA-256 of the UTF-8 bytes of event_type_definitions::text,
-- the repair tool's hash). No fencing decision reads it.

CREATE TABLE public.connector_event_type_declaration_generations (
    organization_id         UUID        NOT NULL,
    connector_id            UUID        NOT NULL,
    fence_generation        BIGINT      NOT NULL,
    event_type_definitions  JSONB       NOT NULL,
    declaration_sha256      TEXT        NOT NULL,
    opened_at               TIMESTAMPTZ NOT NULL,
    superseded_at           TIMESTAMPTZ NULL,

    CONSTRAINT connector_event_type_declaration_generations_pkey
        PRIMARY KEY (organization_id, connector_id, fence_generation),

    CONSTRAINT connector_event_type_declaration_generations_connector_fkey
        FOREIGN KEY (organization_id, connector_id)
        REFERENCES public.connectors (organization_id, id)
        ON DELETE NO ACTION ON UPDATE NO ACTION,

    CONSTRAINT connector_event_type_declaration_generations_generation_check
        CHECK (fence_generation >= 1),

    CONSTRAINT connector_event_type_declaration_generations_sha256_check
        CHECK (declaration_sha256 ~ '^[0-9a-f]{64}$'),

    CONSTRAINT connector_event_type_declaration_generations_superseded_check
        CHECK (superseded_at IS NULL OR superseded_at >= opened_at)
);

-- At most one CURRENT generation per connector.
CREATE UNIQUE INDEX connector_event_type_declaration_generations_current_key
    ON public.connector_event_type_declaration_generations (organization_id, connector_id)
    WHERE superseded_at IS NULL;

ALTER TABLE public.connector_event_type_declaration_generations ENABLE ROW LEVEL SECURITY;
ALTER TABLE public.connector_event_type_declaration_generations FORCE ROW LEVEL SECURITY;
CREATE POLICY tenant_isolation ON public.connector_event_type_declaration_generations
    AS PERMISSIVE FOR ALL
    USING      (organization_id = NULLIF(current_setting('app.current_organization_id', TRUE), '')::UUID)
    WITH CHECK (organization_id = NULLIF(current_setting('app.current_organization_id', TRUE), '')::UUID);


-- ─────────────────────────────────────────────────────────────────────────────
-- 4. The fence functions — created, hardened, and handed to the fence owner BEFORE any trigger uses them
-- ─────────────────────────────────────────────────────────────────────────────
--
-- Every function pins search_path = pg_catalog and schema-qualifies every application object, so nothing resolves
-- through a caller's search_path. None takes an identifier from input or builds SQL dynamically.

-- The effective declared set: the distinct event_type identifiers of a USABLE declaration, sorted bytewise; NULL
-- when unusable. Usable = a non-empty JSON array whose every entry is an object with an own event_type that is a
-- non-blank string. Blank = .NET string.IsNullOrWhiteSpace, the exact character list validate spells out.
CREATE FUNCTION public.event_type_fence_declared_set(declaration JSONB)
RETURNS TEXT[]
LANGUAGE plpgsql
IMMUTABLE
SET search_path = pg_catalog
AS $fn$
DECLARE
    entry JSONB;
    event_type JSONB;
    declared TEXT[] := '{}';
BEGIN
    IF declaration IS NULL OR pg_catalog.jsonb_typeof(declaration) IS DISTINCT FROM 'array' THEN
        RETURN NULL;
    END IF;
    IF pg_catalog.jsonb_array_length(declaration) = 0 THEN
        RETURN NULL;
    END IF;
    FOR entry IN SELECT e FROM pg_catalog.jsonb_array_elements(declaration) AS e LOOP
        IF pg_catalog.jsonb_typeof(entry) IS DISTINCT FROM 'object' THEN
            RETURN NULL;
        END IF;
        IF NOT (entry ? 'event_type') THEN
            RETURN NULL;
        END IF;
        event_type := entry -> 'event_type';
        IF pg_catalog.jsonb_typeof(event_type) IS DISTINCT FROM 'string' THEN
            RETURN NULL;
        END IF;
        IF (event_type #>> '{}') ~ '^[\t\n\v\f\r \u0085\u00a0\u1680\u2000-\u200a\u2028\u2029\u202f\u205f\u3000]*$' THEN
            RETURN NULL;
        END IF;
        declared := declared || (event_type #>> '{}');
    END LOOP;
    RETURN ARRAY(SELECT DISTINCT (d COLLATE "C") AS member FROM pg_catalog.unnest(declared) AS d ORDER BY member);
END
$fn$;

-- Lowercase hex SHA-256 of the UTF-8 bytes of event_type_definitions::text — byte-identical to the repair tool's
-- RepairPlanner.Sha256Of. Built-in sha256(): no extension, no grant.
CREATE FUNCTION public.event_type_fence_declaration_sha256(declaration JSONB)
RETURNS TEXT
LANGUAGE sql
STABLE
SET search_path = pg_catalog
AS $fn$
    SELECT pg_catalog.encode(pg_catalog.sha256(pg_catalog.convert_to(declaration::TEXT, 'UTF8')), 'hex')
$fn$;

-- BEFORE INSERT OR UPDATE ON connectors: decides the generation. Writes nothing.
CREATE FUNCTION public.event_type_fence_classify_connector_write()
RETURNS TRIGGER
LANGUAGE plpgsql
SECURITY DEFINER
SET search_path = pg_catalog
AS $fn$
DECLARE
    old_set TEXT[];
    new_set TEXT[];
BEGIN
    IF TG_OP = 'INSERT' THEN
        IF NEW.event_type_fence_generation IS DISTINCT FROM 1 THEN
            RAISE EXCEPTION 'event_type_fence_generation is maintained by the database: a new connector starts at generation 1'
                USING ERRCODE = 'check_violation';
        END IF;
        RETURN NEW;
    END IF;

    IF NEW.event_type_fence_generation IS DISTINCT FROM OLD.event_type_fence_generation THEN
        RAISE EXCEPTION 'event_type_fence_generation is maintained by the database and cannot be written'
            USING ERRCODE = 'check_violation';
    END IF;
    IF NEW.organization_id IS DISTINCT FROM OLD.organization_id OR NEW.id IS DISTINCT FROM OLD.id THEN
        RAISE EXCEPTION 'a connector''s organization_id and id are bound to its event-type fence lineage and cannot change'
            USING ERRCODE = 'check_violation';
    END IF;

    IF (NEW.event_type_definitions::TEXT COLLATE "C") = (OLD.event_type_definitions::TEXT COLLATE "C") THEN
        RETURN NEW;
    END IF;

    old_set := public.event_type_fence_declared_set(OLD.event_type_definitions);
    new_set := public.event_type_fence_declared_set(NEW.event_type_definitions);
    IF old_set IS NOT NULL AND new_set IS NOT NULL AND new_set @> old_set THEN
        RETURN NEW;
    END IF;

    IF OLD.event_type_fence_generation >= 9223372036854775807 THEN
        RAISE EXCEPTION 'event_type_fence_generation is exhausted for this connector'
            USING ERRCODE = 'numeric_value_out_of_range';
    END IF;
    NEW.event_type_fence_generation := OLD.event_type_fence_generation + 1;
    RETURN NEW;
END
$fn$;

-- AFTER INSERT OR UPDATE ON connectors: records the generation's declaration, atomically with the connector write.
CREATE FUNCTION public.event_type_fence_record_connector_write()
RETURNS TRIGGER
LANGUAGE plpgsql
SECURITY DEFINER
SET search_path = pg_catalog
AS $fn$
DECLARE
    prior_context TEXT := pg_catalog.current_setting('app.current_organization_id', TRUE);
    context_was_absent BOOLEAN;
    stamped_at TIMESTAMPTZ := pg_catalog.now();
    changed BIGINT;
BEGIN
    IF TG_OP = 'UPDATE'
       AND NEW.event_type_fence_generation = OLD.event_type_fence_generation
       AND (NEW.event_type_definitions::TEXT COLLATE "C") = (OLD.event_type_definitions::TEXT COLLATE "C") THEN
        RETURN NULL;
    END IF;

    context_was_absent := NULLIF(prior_context, '') IS NULL;
    IF context_was_absent THEN
        PERFORM pg_catalog.set_config('app.current_organization_id', NEW.organization_id::TEXT, TRUE);
    ELSIF prior_context::UUID IS DISTINCT FROM NEW.organization_id THEN
        RAISE EXCEPTION 'tenant context does not match the connector being written'
            USING ERRCODE = 'insufficient_privilege';
    END IF;

    IF TG_OP = 'INSERT' THEN
        INSERT INTO public.connector_event_type_declaration_generations
            (organization_id, connector_id, fence_generation, event_type_definitions, declaration_sha256, opened_at, superseded_at)
        VALUES
            (NEW.organization_id, NEW.id, NEW.event_type_fence_generation, NEW.event_type_definitions,
             public.event_type_fence_declaration_sha256(NEW.event_type_definitions), stamped_at, NULL);
    ELSIF NEW.event_type_fence_generation = OLD.event_type_fence_generation THEN
        UPDATE public.connector_event_type_declaration_generations
           SET event_type_definitions = NEW.event_type_definitions,
               declaration_sha256     = public.event_type_fence_declaration_sha256(NEW.event_type_definitions)
         WHERE organization_id = NEW.organization_id
           AND connector_id = NEW.id
           AND fence_generation = NEW.event_type_fence_generation
           AND superseded_at IS NULL;
        GET DIAGNOSTICS changed = ROW_COUNT;
        IF changed <> 1 THEN
            RAISE EXCEPTION 'event-type fence lineage is missing its current generation'
                USING ERRCODE = 'integrity_constraint_violation';
        END IF;
    ELSE
        UPDATE public.connector_event_type_declaration_generations
           SET superseded_at = stamped_at
         WHERE organization_id = NEW.organization_id
           AND connector_id = NEW.id
           AND fence_generation = OLD.event_type_fence_generation
           AND superseded_at IS NULL;
        GET DIAGNOSTICS changed = ROW_COUNT;
        IF changed <> 1 THEN
            RAISE EXCEPTION 'event-type fence lineage is missing its current generation'
                USING ERRCODE = 'integrity_constraint_violation';
        END IF;
        INSERT INTO public.connector_event_type_declaration_generations
            (organization_id, connector_id, fence_generation, event_type_definitions, declaration_sha256, opened_at, superseded_at)
        VALUES
            (NEW.organization_id, NEW.id, NEW.event_type_fence_generation, NEW.event_type_definitions,
             public.event_type_fence_declaration_sha256(NEW.event_type_definitions), stamped_at, NULL);
    END IF;

    IF context_was_absent THEN
        PERFORM pg_catalog.set_config('app.current_organization_id', COALESCE(prior_context, ''), TRUE);
    END IF;
    RETURN NULL;
END
$fn$;

-- BEFORE INSERT OR UPDATE ON the history: the immutability guard, for every writer including the trigger pathway.
-- A superseded row never changes. A current row may only be superseded (declaration and hash frozen as they are)
-- or rewritten in place to a usable superset of its usable declaration. Identity columns never change.
CREATE FUNCTION public.event_type_fence_guard_history_write()
RETURNS TRIGGER
LANGUAGE plpgsql
SET search_path = pg_catalog
AS $fn$
DECLARE
    old_set TEXT[];
    new_set TEXT[];
BEGIN
    IF NEW.declaration_sha256 IS DISTINCT FROM public.event_type_fence_declaration_sha256(NEW.event_type_definitions) THEN
        RAISE EXCEPTION 'declaration_sha256 must be the hash of the generation''s declaration'
            USING ERRCODE = 'check_violation';
    END IF;

    IF TG_OP = 'INSERT' THEN
        IF NEW.superseded_at IS NOT NULL THEN
            RAISE EXCEPTION 'a fence generation opens current'
                USING ERRCODE = 'check_violation';
        END IF;
        RETURN NEW;
    END IF;

    IF OLD.superseded_at IS NOT NULL THEN
        RAISE EXCEPTION 'a superseded event-type fence generation is immutable'
            USING ERRCODE = 'check_violation';
    END IF;
    IF NEW.organization_id IS DISTINCT FROM OLD.organization_id
       OR NEW.connector_id IS DISTINCT FROM OLD.connector_id
       OR NEW.fence_generation IS DISTINCT FROM OLD.fence_generation
       OR NEW.opened_at IS DISTINCT FROM OLD.opened_at THEN
        RAISE EXCEPTION 'an event-type fence generation''s identity cannot change'
            USING ERRCODE = 'check_violation';
    END IF;

    IF NEW.superseded_at IS NOT NULL THEN
        IF (NEW.event_type_definitions::TEXT COLLATE "C") IS DISTINCT FROM (OLD.event_type_definitions::TEXT COLLATE "C") THEN
            RAISE EXCEPTION 'a generation is superseded with its declaration as it stands'
                USING ERRCODE = 'check_violation';
        END IF;
        RETURN NEW;
    END IF;

    old_set := public.event_type_fence_declared_set(OLD.event_type_definitions);
    new_set := public.event_type_fence_declared_set(NEW.event_type_definitions);
    IF old_set IS NULL OR new_set IS NULL OR NOT (new_set @> old_set) THEN
        RAISE EXCEPTION 'a current fence generation may only be widened in place'
            USING ERRCODE = 'check_violation';
    END IF;
    RETURN NEW;
END
$fn$;

REVOKE ALL ON FUNCTION public.event_type_fence_declared_set(JSONB)         FROM PUBLIC;
REVOKE ALL ON FUNCTION public.event_type_fence_declaration_sha256(JSONB)   FROM PUBLIC;
REVOKE ALL ON FUNCTION public.event_type_fence_classify_connector_write()  FROM PUBLIC;
REVOKE ALL ON FUNCTION public.event_type_fence_record_connector_write()    FROM PUBLIC;
REVOKE ALL ON FUNCTION public.event_type_fence_guard_history_write()       FROM PUBLIC;

ALTER FUNCTION public.event_type_fence_declared_set(JSONB)         OWNER TO orqentra_event_type_fence;
ALTER FUNCTION public.event_type_fence_declaration_sha256(JSONB)   OWNER TO orqentra_event_type_fence;
ALTER FUNCTION public.event_type_fence_classify_connector_write()  OWNER TO orqentra_event_type_fence;
ALTER FUNCTION public.event_type_fence_record_connector_write()    OWNER TO orqentra_event_type_fence;
ALTER FUNCTION public.event_type_fence_guard_history_write()       OWNER TO orqentra_event_type_fence;

GRANT USAGE ON SCHEMA public TO orqentra_event_type_fence;
GRANT SELECT, INSERT, UPDATE ON public.connector_event_type_declaration_generations TO orqentra_event_type_fence;


-- ─────────────────────────────────────────────────────────────────────────────
-- 5. Posture proof — before any trigger exists
-- ─────────────────────────────────────────────────────────────────────────────

DO $$
DECLARE
    fence_oid OID := (SELECT r.oid FROM pg_catalog.pg_roles r WHERE r.rolname = 'orqentra_event_type_fence');
    fn RECORD;
    fn_count INTEGER := 0;
BEGIN
    FOR fn IN
        SELECT p.proname, p.proowner, p.prosecdef, p.proconfig, p.proacl
          FROM pg_catalog.pg_proc p
         WHERE p.pronamespace = 'public'::regnamespace AND p.proname LIKE 'event\_type\_fence\_%'
    LOOP
        fn_count := fn_count + 1;
        IF fn.proowner <> fence_oid THEN
            RAISE EXCEPTION 'V042 posture: % is not owned by orqentra_event_type_fence', fn.proname;
        END IF;
        IF fn.prosecdef <> (fn.proname IN ('event_type_fence_classify_connector_write',
                                           'event_type_fence_record_connector_write')) THEN
            RAISE EXCEPTION 'V042 posture: % has the wrong SECURITY DEFINER setting', fn.proname;
        END IF;
        IF fn.proconfig IS DISTINCT FROM ARRAY['search_path=pg_catalog'] THEN
            RAISE EXCEPTION 'V042 posture: % does not pin search_path = pg_catalog', fn.proname;
        END IF;
        IF fn.proacl IS NULL OR EXISTS (SELECT 1 FROM pg_catalog.aclexplode(fn.proacl) a
                                         WHERE a.grantee <> fence_oid) THEN
            RAISE EXCEPTION 'V042 posture: % is executable by a role other than its owner', fn.proname;
        END IF;
    END LOOP;
    IF fn_count <> 5 THEN
        RAISE EXCEPTION 'V042 posture: expected exactly 5 event_type_fence functions, found %', fn_count;
    END IF;

    IF (SELECT pg_catalog.array_agg(a.privilege_type ORDER BY a.privilege_type)
          FROM pg_catalog.pg_class c, LATERAL pg_catalog.aclexplode(c.relacl) a
         WHERE c.oid = 'public.connector_event_type_declaration_generations'::regclass AND a.grantee = fence_oid)
       IS DISTINCT FROM ARRAY['INSERT', 'SELECT', 'UPDATE'] THEN
        RAISE EXCEPTION 'V042 posture: the fence owner''s history privileges are not exactly SELECT, INSERT, UPDATE';
    END IF;
    IF EXISTS (SELECT 1 FROM pg_catalog.pg_class c, LATERAL pg_catalog.aclexplode(c.relacl) a
                WHERE c.oid = 'public.connector_event_type_declaration_generations'::regclass
                  AND a.grantee NOT IN (fence_oid, c.relowner)) THEN
        RAISE EXCEPTION 'V042 posture: the history table is granted to a role other than the fence owner';
    END IF;
    IF pg_catalog.has_schema_privilege(fence_oid, 'public', 'CREATE') THEN
        RAISE EXCEPTION 'V042 posture: the fence owner can CREATE in public';
    END IF;
    IF pg_catalog.has_table_privilege(fence_oid, 'public.connectors', 'INSERT, UPDATE, DELETE, TRUNCATE, SELECT') THEN
        RAISE EXCEPTION 'V042 posture: the fence owner holds a privilege on connectors';
    END IF;
    IF EXISTS (SELECT 1 FROM pg_catalog.pg_roles r
                WHERE r.oid = fence_oid
                  AND (r.rolcanlogin OR r.rolsuper OR r.rolbypassrls OR r.rolcreatedb OR r.rolcreaterole
                       OR r.rolreplication OR r.rolinherit))
       OR EXISTS (SELECT 1 FROM pg_catalog.pg_auth_members m WHERE m.member = fence_oid OR m.roleid = fence_oid) THEN
        RAISE EXCEPTION 'V042 posture: the fence owner''s role posture changed';
    END IF;
END
$$;


-- ─────────────────────────────────────────────────────────────────────────────
-- 6. History guard, epoch backfill, then the connector triggers
-- ─────────────────────────────────────────────────────────────────────────────

CREATE TRIGGER event_type_fence_guard
    BEFORE INSERT OR UPDATE ON public.connector_event_type_declaration_generations
    FOR EACH ROW EXECUTE FUNCTION public.event_type_fence_guard_history_write();

-- Generation 1 for every connector existing now, with its declaration copied exactly (including a legacy or
-- unusable one: the history records what is stored, and usability is judged by its readers). One timestamp — the
-- migration's transaction time — for the whole epoch.
INSERT INTO public.connector_event_type_declaration_generations
    (organization_id, connector_id, fence_generation, event_type_definitions, declaration_sha256, opened_at, superseded_at)
SELECT c.organization_id, c.id, 1, c.event_type_definitions,
       public.event_type_fence_declaration_sha256(c.event_type_definitions), pg_catalog.now(), NULL
  FROM public.connectors c;

CREATE TRIGGER event_type_fence_classify
    BEFORE INSERT OR UPDATE ON public.connectors
    FOR EACH ROW EXECUTE FUNCTION public.event_type_fence_classify_connector_write();

CREATE TRIGGER event_type_fence_record
    AFTER INSERT OR UPDATE ON public.connectors
    FOR EACH ROW EXECUTE FUNCTION public.event_type_fence_record_connector_write();

DO $$
BEGIN
    IF EXISTS (SELECT 1 FROM public.connectors c
                WHERE c.event_type_fence_generation <> 1
                   OR NOT EXISTS (SELECT 1 FROM public.connector_event_type_declaration_generations h
                                   WHERE h.organization_id = c.organization_id AND h.connector_id = c.id
                                     AND h.fence_generation = 1 AND h.superseded_at IS NULL
                                     AND (h.event_type_definitions::TEXT COLLATE "C") = (c.event_type_definitions::TEXT COLLATE "C")))
       OR (SELECT count(*) FROM public.connector_event_type_declaration_generations)
          <> (SELECT count(*) FROM public.connectors) THEN
        RAISE EXCEPTION 'V042 backfill: every connector must have exactly one generation-1 history row with its exact declaration';
    END IF;
END
$$;
