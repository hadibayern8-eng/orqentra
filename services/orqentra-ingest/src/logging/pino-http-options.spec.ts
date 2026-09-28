import { createServer } from 'node:http';
import { Writable } from 'node:stream';
import pinoHttp from 'pino-http';
import { pinoHttpOptions } from './pino-http-options';

/**
 * ITEM 12, S5a — the access log, driven by the REAL options object the application uses, never prints an
 * Authorization header or a bearer token.
 */
describe('pinoHttpOptions', () => {
  it('logs method, url and id — and never the Authorization header', async () => {
    const lines: string[] = [];
    const sink = new Writable({
      write(chunk, _enc, done) {
        lines.push(String(chunk));
        done();
      },
    });
    const logger = pinoHttp(pinoHttpOptions('info'), sink);
    const server = createServer((req, res) => {
      logger(req, res);
      res.end('ok');
    });
    await new Promise<void>((resolve) => server.listen(0, '127.0.0.1', resolve));
    const { port } = server.address() as { port: number };

    await fetch(`http://127.0.0.1:${port}/v1/events`, {
      method: 'POST',
      headers: { authorization: 'Bearer CANARYbearer55e1', 'x-api-key': 'CANARYheader' },
      body: '{}',
    });
    await new Promise<void>((resolve) => server.close(() => resolve()));

    const log = lines.join('');
    expect(log).toContain('/v1/events'); // anti-vacuity: the request WAS logged
    expect(log).not.toContain('CANARYbearer55e1');
    expect(log).not.toContain('Bearer');
    expect(log).not.toContain('CANARYheader');
    expect(pinoHttpOptions().redact).toEqual(['req.headers.authorization']);
  });
});
