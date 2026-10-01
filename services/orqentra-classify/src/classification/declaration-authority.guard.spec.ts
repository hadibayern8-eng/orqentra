import { existsSync, readdirSync, readFileSync } from 'node:fs';
import { dirname, join, relative, resolve } from 'node:path';

/**
 * E4 ARCHITECTURE GUARD — orqentra-classify is NOT a declaration authority.
 *
 * Event-type declaration is enforced ONCE, by orqentra-validate (CONNECTOR_UNKNOWN_EVENT_TYPE, before the event is
 * resolved). A second check in classify would re-judge an already-accepted event against a possibly narrowed
 * declaration (no contract version travels with events), so classify must never look a declaration up, hold database
 * authority for one, decide membership, or emit a declaration refusal. It still READS the canonical carrier
 * payload._source_event_type — through its one reader, for its rule set — to CLASSIFY.
 *
 * This guard fails if any of that changes: the retired placeholder or a lookup returns, a PostgreSQL client appears,
 * connector declarations or the validate role are named, the retired synonym is produced, a membership check is
 * re-added, the carrier is read any other way (or from source_raw), or the rule set stops using the carrier.
 */

const SRC = resolve(__dirname, '..');
const PACKAGE = resolve(SRC, '..', 'package.json');
const rel = (file: string) => relative(SRC, file).replace(/\\/g, '/');
const read = (file: string) => readFileSync(file, 'utf8');
/** Code only: block and line comments removed (a comment may NAME the retired design; code may not use it). */
const code = (text: string) => text.replace(/\/\*[\s\S]*?\*\//g, '').replace(/^\s*\/\/.*$/gm, '').replace(/\s\/\/.*$/gm, '');

function productionSources(dir = SRC): string[] {
  return readdirSync(dir, { withFileTypes: true }).flatMap((entry) => {
    const full = join(dir, entry.name);
    if (entry.isDirectory()) return productionSources(full);
    return entry.name.endsWith('.ts') && !entry.name.endsWith('.spec.ts') ? [full] : [];
  });
}

function specifiers(source: string): string[] {
  const found: string[] = [];
  for (const pattern of [
    /\bimport\s+(?:type\s+)?(?:[\w*{}\s,]+\s+from\s+)?['"]([^'"]+)['"]/g,
    /\bexport\s+(?:type\s+)?(?:[\w*{}\s,]+\s+)?from\s+['"]([^'"]+)['"]/g,
    /\brequire\(\s*['"]([^'"]+)['"]\s*\)/g,
    /\bimport\(\s*['"]([^'"]+)['"]\s*\)/g,
  ]) {
    for (const m of source.matchAll(pattern)) found.push(m[1]);
  }
  return found;
}

/** Every local file and bare package reachable by import from main.ts — the running service. */
function runtimeGraph() {
  const files = new Set<string>();
  const packages = new Set<string>();
  const queue = [join(SRC, 'main.ts')];
  while (queue.length > 0) {
    const file = queue.pop()!;
    if (files.has(file)) continue;
    files.add(file);
    for (const spec of specifiers(read(file))) {
      if (spec.startsWith('.')) {
        const base = resolve(dirname(file), spec);
        const target = [`${base}.ts`, join(base, 'index.ts')].find((c) => existsSync(c));
        if (!target) throw new Error(`unresolved import ${spec} in ${rel(file)}`);
        queue.push(target);
      } else {
        packages.add(spec.startsWith('@') ? spec.split('/').slice(0, 2).join('/') : spec.split('/')[0]);
      }
    }
  }
  return { files: [...files].map(rel).sort(), packages };
}

const DB_PACKAGES = ['pg', 'postgres', 'pg-promise', 'typeorm', '@nestjs/typeorm', 'prisma', '@prisma/client', 'knex',
  'sequelize', 'slonik', 'kysely', '@mikro-orm/core'];

describe('E4: classify holds NO declaration authority', () => {
  const sources = productionSources();
  const graph = runtimeGraph();
  const each = (check: (file: string, text: string) => void) => {
    for (const file of sources) check(rel(file), code(read(file)));
  };

  it('the guard reads real production code (non-vacuous)', () => {
    expect(sources.length).toBeGreaterThanOrEqual(10);
    for (const expected of ['main.ts', 'app.module.ts', 'classification/classification.service.ts', 'rules/default-rules.ts']) {
      expect(graph.files).toContain(expected);
    }
  });

  it('the retired placeholder is gone: no src/contract/, no contract service, lookup or "declared" helper', () => {
    expect(existsSync(join(SRC, 'contract'))).toBe(false);
    each((file, text) => {
      for (const banned of [/EventTypeContract/, /ContractModule/, /lookupContract/, /isEventTypeDeclared/, /\bisDeclared\b/,
        /declared_event_types/, /declaredEventTypes/, /contractService/]) {
        expect({ file, banned: String(banned), hit: banned.test(text) }).toEqual({ file, banned: String(banned), hit: false });
      }
    });
  });

  it('no PostgreSQL / ORM client: not a dependency, not imported, never reachable from main.ts, no .query(', () => {
    const pkg = JSON.parse(read(PACKAGE)) as Record<string, Record<string, string> | undefined>;
    for (const section of ['dependencies', 'devDependencies', 'optionalDependencies', 'peerDependencies']) {
      for (const name of Object.keys(pkg[section] ?? {})) {
        expect({ section, name, db: DB_PACKAGES.includes(name) }).toEqual({ section, name, db: false });
      }
    }
    for (const name of DB_PACKAGES) expect({ name, reachable: graph.packages.has(name) }).toEqual({ name, reachable: false });
    each((file, text) => {
      expect({ file, query: /\.query\(/.test(text) }).toEqual({ file, query: false });
      expect({ file, env: /POSTGRES_|DATABASE_URL|PGPASSWORD/.test(text) }).toEqual({ file, env: false });
    });
  });

  it('never names connector declarations or the validate database role', () => {
    each((file, text) => {
      for (const banned of [/event_type_definitions/, /orqentra_validate/, /\bconnectors\b/, /app\.current_organization_id/]) {
        expect({ file, banned: String(banned), hit: banned.test(text) }).toEqual({ file, banned: String(banned), hit: false });
      }
    });
  });

  it('never produces a declaration refusal: no retired synonym, no validate code, no event_type_contract detail', () => {
    each((file, text) => {
      for (const banned of ['CONNECTOR_UNDECLARED_EVENT_TYPE', 'CONNECTOR_UNKNOWN_EVENT_TYPE', 'event_type_contract']) {
        expect({ file, banned, hit: text.includes(banned) }).toEqual({ file, banned, hit: false });
      }
    });
  });

  it('the carrier is read ONLY through classify\'s one reader (verbatim, no source_raw), and ONLY by the rule set', () => {
    const readers = sources
      .filter((f) => /(^|[^A-Za-z0-9_])readSourceEventType([^A-Za-z0-9_]|$)/.test(code(read(f))))
      .map(rel)
      .sort();
    expect(readers).toEqual(['classification/event-type-carrier.ts', 'rules/default-rules.ts']);
    each((file, text) => {
      if (file === 'classification/event-type-carrier.ts') return;
      expect({ file, direct: /_source_event_type/.test(text) }).toEqual({ file, direct: false });
    });
    const reader = code(read(join(SRC, 'classification', 'event-type-carrier.ts')));
    expect(reader).not.toMatch(/source_raw|toLowerCase|toUpperCase|\.trim\(|normalize\(/);
  });

  it('the rule set still USES the carrier for classification (legitimate consumption is retained)', () => {
    const rules = code(read(join(SRC, 'rules', 'default-rules.ts')));
    expect(rules).toContain("import { readSourceEventType } from '../classification/event-type-carrier';");
    expect(rules.match(/erpEventType\(payload\) === '[a-z_]+'/g)?.length ?? 0).toBeGreaterThanOrEqual(3);
  });

  it('ClassificationService goes from the organization check straight to the rule engine (no step in between)', () => {
    const service = code(read(join(SRC, 'classification', 'classification.service.ts')));
    expect(service).toMatch(
      /if \(event\.organization_id !== envelope\.organizationId\) \{[\s\S]*?return;\s*\}\s*const classification = this\.ruleEngine\.evaluate\(/,
    );
    expect(service).toMatch(/constructor\(\s*private readonly kafka: KafkaProducerService,\s*private readonly ruleEngine: RuleEngineService,\s*\)/);
  });
});
