import type { IHeaders } from 'kafkajs';
import { verifyRawEnvelope } from './raw-envelope';

/**
 * RUNTIME EVENT-TYPE H1c-F4 → H1c-F5 COMPATIBILITY — validate consumes EXACTLY the raw inventory F4 ingest publishes.
 *
 * F4 ingest stamps one raw-hop header, `event_type_fence_generation` (canonical decimal, possibly above
 * Number.MAX_SAFE_INTEGER). Since H1c-F5 validate REQUIRES it and carries it into the generation-bound contract lookup
 * as the exact decimal string. A PRE-F4 (unfenced) raw record is a structural refusal by design: there is no dual-mode
 * parsing, no "missing means generation 1" and no "missing means the current declaration" — both would reopen the race
 * the generation history closes. Deployment keeps such records away from F5 validate with the raw-backlog barrier
 * (services/orqentra-validate/tools/raw-backlog-barrier), not with a parser fallback.
 */

const buf = (s: string) => Buffer.from(s, 'utf8');
const ORG = '0b1c0000-0000-4000-8000-0000000000a1';

/** The exact seven-header inventory F4 ingest publishes (contracts/kafka-message-headers.md). */
function f4Headers(generation: string): IHeaders {
  return {
    schema_version: buf('1'),
    organization_id: buf(ORG),
    request_id: buf('req_3f1d2c4e-1111-4222-8333-944455556666'),
    service_name: buf('orqentra-ingest'),
    produced_at: buf('2026-10-01T10:00:00.123Z'),
    event_id: buf('0f4a0000-0000-4000-8000-000000000001'),
    event_type_fence_generation: buf(generation),
  };
}

describe('F5 validate consumes the F4 fence header', () => {
  it.each(['1', '9007199254740993', '9223372036854775807'])('a fenced F4 raw message (generation %s) verifies and carries the exact generation', (generation) => {
    const verdict = verifyRawEnvelope(f4Headers(generation));
    expect(verdict.ok).toBe(true);
    expect(verdict.ok && verdict.envelope.fenceGeneration).toBe(generation);
  });

  it('the same message WITHOUT the fence (a pre-F4 record) is the normal structural missing-header refusal', () => {
    const { event_type_fence_generation: _dropped, ...unfenced } = f4Headers('1') as Record<string, Buffer>;
    expect(verifyRawEnvelope(unfenced as IHeaders)).toEqual({
      ok: false,
      reason: 'ENVELOPE_HEADER_MISSING',
      header: 'event_type_fence_generation',
    });
  });

  it('the source carries no fallback for a missing fence (no default generation, no current-declaration read)', () => {
    // eslint-disable-next-line @typescript-eslint/no-var-requires
    const source: string = require('fs').readFileSync(require('path').join(__dirname, 'raw-envelope.ts'), 'utf8');
    const code = source.replace(/\/\*[\s\S]*?\*\//g, '').replace(/\/\/.*$/gm, '');
    expect(code).not.toMatch(/fenceGeneration\s*[:=]\s*['"`]?1\b/);
    expect(code).not.toMatch(/event_type_fence_generation[^;\n]*\?\?/);
    expect(code).not.toMatch(/event_type_definitions|current_generation|currentGeneration/);
  });
});
