import { createHash } from 'crypto';
import { readdirSync, readFileSync } from 'fs';
import { join, resolve } from 'path';
import { ENTITY_TYPES } from './entity-vocabulary';

/**
 * S13-3 — the frozen database contract the core is built against, and the core's source hygiene.
 *
 * V044 is FROZEN: its exact bytes, no V045. The core reads no environment, opens no Redis / Kafka client, logs
 * nothing (no names, keys, source ids, digests or fingerprints can leak through a log line it does not have) and
 * never touches source_raw.
 */

const REPO = resolve(__dirname, '../../../..');
const MIGRATIONS = join(REPO, 'migrations/postgresql');
const sha256 = (file: string) => createHash('sha256').update(readFileSync(file)).digest('hex');

describe('the frozen V044 contract', () => {
  it('V043 is its frozen bytes', () => {
    expect(sha256(join(MIGRATIONS, 'V043__scheduler_enumeration_policy.sql'))).toBe(
      'bbd644872fc3b685ddcda3344a7384ce98464ab0bd48f6ab083eede5b2fa266d',
    );
  });

  it('V044 is its frozen bytes', () => {
    expect(sha256(join(MIGRATIONS, 'V044__entity_registry_authority.sql'))).toBe(
      'e85b76e630b0e25f7d98ddca61faaf5c8c3f75085a2ba92e33cc9c0865ec167c',
    );
  });

  it('V044 is frozen; only the S12-G3 V045 (graph routing authority, frozen) follows it', () => {
    const versions = readdirSync(MIGRATIONS)
      .map((f) => /^V(\d+)__/.exec(f)?.[1])
      .filter((v): v is string => v !== undefined)
      .map(Number);
    expect(Math.max(...versions)).toBe(45);
    expect(versions.filter((v) => v === 44)).toHaveLength(1);
    expect(versions.filter((v) => v === 45)).toHaveLength(1);
    expect(sha256(join(MIGRATIONS, 'V045__organization_graph_routing_authority.sql'))).toBe(
      'f7ea0c7ff9731f914f5895697e9ec2002426d1105903b57663f0ec40e58c64f3',
    );
  });

  it('the TypeScript vocabulary is exactly V044 entity_canonical_type_check', () => {
    const v044 = readFileSync(join(MIGRATIONS, 'V044__entity_registry_authority.sql'), 'utf8');
    const literals = /entity_canonical_type_check CHECK \(type IN \(([^)]*)\)\)/.exec(v044)?.[1];
    expect(literals?.replace(/\s+/g, ' ').trim()).toBe(ENTITY_TYPES.map((t) => `'${t}'`).join(', '));
  });
});

describe('core source hygiene', () => {
  const core = readdirSync(__dirname)
    .filter((f) => f.endsWith('.ts') && !f.endsWith('.spec.ts'))
    .map((f) => ({ file: f, code: stripComments(readFileSync(join(__dirname, f), 'utf8')) }));

  function stripComments(text: string): string {
    return text.replace(/\/\*[\s\S]*?\*\//g, '').replace(/(^|[^:'"`\\])\/\/.*$/gm, '$1');
  }

  it('covers the whole core', () => {
    expect(core.map((c) => c.file).sort()).toEqual([
      'canonical-id.ts',
      'entity-cache.ts',
      'entity-vocabulary.ts',
      'evidence-digest.ts',
      'jaro-winkler.ts',
      'matching-policy.ts',
      'name-key.ts',
      'pg-entity-registry.ts',
      'registry-errors.ts',
      'registry-result.ts',
      'subject-carrier.ts',
    ]);
  });

  it.each([
    ['environment', /process\.env/],
    ['logging', /\bLogger\b|console\.|\.log\(|\.warn\(|\.error\(|\.debug\(|nestjs-pino/],
    ['a Redis / Kafka / Nest runtime dependency', /from '(ioredis|kafkajs|@nestjs\/[^']+)'/],
    ['source_raw', /source_raw|sourceRaw/],
    ['locale-sensitive text operations', /toLocale(Lower|Upper)Case|localeCompare/],
    ['SQL text built by interpolation', /`[^`]*\b(SELECT|INSERT|UPDATE|DELETE)\b[^`]*\$\{/],
  ])('no %s in the core', (_label, pattern) => {
    expect(core.filter((c) => pattern.test(c.code)).map((c) => c.file)).toEqual([]);
  });
});
