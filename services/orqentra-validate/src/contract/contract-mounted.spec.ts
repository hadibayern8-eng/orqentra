import { existsSync, readdirSync, readFileSync } from 'node:fs';
import { dirname, join, relative, resolve } from 'node:path';

/**
 * E3 ARCHITECTURE GUARD — runtime event-type enforcement is MOUNTED, and only through the E2 path.
 *
 * This replaces E2's contract-not-mounted.spec.ts, which E3 inverted deliberately. The active runtime is everything
 * reachable by import from src/main.ts. This guard fails if:
 *   - the E2 lookup, carrier reader or decision core stops being reachable from main.ts, or `pg` does;
 *   - the historical permissive placeholder (ConnectorContractService / allowed_source_systems) returns anywhere;
 *   - startup can compose the application without the configuration + posture check, or AppModule regains a static
 *     composition without the contract database;
 *   - there is any provider of the lookup token other than PgConnectorContractLookup over the verified pool;
 *   - ValidationService bypasses the lookup, reimplements the decision, swallows a lookup failure, or marks dedup
 *     before the refusal's DLQ publish;
 *   - an E2 component gains Nest wiring, configuration, logging or a pool of its own.
 */

const SRC = resolve(__dirname, '..');
const rel = (file: string) => relative(SRC, file).replace(/\\/g, '/');
const read = (file: string) => readFileSync(file, 'utf8');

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

/** Every non-spec TypeScript file under src/, recursively. */
function allRuntimeSources(dir = SRC): string[] {
  return readdirSync(dir, { withFileTypes: true }).flatMap((entry) => {
    const full = join(dir, entry.name);
    if (entry.isDirectory()) return allRuntimeSources(full);
    return entry.name.endsWith('.ts') && !entry.name.endsWith('.spec.ts') ? [full] : [];
  });
}

const service = () => read(join(SRC, 'validation', 'validation.service.ts'));
/** Code only: block and line comments removed (a comment may NAME a forbidden field; code may not read it). */
const code = (text: string) => text.replace(/\/\*[\s\S]*?\*\//g, '').replace(/^\s*\/\/.*$/gm, '');

describe('E3 event-type enforcement is MOUNTED in the running validate service', () => {
  const graph = runtimeGraph();

  it('main.ts reaches the E2 lookup, carrier reader, decision core, the startup check and `pg`', () => {
    for (const expected of [
      'main.ts',
      'bootstrap.ts',
      'app.module.ts',
      'config/validate-env.ts',
      'database/contract-database.ts',
      'database/contract-database.module.ts',
      'validation/validation.service.ts',
      'contract/connector-event-contract.ts',
      'contract/pg-connector-contract-lookup.ts',
      'contract/source-event-type-carrier.ts',
      'contract/event-type-contract-decision.ts',
    ]) {
      expect(graph.files).toContain(expected);
    }
    expect(graph.packages.has('pg')).toBe(true);
  });

  it('the permissive placeholder is GONE: no src/connector/, no ConnectorContractService, no allowlist', () => {
    expect(existsSync(join(SRC, 'connector'))).toBe(false);
    for (const file of allRuntimeSources()) {
      const text = read(file);
      for (const banned of ['ConnectorContractService', 'allowed_source_systems', 'connector-contract.service']) {
        expect({ file: rel(file), banned, present: text.includes(banned) }).toEqual({ file: rel(file), banned, present: false });
      }
    }
  });

  it('main.ts verifies configuration + posture BEFORE creating the application, and fails closed', () => {
    const main = read(join(SRC, 'main.ts'));
    const prepared = main.indexOf('await prepareValidateRuntime(process.env)');
    const created = main.indexOf('NestFactory.create(AppModule.forRoot(runtime)');
    expect(prepared).toBeGreaterThan(-1);
    expect(created).toBeGreaterThan(prepared);
    expect(main).toContain('process.exit(1)');
  });

  it('AppModule can only be composed with the contract database (no static composition)', () => {
    const appModule = read(join(SRC, 'app.module.ts'));
    expect(appModule).toMatch(/@Module\(\{\}\)\s*export class AppModule/);
    expect(appModule).toContain('static forRoot(runtime: ValidateRuntime): DynamicModule');
    expect(appModule).toContain('ContractDatabaseModule.register(runtime)');
  });

  it('bootstrap runs configuration → pool → posture, and ends the pool on refusal', () => {
    const bootstrap = read(join(SRC, 'bootstrap.ts'));
    const order = ['loadValidateEnv(env)', 'createContractPool(config)', 'await assertContractDatabasePosture(pool)'].map((s) =>
      bootstrap.indexOf(s),
    );
    expect(order.every((i) => i > -1)).toBe(true);
    expect([...order].sort((a, b) => a - b)).toEqual(order);
    expect(bootstrap).toMatch(/catch \(error\) \{\s*await pool\.end\(\)\.catch\(\(\) => undefined\);\s*throw error;\s*\}/);
  });

  it('the ONLY provider of the lookup token is PgConnectorContractLookup over the verified pool', () => {
    const providers = allRuntimeSources().flatMap((file) =>
      [...read(file).matchAll(/provide:\s*CONNECTOR_CONTRACT_LOOKUP\s*,\s*useValue:\s*([^}]+)\}/g)].map((m) => ({
        file: rel(file),
        value: m[1].trim(),
      })),
    );
    expect(providers).toEqual([
      { file: 'database/contract-database.module.ts', value: 'new PgConnectorContractLookup(runtime.pool)' },
    ]);
  });

  it('ValidationService injects the token and looks up with (verified organization, connector id, raw fence) — no bypass', () => {
    const text = service();
    expect(text).toContain('@Inject(CONNECTOR_CONTRACT_LOOKUP) private readonly contracts: ConnectorContractLookup,');
    expect(text.match(/this\.contracts\.lookup\(/g)).toHaveLength(1);
    expect(text).toContain('return await this.contracts.lookup(event.organization_id, event.connector_id, fenceGeneration);');
    expect(text.match(/await this\.lookupContract\(event, requestId, envelope\.fenceGeneration\)/g)).toHaveLength(1);
  });

  it('H1c-F5: the raw fence generation is a lookup INPUT only — never compared, defaulted, logged or forwarded', () => {
    const body = code(service());
    // Exactly: the call argument, the parameter declaration and the pass-through to the lookup.
    expect(body.match(/fenceGeneration/g)).toHaveLength(3);
    expect(body).not.toMatch(/fenceGeneration\s*(===|!==|==|!=|<|>|\?\?|\|\|)/);
    expect(body).not.toMatch(/(===|!==|<|>)\s*[\w.]*fenceGeneration/);
    expect(body).not.toMatch(/event_type_fence_generation|current_generation|currentGeneration|BigInt\(|Number\(/);
  });

  it('ValidationService delegates the decision to the E2 core (carrier reader + pure decision), not its own logic', () => {
    const text = service();
    expect(text).toMatch(
      /decideEventTypeContract\(\{\s*eventSourceSystem: event\.source_system,\s*carrier: readSourceEventTypeCarrier\(event\),\s*contract,\s*\}\)/,
    );
    for (const reimplemented of ['_source_event_type', 'source_raw', 'event_type_definitions', '.declaredEventTypes', 'toLowerCase', '.trim(']) {
      expect({ reimplemented, present: code(text).includes(reimplemented) }).toEqual({ reimplemented, present: false });
    }
  });

  it('a refusal publishes the DLQ BEFORE marking dedup, then returns', () => {
    expect(service()).toMatch(
      /if \(decision\.outcome === 'refused'\) \{\s*await this\.publishToDlq\(verified\(decision\.detail\)\);\s*await this\.markHandedOff\(dedupKey\);/,
    );
  });

  it('a lookup failure is logged with a closed code and RETHROWN — never swallowed or converted', () => {
    const text = service();
    const start = text.indexOf('private async lookupContract(');
    const body = text.slice(start, text.indexOf('\n  }\n', start));
    expect(body).toMatch(/\} catch \(error\) \{[\s\S]*throw error;\s*\}\s*$/);
    expect(body.slice(body.indexOf('catch (error)'))).not.toMatch(/\breturn\b/);
    expect(body).not.toContain('CONTRACT_NOT_FOUND');
    expect(body).not.toContain('publishToDlq');
  });

  it('the E2 components stay plain code: no Nest decorator, pool, configuration or logging of their own', () => {
    const dir = join(SRC, 'contract');
    for (const file of readdirSync(dir).filter((f) => f.endsWith('.ts') && !f.endsWith('.spec.ts')).map((f) => join(dir, f))) {
      const text = read(file);
      for (const forbidden of [/@Injectable/, /@Module/, /@nestjs\//, /new\s+Pool\b/, /new\s+Client\b/, /process\.env/, /\bLogger\b/, /console\./]) {
        expect({ file: rel(file), forbidden: String(forbidden), hit: forbidden.test(text) }).toEqual({
          file: rel(file),
          forbidden: String(forbidden),
          hit: false,
        });
      }
    }
  });

  it('no runtime source carries a credential: POSTGRES_PASSWORD is only ever READ from the environment', () => {
    for (const file of allRuntimeSources()) {
      const text = read(file);
      const mentions = text.match(/POSTGRES_PASSWORD/g)?.length ?? 0;
      if (rel(file) === 'config/validate-env.ts') {
        expect(text).toContain('const password = env.POSTGRES_PASSWORD;');
      } else {
        expect({ file: rel(file), mentions }).toEqual({ file: rel(file), mentions: 0 });
      }
      expect({ file: rel(file), literal: /password\s*[:=]\s*['"`][^'"`]+['"`]/i.test(text) }).toEqual({ file: rel(file), literal: false });
    }
  });
});
