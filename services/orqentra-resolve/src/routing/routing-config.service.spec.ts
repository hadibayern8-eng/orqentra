import { readdirSync, readFileSync } from 'fs';
import { join, resolve } from 'path';
import { GraphRoutingError, GraphRouteReader } from './graph-route';
import { RoutingConfigService } from './routing-config.service';

/** S12-G3 — routing_config.graph_engine comes from the authoritative route, and only from it. */

const ORG_A = '5a12c300-0000-4000-8000-0000000000a1';
const ROUTING_DIR = __dirname;
const runtimeSources = () =>
  readdirSync(ROUTING_DIR)
    .filter((f) => f.endsWith('.ts') && !f.endsWith('.spec.ts'))
    .map((f) => [f, readFileSync(join(ROUTING_DIR, f), 'utf8')] as const);
const code = (text: string) => text.replace(/\/\*[\s\S]*?\*\//g, '').replace(/\/\/.*$/gm, '');

describe('RoutingConfigService', () => {
  it.each(['age', 'neo4j'] as const)('emits graph_engine = the route engine (%s)', async (engine) => {
    const reader: GraphRouteReader = { readServingRoute: jest.fn().mockResolvedValue({ organizationId: ORG_A, engine }) };
    await expect(new RoutingConfigService(reader).lookup(ORG_A)).resolves.toEqual({ graph_engine: engine, kafka_topic_mode: 'bulk' });
    expect(reader.readServingRoute).toHaveBeenCalledWith(ORG_A);
  });

  it.each(['route_missing', 'route_invalid', 'route_not_ready', 'engine_unsupported', 'route_unauthorized', 'route_store_unavailable'] as const)(
    '%s propagates — no default engine, no config',
    async (code) => {
      const reader: GraphRouteReader = { readServingRoute: jest.fn().mockRejectedValue(new GraphRoutingError(code)) };
      const error = await new RoutingConfigService(reader).lookup(ORG_A).catch((e) => e);
      expect(error).toBeInstanceOf(GraphRoutingError);
      expect(error.failure).toBe(code);
    },
  );

  it('reads the route on every lookup (no cache)', async () => {
    const reader: GraphRouteReader = { readServingRoute: jest.fn().mockResolvedValue({ organizationId: ORG_A, engine: 'age' }) };
    const service = new RoutingConfigService(reader);
    await service.lookup(ORG_A);
    await service.lookup(ORG_A);
    expect(reader.readServingRoute).toHaveBeenCalledTimes(2);
  });
});

describe('S12-G3 static routing boundary', () => {
  it('no routing runtime source names a default engine, a plan, Redis or a cache', () => {
    for (const [file, text] of runtimeSources()) {
      const c = code(text);
      expect([file, /graph_engine\s*:\s*'(age|neo4j)'/.test(c)]).toEqual([file, false]);
      expect([file, /\?\?\s*'(age|neo4j)'|\|\|\s*'(age|neo4j)'/.test(c)]).toEqual([file, false]);
      expect([file, /tenant_plans|plan_code|plan_id/.test(c)]).toEqual([file, false]);
      expect([file, /redis|RedisService|cacheTtl|ioredis/i.test(c)]).toEqual([file, false]);
    }
  });

  it('the routing wire DTO carries only graph_engine and kafka_topic_mode — no endpoint, reference or migration internals', () => {
    const service = code(readFileSync(join(ROUTING_DIR, 'routing-config.service.ts'), 'utf8'));
    const shape = service.slice(service.indexOf('export interface RoutingConfig {'), service.indexOf('}', service.indexOf('export interface RoutingConfig {')));
    expect(shape.match(/^\s*(\w+)\??:/gm)?.map((m) => m.trim().replace(/\??:$/, ''))).toEqual(['graph_engine', 'kafka_topic_mode']);
    for (const [, text] of runtimeSources()) expect(text).not.toMatch(/neo4j_uri|neo4j_credential_ref|vault:/);
  });

  it('nothing else in the service reads the route table or plans for routing', () => {
    const src = resolve(ROUTING_DIR, '..');
    const walk = (dir: string): string[] =>
      readdirSync(dir, { withFileTypes: true }).flatMap((d) =>
        d.isDirectory() ? walk(join(dir, d.name)) : d.name.endsWith('.ts') && !d.name.endsWith('.spec.ts') ? [join(dir, d.name)] : []);
    const readers = walk(src)
      .filter((f) => /FROM\s+public\.organization_graph_routing|tenant_plans/.test(code(readFileSync(f, 'utf8'))))
      .map((f) => f.slice(src.length + 1).replace(/\\/g, '/'));
    expect(readers).toEqual(['routing/pg-graph-route-reader.ts']);
  });
});
