import 'reflect-metadata';
import { randomUUID } from 'node:crypto';
import { readFileSync } from 'node:fs';
import { join } from 'node:path';
import { Test, TestingModule } from '@nestjs/testing';
import { Admin, Consumer, Kafka, Producer } from 'kafkajs';
import { createClient, ClickHouseClient } from '@clickhouse/client';
import { StoreService } from './store.service';
import { JoinService } from './join.service';
import { ClickHouseWriterService } from './clickhouse.writer';
import { NormalizedConsumer } from '../kafka/normalized.consumer';
import { AnomaliesConsumer } from '../kafka/anomalies.consumer';
import { PartitionCommitTracker } from './partition-commit-tracker';

/**
 * REAL Kafka + REAL ClickHouse delivery-integrity proof for orqentra-store (Platform Pipeline Hardening).
 *
 * Runs ONLY under scripts/test-store-delivery-harness.ps1: a DISPOSABLE KRaft broker (per-run CLUSTER_ID,
 * auto topic creation off) and a DISPOSABLE ClickHouse (per-run database and credentials), on their own
 * network and ports. Without that environment the suite is skipped. It refuses to run unless the broker
 * reports the harness's cluster id, its per-run database exists, and NO `orqentra` database exists on the
 * ClickHouse server - so it can never reach real development.
 *
 * The REAL StoreService, JoinService, ClickHouseWriterService and both join consumers run unmodified.
 *   A  a failed ClickHouse write is retained and retried; a later record cannot commit past it
 *   B  a record still in the join window holds the commit; restart replays it instead of losing it
 *   C  after a rebalance, a completion from the old epoch issues no commit; the current epoch commits
 *   D  an orphan anomaly is skipped after its window, so it cannot hold its partition's commit forever
 *   E  a failed Kafka commit after a successful write keeps DONE state; restart replays, never loses
 */
const env = {
  brokers: process.env.STORE_DELIVERY_KAFKA_BROKERS,
  clusterId: process.env.STORE_DELIVERY_CLUSTER_ID,
  chUrl: process.env.STORE_DELIVERY_CH_URL,
  chUser: process.env.STORE_DELIVERY_CH_USER,
  chPassword: process.env.STORE_DELIVERY_CH_PASSWORD,
  chDatabase: process.env.STORE_DELIVERY_CH_DATABASE,
  runId: process.env.STORE_DELIVERY_RUN_ID,
};
const configured = Object.values(env).every((v) => typeof v === 'string' && v.length > 0);
const describeReal = configured ? describe : describe.skip;

const sleep = (ms: number) => new Promise((r) => setTimeout(r, ms));
async function waitFor<T>(what: string, probe: () => Promise<T | undefined>, timeoutMs: number): Promise<T> {
  const deadline = Date.now() + timeoutMs;
  for (;;) {
    const v = await probe();
    if (v !== undefined) return v;
    if (Date.now() > deadline) throw new Error(`timed out waiting for: ${what}`);
    await sleep(250);
  }
}

interface RunningStore {
  app: TestingModule;
  store: StoreService;
  join: JoinService;
  received: string[];
  normalizedTracker: PartitionCommitTracker;
  normalizedCommitCalls: string[];
  failNextCommits: (n: number | 'all' | 'none') => void;
}

describeReal('store delivery integrity against REAL Kafka and ClickHouse (disposable)', () => {
  jest.setTimeout(600_000);

  const run = (env.runId ?? '').replace(/[^a-z0-9]/gi, '').toLowerCase();
  const db = env.chDatabase!;
  let kafka: Kafka;
  let admin: Admin;
  let producer: Producer;
  let ch: ClickHouseClient;

  const org = '00000000-0000-4000-8000-0000000d0001';
  const normalized = (id: string) => ({
    event_id: id, schema_version: '1.0.0', raw_event_id: null, correlation_id: null,
    source_idempotency_key: `k-${id}`, organization_id: org,
    event_time: new Date().toISOString(), processing_time: new Date().toISOString(), arrival_lag_sec: 1, is_late_arrival: false,
    source_system: 'dgtest', source_raw: 'dgtest/rec', source_category: 'erp', connector_id: '00000000-0000-4000-8000-0000000c0001',
    category: 'business', subcategory: 'order', preliminary_severity: 'info', entities: [], payload: { n: id }, ai_tags: [],
  });
  const anomaly = (id: string) => ({ event_id: id, organization_id: org, final_severity: 'high', severity_score: 0.9, anomaly_score: 0.8 });

  const send = (topic: string, value: unknown) =>
    producer.send({ topic, messages: [{ key: 'k', value: JSON.stringify(value) }] });

  async function committed(groupId: string, topic: string): Promise<string> {
    let last: unknown;
    for (let i = 0; i < 60; i++) {
      try {
        const [t] = await admin.fetchOffsets({ groupId, topics: [topic] });
        return t.partitions.find((p) => p.partition === 0)?.offset ?? '-1';
      } catch (e) { last = e; await sleep(500); }
    }
    throw last;
  }

  async function rowCount(table: string, eventId: string, final = true): Promise<number> {
    const r = await ch.query({
      query: `SELECT count() AS c FROM ${db}.${table}${final ? ' FINAL' : ''} WHERE event_id = {id:UUID}`,
      query_params: { id: eventId }, format: 'JSONEachRow',
    });
    return Number(((await r.json()) as Array<{ c: string }>)[0].c);
  }

  async function createEventsTable(table: string): Promise<void> {
    const ddl = readFileSync(join(__dirname, '..', '..', '..', '..', 'infra', 'docker', 'clickhouse', 'init', '01_events_table.sql'), 'utf8');
    const start = ddl.indexOf('CREATE TABLE IF NOT EXISTS orqentra.events');
    const stmt = ddl.slice(start, ddl.indexOf(';', start)).replace('orqentra.events', `${db}.${table}`);
    await ch.command({ query: stmt });
  }

  /** Fresh topics and groups for one scenario, both groups positioned at offset 0 before any member joins. */
  async function scenario(tag: string) {
    const normTopic = `orqentra.dgtest.${run}.${tag}.normalized`;
    const anomTopic = `orqentra.dgtest.${run}.${tag}.anomalies`;
    const group = `orqentra-dgtest-store-${run}-${tag}`;
    await admin.createTopics({ waitForLeaders: true, topics: [{ topic: normTopic, numPartitions: 1 }, { topic: anomTopic, numPartitions: 1 }] });
    await admin.setOffsets({ groupId: `${group}-normalized`, topic: normTopic, partitions: [{ partition: 0, offset: '0' }] });
    await admin.setOffsets({ groupId: `${group}-anomalies`, topic: anomTopic, partitions: [{ partition: 0, offset: '0' }] });
    return { normTopic, anomTopic, group, normGroup: `${group}-normalized`, anomGroup: `${group}-anomalies` };
  }

  async function startStore(s: { normTopic: string; anomTopic: string; group: string }, table: string, joinWindowMs: number): Promise<RunningStore> {
    Object.assign(process.env, {
      KAFKA_BROKERS: env.brokers, KAFKA_CLIENT_ID: `store-dgtest-${run}`, KAFKA_CONSUMER_GROUP: s.group,
      KAFKA_NORMALIZED_TOPIC: s.normTopic, KAFKA_ANOMALIES_TOPIC: s.anomTopic,
      CLICKHOUSE_URL: env.chUrl, CLICKHOUSE_USERNAME: env.chUser, CLICKHOUSE_PASSWORD: env.chPassword,
      CLICKHOUSE_DATABASE: db, CLICKHOUSE_EVENTS_TABLE: table,
      JOIN_WINDOW_MS: String(joinWindowMs), BATCH_MAX_AGE_MS: '100',
    });
    const app = await Test.createTestingModule({
      providers: [JoinService, ClickHouseWriterService, StoreService, NormalizedConsumer, AnomaliesConsumer],
    }).compile();
    const store = app.get(StoreService);
    const received: string[] = [];
    const recv = store.receiveNormalized.bind(store);
    store.receiveNormalized = (e, h) => { received.push(e.event_id); recv(e, h); };
    await app.init();

    // Pass-through instrumentation on the REAL consumer's commitOffsets: records every commit the
    // tracker initiates, and can reject the next N calls to simulate a failed commit (scenario E).
    const nc = app.get(NormalizedConsumer) as unknown as { consumer: Consumer; tracker: PartitionCommitTracker };
    const realCommit = nc.consumer.commitOffsets.bind(nc.consumer);
    const normalizedCommitCalls: string[] = [];
    let failBudget: number | 'all' = 0;
    nc.consumer.commitOffsets = async (tps) => {
      normalizedCommitCalls.push(tps.map((t) => t.offset).join(','));
      if (failBudget === 'all' || (typeof failBudget === 'number' && failBudget > 0)) {
        if (typeof failBudget === 'number') failBudget--;
        throw new Error('injected commit failure');
      }
      return realCommit(tps);
    };
    return {
      app, store, join: app.get(JoinService), received, normalizedTracker: nc.tracker, normalizedCommitCalls,
      failNextCommits: (n) => { failBudget = n === 'none' ? 0 : n; },
    };
  }

  beforeAll(async () => {
    const brokerPorts = env.brokers!.split(',').map((b) => b.split(':').pop()!);
    const chPort = new URL(env.chUrl!).port;
    if (brokerPorts.some((p) => ['9092', '29092'].includes(p)) || chPort === '8123' || run.length < 8 || !db.includes(run)) {
      throw new Error('Refusing to run: the configured target is not unmistakably disposable.');
    }
    kafka = new Kafka({ clientId: `dgtest-${run}`, brokers: env.brokers!.split(','), logCreator: () => () => {} });
    admin = kafka.admin();
    await admin.connect();
    if ((await admin.describeCluster()).clusterId !== env.clusterId) {
      throw new Error("Refusing to run: the broker is not the harness's disposable cluster.");
    }
    ch = createClient({ url: env.chUrl, username: env.chUser, password: env.chPassword });
    const dbs = (await (await ch.query({ query: 'SELECT name FROM system.databases', format: 'JSONEachRow' })).json()) as Array<{ name: string }>;
    const names = dbs.map((d) => d.name);
    if (!names.includes(db) || names.includes('orqentra')) {
      throw new Error("Refusing to run: the ClickHouse server is not the harness's disposable one.");
    }
    producer = kafka.producer();
    await producer.connect();
  });

  afterAll(async () => {
    await producer?.disconnect();
    await admin?.disconnect();
    await ch?.close();
  });

  it('A. a FAILED ClickHouse write is retained and retried; a later record can NOT commit past it', async () => {
    const s = await scenario('a');
    const table = 'events_a'; // deliberately absent: the write genuinely fails
    const st = await startStore(s, table, 1000);
    try {
      const N1 = randomUUID(), N2 = randomUUID();
      await send(s.normTopic, normalized(N1));
      await send(s.normTopic, normalized(N2));
      await waitFor('both records queued behind the failing write', async () =>
        ((st.store as unknown as { buffer: { size(): number } }).buffer.size() === 2 ? true : undefined), 60_000);
      await sleep(3_000); // several failed attempts
      expect(await committed(s.normGroup, s.normTopic)).toBe('0'); // nothing committed past N1
      expect(st.normalizedCommitCalls).toEqual([]);

      await createEventsTable(table); // "restore ClickHouse"
      await waitFor('N1 and N2 persisted by the retry', async () =>
        ((await rowCount(table, N1)) === 1 && (await rowCount(table, N2)) === 1 ? true : undefined), 90_000);
      await waitFor('commit advanced past both only now', async () =>
        ((await committed(s.normGroup, s.normTopic)) === '2' ? true : undefined), 30_000);
    } finally {
      await st.app.close();
    }
  });

  it('B. a record waiting in the join window holds the commit; a restart REPLAYS it instead of losing it', async () => {
    const s = await scenario('b');
    const table = 'events_b';
    await createEventsTable(table);
    const N1 = randomUUID(), N2 = randomUUID();

    // Long window: N1 cannot time out in this instance.
    const st1 = await startStore(s, table, 600_000);
    try {
      await send(s.normTopic, normalized(N1));
      await send(s.normTopic, normalized(N2));
      await send(s.anomTopic, anomaly(N2));
      await waitFor('N2 joined and written', async () => ((await rowCount(table, N2)) === 1 ? true : undefined), 60_000);
      await sleep(1_500);
      expect(st1.join.pendingCount()).toBe(1); // N1 still waiting
      expect(await committed(s.normGroup, s.normTopic)).toBe('0'); // N2 finished first, but cannot pass N1
      expect(await rowCount(table, N1)).toBe(0);
    } finally {
      await st1.app.close(); // crash/shutdown with N1 only in memory
    }

    // Restart with a short window: N1 must come back and be written.
    const st2 = await startStore(s, table, 2_000);
    try {
      await waitFor('N1 redelivered after restart', async () => (st2.received.includes(N1) ? true : undefined), 60_000);
      await waitFor('N1 persisted', async () => ((await rowCount(table, N1)) === 1 ? true : undefined), 60_000);
      await waitFor('commit advanced past both', async () => ((await committed(s.normGroup, s.normTopic)) === '2' ? true : undefined), 60_000);
      expect(await rowCount(table, N2)).toBe(1); // replayed N2 converges by event_id under FINAL
    } finally {
      await st2.app.close();
    }
  });

  it('C. after a rebalance, a completion from the OLD epoch commits nothing; the current epoch persists and commits', async () => {
    const s = await scenario('c');
    const table = 'events_c';
    await createEventsTable(table);
    const R = randomUUID();
    const st = await startStore(s, table, 20_000);
    let other: Consumer | undefined;
    try {
      await send(s.normTopic, normalized(R));
      await waitFor('R held in the join window', async () => (st.received.includes(R) ? true : undefined), 60_000);
      const epochBefore = st.normalizedTracker.currentEpoch();

      // A second member whose client id sorts first takes partition 0 (round-robin over sorted member ids).
      let otherAssignment: Record<string, number[]> = {};
      other = kafka.consumer({ groupId: s.normGroup });
      // Its member id starts with this Kafka client's id ("dgtest-..."), which sorts before the store's
      // ("store-dgtest-..."), so the round-robin assigner gives it partition 0 deterministically.
      other.on(other.events.GROUP_JOIN, (e) => { otherAssignment = e.payload.memberAssignment; });
      await other.connect();
      await other.subscribe({ topic: s.normTopic, fromBeginning: false });
      await other.run({ autoCommit: false, eachMessage: async () => { /* never commits */ } });
      await waitFor('rebalance reached the store tracker', async () =>
        (st.normalizedTracker.currentEpoch() > epochBefore ? true : undefined), 60_000);
      await waitFor('the other member owns partition 0', async () =>
        ((otherAssignment[s.normTopic] ?? []).includes(0) ? true : undefined), 60_000);
      const commitsBefore = st.normalizedCommitCalls.length;

      // Now R (registered in the OLD epoch) joins its anomaly and is written: its completion is stale.
      await send(s.anomTopic, anomaly(R));
      await waitFor('R written by the old owner', async () => ((await rowCount(table, R)) === 1 ? true : undefined), 60_000);
      await sleep(2_000);
      expect(st.normalizedCommitCalls.length).toBe(commitsBefore); // ZERO commits from the stale epoch
      expect(await committed(s.normGroup, s.normTopic)).toBe('0');

      // Ownership returns: the current epoch receives R again, persists it, and commits it.
      await other.disconnect();
      other = undefined;
      await waitFor('R replayed to the current epoch', async () =>
        (st.received.filter((id) => id === R).length >= 2 ? true : undefined), 90_000);
      await waitFor('the current epoch committed past R', async () =>
        ((await committed(s.normGroup, s.normTopic)) === '1' ? true : undefined), 90_000);
      expect(await rowCount(table, R)).toBe(1); // same event_id converges under FINAL
    } finally {
      await other?.disconnect();
      await st.app.close();
    }
  });

  it('D. an ORPHAN anomaly is skipped after its window, so its partition watermark advances past it', async () => {
    const s = await scenario('d');
    const table = 'events_d';
    await createEventsTable(table);
    const st = await startStore(s, table, 3_000);
    try {
      const O1 = randomUUID(), O2 = randomUUID(), N = randomUUID();
      await send(s.anomTopic, anomaly(O1)); // anomaly offset 0: its event never arrives
      await send(s.anomTopic, anomaly(O2)); // offset 1
      await waitFor('orphans skipped and committed', async () =>
        ((await committed(s.anomGroup, s.anomTopic)) === '2' ? true : undefined), 60_000);
      expect(await rowCount(table, O1)).toBe(0); // skipped: no row, no retroactive update
      expect(await rowCount(table, O2)).toBe(0);

      await send(s.normTopic, normalized(N));
      await send(s.anomTopic, anomaly(N)); // offset 2: a later anomaly advances after the orphans
      await waitFor('joined anomaly committed', async () =>
        ((await committed(s.anomGroup, s.anomTopic)) === '3' ? true : undefined), 60_000);
      expect(await rowCount(table, N)).toBe(1);
    } finally {
      await st.app.close();
    }
  });

  it('E. a failed Kafka commit after a successful write keeps DONE state, retries, and a restart replays rather than loses', async () => {
    const s = await scenario('e');
    const table = 'events_e';
    await createEventsTable(table);
    const N1 = randomUUID(), N2 = randomUUID();

    const st1 = await startStore(s, table, 1_000);
    try {
      st1.failNextCommits(3);
      await send(s.normTopic, normalized(N1));
      await waitFor('N1 persisted', async () => ((await rowCount(table, N1)) === 1 ? true : undefined), 60_000);
      await waitFor('three rejected commit attempts', async () =>
        (st1.normalizedCommitCalls.length >= 3 ? true : undefined), 30_000);
      expect(st1.normalizedTracker.watermark(s.normTopic, 0)).toBe('1'); // DONE is remembered
      await waitFor('a later current-epoch commit succeeds at the latest watermark', async () =>
        ((await committed(s.normGroup, s.normTopic)) === '1' ? true : undefined), 30_000);

      st1.failNextCommits('all');
      await send(s.normTopic, normalized(N2));
      await waitFor('N2 persisted', async () => ((await rowCount(table, N2)) === 1 ? true : undefined), 60_000);
      await sleep(1_500);
      expect(await committed(s.normGroup, s.normTopic)).toBe('1'); // never confirmed
    } finally {
      await st1.app.close(); // restart before any successful commit of N2
    }

    const st2 = await startStore(s, table, 1_000);
    try {
      await waitFor('N2 replayed after restart', async () => (st2.received.includes(N2) ? true : undefined), 60_000);
      await waitFor('replayed N2 committed', async () =>
        ((await committed(s.normGroup, s.normTopic)) === '2' ? true : undefined), 60_000);
      expect(st2.received.includes(N1)).toBe(false); // N1 was confirmed, so it is not replayed
      expect(await rowCount(table, N2, false)).toBeGreaterThanOrEqual(1); // duplicate allowed ...
      expect(await rowCount(table, N2)).toBe(1); // ... and it converges by event_id under FINAL: no loss
    } finally {
      await st2.app.close();
    }
  });
});
