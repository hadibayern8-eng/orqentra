-- =====================================================================================================
-- OPERATOR SCRIPT — the exact AGE graph runtime privilege surface (Build Order Step 12, S12-G2)
-- =====================================================================================================
--
-- Run as the bootstrap / migration identity AFTER orqentra_graph_bootstrap.sql and
-- infra/docker/postgres/graph/orqentra_graph_runtime.sql:
--     psql -U <owner> -d <database> -v ON_ERROR_STOP=1 -f orqentra_graph_grants.sql
--
-- THE SURFACE (and nothing else):
--   PUBLIC                     no EXECUTE on any AGE entry point (cypher, create/drop/alter graph, labels, loaders,
--                              generators, prepare) and no usage on ag_catalog
--   orqentra_graph_read_exec   USAGE ag_catalog; EXECUTE ag_catalog.cypher; SELECT ag_graph, ag_label; USAGE orq_graph;
--                              SELECT label_registry; EXECUTE the internal helpers
--   orqentra_graph_write_exec  USAGE ag_catalog; EXECUTE ag_catalog.cypher; SELECT ag_graph; USAGE orq_graph;
--                              SELECT label_registry; EXECUTE the internal helpers + _properties
--   orqentra_graph_reader      CONNECT; USAGE orq_graph; EXECUTE namespace_present, namespace_posture, vertex_id,
--                              neighbors, runtime_version, runtime_posture
--   orqentra_graph_writer      the reader set + upsert_vertex, upsert_edge
-- Per-namespace table privileges of the executors are granted by the namespace provisioner (read_exec: SELECT;
-- write_exec: SELECT, INSERT, UPDATE + sequence USAGE; never DELETE / TRUNCATE). The runtime roles never receive any
-- table, sequence, graph-schema or ag_catalog privilege.
--
-- Earlier grants to the runtime roles on ag_catalog / orq_graph are revoked first (normalization), then the exact
-- surface is granted, then orq_graph.runtime_posture() must report every check true for BOTH runtime roles - any drift
-- (excess privilege, membership, ownership, executor posture, PUBLIC EXECUTE, search_path) aborts the transaction.
-- =====================================================================================================

BEGIN;

DO $$
BEGIN
    IF NOT EXISTS (SELECT 1 FROM pg_catalog.pg_extension WHERE extname = 'age' AND extversion = '1.6.0') THEN
        RAISE EXCEPTION 'AGE 1.6.0 is not installed in this database: refusing.';
    END IF;
    IF to_regnamespace('orq_graph') IS NULL THEN
        RAISE EXCEPTION 'schema orq_graph is absent (apply orqentra_graph_runtime.sql first): refusing.';
    END IF;
    IF (SELECT count(*) FROM pg_catalog.pg_roles WHERE rolname IN
        ('orqentra_graph_writer', 'orqentra_graph_reader', 'orqentra_graph_write_exec', 'orqentra_graph_read_exec')) <> 4 THEN
        RAISE EXCEPTION 'graph roles are absent (apply orqentra_graph_bootstrap.sql first): refusing.';
    END IF;
END
$$;

-- AGE entry points are never executable by PUBLIC.
DO $$
DECLARE
    f record;
BEGIN
    FOR f IN SELECT p.oid::regprocedure AS sig
               FROM pg_catalog.pg_proc p JOIN pg_catalog.pg_namespace n ON n.oid = p.pronamespace
              WHERE n.nspname = 'ag_catalog'
                AND p.proname IN ('cypher', 'create_graph', 'drop_graph', 'create_vlabel', 'create_elabel', 'alter_graph',
                                  'drop_label', 'load_labels_from_file', 'load_edges_from_file', 'create_complete_graph',
                                  'age_create_barbell_graph', 'age_delete_global_graphs', 'age_prepare_cypher')
    LOOP
        EXECUTE format('REVOKE ALL ON FUNCTION %s FROM PUBLIC', f.sig);
    END LOOP;
END
$$;
REVOKE ALL ON SCHEMA ag_catalog FROM PUBLIC;

-- Normalize: the runtime roles hold nothing on ag_catalog or orq_graph before the exact grants below.
REVOKE ALL ON SCHEMA ag_catalog FROM orqentra_graph_writer, orqentra_graph_reader;
REVOKE ALL ON ALL FUNCTIONS IN SCHEMA ag_catalog FROM orqentra_graph_writer, orqentra_graph_reader;
REVOKE ALL ON ALL TABLES IN SCHEMA ag_catalog FROM orqentra_graph_writer, orqentra_graph_reader;
REVOKE ALL ON SCHEMA orq_graph FROM orqentra_graph_writer, orqentra_graph_reader;
REVOKE ALL ON ALL FUNCTIONS IN SCHEMA orq_graph FROM orqentra_graph_writer, orqentra_graph_reader;
REVOKE ALL ON ALL TABLES IN SCHEMA orq_graph FROM orqentra_graph_writer, orqentra_graph_reader;

-- Executors.
GRANT USAGE ON SCHEMA ag_catalog TO orqentra_graph_read_exec, orqentra_graph_write_exec;
GRANT EXECUTE ON FUNCTION ag_catalog.cypher(name, cstring, ag_catalog.agtype) TO orqentra_graph_read_exec, orqentra_graph_write_exec;
GRANT SELECT ON ag_catalog.ag_graph TO orqentra_graph_read_exec, orqentra_graph_write_exec;
GRANT SELECT ON ag_catalog.ag_label TO orqentra_graph_read_exec;
GRANT USAGE ON SCHEMA orq_graph TO orqentra_graph_read_exec, orqentra_graph_write_exec;
GRANT SELECT ON orq_graph.label_registry TO orqentra_graph_read_exec, orqentra_graph_write_exec;
GRANT EXECUTE ON FUNCTION orq_graph._load_age(), orq_graph._tenant_organization(), orq_graph._tenant_namespace(),
                          orq_graph._require_namespace(text), orq_graph._label(text, text), orq_graph._key(text)
    TO orqentra_graph_read_exec, orqentra_graph_write_exec;
GRANT EXECUTE ON FUNCTION orq_graph._properties(text, jsonb, text) TO orqentra_graph_write_exec;
GRANT EXECUTE ON FUNCTION orq_graph.runtime_version() TO orqentra_graph_read_exec, orqentra_graph_write_exec;

-- Runtime roles: wrappers only.
DO $$ BEGIN EXECUTE format('GRANT CONNECT ON DATABASE %I TO orqentra_graph_writer, orqentra_graph_reader', current_database()); END $$;
GRANT USAGE ON SCHEMA orq_graph TO orqentra_graph_writer, orqentra_graph_reader;
GRANT EXECUTE ON FUNCTION orq_graph.namespace_present(), orq_graph.namespace_posture(), orq_graph.vertex_id(text, text),
                          orq_graph.neighbors(bigint[], bigint[], text, text, integer), orq_graph.runtime_version(),
                          orq_graph.runtime_posture(name)
    TO orqentra_graph_writer, orqentra_graph_reader;
GRANT EXECUTE ON FUNCTION orq_graph.upsert_vertex(text, text, jsonb), orq_graph.upsert_edge(text, text, text, text, text, jsonb)
    TO orqentra_graph_writer;

-- Verification: every posture check true for both runtime roles, or nothing above is committed.
DO $$
DECLARE
    bad text;
BEGIN
    SELECT string_agg(p.r || ':' || x.check_name, ', ' ORDER BY p.r, x.check_name) INTO bad
      FROM (VALUES ('orqentra_graph_writer'::name), ('orqentra_graph_reader'::name)) AS p(r),
           LATERAL orq_graph.runtime_posture(p.r) x
     WHERE NOT x.ok;
    IF bad IS NOT NULL THEN
        RAISE EXCEPTION 'graph runtime privilege surface is not exact: %', bad;
    END IF;
END
$$;

COMMIT;
