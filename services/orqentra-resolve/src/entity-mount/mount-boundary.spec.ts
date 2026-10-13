import 'reflect-metadata';
import { existsSync, readdirSync, readFileSync, statSync } from 'fs';
import { dirname, join, relative, resolve, sep } from 'path';
import { Test } from '@nestjs/testing';
import type { Pool } from 'pg';
import { AppModule } from '../app.module';
import { prepareResolveRuntime } from '../bootstrap';
import { loadResolveEnv, PERSISTENT_ACTIVATION_VARIABLE, ResolveStartupError } from '../config/resolve-env';
import { EntityRegistryService } from '../entity/entity-registry.service';
import { EntityModule } from '../entity/entity.module';
import { KafkaConsumerService } from '../kafka/kafka.consumer';
import { KafkaProducerService } from '../kafka/kafka.producer';
import { RedisService } from '../redis/redis.service';
import { ResolutionService } from '../resolution/resolution.service';
import { RoutingConfigService } from '../routing/routing-config.service';
import { ENTITY_REGISTRY_STATUS, PERSISTENT_ENTITY_RESOLVER, ResolveRuntime } from './entity-mount.module';
import { PersistentEntityResolver } from './persistent-entity-resolver';

/**
 * S13-4 — THE PERMANENT MOUNT-BOUNDARY GUARD. It replaces S13-3's not-mounted guard, whose invariant ("the core is
 * unreachable") S13-4 deliberately ends. What must now hold forever:
 *
 *   1. the checked-in activation is FALSE, and only the exact string `true` enables the persistent registry;
 *   2. the disabled default mounts a `null` resolver (since S12-G3 it still needs its database: graph routing reads the
 *      per-organization route through the same posture-checked pool, and there is no default engine);
 *   3. the persistent path is reachable only through the explicit gate: bootstrap → AppModule.forRoot →
 *      EntityMountModule → ResolutionService (and readiness). The Kafka consumer still reaches entity resolution only
 *      through ResolutionService.handleRecord, and the trusting S13-3 CachedEntityRegistry is never mounted.
 */

const SRC = resolve(__dirname, '..');
const SERVICE = resolve(SRC, '..');
const isSpec = (f: string) => /\.spec\.ts$/.test(f);
const rel = (f: string) => relative(SRC, f).split(sep).join('/');

function sourceFiles(dir: string): string[] {
  return readdirSync(dir).flatMap((name) => {
    const path = join(dir, name);
    if (statSync(path).isDirectory()) return sourceFiles(path);
    return path.endsWith('.ts') ? [path] : [];
  });
}

/** [specifier, typeOnly] for every import / export-from / require in a file. */
function imports(file: string): Array<[string, boolean]> {
  const text = readFileSync(file, 'utf8');
  const found: Array<[string, boolean]> = [];
  for (const m of text.matchAll(/\bimport\s+(type\s+)?(?:[^'";]+?\s+from\s+)?['"]([^'"]+)['"]/g)) found.push([m[2], Boolean(m[1])]);
  for (const m of text.matchAll(/\bexport\s+(type\s+)?[^'";]*?\s+from\s+['"]([^'"]+)['"]/g)) found.push([m[2], Boolean(m[1])]);
  for (const m of text.matchAll(/\b(?:require|import)\(\s*['"]([^'"]+)['"]\s*\)/g)) found.push([m[1], false]);
  return found;
}

function resolveLocal(from: string, specifier: string): string | null {
  if (!specifier.startsWith('.')) return null;
  const base = resolve(dirname(from), specifier);
  for (const candidate of [`${base}.ts`, join(base, 'index.ts')]) if (existsSync(candidate)) return candidate;
  throw new Error(`unresolvable import ${specifier} in ${rel(from)}`);
}

const runtimeFiles = sourceFiles(SRC).filter((f) => !isSpec(f));

/** Runtime files that import (any form) a local module under `dir`. */
const importersOf = (dir: string) =>
  runtimeFiles
    .filter((f) => !rel(f).startsWith(`${dir}/`))
    .filter((f) => imports(f).some(([s]) => rel(resolveLocal(f, s) ?? '/').startsWith(`${dir}/`)))
    .map(rel)
    .sort();

const database = {
  POSTGRES_HOST: 'h', POSTGRES_PORT: '5432', POSTGRES_DB: 'd', POSTGRES_USER: 'orqentra_resolve', POSTGRES_PASSWORD: 'p',
};

describe('S13-4 mount boundary — the activation gate', () => {
  it('the checked-in default is DISABLED: absent or exactly "false"', () => {
    expect(loadResolveEnv(database)).toMatchObject({ persistentRegistry: false });
    expect(loadResolveEnv({ ...database, [PERSISTENT_ACTIVATION_VARIABLE]: 'false' })).toMatchObject({ persistentRegistry: false });
  });

  it.each(['TRUE', 'True', '1', 'yes', 'on', '', ' true', 'true '])('refuses the ambiguous gate value %p', (value) => {
    expect(() => loadResolveEnv({ [PERSISTENT_ACTIVATION_VARIABLE]: value })).toThrow(ResolveStartupError);
  });

  it('no tracked runtime configuration enables the gate or carries resolver database values', () => {
    // Service-level .env.example files are untracked by repository convention (.gitignore `.env.*`); the CHECKED-IN
    // default is therefore the code default above, and the tracked runtime configuration must never switch it on.
    const repo = resolve(SERVICE, '../..');
    for (const tracked of ['infra/docker/docker-compose.yml', 'infra/docker/.env.example']) {
      const text = readFileSync(join(repo, tracked), 'utf8');
      expect(text).not.toContain(PERSISTENT_ACTIVATION_VARIABLE);
      expect(text).not.toContain('orqentra_resolve');
    }
  });

  it('S12-G3: disabled still refuses an invalid database configuration before any pool exists (no default route)', async () => {
    const createPool = jest.fn();
    await expect(prepareResolveRuntime({ POSTGRES_USER: 'not-even-valid', POSTGRES_PORT: 'x' }, createPool)).rejects.toBeInstanceOf(ResolveStartupError);
    expect(createPool).not.toHaveBeenCalled();
  });
});

describe('S13-4 mount boundary — the Nest graph', () => {
  const compile = (runtime: ResolveRuntime) => Test.createTestingModule({ imports: [AppModule.forRoot(runtime)] }).compile();

  it('disabled: the persistent resolver is null everywhere it is injected; the legacy registry is still provided', async () => {
    const pool = { connect: jest.fn(), query: jest.fn(), end: jest.fn().mockResolvedValue(undefined) };
    const app = await compile({ persistentRegistry: false, pool: pool as unknown as Pool });
    expect(app.get(PERSISTENT_ENTITY_RESOLVER)).toBeNull();
    expect(app.get(ENTITY_REGISTRY_STATUS)).toEqual({ enabled: false, verified: false });
    expect((app.get(ResolutionService) as unknown as { persistentResolver: unknown }).persistentResolver).toBeNull();
    expect(app.get(EntityRegistryService)).toBeInstanceOf(EntityRegistryService);
  });

  it('enabled: exactly one PersistentEntityResolver, shared by ResolutionService; composing it touches no database', async () => {
    const pool = { connect: jest.fn(), query: jest.fn(), end: jest.fn().mockResolvedValue(undefined) };
    const app = await compile({ persistentRegistry: true, pool: pool as unknown as Pool, entityCacheTtlSec: 300 });
    const mounted = app.get(PERSISTENT_ENTITY_RESOLVER);
    expect(mounted).toBeInstanceOf(PersistentEntityResolver);
    expect((app.get(ResolutionService) as unknown as { persistentResolver: unknown }).persistentResolver).toBe(mounted);
    expect(pool.connect).not.toHaveBeenCalled();
    expect(pool.query).not.toHaveBeenCalled();
  });

  it('the legacy EntityModule is unchanged and ResolutionService adds only the optional persistent resolver', () => {
    expect(Reflect.getMetadata('providers', EntityModule)).toEqual([EntityRegistryService]);
    expect(Reflect.getMetadata('design:paramtypes', EntityRegistryService)).toEqual([RedisService]);
    expect(Reflect.getMetadata('design:paramtypes', ResolutionService)).toEqual([
      KafkaProducerService,
      EntityRegistryService,
      RoutingConfigService,
      Object,
    ]);
  });

  it('the Kafka consumer still reaches entity resolution only through ResolutionService.handleRecord', () => {
    expect(Reflect.getMetadata('design:paramtypes', KafkaConsumerService)).toEqual([ResolutionService]);
    const consumer = join(SRC, 'kafka/kafka.consumer.ts');
    expect(imports(consumer).map(([s]) => s)).toEqual(['@nestjs/common', 'kafkajs', '../resolution/resolution.service']);
    expect(readFileSync(consumer, 'utf8')).toContain('await this.resolutionService.handleRecord({');
  });
});

describe('S13-4 mount boundary — the static import graph', () => {
  it('only the gate path imports the mount module', () => {
    expect(importersOf('entity-mount')).toEqual([
      'app.module.ts',
      'bootstrap.ts',
      'health/health.controller.ts',
      'resolution/resolution.service.ts',
    ]);
  });

  it('only the mount and ResolutionService (the subject reader) reach the S13-3 core', () => {
    expect(importersOf('entity-registry')).toEqual([
      'entity-mount/entity-mount.module.ts',
      'entity-mount/persistent-entity-resolver.ts',
      'entity-mount/redis-entity-cache-store.ts',
      'resolution/resolution.service.ts',
    ]);
    const resolution = imports(join(SRC, 'resolution/resolution.service.ts')).filter(([s]) => s.includes('/entity-registry/'));
    expect(resolution).toEqual([
      ['../entity-registry/subject-carrier', false],
      ['../entity-registry/registry-result', true],
    ]);
  });

  it('the trusting S13-3 CachedEntityRegistry is mounted nowhere', () => {
    expect(runtimeFiles.filter((f) => !rel(f).startsWith('entity-registry/') && /CachedEntityRegistry\b/.test(readFileSync(f, 'utf8').replace(/\/\*[\s\S]*?\*\//g, '')))).toEqual([]);
  });

  it('the PostgreSQL driver is loaded (at runtime) only by the registry database module', () => {
    const loaders = runtimeFiles.filter((f) => imports(f).some(([s, typeOnly]) => s === 'pg' && !typeOnly)).map(rel);
    expect(loaders).toEqual(['entity-mount/registry-database.ts']);
  });

  it('main.ts settles the runtime before Nest exists and composes only AppModule.forRoot(runtime)', () => {
    const main = readFileSync(join(SRC, 'main.ts'), 'utf8');
    const prepare = main.indexOf('await prepareResolveRuntime(process.env)');
    const create = main.indexOf('NestFactory.create(AppModule.forRoot(runtime)');
    expect(prepare).toBeGreaterThan(0);
    expect(create).toBeGreaterThan(prepare);
  });
});
