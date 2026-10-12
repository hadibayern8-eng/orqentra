import { AgeGraphHealth, RUNTIME_POSTURE_CHECKS, trustedOrganizationId } from '../src';
import { FakePool, pgError, rows, type Handler } from './support/fake-pool';
import { ORG_A } from './support/test-vocabulary';

const A = trustedOrganizationId(ORG_A);

function engine(over: Partial<Record<string, () => ReturnType<Handler>>> = {}): Handler {
  return (text, values) => {
    for (const [k, f] of Object.entries(over)) if (text.includes(k)) return f!();
    if (text.includes('extversion')) return rows({ extversion: '1.6.0' });
    if (text.includes('runtime_version')) return rows({ v: 'orq_graph/s12g2.1' });
    if (text.includes('session_user')) return rows({ s: 'orqentra_graph_reader', c: 'orqentra_graph_reader' });
    if (text.includes('runtime_posture')) {
      expect(values).toEqual(['orqentra_graph_reader']);
      return rows(...RUNTIME_POSTURE_CHECKS.map((check_name) => ({ check_name, ok: true })));
    }
    if (text.includes('namespace_posture')) return rows({ present: true, labels_complete: true, isolation_complete: true, executor_grants: true });
    if (text.includes('pg_stat_activity')) return rows({ n: 0 });
    if (text.includes('SELECT 1 AS ok')) return rows({ ok: 1 });
    return rows();
  };
}

const failed = (r: { checks: readonly { name: string; ok: boolean }[] }) => r.checks.filter((c) => !c.ok).map((c) => c.name);

describe('S12-G2 graph health / readiness', () => {
  it('READY: every check true on a correct engine; read-only transaction rolled back; nothing written', async () => {
    const pool = new FakePool(engine());
    const r = await new AgeGraphHealth(pool, 'orqentra_graph_reader').readiness([A]);
    expect(r.ready).toBe(true);
    expect(r.checks.map((c) => c.name)).toEqual([
      'engine_reachable',
      'age_extension',
      'age_plugin_loadable',
      'wrapper_version',
      'runtime_identity',
      'runtime_posture_exact',
      `namespace:${ORG_A}`,
      'query_safety_bounds',
      'no_long_running_backend',
    ]);
    const t = pool.texts();
    expect(t).toContain('BEGIN TRANSACTION READ ONLY');
    expect(t[t.length - 1]).toBe('ROLLBACK');
    expect(t.some((x) => /INSERT|UPDATE|DELETE|upsert|pg_terminate|pg_cancel/i.test(x))).toBe(false);
    expect(t.find((x) => x.includes('pg_stat_activity'))).toMatch(/^SELECT count[(][*][)]::int AS n FROM/);
  });

  it('READY-POSTURE-SET: a posture verifier that returns fewer checks (or any false) is NOT ready', async () => {
    const fewer = new FakePool(engine({ runtime_posture: () => rows(...RUNTIME_POSTURE_CHECKS.slice(1).map((check_name) => ({ check_name, ok: true }))) }));
    expect(failed(await new AgeGraphHealth(fewer, 'orqentra_graph_reader').readiness())).toEqual(['runtime_posture_exact']);
    const drift = new FakePool(engine({ runtime_posture: () => rows(...RUNTIME_POSTURE_CHECKS.map((check_name) => ({ check_name, ok: check_name !== 'execute_allowlist_exact' }))) }));
    expect(failed(await new AgeGraphHealth(drift, 'orqentra_graph_reader').readiness())).toEqual(['runtime_posture_exact']);
  });

  it('READY-FAIL-CLOSED: wrong identity, absent namespace, wrong AGE version, long-running backend, errors -> not ready', async () => {
    const wrongRole = new FakePool(engine({ session_user: () => rows({ s: 'orqentra_graph_writer', c: 'orqentra_graph_writer' }) }));
    expect(failed(await new AgeGraphHealth(wrongRole, 'orqentra_graph_reader').readiness())).toEqual(['runtime_identity']);
    const absent = new FakePool(engine({ namespace_posture: () => rows({ present: false, labels_complete: false, isolation_complete: false, executor_grants: false }) }));
    expect(failed(await new AgeGraphHealth(absent, 'orqentra_graph_reader').readiness([A]))).toEqual([`namespace:${ORG_A}`]);
    const oldAge = new FakePool(engine({ extversion: () => rows({ extversion: '1.5.0' }) }));
    expect(failed(await new AgeGraphHealth(oldAge, 'orqentra_graph_reader').readiness())).toEqual(['age_extension']);
    const runaway = new FakePool(engine({ pg_stat_activity: () => rows({ n: 1 }) }));
    expect(failed(await new AgeGraphHealth(runaway, 'orqentra_graph_reader').readiness())).toEqual(['no_long_running_backend']);
    const noWrapper = new FakePool(engine({ runtime_version: () => Promise.reject(pgError('3F000')) as never }));
    const r = await new AgeGraphHealth(noWrapper, 'orqentra_graph_reader').readiness();
    expect(r.ready).toBe(false);
    expect(r.checks.find((c) => c.name === 'wrapper_version')).toEqual({ name: 'wrapper_version', ok: false, failure: 'graph_misconfigured' });
    const denied = new FakePool(engine({ runtime_posture: () => Promise.reject(pgError('42501')) as never }));
    expect((await new AgeGraphHealth(denied, 'orqentra_graph_reader').readiness()).checks.find((c) => c.name === 'runtime_posture_exact')!.failure).toBe('graph_unauthorized');
  });

  it('HEALTH: reachable vs unreachable; never a healthy result on failure', async () => {
    expect(await new AgeGraphHealth(new FakePool(engine()), 'orqentra_graph_writer').health()).toEqual({ healthy: true });
    const down = new FakePool(engine());
    down.connectError = Object.assign(new Error('refused'), { code: 'ECONNREFUSED' });
    expect(await new AgeGraphHealth(down, 'orqentra_graph_writer').health()).toEqual({ healthy: false, failure: 'graph_unavailable' });
    expect(await new AgeGraphHealth(down, 'orqentra_graph_writer').readiness()).toEqual({
      ready: false,
      checks: [{ name: 'engine_reachable', ok: false, failure: 'graph_unavailable' }],
    });
  });

  it('HEALTH-CONFIG: unknown roles and unbounded thresholds are refused at construction', () => {
    expect(() => new AgeGraphHealth(new FakePool(engine()), 'postgres' as never)).toThrow();
    expect(() => new AgeGraphHealth(new FakePool(engine()), 'orqentra_graph_reader', { longRunningThresholdMs: 0 })).toThrow();
  });
});
