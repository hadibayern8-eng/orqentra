import { spawnSync } from 'node:child_process';
import { mkdtempSync, readFileSync, rmSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { Admin, Kafka } from 'kafkajs';
import { buildBarrierArtifact, parseBarrierArtifact, serializeBarrierArtifact } from './barrier';

/**
 * H1c-F5 — the raw-backlog barrier against a REAL, DISPOSABLE Kafka broker, through the REAL CLI (a child process,
 * exactly as scripts/validate-runtime.ps1 runs it).
 *
 * Runs only under scripts/test-validate-fence-harness.ps1 (a throwaway KRaft broker with a per-run cluster id and topic
 * auto-creation OFF). It refuses any broker whose cluster id is not that run's. Committed group offsets are set
 * through the admin API where a scenario needs an exact value, and by a REAL KafkaJS consumer group where the scenario
 * is "a consumer processed and committed".
 */

const env = {
  brokers: process.env.VALIDATE_FENCE_KAFKA_BROKERS,
  clusterId: process.env.VALIDATE_FENCE_CLUSTER_ID,
  runId: process.env.VALIDATE_FENCE_RUN_ID,
};
const configured = Object.values(env).every((v) => typeof v === 'string' && v.length > 0);
const suite = configured ? describe : describe.skip;

const VALIDATE_DIR = join(__dirname, '..', '..');
const CLI = join(__dirname, 'cli.ts');

function cli(...args: string[]) {
  const r = spawnSync(process.execPath, ['-r', 'ts-node/register/transpile-only', CLI, ...args], {
    cwd: VALIDATE_DIR,
    encoding: 'utf8',
    timeout: 120_000,
  });
  return { code: r.status, out: (r.stdout ?? '').trim(), err: (r.stderr ?? '').trim() };
}

/**
 * FIXTURE READINESS — the group coordinator of every group this spec reads must ANSWER before any test does.
 *
 * On a freshly started broker the first OffsetFetch for a group triggers creation of `__consumer_offsets` and the
 * election of that group's coordinator; until then FindCoordinator answers COORDINATOR_NOT_AVAILABLE. The production
 * CLI's deliberately tight retry budget (retries: 2 — unchanged) may exhaust during that window and correctly report
 * `BARRIER_ERROR kafka_or_io`, which would make a refusal test measure broker start-up instead of the refusal.
 *
 * The readiness signal is REAL, never a sleep: an OffsetFetch for the group succeeds through this spec's own admin
 * client. OffsetFetch is read-only — it commits nothing — so a group warmed here still has NO committed offset, which
 * is exactly test 3's premise. Each failed attempt is paced by KafkaJS's own retry backoff; the bound is test-only.
 */
async function awaitGroupCoordinators(admin: Admin, groups: string[], topic: string, boundMs = 120_000): Promise<void> {
  const deadline = Date.now() + boundMs;
  for (const groupId of groups) {
    for (;;) {
      try {
        const offsets = await admin.fetchOffsets({ groupId, topics: [topic] });
        if (offsets.some((t) => t.partitions.some((p) => p.offset !== '-1')))
          throw new Error(`fixture: group ${groupId} unexpectedly has a committed offset before the tests`);
        break;
      } catch (error) {
        if ((error as Error).message.startsWith('fixture:')) throw error;
        if (Date.now() > deadline) throw new Error(`fixture: the coordinator for ${groupId} never answered: ${(error as Error).message}`);
      }
    }
  }
}

suite('H1c-F5 raw-backlog barrier — real disposable Kafka, real CLI', () => {
  jest.setTimeout(600_000);

  const run = (env.runId ?? '').replace(/[^a-z0-9]/gi, '').toLowerCase();
  const T = `orqentra.raw.events.bartest${run}`;
  const EXTRA = `orqentra.raw.events.barextra${run}`;
  const GROUP = `orqentra-validate-bartest-${run}`;
  const dir = mkdtempSync(join(tmpdir(), 'orq-barrier-'));
  const artifactPath = join(dir, 'barrier.json');
  let kafka: Kafka;
  let admin: Admin;
  let B0: string;
  let B1: string;

  const setOffsets = (p0: string, p1: string) =>
    admin.setOffsets({ groupId: GROUP, topic: T, partitions: [{ partition: 0, offset: p0 }, { partition: 1, offset: p1 }] });
  const verify = (group = GROUP, file = artifactPath) => cli('verify', '--brokers', env.brokers!, '--group', group, '--artifact', file);
  const produce = async (partition: number, n: number) => {
    const producer = kafka.producer();
    await producer.connect();
    await producer.send({ topic: T, messages: Array.from({ length: n }, (_, i) => ({ partition, value: `{"n":${i}}` })) });
    await producer.disconnect();
  };

  beforeAll(async () => {
    if (run.length < 8 || /:(9092|29092)$/.test(env.brokers!)) throw new Error('Refusing to run: the broker is not unmistakably disposable.');
    kafka = new Kafka({ clientId: `bartest-${run}`, brokers: env.brokers!.split(','), logCreator: () => () => undefined });
    admin = kafka.admin();
    await admin.connect();
    if ((await admin.describeCluster()).clusterId !== env.clusterId) throw new Error("Refusing to run: not the harness's disposable cluster.");
    expect((await admin.listTopics()).filter((t) => t.startsWith('orqentra.raw.events.'))).toEqual([]);
    await admin.createTopics({ waitForLeaders: true, topics: [{ topic: T, numPartitions: 2 }] });
    await produce(0, 5); // B0 = 5
    await produce(1, 3); // B1 = 3
    // Every group the CLI is asked about below — its coordinator answers BEFORE test 1 (see awaitGroupCoordinators).
    await awaitGroupCoordinators(admin, [GROUP, `${GROUP}-real`, `${GROUP}-other`], T);
  });

  afterAll(async () => {
    await admin?.deleteTopics({ topics: [T] }).catch(() => undefined);
    await admin?.deleteTopics({ topics: [EXTRA] }).catch(() => undefined);
    await admin?.disconnect();
    rmSync(dir, { recursive: true, force: true });
  });

  it('1. capture writes ONE artifact naming this cluster, the raw pattern, the group and both partitions — exact strings', () => {
    const r = cli('capture', '--brokers', env.brokers!, '--group', GROUP, '--out', artifactPath);
    expect(r).toMatchObject({ code: 0, out: 'BARRIER_CAPTURED partitions=2' });
    const a = parseBarrierArtifact(readFileSync(artifactPath, 'utf8'));
    expect(a.cluster_id).toBe(env.clusterId);
    expect(a.consumer_group).toBe(GROUP);
    expect(a.partitions.map((p) => [p.topic, p.partition, p.barrier_offset, p.log_start_offset])).toEqual([
      [T, 0, '5', '0'],
      [T, 1, '3', '0'],
    ]);
    B0 = a.partitions[0].barrier_offset;
    B1 = a.partitions[1].barrier_offset;
    expect(readFileSync(artifactPath, 'utf8')).not.toMatch(new RegExp(env.brokers!.replace(/[.*+?^${}()|[\]\\]/g, '\\$&')));
  });

  it('2. capture NEVER overwrites an existing artifact', () => {
    const before = readFileSync(artifactPath, 'utf8');
    expect(cli('capture', '--brokers', env.brokers!, '--group', GROUP, '--out', artifactPath)).toMatchObject({ code: 2, out: 'BARRIER_REFUSED artifact_exists' });
    expect(readFileSync(artifactPath, 'utf8')).toBe(before);
  });

  it('3. NO group offset at all → refused (group_offset_missing)', () => {
    expect(verify()).toMatchObject({ code: 2, out: `BARRIER_REFUSED group_offset_missing ${T}/0` });
  });

  it('4. group BELOW one barrier (p0 = B0 - 1, p1 = B1) → refused, naming partition 0', async () => {
    await setOffsets(String(BigInt(B0) - 1n), B1);
    expect(verify()).toMatchObject({ code: 2, out: `BARRIER_REFUSED group_offset_below_barrier ${T}/0` });
  });

  it('5. group below the OTHER barrier only (p0 = B0, p1 = B1 - 1) → refused, naming partition 1 (no partition ignored)', async () => {
    await setOffsets(B0, String(BigInt(B1) - 1n));
    expect(verify()).toMatchObject({ code: 2, out: `BARRIER_REFUSED group_offset_below_barrier ${T}/1` });
  });

  it('6. group EQUAL to all barriers → DRAINED', async () => {
    await setOffsets(B0, B1);
    expect(verify()).toMatchObject({ code: 0, out: 'BARRIER_DRAINED partitions=2 vacuous=0' });
  });

  it('7. group ABOVE all barriers (records produced after the barrier, committed past) → DRAINED', async () => {
    await produce(0, 4);
    await produce(1, 2);
    await setOffsets(String(BigInt(B0) + 4n), String(BigInt(B1) + 2n));
    expect(verify()).toMatchObject({ code: 0, out: 'BARRIER_DRAINED partitions=2 vacuous=0' });
  });

  it('8. a REAL consumer group that processed and committed every record → DRAINED (the production commit path)', async () => {
    const group = `${GROUP}-real`;
    const file = join(dir, 'real.json');
    expect(cli('capture', '--brokers', env.brokers!, '--group', group, '--out', file).code).toBe(0);
    expect(verify(group, file).out).toBe(`BARRIER_REFUSED group_offset_missing ${T}/0`);
    const consumer = kafka.consumer({ groupId: group });
    await consumer.connect();
    await consumer.subscribe({ topics: [T], fromBeginning: true });
    let seen = 0;
    await consumer.run({ eachMessage: async () => void (seen += 1) });
    const deadline = Date.now() + 120_000;
    while (Date.now() < deadline) {
      if (verify(group, file).code === 0) break;
      await new Promise((r) => setTimeout(r, 1000));
    }
    await consumer.disconnect();
    expect(seen).toBe(14);
    expect(verify(group, file)).toMatchObject({ code: 0, out: 'BARRIER_DRAINED partitions=2 vacuous=0' });
  });

  it('9. the WRONG consumer group → refused (group_mismatch)', () => {
    expect(verify(`${GROUP}-other`)).toMatchObject({ code: 2, out: 'BARRIER_REFUSED group_mismatch' });
  });

  it('10. an artifact from ANOTHER cluster (valid hash, wrong cluster id) → refused (cluster_mismatch)', () => {
    const a = parseBarrierArtifact(readFileSync(artifactPath, 'utf8'));
    const other = buildBarrierArtifact(
      { clusterId: 'AnotherClusterAAAAAAAAA', partitions: a.partitions.map((p) => ({ topic: p.topic, partition: p.partition, high: p.barrier_offset, low: p.log_start_offset })) },
      GROUP,
      new Date(),
    );
    const file = join(dir, 'other-cluster.json');
    writeFileSync(file, serializeBarrierArtifact(other));
    expect(verify(GROUP, file)).toMatchObject({ code: 2, out: 'BARRIER_REFUSED cluster_mismatch' });
  });

  it.each([
    ['a lowered barrier (hand edit)', (t: string) => t.replace('"barrier_offset": "5"', '"barrier_offset": "1"'), 'BARRIER_REFUSED artifact_integrity_mismatch'],
    ['truncated JSON', (t: string) => t.slice(0, 40), 'BARRIER_REFUSED artifact_corrupt not JSON'],
    ['an added override field', (t: string) => t.replace('{', '{\n  "force": true,'), 'BARRIER_REFUSED artifact_corrupt fields'],
  ])('11. a CORRUPT artifact — %s → refused', (_l, mutate, line) => {
    const file = join(dir, `corrupt-${Math.random().toString(16).slice(2)}.json`);
    writeFileSync(file, mutate(readFileSync(artifactPath, 'utf8')));
    expect(verify(GROUP, file)).toMatchObject({ code: 2, out: line });
  });

  it('12. a missing artifact file → refused (artifact_unreadable)', () => {
    expect(verify(GROUP, join(dir, 'absent.json'))).toMatchObject({ code: 2, out: 'BARRIER_REFUSED artifact_unreadable' });
  });

  it('13. a NEW raw topic after capture → refused (partition_set_changed); removing it restores DRAINED', async () => {
    await admin.createTopics({ waitForLeaders: true, topics: [{ topic: EXTRA, numPartitions: 1 }] });
    expect(verify()).toMatchObject({ code: 2, out: `BARRIER_REFUSED partition_set_changed ${EXTRA}/0` });
    await admin.deleteTopics({ topics: [EXTRA] });
    const deadline = Date.now() + 60_000;
    while (Date.now() < deadline && (await admin.listTopics()).includes(EXTRA)) await new Promise((r) => setTimeout(r, 500));
    expect(verify().out).toBe('BARRIER_DRAINED partitions=2 vacuous=0');
  });

  it('14. a NEW partition on the captured topic → refused (partition_set_changed)', async () => {
    await admin.createPartitions({ topicPartitions: [{ topic: T, count: 3 }] });
    expect(verify()).toMatchObject({ code: 2, out: `BARRIER_REFUSED partition_set_changed ${T}/2` });
  });

  it('15. Kafka UNREACHABLE → a tooling error (exit 1), never drained', () => {
    const r = cli('verify', '--brokers', '127.0.0.1:1', '--group', GROUP, '--artifact', artifactPath);
    expect(r).toMatchObject({ code: 1, out: 'BARRIER_ERROR kafka_or_io' });
  });

  it('16. there is no bypass flag: unknown options are a usage error', () => {
    for (const flag of ['--force', '--skip-backlog', '--yes']) {
      expect(cli('verify', '--brokers', env.brokers!, '--group', GROUP, '--artifact', artifactPath, flag, 'true')).toMatchObject({ code: 1, out: 'BARRIER_ERROR usage' });
    }
  });
});
