import type { Options } from 'pino-http';

/**
 * The single source of truth for IAM's HTTP request/response logging shape.
 *
 * Exported (not inlined into AppModule) specifically so a test can construct a real pino-http
 * middleware from the EXACT object the running application uses, rather than a hand-reimplemented
 * copy that could silently drift from what actually ships. See test/http-log-redaction.spec.ts.
 *
 * WHY BOTH A REDACT PATH AND A SERIALIZER FOR THE SAME HEADER
 *
 * A live refresh token reached a durable log file because pino-http's DEFAULT `res` serializer
 * logs `res.headers` verbatim and nothing here overrode it - only `req` had a minimal serializer.
 * The fix is deliberately two independent layers, not one:
 *   - the `res` serializer below drops headers entirely, the same posture `req` already took;
 *   - `res.headers["set-cookie"]` (bracket notation - pino's path parser does not accept a bare
 *     hyphen as part of a dotted key) stays in `redact.paths` as a second line of defense, so a
 *     future serializer change that reintroduces headers does not reopen this exact hole silently.
 */
export function buildIamPinoHttpOptions(overrides: Partial<Options> = {}): Options {
  return {
    level: process.env['LOG_LEVEL'] ?? 'info',
    base: { service: 'orqentra-iam' },
    redact: {
      paths: [
        'req.headers.authorization',
        'req.headers.cookie',
        'res.headers.authorization',
        'res.headers["set-cookie"]',
        '*.password',
        '*.refresh_token',
        '*.access_token',
        '*.credential',
        '*.secret',
      ],
      censor: '[REDACTED]',
    },
    formatters: {
      level(label: string) {
        return { level: label };
      },
    },
    serializers: {
      req(req: { method: string; url: string; headers: Record<string, unknown> }) {
        return { method: req.method, url: req.url };
      },
      res(res: { statusCode: number }) {
        return { statusCode: res.statusCode };
      },
    },
    ...overrides,
  };
}
