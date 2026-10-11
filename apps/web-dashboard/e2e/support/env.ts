/**
 * S13-8 — the disposable stack's coordinates, supplied ONLY by scripts/test-entity-registry-e2e-harness.ps1.
 *
 * Every value is validated as unmistakably disposable before any test touches the network: loopback hosts only, none of
 * the real-development ports, `_test` databases, `-disposable` containers. A missing or suspicious value refuses the
 * whole run — there is no default that could point at real development.
 */

const REAL_DEV_PORTS = ['5432', '5433', '6379', '9092', '29092', '3003', '5000', '5001', '5174', '8200', '8123'];

function required(name: string): string {
  const v = process.env[name];
  if (!v) throw new Error(`S13-8 refuses to run: ${name} is not set (run scripts/test-entity-registry-e2e-harness.ps1).`);
  return v;
}

export interface S138Env {
  runId: string;
  apiOrigin: string;
  iamOrigin: string;
  frontendOrigin: string;
  resolverHealthUrl: string;
  pgPort: number;
  pgDatabase: string;
  pgOwner: string;
  pgOwnerPassword: string;
  kafkaBroker: string;
  redisPort: number;
  redisPassword: string;
  pgContainer: string;
  redisContainer: string;
  kafkaContainer: string;
  jwtPrivateKeyFile: string;
  jwtIssuer: string;
  full: boolean;
}

let cached: S138Env | null = null;

export function s138(): S138Env {
  if (cached) return cached;
  const e: S138Env = {
    runId: required('S138_RUN_ID'),
    apiOrigin: required('S138_API_ORIGIN'),
    iamOrigin: required('S138_IAM_ORIGIN'),
    frontendOrigin: `http://127.0.0.1:${required('S138_FRONTEND_PORT')}`,
    resolverHealthUrl: required('S138_RESOLVER_HEALTH_URL'),
    pgPort: Number(required('S138_PG_PORT')),
    pgDatabase: required('S138_PG_DATABASE'),
    pgOwner: required('S138_PG_OWNER'),
    pgOwnerPassword: required('S138_PG_OWNER_PASSWORD'),
    kafkaBroker: required('S138_KAFKA_BROKER'),
    redisPort: Number(required('S138_REDIS_PORT')),
    redisPassword: required('S138_REDIS_PASSWORD'),
    pgContainer: required('S138_PG_CONTAINER'),
    redisContainer: required('S138_REDIS_CONTAINER'),
    kafkaContainer: required('S138_KAFKA_CONTAINER'),
    jwtPrivateKeyFile: required('S138_JWT_PRIVATE_KEY_FILE'),
    jwtIssuer: required('S138_JWT_ISSUER'),
    full: process.env.S138_FULL === '1',
  };
  const loopback = [e.apiOrigin, e.resolverHealthUrl, `http://${e.kafkaBroker}`].map(u => new URL(u));
  const ports = [...loopback.map(u => u.port), String(e.pgPort), String(e.redisPort)];
  if (loopback.some(u => u.hostname !== '127.0.0.1') || ports.some(p => REAL_DEV_PORTS.includes(p))
    || !/_test$/.test(e.pgDatabase) || ![e.pgContainer, e.redisContainer, e.kafkaContainer].every(c => /-disposable$/.test(c))
    || !new URL(e.iamOrigin).hostname.endsWith('.test') || e.runId.length < 8) {
    throw new Error('S13-8 refuses to run: the configured stack is not unmistakably disposable.');
  }
  cached = e;
  return e;
}
