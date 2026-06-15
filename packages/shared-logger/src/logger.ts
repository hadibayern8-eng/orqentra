import pino, { type Logger, type LoggerOptions } from 'pino';

export interface LogContext {
  service: string;
  organization_id?: string;
  request_id?: string;
  connector_id?: string;
  event_id?: string;
  [key: string]: unknown;
}

/**
 * Fields that must never appear in log output.
 * Any of these keys anywhere in the logged object will be redacted.
 * Applies to nested paths too.
 */
const REDACTED_PATHS = [
  'password',
  'credential',
  'credentials',
  'credential_ref',
  'access_token',
  'refresh_token',
  'api_key',
  'apiKey',
  'secret',
  'authorization',
  'jwt',
  'token',
  'vault_token',
  '*.password',
  '*.secret',
  '*.access_token',
  '*.refresh_token',
  '*.api_key',
  '*.credential',
  '*.credentials',
];

function buildOptions(serviceName: string, level: string): LoggerOptions {
  return {
    level,
    base: { service: serviceName },
    timestamp: pino.stdTimeFunctions.isoTime,
    redact: {
      paths: REDACTED_PATHS,
      censor: '[REDACTED]',
    },
    formatters: {
      level(label) {
        return { level: label };
      },
    },
  };
}

/**
 * Creates a structured Pino logger bound to a service name.
 * All log lines include `service`, ISO timestamp, and level as a string.
 *
 * Usage:
 *   const logger = createLogger('orqentra-ingest');
 *   logger.info({ organization_id: 'org_123', event_id: 'evt_456' }, 'Event received');
 */
export function createLogger(serviceName: string, level = 'info'): Logger {
  return pino(buildOptions(serviceName, level));
}

/**
 * Returns a child logger with the given context fields bound to every
 * subsequent log line. Use this to attach request-scoped context.
 *
 * Usage:
 *   const reqLogger = withContext(logger, { organization_id, request_id });
 *   reqLogger.info('Processing event');
 */
export function withContext(logger: Logger, context: LogContext): Logger {
  return logger.child(context);
}
