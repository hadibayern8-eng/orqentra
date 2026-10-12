-- =====================================================================================================
-- orq_graph — the hardened AGE runtime boundary (Build Order Step 12, S12-G2). SOURCE; NOT APPLIED LIVE.
-- =====================================================================================================
--
-- Run as the bootstrap / migration identity AFTER `CREATE EXTENSION age` and orqentra_graph_bootstrap.sql:
--     psql -U <owner> -d <database> -v ON_ERROR_STOP=1 -f orqentra_graph_runtime.sql
-- then infra/docker/postgres/operator/orqentra_graph_grants.sql. This file is SCHEMA (it will become a versioned Flyway
-- migration in the authorized live-cutover slice, after the migration that runs CREATE EXTENSION age); it holds no
-- credential and installs no grant except the PUBLIC revocations that every new function needs.
--
-- WHY THIS EXISTS (S12-G1 findings). AGE checks only INSERT privilege: a role with nothing but SELECT can still run
-- Cypher SET / DELETE, even in a READ ONLY transaction. So a runtime role must never reach ag_catalog.cypher at all.
-- The runtime roles (orqentra_graph_reader / orqentra_graph_writer) get NO usage on ag_catalog, NO access to any graph
-- schema or table — only EXECUTE on the fixed wrappers below. The wrappers are SECURITY DEFINER, owned by NOLOGIN
-- executor roles (orqentra_graph_read_exec / orqentra_graph_write_exec) that are NOSUPERUSER, NOBYPASSRLS and own no
-- table, so FORCE row level security and the org-stamp CHECK still apply inside every wrapper. Reader wrappers contain
-- NO mutation template; the reader cannot supply Cypher, a graph name, a schema or an identifier.
--
-- TENANT BINDING. No wrapper takes an organization or a graph name. The namespace is derived from the transaction's
-- tenant context (app.current_organization_id, the same GUC the relational RLS uses): 'orq_g_' + the UUID's 32 hex
-- digits. RLS policies compare the same GUC, so namespace and policy can never disagree.
--
-- LABELS. A wrapper accepts only a label that the bootstrap authority registered in orq_graph.label_registry (checked
-- against the S12-G1 patterns by CHECK constraints), embedded in back-quotes. Values (organization stamp, keys, ids,
-- property values) travel only in the single agtype parameter.
--
-- AGE's agtype -> text cast yields a string scalar UNQUOTED (and an integer as digits), so results are cast directly.
-- runtime_posture never names an ag_catalog type in a regprocedure string: resolving one would need ag_catalog USAGE,
-- which the runtime roles deliberately lack.
--
-- TRAVERSAL. There is NO variable-length relationship pattern: AGE's VLE code (age_vle.c / age_global_graph.c) never
-- checks for interrupts, so statement_timeout cannot stop it. orq_graph.neighbors performs exactly ONE hop as an
-- ordinary executor plan (interruptible); the client iterates hops with a per-hop statement_timeout.
--
-- ERRORS (custom SQLSTATEs, never data): OG001 namespace absent, OG002 label not registered, OG003 invalid tenant
-- context / key / property / bound. Privilege failures stay 42501.
--
-- search_path of every function is pinned to ag_catalog, pg_catalog, pg_temp (pg_temp LAST, explicitly). Idempotent.
-- =====================================================================================================

BEGIN;

CREATE SCHEMA IF NOT EXISTS orq_graph;
REVOKE ALL ON SCHEMA orq_graph FROM PUBLIC;

CREATE TABLE IF NOT EXISTS orq_graph.label_registry (
    name       text PRIMARY KEY,
    kind       text NOT NULL CHECK (kind IN ('vertex', 'edge')),
    properties text[] NOT NULL DEFAULT '{}',
    CONSTRAINT label_registry_name_pattern CHECK (
        (kind = 'vertex' AND name ~ '^[A-Z][A-Za-z0-9]{0,47}$') OR (kind = 'edge' AND name ~ '^[A-Z][A-Z0-9_]{0,47}$')),
    CONSTRAINT label_registry_properties CHECK (
        cardinality(properties) <= 16
        AND array_to_string(properties, ',') ~ '^([a-z][a-z0-9_]{0,47}(,[a-z][a-z0-9_]{0,47})*)?$'
        AND NOT (properties && ARRAY['organization_id', 'key']))
);
REVOKE ALL ON TABLE orq_graph.label_registry FROM PUBLIC;

-- -----------------------------------------------------------------------------------------------------
-- Version (readiness compares it).
-- -----------------------------------------------------------------------------------------------------
CREATE OR REPLACE FUNCTION orq_graph.runtime_version() RETURNS text
LANGUAGE sql IMMUTABLE SET search_path = ag_catalog, pg_catalog, pg_temp
AS $fn$ SELECT 'orq_graph/s12g2.1'::text $fn$;

-- -----------------------------------------------------------------------------------------------------
-- Internal helpers (SECURITY INVOKER; executable only by the executor roles, inside the wrappers).
-- -----------------------------------------------------------------------------------------------------
CREATE OR REPLACE FUNCTION orq_graph._load_age() RETURNS void
LANGUAGE plpgsql VOLATILE SET search_path = ag_catalog, pg_catalog, pg_temp
AS $fn$
BEGIN
    -- $libdir/plugins is the one place a non-superuser may LOAD from (the S12-G1 image symlink). A no-op when loaded.
    LOAD '$libdir/plugins/age';
END
$fn$;

CREATE OR REPLACE FUNCTION orq_graph._tenant_organization() RETURNS text
LANGUAGE plpgsql STABLE SET search_path = ag_catalog, pg_catalog, pg_temp
AS $fn$
DECLARE
    v text := current_setting('app.current_organization_id', true);
BEGIN
    IF v IS NULL OR v !~ '^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$'
       OR v = '00000000-0000-0000-0000-000000000000' THEN
        RAISE EXCEPTION 'graph tenant context is not a canonical organization id' USING ERRCODE = 'OG003';
    END IF;
    RETURN v;
END
$fn$;

CREATE OR REPLACE FUNCTION orq_graph._tenant_namespace() RETURNS text
LANGUAGE plpgsql STABLE SET search_path = ag_catalog, pg_catalog, pg_temp
AS $fn$
DECLARE
    v_ns text := 'orq_g_' || replace(orq_graph._tenant_organization(), '-', '');
BEGIN
    IF v_ns !~ '^orq_g_[0-9a-f]{32}$' THEN
        RAISE EXCEPTION 'graph namespace derivation failed' USING ERRCODE = 'OG003';
    END IF;
    RETURN v_ns;
END
$fn$;

CREATE OR REPLACE FUNCTION orq_graph._require_namespace(p_ns text) RETURNS void
LANGUAGE plpgsql STABLE SET search_path = ag_catalog, pg_catalog, pg_temp
AS $fn$
BEGIN
    IF NOT EXISTS (SELECT 1 FROM ag_catalog.ag_graph g WHERE g.name = p_ns::name) THEN
        RAISE EXCEPTION 'graph namespace absent' USING ERRCODE = 'OG001';
    END IF;
END
$fn$;

CREATE OR REPLACE FUNCTION orq_graph._label(p_name text, p_kind text) RETURNS text
LANGUAGE plpgsql STABLE SET search_path = ag_catalog, pg_catalog, pg_temp
AS $fn$
DECLARE
    v text;
BEGIN
    SELECT r.name INTO v FROM orq_graph.label_registry r WHERE r.name = p_name AND r.kind = p_kind;
    IF v IS NULL THEN
        RAISE EXCEPTION 'graph label is not registered' USING ERRCODE = 'OG002';
    END IF;
    RETURN '`' || v || '`';
END
$fn$;

CREATE OR REPLACE FUNCTION orq_graph._key(p_key text) RETURNS text
LANGUAGE plpgsql IMMUTABLE SET search_path = ag_catalog, pg_catalog, pg_temp
AS $fn$
BEGIN
    IF p_key IS NULL OR p_key !~ '^[A-Za-z0-9][A-Za-z0-9_.:-]{0,127}$' THEN
        RAISE EXCEPTION 'graph element key is invalid' USING ERRCODE = 'OG003';
    END IF;
    RETURN p_key;
END
$fn$;

-- SET clause + parameters for declared scalar properties (writer only). Names come from the registry, values are params.
CREATE OR REPLACE FUNCTION orq_graph._properties(p_label text, p_properties jsonb, p_var text,
                                                 OUT assignments text, OUT params jsonb)
LANGUAGE plpgsql STABLE SET search_path = ag_catalog, pg_catalog, pg_temp
AS $fn$
DECLARE
    v_declared text[];
    k text;
    v jsonb;
BEGIN
    assignments := '';
    params := '{}'::jsonb;
    IF p_var NOT IN ('v', 'e') THEN RAISE EXCEPTION 'invalid property target' USING ERRCODE = 'OG003'; END IF;
    IF p_properties IS NULL THEN RETURN; END IF;
    IF jsonb_typeof(p_properties) <> 'object' THEN
        RAISE EXCEPTION 'graph properties must be an object' USING ERRCODE = 'OG003';
    END IF;
    SELECT r.properties INTO v_declared FROM orq_graph.label_registry r WHERE r.name = p_label;
    FOR k, v IN SELECT e.key, e.value FROM jsonb_each(p_properties) e ORDER BY e.key LOOP
        IF v_declared IS NULL OR NOT (k = ANY (v_declared)) OR k !~ '^[a-z][a-z0-9_]{0,47}$' THEN
            RAISE EXCEPTION 'graph property is not declared for this label' USING ERRCODE = 'OG003';
        END IF;
        IF jsonb_typeof(v) NOT IN ('string', 'number', 'boolean')
           OR (jsonb_typeof(v) = 'string' AND length(v #>> '{}') > 256) THEN
            RAISE EXCEPTION 'graph property value must be a bounded scalar' USING ERRCODE = 'OG003';
        END IF;
        assignments := assignments || CASE WHEN assignments = '' THEN ' SET ' ELSE ', ' END
                       || p_var || '.' || k || ' = $p_' || k;
        params := params || jsonb_build_object('p_' || k, v);
    END LOOP;
END
$fn$;

-- -----------------------------------------------------------------------------------------------------
-- READER wrappers (owner orqentra_graph_read_exec). No mutation template anywhere below this line until WRITER.
-- -----------------------------------------------------------------------------------------------------
CREATE OR REPLACE FUNCTION orq_graph.namespace_present() RETURNS boolean
LANGUAGE plpgsql STABLE SECURITY DEFINER SET search_path = ag_catalog, pg_catalog, pg_temp
AS $fn$
BEGIN
    RETURN EXISTS (SELECT 1 FROM ag_catalog.ag_graph g WHERE g.name = orq_graph._tenant_namespace()::name);
END
$fn$;

CREATE OR REPLACE FUNCTION orq_graph.namespace_posture(
    OUT present boolean, OUT labels_complete boolean, OUT isolation_complete boolean, OUT executor_grants boolean)
LANGUAGE plpgsql STABLE SECURITY DEFINER SET search_path = ag_catalog, pg_catalog, pg_temp
AS $fn$
DECLARE
    v_ns text := orq_graph._tenant_namespace();
    v_org text := orq_graph._tenant_organization();
BEGIN
    present := EXISTS (SELECT 1 FROM ag_catalog.ag_graph g WHERE g.name = v_ns::name);
    IF NOT present THEN
        labels_complete := false; isolation_complete := false; executor_grants := false;
        RETURN;
    END IF;
    labels_complete := NOT EXISTS (
        SELECT 1 FROM orq_graph.label_registry r
         WHERE NOT EXISTS (SELECT 1 FROM ag_catalog.ag_label l JOIN ag_catalog.ag_graph g ON g.graphid = l.graph
                            WHERE g.name = v_ns::name AND l.name = r.name::name));
    isolation_complete := NOT EXISTS (
        SELECT 1 FROM ag_catalog.ag_label l JOIN ag_catalog.ag_graph g ON g.graphid = l.graph
          JOIN pg_catalog.pg_class c ON c.oid = l.relation
         WHERE g.name = v_ns::name
           AND (NOT c.relrowsecurity OR NOT c.relforcerowsecurity
                OR NOT EXISTS (SELECT 1 FROM pg_catalog.pg_policy p WHERE p.polrelid = c.oid AND p.polname = 'orq_graph_tenant'
                                 AND pg_catalog.pg_get_expr(p.polqual, p.polrelid) LIKE '%' || v_org || '%')
                OR NOT EXISTS (SELECT 1 FROM pg_catalog.pg_constraint k WHERE k.conrelid = c.oid AND k.conname = 'orq_graph_org_stamp')));
    executor_grants := NOT EXISTS (
        SELECT 1 FROM ag_catalog.ag_label l JOIN ag_catalog.ag_graph g ON g.graphid = l.graph
         WHERE g.name = v_ns::name
           AND (NOT has_table_privilege('orqentra_graph_read_exec', l.relation, 'SELECT')
                OR has_table_privilege('orqentra_graph_read_exec', l.relation, 'INSERT, UPDATE, DELETE, TRUNCATE')
                OR NOT has_table_privilege('orqentra_graph_write_exec', l.relation, 'SELECT')
                OR NOT has_table_privilege('orqentra_graph_write_exec', l.relation, 'INSERT')
                OR NOT has_table_privilege('orqentra_graph_write_exec', l.relation, 'UPDATE')
                OR has_table_privilege('orqentra_graph_write_exec', l.relation, 'DELETE, TRUNCATE')));
END
$fn$;

CREATE OR REPLACE FUNCTION orq_graph.vertex_id(p_label text, p_key text) RETURNS bigint
LANGUAGE plpgsql STABLE SECURITY DEFINER SET search_path = ag_catalog, pg_catalog, pg_temp
AS $fn$
DECLARE
    v_ns text := orq_graph._tenant_namespace();
    v_label text := orq_graph._label(p_label, 'vertex');
    v_params jsonb := jsonb_build_object('organization_id', orq_graph._tenant_organization(), 'key', orq_graph._key(p_key));
    v_id ag_catalog.agtype;
BEGIN
    PERFORM orq_graph._load_age();
    PERFORM orq_graph._require_namespace(v_ns);
    EXECUTE format(
        'SELECT * FROM ag_catalog.cypher(%L, $c$ MATCH (s:%s {organization_id: $organization_id, key: $key}) '
        'RETURN id(s) ORDER BY id(s) LIMIT 1 $c$, $1) AS (r ag_catalog.agtype)', v_ns, v_label)
        INTO v_id USING v_params::text::ag_catalog.agtype;
    RETURN v_id::bigint;
END
$fn$;

-- ONE hop from p_ids, never revisiting p_exclude; ordered by (key, label, id); at most p_limit rows.
CREATE OR REPLACE FUNCTION orq_graph.neighbors(p_ids bigint[], p_exclude bigint[], p_edge_label text, p_direction text, p_limit integer)
RETURNS TABLE (vertex_id bigint, vertex_label text, vertex_key text)
LANGUAGE plpgsql STABLE SECURITY DEFINER SET search_path = ag_catalog, pg_catalog, pg_temp
AS $fn$
DECLARE
    v_ns text := orq_graph._tenant_namespace();
    v_edge text := orq_graph._label(p_edge_label, 'edge');
    v_pattern text;
    v_params jsonb;
BEGIN
    IF p_ids IS NULL OR cardinality(p_ids) < 1 OR cardinality(p_ids) > 502 OR array_position(p_ids, NULL) IS NOT NULL
       OR p_exclude IS NULL OR cardinality(p_exclude) > 503 OR array_position(p_exclude, NULL) IS NOT NULL
       OR p_limit IS NULL OR p_limit < 1 OR p_limit > 501 THEN
        RAISE EXCEPTION 'graph hop bounds violated' USING ERRCODE = 'OG003';
    END IF;
    IF p_direction = 'outbound' THEN
        v_pattern := '(s)-[e:' || v_edge || ' {organization_id: $organization_id}]->(m)';
    ELSIF p_direction = 'inbound' THEN
        v_pattern := '(s)<-[e:' || v_edge || ' {organization_id: $organization_id}]-(m)';
    ELSE
        RAISE EXCEPTION 'graph hop direction invalid' USING ERRCODE = 'OG003';
    END IF;
    v_params := jsonb_build_object('organization_id', orq_graph._tenant_organization(),
                                   'ids', to_jsonb(p_ids), 'exclude', to_jsonb(p_exclude));
    PERFORM orq_graph._load_age();
    PERFORM orq_graph._require_namespace(v_ns);
    RETURN QUERY EXECUTE format(
        'SELECT (i::text)::bigint, l::text, k::text '
        'FROM ag_catalog.cypher(%L, $c$ MATCH ' || v_pattern || ' '
        'WHERE id(s) IN $ids AND s.organization_id = $organization_id AND m.organization_id = $organization_id '
        'AND NOT (id(m) IN $exclude) '
        'WITH DISTINCT m RETURN id(m), label(m), m.key ORDER BY m.key, label(m), id(m) LIMIT %s $c$, $1) '
        'AS (i ag_catalog.agtype, l ag_catalog.agtype, k ag_catalog.agtype)', v_ns, p_limit)
        USING v_params::text::ag_catalog.agtype;
END
$fn$;

-- -----------------------------------------------------------------------------------------------------
-- WRITER wrappers (owner orqentra_graph_write_exec). Typed upserts only: no DELETE, no DDL, no free Cypher.
-- -----------------------------------------------------------------------------------------------------
CREATE OR REPLACE FUNCTION orq_graph.upsert_vertex(p_label text, p_key text, p_properties jsonb) RETURNS void
LANGUAGE plpgsql VOLATILE SECURITY DEFINER SET search_path = ag_catalog, pg_catalog, pg_temp
AS $fn$
DECLARE
    v_ns text := orq_graph._tenant_namespace();
    v_label text := orq_graph._label(p_label, 'vertex');
    v_props record;
    v_params jsonb;
    v_r ag_catalog.agtype;
BEGIN
    SELECT * INTO v_props FROM orq_graph._properties(p_label, p_properties, 'v');
    v_params := jsonb_build_object('organization_id', orq_graph._tenant_organization(), 'key', orq_graph._key(p_key))
                || v_props.params;
    PERFORM orq_graph._load_age();
    PERFORM orq_graph._require_namespace(v_ns);
    EXECUTE format(
        'SELECT * FROM ag_catalog.cypher(%L, $c$ MERGE (v:%s {organization_id: $organization_id, key: $key})%s '
        'RETURN v.key $c$, $1) AS (r ag_catalog.agtype)', v_ns, v_label, v_props.assignments)
        INTO v_r USING v_params::text::ag_catalog.agtype;
    IF v_r IS NULL THEN RAISE EXCEPTION 'graph vertex upsert produced no row' USING ERRCODE = 'XX000'; END IF;
END
$fn$;

-- Returns false when an endpoint does not exist in the tenant namespace (nothing is written).
CREATE OR REPLACE FUNCTION orq_graph.upsert_edge(p_edge_label text, p_from_label text, p_from_key text,
                                                 p_to_label text, p_to_key text, p_properties jsonb) RETURNS boolean
LANGUAGE plpgsql VOLATILE SECURITY DEFINER SET search_path = ag_catalog, pg_catalog, pg_temp
AS $fn$
DECLARE
    v_ns text := orq_graph._tenant_namespace();
    v_edge text := orq_graph._label(p_edge_label, 'edge');
    v_from text := orq_graph._label(p_from_label, 'vertex');
    v_to text := orq_graph._label(p_to_label, 'vertex');
    v_props record;
    v_params jsonb;
    v_r ag_catalog.agtype;
BEGIN
    SELECT * INTO v_props FROM orq_graph._properties(p_edge_label, p_properties, 'e');
    v_params := jsonb_build_object('organization_id', orq_graph._tenant_organization(),
                                   'from_key', orq_graph._key(p_from_key), 'to_key', orq_graph._key(p_to_key))
                || v_props.params;
    PERFORM orq_graph._load_age();
    PERFORM orq_graph._require_namespace(v_ns);
    EXECUTE format(
        'SELECT * FROM ag_catalog.cypher(%L, $c$ MATCH (a:%s {organization_id: $organization_id, key: $from_key}), '
        '(b:%s {organization_id: $organization_id, key: $to_key}) '
        'MERGE (a)-[e:%s {organization_id: $organization_id}]->(b)%s RETURN e.organization_id $c$, $1) '
        'AS (r ag_catalog.agtype)', v_ns, v_from, v_to, v_edge, v_props.assignments)
        INTO v_r USING v_params::text::ag_catalog.agtype;
    RETURN v_r IS NOT NULL;
END
$fn$;

-- -----------------------------------------------------------------------------------------------------
-- The ONE exact posture verifier (SECURITY INVOKER; catalog reads only). Used by orqentra_graph_grants.sql (refuses on
-- any false row), scripts/graph-db-credential.ps1 and the readiness check. Expected allowlists live HERE only.
-- -----------------------------------------------------------------------------------------------------
CREATE OR REPLACE FUNCTION orq_graph.runtime_posture(p_role name) RETURNS TABLE (check_name text, ok boolean)
LANGUAGE plpgsql STABLE SET search_path = ag_catalog, pg_catalog, pg_temp
AS $fn$
DECLARE
    r pg_catalog.pg_roles%ROWTYPE;
    v_found boolean;
    v_expected text[];
    v_actual text[];
    v_reader text[] := ARRAY['namespace_present()', 'namespace_posture()', 'neighbors(bigint[],bigint[],text,text,integer)',
                             'runtime_posture(name)', 'runtime_version()', 'vertex_id(text,text)'];
    v_writer_only text[] := ARRAY['upsert_edge(text,text,text,text,text,jsonb)', 'upsert_vertex(text,text,jsonb)'];
    v_entry text[] := ARRAY['cypher', 'create_graph', 'drop_graph', 'create_vlabel', 'create_elabel', 'alter_graph',
                            'drop_label', 'load_labels_from_file', 'load_edges_from_file', 'create_complete_graph',
                            'age_create_barbell_graph', 'age_delete_global_graphs', 'age_prepare_cypher'];
    v_read_wrappers text[] := ARRAY['namespace_present', 'namespace_posture', 'neighbors', 'vertex_id'];
    v_write_wrappers text[] := ARRAY['upsert_edge', 'upsert_vertex'];
BEGIN
    IF p_role NOT IN ('orqentra_graph_writer', 'orqentra_graph_reader') THEN
        RAISE EXCEPTION 'runtime_posture: unknown graph runtime role' USING ERRCODE = 'OG003';
    END IF;
    SELECT * INTO r FROM pg_catalog.pg_roles WHERE rolname = p_role;
    v_found := FOUND;

    check_name := 'role_exists'; ok := v_found; RETURN NEXT;
    IF NOT v_found THEN RETURN; END IF;

    check_name := 'role_posture';
    ok := r.rolcanlogin AND NOT r.rolsuper AND NOT r.rolbypassrls AND NOT r.rolcreatedb AND NOT r.rolcreaterole
          AND NOT r.rolreplication AND NOT r.rolinherit;
    RETURN NEXT;

    check_name := 'no_memberships';
    ok := NOT EXISTS (SELECT 1 FROM pg_catalog.pg_auth_members m WHERE m.member = r.oid OR m.roleid = r.oid);
    RETURN NEXT;

    check_name := 'owns_nothing';
    ok := NOT EXISTS (SELECT 1 FROM pg_catalog.pg_class WHERE relowner = r.oid)
          AND NOT EXISTS (SELECT 1 FROM pg_catalog.pg_namespace WHERE nspowner = r.oid)
          AND NOT EXISTS (SELECT 1 FROM pg_catalog.pg_proc WHERE proowner = r.oid)
          AND NOT EXISTS (SELECT 1 FROM pg_catalog.pg_type WHERE typowner = r.oid)
          AND NOT EXISTS (SELECT 1 FROM pg_catalog.pg_database WHERE datdba = r.oid);
    RETURN NEXT;

    check_name := 'connect'; ok := has_database_privilege(r.oid, current_database(), 'CONNECT'); RETURN NEXT;

    check_name := 'wrapper_schema_usage_only';
    ok := has_schema_privilege(r.oid, 'orq_graph', 'USAGE') AND NOT has_schema_privilege(r.oid, 'orq_graph', 'CREATE');
    RETURN NEXT;

    check_name := 'no_age_catalog_usage'; ok := NOT has_schema_privilege(r.oid, 'ag_catalog', 'USAGE'); RETURN NEXT;

    check_name := 'no_age_entrypoint_execute';
    ok := NOT EXISTS (SELECT 1 FROM pg_catalog.pg_proc p JOIN pg_catalog.pg_namespace n ON n.oid = p.pronamespace
                       WHERE n.nspname = 'ag_catalog' AND p.proname = ANY (v_entry)
                         AND has_function_privilege(r.oid, p.oid, 'EXECUTE'));
    RETURN NEXT;

    check_name := 'no_graph_schema_access';
    ok := NOT EXISTS (SELECT 1 FROM pg_catalog.pg_namespace n WHERE n.nspname ~ '^orq_g_'
                        AND (has_schema_privilege(r.oid, n.oid, 'USAGE') OR has_schema_privilege(r.oid, n.oid, 'CREATE')));
    RETURN NEXT;

    check_name := 'no_relation_privileges';
    ok := NOT EXISTS (SELECT 1 FROM pg_catalog.pg_class c JOIN pg_catalog.pg_namespace n ON n.oid = c.relnamespace
                       WHERE n.nspname NOT IN ('pg_catalog', 'information_schema') AND n.nspname !~ '^pg_toast'
                         AND ((c.relkind IN ('r', 'p', 'v', 'm', 'f')
                               AND has_table_privilege(r.oid, c.oid, 'SELECT, INSERT, UPDATE, DELETE, TRUNCATE, REFERENCES, TRIGGER'))
                           OR (c.relkind = 'S' AND has_sequence_privilege(r.oid, c.oid, 'USAGE, SELECT, UPDATE'))));
    RETURN NEXT;

    check_name := 'no_public_schema_create'; ok := NOT has_schema_privilege(r.oid, 'public', 'CREATE'); RETURN NEXT;

    check_name := 'execute_allowlist_exact';
    v_expected := CASE WHEN p_role = 'orqentra_graph_writer' THEN v_reader || v_writer_only ELSE v_reader END;
    SELECT coalesce(array_agg(x ORDER BY x COLLATE "C"), '{}') INTO v_actual FROM (
        SELECT p.proname || '(' || pg_catalog.oidvectortypes(p.proargtypes) || ')' AS x
          FROM pg_catalog.pg_proc p JOIN pg_catalog.pg_namespace n ON n.oid = p.pronamespace
         WHERE n.nspname = 'orq_graph' AND has_function_privilege(r.oid, p.oid, 'EXECUTE')) s;
    SELECT array_agg(replace(x, ',', ', ') ORDER BY replace(x, ',', ', ') COLLATE "C") INTO v_expected FROM unnest(v_expected) x;
    ok := v_actual = v_expected;
    RETURN NEXT;

    check_name := 'executors_posture';
    ok := (SELECT count(*) FROM pg_catalog.pg_roles x
            WHERE x.rolname IN ('orqentra_graph_read_exec', 'orqentra_graph_write_exec')
              AND NOT x.rolcanlogin AND NOT x.rolsuper AND NOT x.rolbypassrls AND NOT x.rolinherit
              AND NOT x.rolcreatedb AND NOT x.rolcreaterole AND NOT x.rolreplication
              AND NOT EXISTS (SELECT 1 FROM pg_catalog.pg_auth_members m WHERE m.member = x.oid OR m.roleid = x.oid)) = 2;
    RETURN NEXT;

    check_name := 'executors_own_no_relation';
    ok := NOT EXISTS (SELECT 1 FROM pg_catalog.pg_class c JOIN pg_catalog.pg_roles x ON x.oid = c.relowner
                       WHERE x.rolname IN ('orqentra_graph_read_exec', 'orqentra_graph_write_exec'))
          AND NOT EXISTS (SELECT 1 FROM pg_catalog.pg_namespace s JOIN pg_catalog.pg_roles x ON x.oid = s.nspowner
                           WHERE x.rolname IN ('orqentra_graph_read_exec', 'orqentra_graph_write_exec'));
    RETURN NEXT;

    check_name := 'wrappers_definer_owned';
    ok := (SELECT count(*) FROM pg_catalog.pg_proc p JOIN pg_catalog.pg_namespace n ON n.oid = p.pronamespace
            JOIN pg_catalog.pg_roles o ON o.oid = p.proowner
           WHERE n.nspname = 'orq_graph' AND p.prosecdef
             AND ((p.proname = ANY (v_read_wrappers) AND o.rolname = 'orqentra_graph_read_exec')
               OR (p.proname = ANY (v_write_wrappers) AND o.rolname = 'orqentra_graph_write_exec')))
          = cardinality(v_read_wrappers) + cardinality(v_write_wrappers)
          AND NOT EXISTS (SELECT 1 FROM pg_catalog.pg_proc p JOIN pg_catalog.pg_namespace n ON n.oid = p.pronamespace
                           WHERE n.nspname = 'orq_graph' AND p.prosecdef
                             AND NOT (p.proname = ANY (v_read_wrappers || v_write_wrappers)));
    RETURN NEXT;

    check_name := 'wrappers_search_path_pinned';
    ok := NOT EXISTS (SELECT 1 FROM pg_catalog.pg_proc p JOIN pg_catalog.pg_namespace n ON n.oid = p.pronamespace
                       WHERE n.nspname = 'orq_graph'
                         AND (p.proconfig IS NULL OR NOT ('search_path=ag_catalog, pg_catalog, pg_temp' = ANY (p.proconfig))));
    RETURN NEXT;

    check_name := 'no_public_execute';
    ok := NOT EXISTS (SELECT 1 FROM pg_catalog.pg_proc p JOIN pg_catalog.pg_namespace n ON n.oid = p.pronamespace
                       WHERE n.nspname = 'orq_graph'
                         AND (p.proacl IS NULL OR EXISTS (SELECT 1 FROM aclexplode(p.proacl) a WHERE a.grantee = 0)))
          AND NOT EXISTS (SELECT 1 FROM pg_catalog.pg_proc p JOIN pg_catalog.pg_namespace n ON n.oid = p.pronamespace
                           WHERE n.nspname = 'ag_catalog' AND p.proname = ANY (v_entry)
                             AND (p.proacl IS NULL OR EXISTS (SELECT 1 FROM aclexplode(p.proacl) a WHERE a.grantee = 0)));
    RETURN NEXT;

    check_name := 'executors_no_destructive_privilege';
    ok := NOT EXISTS (SELECT 1 FROM pg_catalog.pg_class c JOIN pg_catalog.pg_namespace n ON n.oid = c.relnamespace
                       WHERE n.nspname ~ '^orq_g_' AND c.relkind = 'r'
                         AND (has_table_privilege('orqentra_graph_read_exec', c.oid, 'INSERT, UPDATE, DELETE, TRUNCATE')
                              OR has_table_privilege('orqentra_graph_write_exec', c.oid, 'DELETE, TRUNCATE')))
          AND NOT has_table_privilege('orqentra_graph_read_exec', 'orq_graph.label_registry', 'INSERT, UPDATE, DELETE, TRUNCATE')
          AND NOT has_table_privilege('orqentra_graph_write_exec', 'orq_graph.label_registry', 'INSERT, UPDATE, DELETE, TRUNCATE');
    RETURN NEXT;

    check_name := 'executors_age_access';
    ok := has_schema_privilege('orqentra_graph_read_exec', 'ag_catalog', 'USAGE')
          AND has_schema_privilege('orqentra_graph_write_exec', 'ag_catalog', 'USAGE')
          AND (SELECT bool_and(has_function_privilege('orqentra_graph_read_exec', p.oid, 'EXECUTE')
                               AND has_function_privilege('orqentra_graph_write_exec', p.oid, 'EXECUTE'))
                 FROM pg_catalog.pg_proc p JOIN pg_catalog.pg_namespace n ON n.oid = p.pronamespace
                WHERE n.nspname = 'ag_catalog' AND p.proname = 'cypher')
          AND NOT EXISTS (SELECT 1 FROM pg_catalog.pg_proc p JOIN pg_catalog.pg_namespace n ON n.oid = p.pronamespace
                           WHERE n.nspname = 'ag_catalog' AND p.proname = ANY (v_entry) AND p.proname <> 'cypher'
                             AND (has_function_privilege('orqentra_graph_read_exec', p.oid, 'EXECUTE')
                                  OR has_function_privilege('orqentra_graph_write_exec', p.oid, 'EXECUTE')));
    RETURN NEXT;

    check_name := 'runtime_version'; ok := orq_graph.runtime_version() = 'orq_graph/s12g2.1'; RETURN NEXT;
END
$fn$;

-- Ownership: reader wrappers -> read executor, writer wrappers -> write executor (both NOLOGIN, own no table).
ALTER FUNCTION orq_graph.namespace_present() OWNER TO orqentra_graph_read_exec;
ALTER FUNCTION orq_graph.namespace_posture() OWNER TO orqentra_graph_read_exec;
ALTER FUNCTION orq_graph.vertex_id(text, text) OWNER TO orqentra_graph_read_exec;
ALTER FUNCTION orq_graph.neighbors(bigint[], bigint[], text, text, integer) OWNER TO orqentra_graph_read_exec;
ALTER FUNCTION orq_graph.upsert_vertex(text, text, jsonb) OWNER TO orqentra_graph_write_exec;
ALTER FUNCTION orq_graph.upsert_edge(text, text, text, text, text, jsonb) OWNER TO orqentra_graph_write_exec;

-- No function in orq_graph is executable by PUBLIC; orqentra_graph_grants.sql grants the exact allowlists.
REVOKE ALL ON ALL FUNCTIONS IN SCHEMA orq_graph FROM PUBLIC;

COMMIT;
