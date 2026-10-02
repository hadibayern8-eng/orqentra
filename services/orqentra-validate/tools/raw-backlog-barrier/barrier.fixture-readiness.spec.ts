import { readFileSync } from 'node:fs';
import { join } from 'node:path';

/**
 * H1 test-determinism guard — the real-Kafka barrier spec must make every group's coordinator ANSWER before any test
 * runs, through a real readiness signal, and the production CLI's retry budget stays exactly as designed.
 *
 * Why: on a freshly started broker the first OffsetFetch for a group can meet COORDINATOR_NOT_AVAILABLE while
 * `__consumer_offsets` is created; the CLI's tight budget then correctly reports `BARRIER_ERROR kafka_or_io`, and a
 * refusal test ("no group offset at all → group_offset_missing") would measure broker start-up instead of the refusal.
 * That was the first H1 closeout's blocker. This is a source guard: it reads the spec and the CLI, it runs nothing.
 */
const spec = readFileSync(join(__dirname, 'barrier.integration.spec.ts'), 'utf8');
const cli = readFileSync(join(__dirname, 'cli.ts'), 'utf8');

function helperBody(): string {
  const start = spec.indexOf('async function awaitGroupCoordinators(');
  expect(start).toBeGreaterThanOrEqual(0);
  return spec.slice(start, spec.indexOf("\nsuite('", start));
}

describe('raw-backlog barrier — fixture readiness guard', () => {
  it('warms every group coordinator in beforeAll, after the topic exists and before the first test', () => {
    const beforeAll = spec.indexOf('beforeAll(');
    const createTopics = spec.indexOf('admin.createTopics(', beforeAll);
    const warm = spec.indexOf('await awaitGroupCoordinators(admin, [', beforeAll);
    const firstTest = spec.indexOf("it('1.");
    const missingOffsetTest = spec.indexOf("it('3. NO group offset at all");

    expect([beforeAll, createTopics, warm, firstTest, missingOffsetTest].every((i) => i >= 0)).toBe(true);
    expect(beforeAll).toBeLessThan(createTopics);
    expect(createTopics).toBeLessThan(warm);
    expect(warm).toBeLessThan(firstTest);
    expect(firstTest).toBeLessThan(missingOffsetTest);
  });

  it('warms EVERY group the spec asks the CLI or a consumer about', () => {
    const warmed = new Set(
      [...spec.slice(spec.indexOf('await awaitGroupCoordinators(admin, [')).split('\n')[0].matchAll(/(GROUP|`\$\{GROUP\}-[a-z]+`)/g)]
        .map((m) => m[1]),
    );
    const used = new Set([...spec.matchAll(/`\$\{GROUP\}-[a-z]+`/g)].map((m) => m[0]));
    used.add('GROUP');
    expect([...used].filter((g) => !warmed.has(g))).toEqual([]);
  });

  it('the readiness signal is a real OffsetFetch through the spec admin client — never a sleep, never a commit', () => {
    const body = helperBody();
    expect(body).toContain('admin.fetchOffsets({ groupId, topics: [topic] })');
    expect(body).toMatch(/Date\.now\(\) > deadline/);
    expect(body).not.toMatch(/setTimeout|sleep|delay\(|setOffsets|commitOffsets|resetOffsets/);
  });

  it('the refusal assertion stays exact (exit 2, group_offset_missing) — never "either 1 or 2"', () => {
    expect(spec).toContain("expect(verify()).toMatchObject({ code: 2, out: `BARRIER_REFUSED group_offset_missing ${T}/0` });");
  });

  it("the production CLI's Kafka budget is unchanged: retries 2, connection 5 s, request 15 s", () => {
    expect(cli).toContain('retry: { retries: 2 },');
    expect(cli).toContain('connectionTimeout: 5000,');
    expect(cli).toContain('requestTimeout: 15000,');
  });
});
