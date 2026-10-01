import { existsSync, readdirSync, readFileSync } from 'node:fs';
import { dirname, join, relative, resolve } from 'node:path';

/**
 * E2 ARCHITECTURE GUARD — the event-type contract components exist but are NOT MOUNTED.
 *
 * E2 builds and proves the lookup, parser, carrier reader and decision core without changing what the running
 * service does. The active runtime is everything reachable by import from src/main.ts. This guard fails if any part
 * of src/contract/ — or `pg` — becomes reachable from there, if a contract component is turned into a Nest provider,
 * builds a pool or reads configuration, or if the placeholder stops being the lookup the ValidationService uses.
 *
 * E3 (MOUNT EVENT-TYPE ENFORCEMENT IN VALIDATE) is the slice that deliberately inverts this guard.
 */

const SRC = resolve(__dirname, '..');
const CONTRACT_DIR = join(SRC, 'contract');
const rel = (file: string) => relative(SRC, file).replace(/\\/g, '/');
const read = (file: string) => readFileSync(file, 'utf8');

/** Every import / export-from / require / dynamic import specifier in a TypeScript source. */
function specifiers(source: string): string[] {
  const found: string[] = [];
  const patterns = [
    /\bimport\s+(?:type\s+)?(?:[\w*{}\s,]+\s+from\s+)?['"]([^'"]+)['"]/g,
    /\bexport\s+(?:type\s+)?(?:[\w*{}\s,]+\s+)?from\s+['"]([^'"]+)['"]/g,
    /\brequire\(\s*['"]([^'"]+)['"]\s*\)/g,
    /\bimport\(\s*['"]([^'"]+)['"]\s*\)/g,
  ];
  for (const pattern of patterns) for (const m of source.matchAll(pattern)) found.push(m[1]);
  return found;
}

function resolveLocal(fromFile: string, specifier: string): string | null {
  const base = resolve(dirname(fromFile), specifier);
  for (const candidate of [`${base}.ts`, join(base, 'index.ts')]) if (existsSync(candidate)) return candidate;
  return null;
}

/** The transitive import graph of the running service: local files and bare package names. */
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
        const target = resolveLocal(file, spec);
        if (target === null) throw new Error(`unresolved import ${spec} in ${rel(file)}`);
        queue.push(target);
      } else {
        packages.add(spec.startsWith('@') ? spec.split('/').slice(0, 2).join('/') : spec.split('/')[0]);
      }
    }
  }
  return { files: [...files].map(rel).sort(), packages };
}

const contractSources = () =>
  readdirSync(CONTRACT_DIR)
    .filter((f) => f.endsWith('.ts') && !f.endsWith('.spec.ts'))
    .map((f) => join(CONTRACT_DIR, f));

describe('E2 event-type contract components are NOT MOUNTED', () => {
  const graph = runtimeGraph();

  it('the runtime graph is real: it reaches the module, the validation service and the placeholder', () => {
    for (const expected of [
      'main.ts',
      'app.module.ts',
      'validation/validation.service.ts',
      'connector/connector-contract.service.ts',
      'connector/connector.module.ts',
    ]) {
      expect(graph.files).toContain(expected);
    }
    expect(graph.packages.has('kafkajs')).toBe(true);
  });

  it('the E2 components exist (so this guard is not vacuous)', () => {
    expect(contractSources().map(rel).sort()).toEqual([
      'contract/connector-event-contract.ts',
      'contract/event-type-contract-decision.ts',
      'contract/pg-connector-contract-lookup.ts',
      'contract/source-event-type-carrier.ts',
    ]);
  });

  it('NO file under src/contract/ is reachable from main.ts', () => {
    expect(graph.files.filter((f) => f.startsWith('contract/'))).toEqual([]);
  });

  it('`pg` is NOT reachable from main.ts — no PostgreSQL client in the running service', () => {
    expect(graph.packages.has('pg')).toBe(false);
  });

  it('no runtime source names an E2 component', () => {
    const names = [
      'PgConnectorContractLookup',
      'CONNECTOR_CONTRACT_SQL',
      'ConnectorContractLookupFailed',
      'decideEventTypeContract',
      'readSourceEventTypeCarrier',
      'parseStoredDeclaration',
      'contractFromRow',
      'ConnectorEventContract',
    ];
    for (const file of graph.files) {
      const text = read(join(SRC, file));
      for (const name of names) expect({ file, name, present: text.includes(name) }).toEqual({ file, name, present: false });
    }
  });

  it('the E2 components are plain code: no Nest provider/module, no pool, no configuration, no logging', () => {
    for (const file of contractSources()) {
      const text = read(file);
      for (const forbidden of [/@Injectable/, /@Module/, /@nestjs\//, /new\s+Pool\b/, /new\s+Client\b/, /process\.env/, /\bLogger\b/, /console\./, /kafkajs/, /ioredis/]) {
        expect({ file: rel(file), forbidden: String(forbidden), hit: forbidden.test(text) }).toEqual({
          file: rel(file),
          forbidden: String(forbidden),
          hit: false,
        });
      }
      // Only type-level pg imports: nothing here can open a connection on its own.
      for (const spec of specifiers(text)) {
        if (spec === 'pg') expect(text).toMatch(/import\s+type\s+\{[^}]*\}\s+from\s+'pg'/);
      }
    }
  });

  it('the placeholder is STILL the lookup the ValidationService uses', () => {
    const service = read(join(SRC, 'validation', 'validation.service.ts'));
    expect(service).toContain("import { ConnectorContractService } from '../connector/connector-contract.service';");
    expect(service).toContain('private readonly contracts: ConnectorContractService,');
    expect(service).toMatch(/this\.contracts\.lookup\(\s*event\.connector_id,\s*event\.organization_id,\s*\)/);

    const placeholder = read(join(SRC, 'connector', 'connector-contract.service.ts'));
    expect(placeholder).toContain('allowed_source_systems: [],');
  });

  it('the Nest module graph is unchanged: the same modules, the placeholder provider', () => {
    const appModule = read(join(SRC, 'app.module.ts'));
    const start = appModule.indexOf('  imports: [');
    const imports = appModule.slice(start, appModule.indexOf('\n  ],', start));
    expect(start).toBeGreaterThan(-1);
    expect(imports.match(/\b\w+Module\b/g)).toEqual([
      'LoggerModule',
      'RedisModule',
      'ConnectorModule',
      'ValidationModule',
      'KafkaModule',
      'HealthModule',
    ]);
    expect(read(join(SRC, 'connector', 'connector.module.ts'))).toMatch(
      /providers: \[ConnectorContractService\],\s*exports: \[ConnectorContractService\],/,
    );
  });

  it('no runtime PostgreSQL configuration exists for validate', () => {
    for (const file of graph.files) expect({ file, pg: /POSTGRES_|PGPASSWORD|DATABASE_URL/.test(read(join(SRC, file))) }).toEqual({ file, pg: false });
    const envExample = read(join(SRC, '..', '.env.example'));
    expect(envExample).not.toMatch(/POSTGRES_|PGPASSWORD|DATABASE_URL/);
  });
});
