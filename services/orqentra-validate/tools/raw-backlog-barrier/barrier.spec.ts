import { readFileSync } from 'node:fs';
import { join } from 'node:path';
import {
  BARRIER_ARTIFACT_KIND,
  BarrierError,
  buildBarrierArtifact,
  CapturedState,
  CurrentState,
  isCanonicalOffset,
  parseBarrierArtifact,
  RAW_TOPIC_PATTERN_SOURCE,
  serializeBarrierArtifact,
  verifyBarrier,
} from './barrier';
import { RAW_EVENTS_TOPIC_PATTERN } from '../../src/kafka/raw-topics';

/**
 * H1c-F5 — the raw-backlog barrier's pure core: the artifact, its strict parser and integrity hash, and the exact
 * BigInt gate. The same logic against a REAL broker (two partitions, a real consumer group) is
 * barrier.integration.spec.ts under scripts/test-validate-fence-harness.ps1.
 */

const CLUSTER = 'mk3OEOBSRhK2iUp4Kk2gHQ';
const GROUP = 'orqentra-validate';
const T = 'orqentra.raw.events.erp';
const U = 'orqentra.raw.events.security';
const AT = new Date('2026-10-02T10:00:00.000Z');
// Above Number.MAX_SAFE_INTEGER: Number('9007199254740993') === Number('9007199254740992').
const BIG = '9007199254740993';
const BIG_MINUS_1 = '9007199254740992';

const captured = (over: Partial<CapturedState> = {}): CapturedState => ({
  clusterId: CLUSTER,
  partitions: [
    { topic: T, partition: 0, high: '120', low: '0' }, // B0
    { topic: T, partition: 1, high: BIG, low: '7' }, // B1, above 2^53
    { topic: U, partition: 0, high: '40', low: '40' }, // nothing retained: vacuous
  ],
  ...over,
});
const artifact = () => buildBarrierArtifact(captured(), GROUP, AT);

const now = (committed: Record<string, string | null>, over: Partial<CurrentState> = {}): CurrentState => ({
  clusterId: CLUSTER,
  partitions: [{ topic: T, partition: 0 }, { topic: T, partition: 1 }, { topic: U, partition: 0 }],
  committed: Object.entries(committed).map(([k, offset]) => {
    const [topic, partition] = k.split('/');
    return { topic, partition: Number(partition), offset };
  }),
  ...over,
});
const DRAINED_EXACT = { [`${T}/0`]: '120', [`${T}/1`]: BIG, [`${U}/0`]: null };

describe('the artifact', () => {
  it('records cluster, topic pattern, group, creation time, and every raw partition sorted, with an integrity hash', () => {
    const a = artifact();
    expect(a).toMatchObject({
      kind: BARRIER_ARTIFACT_KIND, version: 1, cluster_id: CLUSTER, topic_pattern: RAW_EVENTS_TOPIC_PATTERN.source,
      consumer_group: GROUP, captured_at: '2026-10-02T10:00:00.000Z',
    });
    expect(a.partitions).toEqual([
      { topic: T, partition: 0, barrier_offset: '120', log_start_offset: '0' },
      { topic: T, partition: 1, barrier_offset: BIG, log_start_offset: '7' },
      { topic: U, partition: 0, barrier_offset: '40', log_start_offset: '40' },
    ]);
    expect(a.integrity_sha256).toMatch(/^[0-9a-f]{64}$/);
  });

  it('round-trips through its file text EXACTLY (offsets above 2^53 stay strings)', () => {
    const text = serializeBarrierArtifact(artifact());
    expect(text).toContain(`"barrier_offset": "${BIG}"`);
    expect(parseBarrierArtifact(text)).toEqual(artifact());
  });

  it('contains no secret-shaped field: no brokers, credentials, hosts or passwords', () => {
    expect(serializeBarrierArtifact(artifact())).not.toMatch(/broker|password|secret|sasl|token|localhost|:\d{2,5}"/i);
  });

  it.each<[string, Partial<CapturedState>, string]>([
    ['no raw partition at all', { partitions: [] }, 'no_raw_partitions'],
    ['a non-canonical offset', { partitions: [{ topic: T, partition: 0, high: '012', low: '0' }] }, 'offset_not_canonical'],
    ['an offset above int64', { partitions: [{ topic: T, partition: 0, high: '9223372036854775808', low: '0' }] }, 'offset_not_canonical'],
    ['log-start above log-end', { partitions: [{ topic: T, partition: 0, high: '5', low: '6' }] }, 'offset_not_canonical'],
    ['a duplicate partition', { partitions: [{ topic: T, partition: 0, high: '5', low: '0' }, { topic: T, partition: 0, high: '5', low: '0' }] }, 'artifact_corrupt'],
    ['a non-raw topic', { partitions: [{ topic: 'orqentra.pipeline.validated', partition: 0, high: '5', low: '0' }] }, 'artifact_corrupt'],
    ['a malformed cluster id', { clusterId: 'not a cluster id!' }, 'artifact_corrupt'],
  ])('capture refuses %s', (_l, over, reason) => {
    expect(() => buildBarrierArtifact(captured(over), GROUP, AT)).toThrow(expect.objectContaining({ reason }));
  });
});

describe('the strict parser (a corrupt or edited artifact is refused)', () => {
  const text = () => serializeBarrierArtifact(artifact());
  const edit = (f: (o: Record<string, any>) => void) => {
    const o = JSON.parse(text());
    f(o);
    return JSON.stringify(o);
  };
  const reasonOf = (t: string) => {
    try {
      parseBarrierArtifact(t);
      return 'parsed';
    } catch (e) {
      return (e as BarrierError).reason;
    }
  };

  it.each<[string, string]>([
    ['not JSON', '{"kind":'],
    ['an array', '[]'],
    ['truncated', text().slice(0, 100)],
  ])('%s → artifact_corrupt', (_l, t) => expect(reasonOf(t)).toBe('artifact_corrupt'));

  it.each<[string, (o: Record<string, any>) => void, string]>([
    ['a barrier LOWERED by hand (hash no longer matches)', (o) => (o.partitions[1].barrier_offset = '100'), 'artifact_integrity_mismatch'],
    ['a different cluster id (hash no longer matches)', (o) => (o.cluster_id = 'OtherClusterIdAAAAAAAAA'), 'artifact_integrity_mismatch'],
    ['a partition removed (hash no longer matches)', (o) => o.partitions.pop(), 'artifact_integrity_mismatch'],
    ['the hash itself replaced', (o) => (o.integrity_sha256 = '0'.repeat(64)), 'artifact_integrity_mismatch'],
    ['an extra field', (o) => (o.force = true), 'artifact_corrupt'],
    ['a missing field', (o) => delete o.consumer_group, 'artifact_corrupt'],
    ['a numeric offset (a Number-encoded artifact)', (o) => (o.partitions[0].barrier_offset = 120), 'artifact_corrupt'],
    ['an offset with a leading zero', (o) => (o.partitions[0].barrier_offset = '0120'), 'artifact_corrupt'],
    ['an unknown version', (o) => (o.version = 2), 'artifact_corrupt'],
    ['an unsorted partition list', (o) => o.partitions.reverse(), 'artifact_corrupt'],
    ['a timestamp-only artifact (no partitions)', (o) => (o.partitions = []), 'artifact_corrupt'],
  ])('%s → %s', (_l, f, reason) => expect(reasonOf(edit(f))).toBe(reason));
});

describe('verifyBarrier — the activation gate', () => {
  it('group EQUAL to every barrier → drained (the vacuous partition needs no commit)', () => {
    expect(verifyBarrier(artifact(), GROUP, now(DRAINED_EXACT))).toEqual({ drained: true, partitions: 3, vacuous: 1 });
  });

  it('group ABOVE every barrier → drained', () => {
    expect(verifyBarrier(artifact(), GROUP, now({ [`${T}/0`]: '500', [`${T}/1`]: '9223372036854775807', [`${U}/0`]: '41' }))).toEqual({
      drained: true, partitions: 3, vacuous: 0,
    });
  });

  it('group BELOW one barrier (partition 0) → refused, naming that partition', () => {
    expect(verifyBarrier(artifact(), GROUP, now({ ...DRAINED_EXACT, [`${T}/0`]: '119' }))).toEqual({
      drained: false, reason: 'group_offset_below_barrier', where: `${T}/0`,
    });
  });

  it('EXACT above 2^53: committed 9007199254740992 < barrier 9007199254740993 → refused (a Number compare would pass)', () => {
    expect(Number(BIG_MINUS_1) >= Number(BIG)).toBe(true); // the hazard
    expect(verifyBarrier(artifact(), GROUP, now({ ...DRAINED_EXACT, [`${T}/1`]: BIG_MINUS_1 }))).toEqual({
      drained: false, reason: 'group_offset_below_barrier', where: `${T}/1`,
    });
  });

  it('a MISSING group offset on a partition that held records → refused', () => {
    expect(verifyBarrier(artifact(), GROUP, now({ ...DRAINED_EXACT, [`${T}/0`]: null }))).toEqual({
      drained: false, reason: 'group_offset_missing', where: `${T}/0`,
    });
    const { [`${T}/1`]: _omitted, ...withoutP1 } = DRAINED_EXACT;
    expect(verifyBarrier(artifact(), GROUP, now(withoutP1))).toMatchObject({ drained: false, reason: 'group_offset_missing', where: `${T}/1` });
  });

  it('a non-canonical committed offset → refused, never coerced', () => {
    expect(verifyBarrier(artifact(), GROUP, now({ ...DRAINED_EXACT, [`${T}/0`]: '1.2e3' }))).toMatchObject({ drained: false, reason: 'offset_not_canonical' });
  });

  it('EVERY partition is checked: the last one alone below its barrier is refused', () => {
    expect(verifyBarrier(artifact(), GROUP, now({ ...DRAINED_EXACT, [`${U}/0`]: '39' }))).toMatchObject({ drained: false, where: `${U}/0` });
  });

  it.each<[string, Partial<CurrentState>, string]>([
    ['a NEW partition on a captured topic', { partitions: [{ topic: T, partition: 0 }, { topic: T, partition: 1 }, { topic: T, partition: 2 }, { topic: U, partition: 0 }] }, 'partition_set_changed'],
    ['a NEW raw topic', { partitions: [{ topic: T, partition: 0 }, { topic: T, partition: 1 }, { topic: U, partition: 0 }, { topic: 'orqentra.raw.events.zz', partition: 0 }] }, 'partition_set_changed'],
    ['a VANISHED partition', { partitions: [{ topic: T, partition: 0 }, { topic: U, partition: 0 }] }, 'partition_set_changed'],
    ['no raw partitions now', { partitions: [] }, 'no_raw_partitions'],
    ['the WRONG cluster', { clusterId: 'OtherClusterIdAAAAAAAAA' }, 'cluster_mismatch'],
  ])('%s → refused (%s)', (_l, over, reason) => {
    expect(verifyBarrier(artifact(), GROUP, now(DRAINED_EXACT, over))).toMatchObject({ drained: false, reason });
  });

  it('the WRONG consumer group → refused', () => {
    expect(verifyBarrier(artifact(), 'orqentra-validate-other', now(DRAINED_EXACT))).toMatchObject({ drained: false, reason: 'group_mismatch' });
  });

  it('an artifact for ANOTHER topic family → refused', () => {
    const other = { ...artifact(), topic_pattern: '^orqentra\\.pipeline\\.' };
    expect(verifyBarrier(other, GROUP, now(DRAINED_EXACT))).toMatchObject({ drained: false, reason: 'topic_pattern_mismatch' });
  });

  it('the pattern recorded is EXACTLY the one validate subscribes with', () => {
    expect(RAW_TOPIC_PATTERN_SOURCE).toBe('^orqentra\\.raw\\.events\\.');
  });
});

describe('permanent source guards', () => {
  const read = (f: string) => readFileSync(join(__dirname, f), 'utf8').replace(/\/\*[\s\S]*?\*\//g, '').replace(/\/\/.*$/gm, '');

  it('offsets are never converted through Number/parseInt/parseFloat in the barrier core or the Kafka reader', () => {
    for (const f of ['barrier.ts', 'kafka-source.ts']) {
      expect({ f, hit: /\bNumber\(|parseInt|parseFloat|\+offset|\+p\.(high|low|offset)/.test(read(f)) }).toEqual({ f, hit: false });
    }
    expect(read('barrier.ts')).toContain('BigInt(offset) < barrier');
  });

  it('the gate is offsets only: no clock, timestamp or sleep takes part in the decision', () => {
    const gate = read('barrier.ts').slice(read('barrier.ts').indexOf('export function verifyBarrier'));
    expect(gate).not.toMatch(/captured_at|Date|setTimeout|sleep|now\(\)/);
  });

  it('the CLI has no force / skip / bypass / override switch, and the consumer reuses the shared raw pattern', () => {
    expect(read('cli.ts')).not.toMatch(/force|skip|bypass|override|--yes|ignore/i);
    const consumer = readFileSync(join(__dirname, '..', '..', 'src', 'kafka', 'kafka.consumer.ts'), 'utf8');
    expect(consumer).toContain('topics: [RAW_EVENTS_TOPIC_PATTERN]');
  });

  it('the tool is not compiled into the validate image', () => {
    const build = JSON.parse(readFileSync(join(__dirname, '..', '..', 'tsconfig.build.json'), 'utf8'));
    expect(build.exclude).toContain('tools');
  });

  it('isCanonicalOffset is exact', () => {
    for (const ok of ['0', '1', BIG, '9223372036854775807']) expect(isCanonicalOffset(ok)).toBe(true);
    for (const bad of ['', '-1', '01', ' 1', '1 ', '1.0', '1e3', '9223372036854775808', 1, null]) expect(isCanonicalOffset(bad)).toBe(false);
  });
});
