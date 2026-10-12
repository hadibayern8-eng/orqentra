import {
  assertProperties,
  boundHops,
  boundResultLimit,
  boundTimeoutMs,
  defineGraphVocabulary,
  GRAPH_DEFAULT_RESULT_LIMIT,
  GRAPH_DEFAULT_TIMEOUT_MS,
  GRAPH_MAX_HOPS,
  GRAPH_MAX_RESULT_LIMIT,
  GRAPH_MAX_TIMEOUT_MS,
  GraphClientError,
} from '../src';

const failure = (fn: () => unknown): string | undefined => {
  try {
    fn();
  } catch (e) {
    return e instanceof GraphClientError ? e.failure : 'not-a-graph-error';
  }
  return undefined;
};

describe('S12-G1 frozen query bounds', () => {
  it('BOUND-HOPS: 1..5 accepted; 0, 6, negative, fractional, NaN, Infinity, strings rejected', () => {
    expect(GRAPH_MAX_HOPS).toBe(5);
    for (const ok of [1, 2, 3, 4, 5]) expect(boundHops(ok)).toBe(ok);
    for (const bad of [0, 6, 50, -1, 2.5, Number.NaN, Number.POSITIVE_INFINITY, '3', undefined, null]) {
      expect(failure(() => boundHops(bad))).toBe('invalid_request');
    }
  });

  it('BOUND-LIMIT: finite result cap (default 100, max 500); oversized or invalid rejected', () => {
    expect(boundResultLimit(undefined)).toBe(GRAPH_DEFAULT_RESULT_LIMIT);
    expect(GRAPH_MAX_RESULT_LIMIT).toBe(500);
    expect(boundResultLimit(1)).toBe(1);
    expect(boundResultLimit(500)).toBe(500);
    for (const bad of [0, 501, 1_000_000, -5, 10.5, Number.NaN, Number.POSITIVE_INFINITY, '10', null]) {
      expect(failure(() => boundResultLimit(bad))).toBe('invalid_request');
    }
  });

  it('BOUND-TIMEOUT: finite timeout (default 2000 ms, 50..4000 ms); oversized or invalid rejected', () => {
    expect(boundTimeoutMs(undefined)).toBe(GRAPH_DEFAULT_TIMEOUT_MS);
    expect(GRAPH_MAX_TIMEOUT_MS).toBe(4000);
    expect(boundTimeoutMs(50)).toBe(50);
    expect(boundTimeoutMs(4000)).toBe(4000);
    for (const bad of [0, 49, 4001, 600_000, -1, 1.5, Number.NaN, Number.POSITIVE_INFINITY, '100', null]) {
      expect(failure(() => boundTimeoutMs(bad))).toBe('invalid_request');
    }
  });

  it('PROPS: only declared snake_case names and bounded scalars; reserved names refused', () => {
    expect(assertProperties(['b', 'a'], { b: 1, a: 'x' })).toEqual([
      ['a', 'x'],
      ['b', 1],
    ]);
    for (const bad of [
      { organization_id: 'x' },
      { key: 'x' },
      { undeclared: 1 },
      { a: { nested: 1 } },
      { a: [1] },
      { a: Number.NaN },
      { a: 'x'.repeat(257) },
      { 'a}) DETACH DELETE (n': 1 },
    ]) {
      expect(failure(() => assertProperties(['a', 'b'], bad as never))).toBe('invalid_request');
    }
  });
});

describe('S12-G1 closed vocabulary', () => {
  it('VOCAB-PATTERNS: labels and properties must match the fixed safe patterns', () => {
    const bad = [
      { vertexLabels: [{ name: 'lowercase' }], edgeLabels: [] },
      { vertexLabels: [{ name: 'Bad Label' }], edgeLabels: [] },
      { vertexLabels: [{ name: 'X`) DETACH DELETE (n' }], edgeLabels: [] },
      { vertexLabels: [], edgeLabels: [{ name: 'lower_edge' }] },
      { vertexLabels: [{ name: '_ag_label_vertex' }], edgeLabels: [] },
      { vertexLabels: [{ name: 'Node', properties: ['organization_id'] }], edgeLabels: [] },
      { vertexLabels: [{ name: 'Node', properties: ['Bad-Prop'] }], edgeLabels: [] },
      { vertexLabels: [{ name: 'Same' }], edgeLabels: [{ name: 'Same' }] },
      { vertexLabels: [], edgeLabels: [] },
    ];
    for (const spec of bad) expect(failure(() => defineGraphVocabulary(spec))).toBe('invalid_request');
  });

  it('VOCAB-FROZEN: a defined vocabulary cannot be altered afterwards', () => {
    const v = defineGraphVocabulary({ vertexLabels: [{ name: 'FrozenNode' }], edgeLabels: [{ name: 'FROZEN_LINK' }] });
    expect(Object.isFrozen(v)).toBe(true);
    expect(Object.isFrozen(v.vertexLabels)).toBe(true);
    expect(Object.isFrozen(v.vertexLabels[0])).toBe(true);
    expect(() => {
      (v.vertexLabels[0] as { name: string }).name = 'Injected';
    }).toThrow();
  });
});
