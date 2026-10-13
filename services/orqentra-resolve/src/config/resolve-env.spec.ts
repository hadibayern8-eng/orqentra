import { loadResolveEnv, ResolveStartupError } from './resolve-env';

/** S13-4 — the activation gate; S12-G3 — the database configuration is required in BOTH modes (graph routing). */

const enabled = {
  ENTITY_REGISTRY_PERSISTENT_ENABLED: 'true',
  POSTGRES_HOST: 'db.internal',
  POSTGRES_PORT: '5432',
  POSTGRES_DB: 'orqentra',
  POSTGRES_USER: 'orqentra_resolve',
  POSTGRES_PASSWORD: 'p-secret-value',
};

describe('loadResolveEnv', () => {
  const { ENTITY_REGISTRY_PERSISTENT_ENABLED: _gate, ...database } = enabled;

  it('S12-G3 — disabled still requires the database (graph routing), and does not read the entity-cache TTL', () => {
    expect(loadResolveEnv(database)).toEqual({
      persistentRegistry: false,
      database: { host: 'db.internal', port: 5432, database: 'orqentra', user: 'orqentra_resolve', password: 'p-secret-value' },
    });
    expect(loadResolveEnv({ ...database, ENTITY_CACHE_TTL_SEC: 'not-read' })).toMatchObject({ persistentRegistry: false });
  });

  it.each([
    ['POSTGRES_USER', { POSTGRES_USER: 'postgres' }],
    ['POSTGRES_HOST', { POSTGRES_HOST: undefined }],
    ['POSTGRES_PASSWORD', { POSTGRES_PASSWORD: '' }],
  ])('S12-G3 — disabled refuses a missing / invalid %s: no route can be read, so the resolver never starts', (name, change) => {
    expect(() => loadResolveEnv({ ...database, ...change })).toThrow(name);
    expect(() => loadResolveEnv({})).toThrow(ResolveStartupError);
  });

  it('enabled with complete configuration', () => {
    expect(loadResolveEnv(enabled)).toEqual({
      persistentRegistry: true,
      database: { host: 'db.internal', port: 5432, database: 'orqentra', user: 'orqentra_resolve', password: 'p-secret-value' },
      entityCacheTtlSec: 300,
    });
    expect(loadResolveEnv({ ...enabled, ENTITY_CACHE_TTL_SEC: '60' })).toMatchObject({ entityCacheTtlSec: 60 });
  });

  it.each([
    ['POSTGRES_HOST', { POSTGRES_HOST: '' }],
    ['POSTGRES_PORT', { POSTGRES_PORT: '54x' }],
    ['POSTGRES_PORT', { POSTGRES_PORT: '0' }],
    ['POSTGRES_DB', { POSTGRES_DB: undefined }],
    ['POSTGRES_USER', { POSTGRES_USER: 'orqentra_dev' }],
    ['POSTGRES_USER', { POSTGRES_USER: 'postgres' }],
    ['POSTGRES_PASSWORD', { POSTGRES_PASSWORD: '' }],
    ['ENTITY_CACHE_TTL_SEC', { ENTITY_CACHE_TTL_SEC: '0' }],
    ['ENTITY_CACHE_TTL_SEC', { ENTITY_CACHE_TTL_SEC: '1.5' }],
  ])('enabled refuses a missing / invalid %s, naming the variable only', (name, change) => {
    let error: unknown;
    try {
      loadResolveEnv({ ...enabled, ...change });
    } catch (e) {
      error = e;
    }
    expect(error).toBeInstanceOf(ResolveStartupError);
    expect((error as Error).message).toContain(name);
    expect((error as Error).message).not.toMatch(/p-secret-value|db\.internal|orqentra_dev|postgres\b/);
  });

  it.each(['POSTGRES_HOST', 'POSTGRES_PORT', 'POSTGRES_DB', 'POSTGRES_USER', 'POSTGRES_PASSWORD'])(
    'enabled refuses an ABSENT %s — no variable has a default (no implicit real-development target)',
    (name) => {
      const env: Record<string, string | undefined> = { ...enabled };
      delete env[name];
      expect(() => loadResolveEnv(env)).toThrow(name);
    },
  );

  it('missing configuration entirely is a refusal, never a silent fallback to legacy', () => {
    expect(() => loadResolveEnv({ ENTITY_REGISTRY_PERSISTENT_ENABLED: 'true' })).toThrow(ResolveStartupError);
  });
});
