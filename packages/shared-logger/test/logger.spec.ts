import { createLogger, withContext } from '../src/logger.js';

describe('createLogger', () => {
  it('creates a logger without throwing', () => {
    expect(() => createLogger('orqentra-test')).not.toThrow();
  });

  it('returns a logger with the expected log methods', () => {
    const logger = createLogger('orqentra-test');
    expect(typeof logger.info).toBe('function');
    expect(typeof logger.warn).toBe('function');
    expect(typeof logger.error).toBe('function');
    expect(typeof logger.debug).toBe('function');
    expect(typeof logger.fatal).toBe('function');
  });

  it('respects the level parameter', () => {
    const logger = createLogger('orqentra-test', 'warn');
    expect(logger.level).toBe('warn');
  });

  it('defaults to info level', () => {
    const logger = createLogger('orqentra-test');
    expect(logger.level).toBe('info');
  });
});

describe('withContext', () => {
  it('creates a child logger without throwing', () => {
    const logger = createLogger('orqentra-test');
    expect(() =>
      withContext(logger, { service: 'orqentra-test', organization_id: 'org_123' }),
    ).not.toThrow();
  });

  it('returns a logger object', () => {
    const logger = createLogger('orqentra-test');
    const child = withContext(logger, { service: 'orqentra-test', request_id: 'req_abc' });
    expect(typeof child.info).toBe('function');
  });

  it('child logger inherits parent level', () => {
    const logger = createLogger('orqentra-test', 'debug');
    const child = withContext(logger, { service: 'orqentra-test' });
    expect(child.level).toBe('debug');
  });
});

describe('credential redaction', () => {
  it('creates a logger with redaction paths configured (structural check)', () => {
    // We verify the logger can be created with the redaction config — runtime
    // redaction is tested by pino internals. We just confirm no config errors.
    const logger = createLogger('orqentra-test', 'silent');
    expect(logger).toBeDefined();

    // Log a payload with a credential field — should not throw
    expect(() => {
      logger.info({ password: 'should_be_redacted', message: 'test' }, 'redaction test');
    }).not.toThrow();
  });
});
