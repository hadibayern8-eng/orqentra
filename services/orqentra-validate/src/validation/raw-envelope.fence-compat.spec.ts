import type { IHeaders } from 'kafkajs';
import { verifyRawEnvelope } from './raw-envelope';

/**
 * RUNTIME EVENT-TYPE H1c-F4 COMPATIBILITY — the PRE-F5 validate parser accepts a raw message produced by F4 ingest.
 *
 * F4 adds exactly one raw-hop header, `event_type_fence_generation` (canonical decimal, possibly above
 * Number.MAX_SAFE_INTEGER). Validate does NOT consume it until H1c-F5: it verifies only its five mandatory headers
 * and ignores extras, so the additional header alone can never send a valid event to the DLQ. This spec is the only
 * validate change in F4; production validate source is untouched.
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

describe('pre-F5 validate ignores the F4 fence header', () => {
  it.each(['1', '9007199254740993', '9223372036854775807'])('a fenced raw message (generation %s) verifies exactly as an unfenced one', (generation) => {
    const fenced = verifyRawEnvelope(f4Headers(generation));
    const { event_type_fence_generation: _dropped, ...withoutFence } = f4Headers(generation) as Record<string, Buffer>;
    const unfenced = verifyRawEnvelope(withoutFence as IHeaders);

    expect(fenced.ok).toBe(true);
    expect(fenced).toEqual(unfenced);
    if (generation.length > 3) expect(JSON.stringify(fenced)).not.toContain(generation); // the fence is not envelope data
  });
});
