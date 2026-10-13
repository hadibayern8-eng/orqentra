-- V045 — Per-organization graph routing authority (Build Order Step 12, S12-G3; operator decision D-G4 Option A)
--
-- WHAT THIS IS. The relational authority that decides which graph engine serves each organization. It creates ONE
-- table, public.organization_graph_routing, with exactly one row per organization, and the triggers that keep it so.
--
--   tenant_plans.graph_engine         the PLAN DEFAULT / product-tier policy (V002, V015) — unchanged. It seeds an
--                                     organization's INITIAL route and is never read again for routing.
--   organization_graph_routing        the OPERATIONAL authority (this migration): the effective engine, the
--                                     provisioning / migration state, and — for Neo4j only — the endpoint and a Vault
--                                     credential REFERENCE. Never a credential, never a graph name.
--
-- Runtime routing reads this table only. A missing, invalid, unsupported or unprovisioned route FAILS CLOSED; nothing
-- falls back to 'age' or to tenant_plans.graph_engine.
--
-- THE STATE MODEL (routing_state). The smallest set that represents the source truth (docs/03_BACKEND_RULES.md, Build
-- Order Step 12: AGE → Neo4j dual-write upgrade, the switch, 30-day AGE retention):
--
--   unprovisioned        the route is established from the plan, but the engine has NOT been provisioned for this
--                        organization. effective_engine names the engine provisioning will build; NOTHING may be
--                        served from it. Every backfilled and every new route starts here.
--   ready                the effective engine is provisioned and serves reads and writes.
--   target_provisioning  serving on effective_engine; target_engine (≠ effective) is being provisioned / backfilled.
--   dual_write           serving reads on effective_engine; writes go to effective_engine AND target_engine.
--   rollback_window      after the cutover: serving on effective_engine (the former target); previous_engine (the
--                        former effective) is retained, unused, until previous_retained_until for rollback.
--
-- THE CUTOVER is not a state: it is the single atomic transition dual_write → rollback_window that swaps the engines
-- (effective := the old target, previous := the old effective). A serving engine is therefore always named by exactly
-- one column, effective_engine.
--
-- LEGAL TRANSITIONS (enforced by organization_graph_routing_guard; every other change is refused):
--
--   unprovisioned → ready                 engine unchanged (provisioning completed)
--   unprovisioned → unprovisioned         engine re-derived from the organization's CURRENT plan, or unchanged
--   ready → target_provisioning           engine unchanged; target set
--   target_provisioning → dual_write      engine and target unchanged
--   target_provisioning | dual_write → ready      abort: engine unchanged, target cleared
--   dual_write → rollback_window          the cutover (above)
--   rollback_window → ready               finalize (engine unchanged) or roll back (engine := previous)
--   any state → the same state            engines unchanged (e.g. a Neo4j endpoint / reference rotation)
--
-- No transition is performed here and no runtime role can perform one: route mutation belongs to the future
-- orqentra-provision / operator provisioning path. revision is maintained by the database (+1 on every update) so
-- that future path can compare-and-set.
--
-- PLAN CHANGE IS NOT A CUTOVER. Nothing here reacts to an UPDATE of organizations.plan_id or of
-- tenant_plans.graph_engine: once a route exists, only an explicit transition changes it.
--
-- THE ROUTE INVARIANT. Exactly one route per organization, always:
--   * the backfill below gives every existing organization (soft-deleted ones included) one route;
--   * organization_graph_routing_establish (AFTER INSERT ON organizations) creates the route in the SAME statement as
--     the organization, so a committed organization always has one and a failed one leaves none;
--   * the primary key forbids a second route; the foreign key forbids a route without its organization;
--   * a route can only be deleted by deleting its organization (ON DELETE CASCADE; production soft-deletes only).
--   The one bypass is a superuser's session_replication_role = replica (which also disables foreign keys); it is what
--   pg_dump / restore uses, and it is never available to a runtime role.
--
-- NO SECRET CAN BE STORED. neo4j_uri admits only 'neo4j+s://<dns name>[:port]' (TLS; no user info, password, path,
-- query or fragment). neo4j_credential_ref admits only the organization's own fixed-shape Vault reference
-- 'vault:secret/orqentra/<environment>/organizations/<this organization_id>/graph/neo4j'. Both are present exactly when
-- Neo4j is provisioned, being provisioned or retained for this organization, and absent otherwise.
--
-- The AGE graph namespace is NOT stored: it stays derived from the organization UUID (orq_g_<32 hex>, D-G2).
--
-- TENANT ISOLATION. ENABLE + FORCE row level security with the canonical tenant_isolation policy (V016 form). Both
-- functions are SECURITY INVOKER, pin search_path = pg_catalog and are not executable by PUBLIC. NO ROLE, NO GRANT
-- (operator scripts own grants: orqentra_resolve_grants.sql gives the resolver column SELECT on organization_id,
-- effective_engine and routing_state only).
--
-- Flyway runs each migration in its own transaction; no explicit BEGIN appears here. No statement carries
-- IF [NOT] EXISTS: anything pre-existing under these names is drift.

SET LOCAL lock_timeout = '5s';


-- ─────────────────────────────────────────────────────────────────────────────
-- 1. Freeze organization creation for the duration, then refuse before any change
-- ─────────────────────────────────────────────────────────────────────────────
--
-- SHARE ROW EXCLUSIVE blocks every concurrent INSERT / UPDATE / DELETE on organizations (reads continue) until this
-- migration commits, so no organization can be created between the backfill and the creation trigger.

LOCK TABLE public.organizations IN SHARE ROW EXCLUSIVE MODE;

DO $$
DECLARE
    unsupported TEXT;
BEGIN
    IF EXISTS (SELECT 1 FROM public.organizations o
                WHERE NOT EXISTS (SELECT 1 FROM public.tenant_plans p WHERE p.id = o.plan_id)) THEN
        RAISE EXCEPTION 'V045 refuses: an organization references no tenant plan; no graph route is guessed.';
    END IF;

    SELECT pg_catalog.string_agg(DISTINCT p.plan_code, ', ') INTO unsupported
      FROM public.organizations o
      JOIN public.tenant_plans p ON p.id = o.plan_id
     WHERE p.graph_engine IS NULL OR p.graph_engine NOT IN ('age', 'neo4j');
    IF unsupported IS NOT NULL THEN
        RAISE EXCEPTION 'V045 refuses: tenant plan(s) % carry an unsupported graph_engine; no graph route is guessed.',
            unsupported;
    END IF;
END
$$;


-- ─────────────────────────────────────────────────────────────────────────────
-- 2. The routing table
-- ─────────────────────────────────────────────────────────────────────────────

CREATE TABLE public.organization_graph_routing (
    organization_id          UUID        NOT NULL,
    effective_engine         TEXT        NOT NULL,
    routing_state            TEXT        NOT NULL,
    target_engine            TEXT        NULL,
    previous_engine          TEXT        NULL,
    previous_retained_until  TIMESTAMPTZ NULL,
    neo4j_uri                TEXT        NULL,
    neo4j_credential_ref     TEXT        NULL,
    revision                 BIGINT      NOT NULL DEFAULT 1,
    created_at               TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    updated_at               TIMESTAMPTZ NOT NULL DEFAULT NOW(),

    CONSTRAINT organization_graph_routing_pkey PRIMARY KEY (organization_id),
    CONSTRAINT organization_graph_routing_organization_fkey
        FOREIGN KEY (organization_id) REFERENCES public.organizations (id) ON DELETE CASCADE,

    CONSTRAINT organization_graph_routing_effective_engine_check
        CHECK (effective_engine IN ('age', 'neo4j')),
    CONSTRAINT organization_graph_routing_target_engine_check
        CHECK (target_engine IS NULL OR target_engine IN ('age', 'neo4j')),
    CONSTRAINT organization_graph_routing_previous_engine_check
        CHECK (previous_engine IS NULL OR previous_engine IN ('age', 'neo4j')),
    CONSTRAINT organization_graph_routing_state_check
        CHECK (routing_state IN ('unprovisioned', 'ready', 'target_provisioning', 'dual_write', 'rollback_window')),

    -- A target exists exactly while a migration is in flight, and is never the engine already serving.
    CONSTRAINT organization_graph_routing_target_check
        CHECK ((target_engine IS NOT NULL) = (routing_state IN ('target_provisioning', 'dual_write'))
               AND target_engine IS DISTINCT FROM effective_engine),
    -- A retained previous engine (and its retention deadline) exists exactly in the rollback window.
    CONSTRAINT organization_graph_routing_rollback_check
        CHECK ((previous_engine IS NOT NULL) = (routing_state = 'rollback_window')
               AND (previous_retained_until IS NOT NULL) = (routing_state = 'rollback_window')
               AND previous_engine IS DISTINCT FROM effective_engine),

    -- The Neo4j binding is all-or-nothing, and present exactly when Neo4j is provisioned (serving), being provisioned
    -- (target) or retained (previous) for this organization. An AGE-only or unprovisioned route carries none.
    CONSTRAINT organization_graph_routing_neo4j_binding_pair_check
        CHECK ((neo4j_uri IS NULL) = (neo4j_credential_ref IS NULL)),
    CONSTRAINT organization_graph_routing_neo4j_binding_check
        CHECK ((neo4j_uri IS NOT NULL) = (
                   (routing_state <> 'unprovisioned' AND effective_engine = 'neo4j')
                   OR target_engine IS NOT DISTINCT FROM 'neo4j'
                   OR previous_engine IS NOT DISTINCT FROM 'neo4j')),
    -- TLS Neo4j only, a DNS host name and an optional port: no user info / password, path, query or fragment.
    CONSTRAINT organization_graph_routing_neo4j_uri_check
        CHECK (neo4j_uri IS NULL
               OR (pg_catalog.length(neo4j_uri) <= 270
                   AND neo4j_uri ~ '^neo4j[+]s://[a-z0-9]([a-z0-9-]{0,61}[a-z0-9])?([.][a-z0-9]([a-z0-9-]{0,61}[a-z0-9])?)+(:[0-9]{1,5})?$')),
    -- A Vault REFERENCE of one fixed shape, bound to this organization: there is no room for a secret value.
    CONSTRAINT organization_graph_routing_neo4j_credential_ref_check
        CHECK (neo4j_credential_ref IS NULL
               OR (neo4j_credential_ref ~ '^vault:secret/orqentra/[a-z]{1,32}/organizations/[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}/graph/neo4j$'
                   AND pg_catalog.split_part(neo4j_credential_ref, '/', 5) = organization_id::TEXT)),

    CONSTRAINT organization_graph_routing_revision_check CHECK (revision >= 1)
);

COMMENT ON TABLE public.organization_graph_routing IS
    'D-G4 per-organization graph routing authority (V045). Exactly one row per organization. Runtime graph routing '
    'reads this table only and fails closed; tenant_plans.graph_engine only seeds the initial route.';
COMMENT ON COLUMN public.organization_graph_routing.effective_engine IS
    'The engine graph traffic uses when routing_state permits serving (every state except unprovisioned).';
COMMENT ON COLUMN public.organization_graph_routing.routing_state IS
    'unprovisioned | ready | target_provisioning | dual_write | rollback_window. Only unprovisioned is not serve-ready.';
COMMENT ON COLUMN public.organization_graph_routing.neo4j_credential_ref IS
    'A Vault reference only, never a credential. Sensitive operational metadata: never logged, never on the wire.';
COMMENT ON COLUMN public.organization_graph_routing.revision IS
    'Maintained by the database: 1 at creation, +1 on every update. The compare-and-set token for future transitions.';


-- ─────────────────────────────────────────────────────────────────────────────
-- 3. The route guard: born from the plan, legal transitions only, deleted only with its organization
-- ─────────────────────────────────────────────────────────────────────────────

CREATE FUNCTION public.organization_graph_routing_guard()
RETURNS TRIGGER
LANGUAGE plpgsql
SECURITY INVOKER
SET search_path = pg_catalog
AS $fn$
DECLARE
    plan_engine TEXT;
    legal BOOLEAN;
BEGIN
    IF TG_OP = 'TRUNCATE' THEN
        RAISE EXCEPTION 'organization_graph_routing cannot be truncated: every organization keeps exactly one route'
            USING ERRCODE = 'integrity_constraint_violation';
    END IF;

    IF TG_OP = 'DELETE' THEN
        -- Only the cascade from deleting the organization itself may remove its route.
        IF EXISTS (SELECT 1 FROM public.organizations o WHERE o.id = OLD.organization_id) THEN
            RAISE EXCEPTION 'a graph route is removed only together with its organization'
                USING ERRCODE = 'integrity_constraint_violation';
        END IF;
        RETURN OLD;
    END IF;

    IF TG_OP = 'INSERT' THEN
        SELECT p.graph_engine INTO plan_engine
          FROM public.organizations o
          JOIN public.tenant_plans p ON p.id = o.plan_id
         WHERE o.id = NEW.organization_id;
        IF NOT FOUND THEN
            RAISE EXCEPTION 'a graph route is established only for an existing organization with a tenant plan'
                USING ERRCODE = 'foreign_key_violation';
        END IF;
        IF NEW.routing_state IS DISTINCT FROM 'unprovisioned'
           OR NEW.target_engine IS NOT NULL OR NEW.previous_engine IS NOT NULL OR NEW.previous_retained_until IS NOT NULL
           OR NEW.neo4j_uri IS NOT NULL OR NEW.neo4j_credential_ref IS NOT NULL THEN
            RAISE EXCEPTION 'a graph route is born unprovisioned, with no target, retained engine or Neo4j binding'
                USING ERRCODE = 'check_violation';
        END IF;
        IF NEW.effective_engine IS DISTINCT FROM plan_engine THEN
            RAISE EXCEPTION 'a graph route''s initial engine is its organization''s plan default'
                USING ERRCODE = 'check_violation';
        END IF;
        NEW.revision := 1;
        NEW.created_at := pg_catalog.now();
        NEW.updated_at := NEW.created_at;
        RETURN NEW;
    END IF;

    -- UPDATE
    IF NEW.organization_id IS DISTINCT FROM OLD.organization_id OR NEW.created_at IS DISTINCT FROM OLD.created_at THEN
        RAISE EXCEPTION 'a graph route''s organization and creation time cannot change'
            USING ERRCODE = 'check_violation';
    END IF;
    IF NEW.revision IS DISTINCT FROM OLD.revision THEN
        RAISE EXCEPTION 'a graph route''s revision is maintained by the database and cannot be written'
            USING ERRCODE = 'check_violation';
    END IF;

    IF OLD.routing_state = NEW.routing_state THEN
        legal := NEW.effective_engine = OLD.effective_engine
                 AND NEW.target_engine IS NOT DISTINCT FROM OLD.target_engine
                 AND NEW.previous_engine IS NOT DISTINCT FROM OLD.previous_engine;
        IF NOT legal AND OLD.routing_state = 'unprovisioned' THEN
            -- Nothing is served from an unprovisioned route, so its engine may be RE-DERIVED from the current plan —
            -- explicitly, by the provisioning authority; never automatically, never to anything but the plan default.
            SELECT p.graph_engine INTO plan_engine
              FROM public.organizations o
              JOIN public.tenant_plans p ON p.id = o.plan_id
             WHERE o.id = NEW.organization_id;
            legal := NEW.effective_engine IS NOT DISTINCT FROM plan_engine;
        END IF;
    ELSE
        legal := CASE
            WHEN OLD.routing_state = 'unprovisioned' AND NEW.routing_state = 'ready'
                THEN NEW.effective_engine = OLD.effective_engine
            WHEN OLD.routing_state = 'ready' AND NEW.routing_state = 'target_provisioning'
                THEN NEW.effective_engine = OLD.effective_engine
            WHEN OLD.routing_state = 'target_provisioning' AND NEW.routing_state = 'dual_write'
                THEN NEW.effective_engine = OLD.effective_engine
                     AND NEW.target_engine IS NOT DISTINCT FROM OLD.target_engine
            WHEN OLD.routing_state IN ('target_provisioning', 'dual_write') AND NEW.routing_state = 'ready'
                THEN NEW.effective_engine = OLD.effective_engine
            WHEN OLD.routing_state = 'dual_write' AND NEW.routing_state = 'rollback_window'
                THEN NEW.effective_engine IS NOT DISTINCT FROM OLD.target_engine
                     AND NEW.previous_engine IS NOT DISTINCT FROM OLD.effective_engine
            WHEN OLD.routing_state = 'rollback_window' AND NEW.routing_state = 'ready'
                THEN NEW.effective_engine = OLD.effective_engine
                     OR NEW.effective_engine IS NOT DISTINCT FROM OLD.previous_engine
            ELSE FALSE
        END;
    END IF;

    IF legal IS NOT TRUE THEN
        RAISE EXCEPTION 'illegal graph route transition from %', OLD.routing_state
            USING ERRCODE = 'check_violation';
    END IF;

    NEW.revision := OLD.revision + 1;
    RETURN NEW;
END
$fn$;

REVOKE ALL ON FUNCTION public.organization_graph_routing_guard() FROM PUBLIC;

CREATE TRIGGER organization_graph_routing_guard
    BEFORE INSERT OR UPDATE OR DELETE ON public.organization_graph_routing
    FOR EACH ROW EXECUTE FUNCTION public.organization_graph_routing_guard();

CREATE TRIGGER organization_graph_routing_guard_truncate
    BEFORE TRUNCATE ON public.organization_graph_routing
    FOR EACH STATEMENT EXECUTE FUNCTION public.organization_graph_routing_guard();

CREATE TRIGGER set_updated_at
    BEFORE UPDATE ON public.organization_graph_routing
    FOR EACH ROW EXECUTE FUNCTION trigger_set_updated_at();


-- ─────────────────────────────────────────────────────────────────────────────
-- 4. Backfill: exactly one route per existing organization, from its plan, unprovisioned
-- ─────────────────────────────────────────────────────────────────────────────
--
-- Every row passes through the guard above. No organization is provisioned by this migration, whatever its plan.

INSERT INTO public.organization_graph_routing (organization_id, effective_engine, routing_state)
SELECT o.id, p.graph_engine, 'unprovisioned'
  FROM public.organizations o
  JOIN public.tenant_plans p ON p.id = o.plan_id;

DO $$
BEGIN
    IF (SELECT pg_catalog.count(*) FROM public.organization_graph_routing)
       <> (SELECT pg_catalog.count(*) FROM public.organizations)
       OR EXISTS (SELECT 1
                    FROM public.organizations o
                    JOIN public.tenant_plans p ON p.id = o.plan_id
                    LEFT JOIN public.organization_graph_routing r ON r.organization_id = o.id
                   WHERE r.organization_id IS NULL
                      OR r.effective_engine IS DISTINCT FROM p.graph_engine
                      OR r.routing_state IS DISTINCT FROM 'unprovisioned'
                      OR r.revision <> 1) THEN
        RAISE EXCEPTION 'V045 backfill: every organization must have exactly one unprovisioned route at its plan default';
    END IF;
END
$$;


-- ─────────────────────────────────────────────────────────────────────────────
-- 5. Tenant isolation (after the backfill, which the migration identity performs across every tenant)
-- ─────────────────────────────────────────────────────────────────────────────

ALTER TABLE public.organization_graph_routing ENABLE ROW LEVEL SECURITY;
ALTER TABLE public.organization_graph_routing FORCE ROW LEVEL SECURITY;
CREATE POLICY tenant_isolation ON public.organization_graph_routing
    AS PERMISSIVE FOR ALL
    USING      (organization_id = NULLIF(current_setting('app.current_organization_id', TRUE), '')::UUID)
    WITH CHECK (organization_id = NULLIF(current_setting('app.current_organization_id', TRUE), '')::UUID);


-- ─────────────────────────────────────────────────────────────────────────────
-- 6. The creation invariant: an organization and its route are inserted by the same statement
-- ─────────────────────────────────────────────────────────────────────────────
--
-- SECURITY INVOKER: the identity that creates organizations must itself be allowed to create their routes (INSERT on
-- this table, SELECT on tenant_plans / organizations); an identity that is not fails the organization INSERT, so no
-- organization is ever committed without a route. Under FORCE row level security the route is written under the new
-- organization's own tenant context, set transaction-locally only when no context is set and restored afterwards; a
-- session already scoped to a DIFFERENT organization is refused.

CREATE FUNCTION public.organization_graph_routing_establish()
RETURNS TRIGGER
LANGUAGE plpgsql
SECURITY INVOKER
SET search_path = pg_catalog
AS $fn$
DECLARE
    prior_context TEXT := pg_catalog.current_setting('app.current_organization_id', TRUE);
    context_was_absent BOOLEAN := NULLIF(prior_context, '') IS NULL;
    plan_engine TEXT;
BEGIN
    SELECT p.graph_engine INTO plan_engine FROM public.tenant_plans p WHERE p.id = NEW.plan_id;
    IF NOT FOUND THEN
        RAISE EXCEPTION 'an organization''s tenant plan does not exist: no graph route can be established'
            USING ERRCODE = 'foreign_key_violation';
    END IF;

    IF context_was_absent THEN
        PERFORM pg_catalog.set_config('app.current_organization_id', NEW.id::TEXT, TRUE);
    ELSIF prior_context::UUID IS DISTINCT FROM NEW.id THEN
        RAISE EXCEPTION 'tenant context does not match the organization being created'
            USING ERRCODE = 'insufficient_privilege';
    END IF;

    INSERT INTO public.organization_graph_routing (organization_id, effective_engine, routing_state)
    VALUES (NEW.id, plan_engine, 'unprovisioned');

    IF context_was_absent THEN
        PERFORM pg_catalog.set_config('app.current_organization_id', COALESCE(prior_context, ''), TRUE);
    END IF;
    RETURN NULL;
END
$fn$;

REVOKE ALL ON FUNCTION public.organization_graph_routing_establish() FROM PUBLIC;

CREATE TRIGGER organization_graph_routing_establish
    AFTER INSERT ON public.organizations
    FOR EACH ROW EXECUTE FUNCTION public.organization_graph_routing_establish();


-- ─────────────────────────────────────────────────────────────────────────────
-- 7. Posture assertions
-- ─────────────────────────────────────────────────────────────────────────────

DO $$
DECLARE
    fn RECORD;
    fn_count INT := 0;
BEGIN
    FOR fn IN SELECT p.oid, p.proname, p.prosecdef, p.proconfig, p.proacl
                FROM pg_catalog.pg_proc p JOIN pg_catalog.pg_namespace n ON n.oid = p.pronamespace
               WHERE n.nspname = 'public' AND p.proname LIKE 'organization\_graph\_routing\_%' LOOP
        fn_count := fn_count + 1;
        IF fn.prosecdef THEN
            RAISE EXCEPTION 'V045 posture: % must be SECURITY INVOKER', fn.proname;
        END IF;
        IF fn.proconfig IS DISTINCT FROM ARRAY['search_path=pg_catalog'] THEN
            RAISE EXCEPTION 'V045 posture: % does not pin search_path = pg_catalog', fn.proname;
        END IF;
        IF pg_catalog.has_function_privilege('public', fn.oid, 'EXECUTE') THEN
            RAISE EXCEPTION 'V045 posture: % is executable by PUBLIC', fn.proname;
        END IF;
    END LOOP;
    IF fn_count <> 2 THEN
        RAISE EXCEPTION 'V045 posture: expected exactly 2 organization_graph_routing functions, found %', fn_count;
    END IF;

    IF NOT (SELECT c.relrowsecurity AND c.relforcerowsecurity FROM pg_catalog.pg_class c
             WHERE c.oid = 'public.organization_graph_routing'::regclass) THEN
        RAISE EXCEPTION 'V045 posture: organization_graph_routing must ENABLE and FORCE row level security';
    END IF;
    IF EXISTS (SELECT 1 FROM pg_catalog.pg_class c, LATERAL pg_catalog.aclexplode(c.relacl) a
                WHERE c.oid = 'public.organization_graph_routing'::regclass AND a.grantee <> c.relowner) THEN
        RAISE EXCEPTION 'V045 posture: organization_graph_routing is granted to a role other than its owner';
    END IF;
END
$$;
