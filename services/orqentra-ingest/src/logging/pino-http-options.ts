import type { Options } from 'pino-http';

/**
 * orqentra-ingest's HTTP access-log configuration, defined once so the application and the test that pins
 * its safety use the SAME object.
 *
 * A request is logged as method, url and id ONLY — never headers, never a body. The Authorization header is
 * ALSO listed for redaction, so that a future serializer change that re-admitted headers would still not
 * print a bearer token.
 */
export function pinoHttpOptions(level: string = process.env.LOG_LEVEL ?? 'info'): Options {
  return {
    level,
    redact: ['req.headers.authorization'],
    serializers: {
      req(req: { method?: string; url?: string; id?: unknown }) {
        return { method: req.method, url: req.url, id: req.id };
      },
    },
  };
}
