import { AgeNamespaceProvisioner, GraphClientError, trustedOrganizationId, type TrustedOrganizationId } from '../src';
import { FakePool, rows } from './support/fake-pool';
import { ORG_A, TEST_VOCABULARY } from './support/test-vocabulary';

const A = trustedOrganizationId(ORG_A);
const NS_A = 'orq_g_' + ORG_A.split('-').join('');
const TABLES = ['S12G1_PROOF_LINK', 'S12g1ProofNode', '_ag_label_edge', '_ag_label_vertex'];

/** A fake catalog: graph / labels exist per the flags; label tables report the given isolation state. */
function catalog(state: { graph: boolean; labels: boolean; isolated: boolean }) {
  return (text: string) => {
    if (text.startsWith('SELECT graphid')) return state.graph ? rows({ graphid: 1 }) : rows();
    if (text.startsWith('SELECT l.kind')) return state.labels ? rows({ kind: 'v' }) : rows();
    if (text.startsWith('SELECT c.relname')) {
      return rows(
        ...TABLES.map((relname) => ({
          relname,
          relrowsecurity: state.isolated,
          relforcerowsecurity: state.isolated,
          has_policy: state.isolated,
          has_stamp: state.isolated,
        })),
      );
    }
    return rows();
  };
}

describe('S12-G1 AGE namespace provisioner', () => {
  it('PROVISION-FRESH: creates graph, labels, stamp CHECK on both parents, ENABLE + FORCE RLS and the tenant policy', async () => {
    const pool = new FakePool(catalog({ graph: false, labels: false, isolated: false }));
    expect(await new AgeNamespaceProvisioner(pool, TEST_VOCABULARY).ensureNamespace(A)).toEqual({ created: true });
    const t = pool.texts();
    expect(t[0]).toBe('BEGIN');
    expect(t).toContain("LOAD '$libdir/plugins/age'");
    expect(pool.calls.find((c) => c.text.startsWith('SELECT pg_advisory_xact_lock'))!.values).toEqual([`orqentra.graph.namespace:${NS_A}`]);
    expect(pool.calls.find((c) => c.text.includes('create_graph'))!.values).toEqual([NS_A]);
    expect(pool.calls.find((c) => c.text.includes('create_vlabel'))!.values).toEqual([NS_A, 'S12g1ProofNode']);
    expect(pool.calls.find((c) => c.text.includes('create_elabel'))!.values).toEqual([NS_A, 'S12G1_PROOF_LINK']);
    const stamp = t.filter((x) => x.includes('ADD CONSTRAINT orq_graph_org_stamp'));
    expect(stamp).toHaveLength(2);
    expect(stamp[0]).toContain(`ALTER TABLE "${NS_A}"."_ag_label_vertex"`);
    expect(stamp[1]).toContain(`ALTER TABLE "${NS_A}"."_ag_label_edge"`);
    for (const s of stamp) {
      expect(s).toContain(`OPERATOR(ag_catalog.=) '"${ORG_A}"'::ag_catalog.agtype, false)`);
      expect(s).toContain(`COALESCE(NULLIF(current_setting('app.current_organization_id', true), ''), '${ORG_A}') = '${ORG_A}'`);
    }
    for (const table of TABLES) {
      const target = `"${NS_A}"."${table}"`;
      expect(t).toContain(`ALTER TABLE ${target} ENABLE ROW LEVEL SECURITY`);
      expect(t).toContain(`ALTER TABLE ${target} FORCE ROW LEVEL SECURITY`);
      const predicate = `(current_setting('app.current_organization_id', true) = '${ORG_A}')`;
      expect(t).toContain(`CREATE POLICY orq_graph_tenant ON ${target} FOR ALL TO PUBLIC USING ${predicate} WITH CHECK ${predicate}`);
    }
    expect(t[t.length - 1]).toBe('COMMIT');
    expect(t.some((x) => /GRANT|CREATE ROLE|ALTER ROLE|SUPERUSER|BYPASSRLS/i.test(x))).toBe(false);
  });

  it('PROVISION-REPLAY: an intact namespace is verified, not recreated (no DDL on replay)', async () => {
    const pool = new FakePool(catalog({ graph: true, labels: true, isolated: true }));
    expect(await new AgeNamespaceProvisioner(pool, TEST_VOCABULARY).ensureNamespace(A)).toEqual({ created: false });
    const t = pool.texts();
    expect(t.some((x) => /create_graph|create_vlabel|create_elabel|ALTER TABLE|CREATE POLICY/.test(x))).toBe(false);
  });

  it('PROVISION-INSPECT: reports absent / complete / incomplete isolation', async () => {
    expect(await new AgeNamespaceProvisioner(new FakePool(catalog({ graph: false, labels: false, isolated: false })), TEST_VOCABULARY).inspectNamespace(A)).toEqual({
      status: 'absent',
      labelsComplete: false,
      isolationComplete: false,
    });
    expect(await new AgeNamespaceProvisioner(new FakePool(catalog({ graph: true, labels: true, isolated: true })), TEST_VOCABULARY).inspectNamespace(A)).toEqual({
      status: 'present',
      labelsComplete: true,
      isolationComplete: true,
    });
    expect((await new AgeNamespaceProvisioner(new FakePool(catalog({ graph: true, labels: true, isolated: false })), TEST_VOCABULARY).inspectNamespace(A)).isolationComplete).toBe(false);
  });

  it('PROVISION-INVALID-ORG: an unvalidated organization never reaches the engine', async () => {
    const pool = new FakePool(catalog({ graph: false, labels: false, isolated: false }));
    const p = new AgeNamespaceProvisioner(pool, TEST_VOCABULARY);
    for (const bad of ["x'; DROP SCHEMA public CASCADE; --", 'Acme Corp', ORG_A.toUpperCase()]) {
      await expect(p.ensureNamespace(bad as TrustedOrganizationId)).rejects.toMatchObject({ failure: 'invalid_organization' });
    }
    expect(pool.connects).toBe(0);
  });

  it('PROVISION-CATALOG-NAMES: an unexpected label-table name from the catalog fails closed (no DDL with it)', async () => {
    const base = catalog({ graph: true, labels: true, isolated: false });
    const pool = new FakePool((text) =>
      text.startsWith('SELECT c.relname')
        ? rows({ relname: 'x"; DROP TABLE y; --', relrowsecurity: false, relforcerowsecurity: false, has_policy: false, has_stamp: false })
        : base(text),
    );
    await expect(new AgeNamespaceProvisioner(pool, TEST_VOCABULARY).ensureNamespace(A)).rejects.toBeInstanceOf(GraphClientError);
    expect(pool.texts().some((x) => x.includes('DROP TABLE'))).toBe(false);
    expect(pool.texts()).toContain('ROLLBACK');
  });
});
