import { readdirSync, readFileSync } from 'node:fs';
import { join, relative, resolve } from 'node:path';

/**
 * E5 GUARD — orqentra-validate reads EXACTLY these environment variables, and none of them can relax
 * declaration enforcement or skip the startup posture check.
 *
 * scripts/validate-runtime.ps1 refuses a list of would-be bypass names, but a blocklist only knows the names it
 * was told. This is the allowlist side: every `process.env.X` / `env.X` read in validate's RUNTIME sources is
 * enumerated, and the set must equal the reviewed one. A new switch - for example something that turns the
 * contract lookup off or skips the posture check - fails here until it is reviewed, and there is no supported
 * permissive mode to review it into.
 */

const SRC = resolve(__dirname, '..');

const APPROVED = [
  // operational
  'DEDUP_TTL_SEC', 'KAFKA_BROKERS', 'KAFKA_CLIENT_ID', 'KAFKA_CONSUMER_GROUP', 'KAFKA_DLQ_TOPIC', 'KAFKA_VALIDATED_TOPIC',
  'LATE_ARRIVAL_THRESHOLD_SEC', 'LOG_LEVEL', 'PORT', 'REDIS_HOST', 'REDIS_PASSWORD', 'REDIS_PORT',
  // the mandatory contract database (config/validate-env.ts) — required, never optional
  'POSTGRES_DB', 'POSTGRES_HOST', 'POSTGRES_PASSWORD', 'POSTGRES_PORT', 'POSTGRES_USER',
].sort();

function runtimeSources(dir = SRC): string[] {
  return readdirSync(dir, { withFileTypes: true }).flatMap((entry) => {
    const full = join(dir, entry.name);
    if (entry.isDirectory()) return runtimeSources(full);
    return entry.name.endsWith('.ts') && !entry.name.endsWith('.spec.ts') ? [full] : [];
  });
}

describe('validate runtime environment (E5 allowlist)', () => {
  const reads = new Map<string, Set<string>>();
  for (const file of runtimeSources()) {
    const text = readFileSync(file, 'utf8');
    for (const m of text.matchAll(/\b(?:process\.env|env)\.([A-Z][A-Z0-9_]*)\b/g)) {
      if (!reads.has(m[1])) reads.set(m[1], new Set());
      reads.get(m[1])!.add(relative(SRC, file).replace(/\\/g, '/'));
    }
    // Dynamic access would escape the allowlist: forbid it.
    expect({ file: relative(SRC, file), dynamic: /process\.env\[/.test(text) }).toEqual({ file: relative(SRC, file), dynamic: false });
  }

  it('reads EXACTLY the reviewed set of variables (non-vacuous: the set is not empty)', () => {
    expect([...reads.keys()].sort()).toEqual(APPROVED);
  });

  it('the database variables are read only by the fail-closed loader', () => {
    for (const name of ['POSTGRES_DB', 'POSTGRES_HOST', 'POSTGRES_PASSWORD', 'POSTGRES_PORT', 'POSTGRES_USER']) {
      expect([...(reads.get(name) ?? [])]).toEqual(['config/validate-env.ts']);
    }
  });

  it('no approved name describes an optional / disabled / skipped enforcement mode', () => {
    for (const name of APPROVED) expect(name).not.toMatch(/DISABLE|SKIP|OPTIONAL|PERMISSIVE|BYPASS|ENFORCEMENT|INSECURE/);
  });
});
