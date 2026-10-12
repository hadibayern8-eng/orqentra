import { AgeNamespaceProvisioner, GraphClientError, trustedOrganizationId, type TrustedOrganizationId } from '../src';
import { FakePool, rows } from './support/fake-pool';
import { ORG_A, TEST_VOCABULARY } from './support/test-vocabulary';

const A = trustedOrganizationId(ORG_A);
const NS_A = 'orq_g_' + ORG_A.split('-').join('');
const TABLES = ['S12G1_PROOF_LINK', 'S12g1ProofNode', '_ag_label_edge', '_ag_label_vertex'];
const REGISTERED: Record<string, { kind: string; properties: string[] }> = {
  S12g1ProofNode: { kind: 'vertex', properties: ['proof_rank', 'proof_tag'] },
  S12G1_PROOF_LINK: { kind: 'edge', properties: ['proof_weight'] },
};

function catalog(state: { graph: boolean; labels: boolean; isolated: boolean; registry?: typeof REGISTERED }) {
  return (text: string, values?: readonly unknown[]) => {
    if (text.startsWith('SELECT kind, properties FROM orq_graph.label_registry')) {
      const r = (state.registry ?? REGISTERED)[values![0] as string];
      return r ? rows(r) : rows();
    }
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
    if (text.includes('orq_graph.namespace_posture()')) {
      return rows({ present: state.graph, labels_complete: state.labels, isolation_complete: state.isolated, executor_grants: state.isolated });
    }
    return rows();
  };
}

describe('S12-G2 AGE namespace provisioner', () => {
  it('PROVISION-FRESH: registers the vocabulary, creates graph + labels, stamp CHECK, ENABLE + FORCE RLS, policy, executor grants', async () => {
    const pool = new FakePool(catalog({ graph: false, labels: false, isolated: false }));
    expect(await new AgeNamespaceProvisioner(pool, TEST_VOCABULARY).ensureNamespace(A)).toEqual({ created: true });
    const t = pool.texts();
    expect(t[0]).toBe('BEGIN');
    expect(pool.calls.filter((c) => c.text.startsWith('INSERT INTO orq_graph.label_registry')).map((c) => c.values)).toEqual([
      ['S12g1ProofNode', 'vertex', ['proof_rank', 'proof_tag']],
      ['S12G1_PROOF_LINK', 'edge', ['proof_weight']],
    ]);
    expect(pool.calls.find((c) => c.text.includes('create_graph'))!.values).toEqual([NS_A]);
    const stamp = t.filter((x) => x.includes('ADD CONSTRAINT orq_graph_org_stamp'));
    expect(stamp).toHaveLength(2);
    for (const table of TABLES) {
      const target = `"${NS_A}"."${table}"`;
      expect(t).toContain(`ALTER TABLE ${target} ENABLE ROW LEVEL SECURITY`);
      expect(t).toContain(`ALTER TABLE ${target} FORCE ROW LEVEL SECURITY`);
      const predicate = `(current_setting('app.current_organization_id', true) = '${ORG_A}')`;
      expect(t).toContain(`CREATE POLICY orq_graph_tenant ON ${target} FOR ALL TO PUBLIC USING ${predicate} WITH CHECK ${predicate}`);
    }
    expect(t).toContain(`GRANT SELECT ON ALL TABLES IN SCHEMA "${NS_A}" TO orqentra_graph_read_exec`);
    expect(t).toContain(`GRANT SELECT, INSERT, UPDATE ON ALL TABLES IN SCHEMA "${NS_A}" TO orqentra_graph_write_exec`);
    expect(t.some((x) => /orqentra_graph_(reader|writer)(?![_a-z])|DELETE|TRUNCATE|CREATE ROLE|ALTER ROLE|SUPERUSER|BYPASSRLS/.test(x))).toBe(false);
    expect(t[t.length - 1]).toBe('COMMIT');
  });

  it('PROVISION-REPLAY: an intact namespace issues no DDL (only idempotent executor grants)', async () => {
    const pool = new FakePool(catalog({ graph: true, labels: true, isolated: true }));
    expect(await new AgeNamespaceProvisioner(pool, TEST_VOCABULARY).ensureNamespace(A)).toEqual({ created: false });
    expect(pool.texts().some((x) => /create_graph|create_vlabel|create_elabel|ALTER TABLE|CREATE POLICY/.test(x))).toBe(false);
  });

  it('PROVISION-VOCABULARY-CONFLICT: a label registered with a different kind / properties is refused', async () => {
    const pool = new FakePool(catalog({ graph: false, labels: false, isolated: false, registry: { ...REGISTERED, S12g1ProofNode: { kind: 'vertex', properties: ['other'] } } }));
    await expect(new AgeNamespaceProvisioner(pool, TEST_VOCABULARY).ensureNamespace(A)).rejects.toMatchObject({ failure: 'graph_misconfigured' });
    expect(pool.texts().some((x) => x.includes('create_graph'))).toBe(false);
    expect(pool.texts()).toContain('ROLLBACK');
  });

  it('PROVISION-INSPECT: reads the namespace_posture() wrapper under the org tenant context', async () => {
    const pool = new FakePool(catalog({ graph: true, labels: true, isolated: true }));
    expect(await new AgeNamespaceProvisioner(pool, TEST_VOCABULARY).inspectNamespace(A)).toEqual({
      status: 'present',
      labelsComplete: true,
      isolationComplete: true,
      executorGrants: true,
    });
    expect(pool.calls.find((c) => c.text.includes("'app.current_organization_id'"))!.values).toEqual([ORG_A]);
    expect((await new AgeNamespaceProvisioner(new FakePool(catalog({ graph: false, labels: false, isolated: false })), TEST_VOCABULARY).inspectNamespace(A)).status).toBe('absent');
  });

  it('PROVISION-INVALID-ORG: an unvalidated organization never reaches the engine', async () => {
    const pool = new FakePool(catalog({ graph: false, labels: false, isolated: false }));
    const p = new AgeNamespaceProvisioner(pool, TEST_VOCABULARY);
    for (const bad of ["x'; DROP SCHEMA public CASCADE; --", 'Acme Corp', ORG_A.toUpperCase()]) {
      await expect(p.ensureNamespace(bad as TrustedOrganizationId)).rejects.toMatchObject({ failure: 'invalid_organization' });
    }
    expect(pool.connects).toBe(0);
  });

  it('PROVISION-CATALOG-NAMES: an unexpected label-table name from the catalog fails closed', async () => {
    const base = catalog({ graph: true, labels: true, isolated: false });
    const pool = new FakePool((text, values) =>
      text.startsWith('SELECT c.relname')
        ? rows({ relname: 'x"; DROP TABLE y; --', relrowsecurity: false, relforcerowsecurity: false, has_policy: false, has_stamp: false })
        : base(text, values),
    );
    await expect(new AgeNamespaceProvisioner(pool, TEST_VOCABULARY).ensureNamespace(A)).rejects.toBeInstanceOf(GraphClientError);
    expect(pool.texts().some((x) => x.includes('DROP TABLE'))).toBe(false);
    expect(pool.releases).toEqual([true]);
  });
});
