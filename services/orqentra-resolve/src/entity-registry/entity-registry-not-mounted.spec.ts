import 'reflect-metadata';
import { existsSync, readdirSync, readFileSync, statSync } from 'fs';
import { dirname, join, relative, resolve, sep } from 'path';
import { AppModule } from '../app.module';
import { EntityRegistryService } from '../entity/entity-registry.service';
import { EntityModule } from '../entity/entity.module';
import { KafkaConsumerService } from '../kafka/kafka.consumer';
import { KafkaProducerService } from '../kafka/kafka.producer';
import { RedisService } from '../redis/redis.service';
import { ResolutionService } from '../resolution/resolution.service';
import { RoutingConfigService } from '../routing/routing-config.service';

/**
 * S13-3 — THE PERMANENT NOT-MOUNTED GUARD. The persistent entity-registry core (src/entity-registry) is built and
 * proved in S13-3 but must stay UNREACHABLE from the running service until S13-4 mounts it deliberately (and updates
 * this guard in the same change).
 *
 * Pinned, both statically (the transitive import closure of the real entry point) and at runtime (the Nest module /
 * provider graph AppModule actually declares): AppModule, the current ResolutionService, the current placeholder
 * EntityRegistryService and the Kafka consumer path. The core may be imported by tests only; it has no barrel export.
 */

const SRC = resolve(__dirname, '..');
const CORE = resolve(__dirname);
const isSpec = (file: string) => /\.spec\.ts$/.test(file);

function sourceFiles(dir: string): string[] {
  return readdirSync(dir).flatMap((name) => {
    const path = join(dir, name);
    if (statSync(path).isDirectory()) return sourceFiles(path);
    return path.endsWith('.ts') ? [path] : [];
  });
}

/** Every import / export-from / require / dynamic import specifier in a file. */
function specifiers(file: string): string[] {
  const text = readFileSync(file, 'utf8');
  const found: string[] = [];
  const patterns = [
    /\bimport\s+(?:type\s+)?(?:[^'";]+?\s+from\s+)?['"]([^'"]+)['"]/g,
    /\bexport\s+(?:type\s+)?[^'";]*?\s+from\s+['"]([^'"]+)['"]/g,
    /\brequire\(\s*['"]([^'"]+)['"]\s*\)/g,
    /\bimport\(\s*['"]([^'"]+)['"]\s*\)/g,
  ];
  for (const pattern of patterns) for (const m of text.matchAll(pattern)) found.push(m[1]);
  return found;
}

/** A relative specifier resolved to a source file, or null for a package. */
function resolveLocal(from: string, specifier: string): string | null {
  if (!specifier.startsWith('.')) return null;
  const base = resolve(dirname(from), specifier);
  for (const candidate of [`${base}.ts`, join(base, 'index.ts')]) if (existsSync(candidate)) return candidate;
  throw new Error(`unresolvable import ${specifier} in ${relative(SRC, from)}`);
}

/** The transitive closure of runtime (non-type-only) imports from the real entry point. */
function runtimeClosure(entry: string): { files: Set<string>; packages: Set<string> } {
  const files = new Set<string>();
  const packages = new Set<string>();
  const queue = [entry];
  while (queue.length > 0) {
    const file = queue.pop() as string;
    if (files.has(file)) continue;
    files.add(file);
    const text = readFileSync(file, 'utf8');
    for (const specifier of specifiers(file)) {
      // `import type` is erased by the compiler: it cannot load code at runtime.
      const typeOnly = new RegExp(`import\\s+type\\s+[^;]+?from\\s+['"]${specifier.replace(/[.*+?^${}()|[\]\\]/g, '\\$&')}['"]`).test(text);
      const local = resolveLocal(file, specifier);
      if (local === null) {
        if (!typeOnly) packages.add(specifier);
      } else if (!typeOnly) {
        queue.push(local);
      }
    }
  }
  return { files, packages };
}

const insideCore = (file: string) => file === CORE || file.startsWith(CORE + sep);

describe('S13-3 not-mounted guard — static import graph', () => {
  const { files, packages } = runtimeClosure(join(SRC, 'main.ts'));

  it('the closure is the real runtime (sanity: it reaches the consumer, the resolution service and the placeholder registry)', () => {
    const names = [...files].map((f) => relative(SRC, f).split(sep).join('/'));
    expect(names).toEqual(
      expect.arrayContaining([
        'main.ts',
        'app.module.ts',
        'kafka/kafka.consumer.ts',
        'resolution/resolution.service.ts',
        'entity/entity-registry.service.ts',
        'entity/entity.module.ts',
      ]),
    );
  });

  it('NO file under src/entity-registry is reachable from main.ts', () => {
    expect([...files].filter(insideCore).map((f) => relative(SRC, f))).toEqual([]);
  });

  it('the runtime does not load the PostgreSQL driver at all', () => {
    expect([...packages].filter((p) => p === 'pg' || p.startsWith('pg/'))).toEqual([]);
  });

  it('no non-test file outside src/entity-registry imports the core, even type-only', () => {
    const offenders = sourceFiles(SRC)
      .filter((f) => !insideCore(f) && !isSpec(f))
      .filter((f) => specifiers(f).some((s) => {
        const local = resolveLocal(f, s);
        return local !== null && insideCore(local);
      }))
      .map((f) => relative(SRC, f));
    expect(offenders).toEqual([]);
  });

  it('the core has no barrel export for the runtime to consume', () => {
    expect(existsSync(join(CORE, 'index.ts'))).toBe(false);
  });

  it('the placeholder modules on the live path are unchanged in shape', () => {
    const resolution = readFileSync(join(SRC, 'resolution/resolution.service.ts'), 'utf8');
    expect(resolution).toContain("from '../entity/entity-registry.service'");
    expect(resolution).toContain('const proposedId = `ent_proposed_${uuidv4()}`;');
    expect(resolution).toContain('event.source_raw,');
    const consumer = readFileSync(join(SRC, 'kafka/kafka.consumer.ts'), 'utf8');
    expect(specifiers(join(SRC, 'kafka/kafka.consumer.ts'))).toEqual(['@nestjs/common', 'kafkajs', '../resolution/resolution.service']);
    expect(consumer).toContain('await this.resolutionService.handleRecord({');
  });
});

describe('S13-3 not-mounted guard — the Nest module / provider graph AppModule declares', () => {
  type ModuleRef = { new (...args: never[]): unknown } | { module: { new (...args: never[]): unknown }; providers?: unknown[]; imports?: unknown[] };

  function graph(root: ModuleRef) {
    const modules = new Set<unknown>();
    const providers = new Set<unknown>();
    const visit = (ref: ModuleRef) => {
      const cls = 'module' in ref ? ref.module : ref;
      if (modules.has(ref)) return;
      modules.add(ref);
      const metaProviders = (Reflect.getMetadata('providers', cls) ?? []) as unknown[];
      const dynamicProviders = 'module' in ref ? ref.providers ?? [] : [];
      for (const p of [...metaProviders, ...dynamicProviders]) {
        providers.add(typeof p === 'object' && p !== null && 'useClass' in p ? (p as { useClass: unknown }).useClass : p);
      }
      const imports = [...((Reflect.getMetadata('imports', cls) ?? []) as ModuleRef[]), ...(('module' in ref ? ref.imports ?? [] : []) as ModuleRef[])];
      imports.forEach(visit);
    };
    visit(root);
    return { modules, providers };
  }

  const { providers } = graph(AppModule);
  const coreModules = sourceFiles(CORE)
    .filter((f) => !isSpec(f))
    .map((f) => relative(CORE, f));

  it('mounts the CURRENT placeholder pipeline and nothing from the core', () => {
    for (const expected of [RedisService, EntityRegistryService, RoutingConfigService, ResolutionService, KafkaProducerService, KafkaConsumerService]) {
      expect(providers.has(expected)).toBe(true);
    }
    const names = [...providers]
      .filter((p): p is { name: string } => typeof p === 'function')
      .map((p) => p.name);
    for (const forbidden of ['PgEntityRegistry', 'CachedEntityRegistry']) expect(names).not.toContain(forbidden);
    expect(coreModules.length).toBeGreaterThan(5);
  });

  it('EntityModule still provides exactly the placeholder EntityRegistryService (not replaced)', () => {
    expect(Reflect.getMetadata('providers', EntityModule)).toEqual([EntityRegistryService]);
    expect(Reflect.getMetadata('design:paramtypes', EntityRegistryService)).toEqual([RedisService]);
  });

  it('ResolutionService still depends on exactly the producer, the placeholder registry and routing', () => {
    expect(Reflect.getMetadata('design:paramtypes', ResolutionService)).toEqual([
      KafkaProducerService,
      EntityRegistryService,
      RoutingConfigService,
    ]);
  });

  it('the Kafka consumer still depends on exactly ResolutionService', () => {
    expect(Reflect.getMetadata('design:paramtypes', KafkaConsumerService)).toEqual([ResolutionService]);
  });
});
