import { readdirSync, readFileSync, statSync } from 'node:fs';
import { join, relative, sep } from 'node:path';
import {
  EVENT_TYPE_FENCE_REQUEST_HEADER,
  RAW_EVENT_TYPE_FENCE_HEADER,
  eventTypeFenceRejection,
  isCanonicalGeneration,
  readEventTypeFence,
  verifyEventTypeFence,
} from './event-type-fence';
import { KafkaProducerService } from '../kafka/kafka.producer';

/**
 * RUNTIME EVENT-TYPE H1c-F4 — the fence parser, verifier and raw header, as pure units, plus the permanent source
 * guards (409 exclusivity, exact integers, no cache, no history, no second read).
 */

const FENCE = EVENT_TYPE_FENCE_REQUEST_HEADER;
const raw = (...pairs: string[]) => pairs;

describe('readEventTypeFence — strict canonical BIGINT, from the RAW header list', () => {
  it.each(['1', '2', '42', '9007199254740993', '9223372036854775807'])('accepts %s exactly, as text', (value) => {
    expect(readEventTypeFence(raw(FENCE, value))).toEqual({ ok: true, generation: value });
  });

  it.each([
    ['empty', ''],
    ['zero', '0'],
    ['negative', '-1'],
    ['plus sign', '+1'],
    ['leading zero', '01'],
    ['leading whitespace', ' 1'],
    ['trailing whitespace', '1 '],
    ['inner whitespace', '1 2'],
    ['tab', '1\t'],
    ['decimal point', '1.0'],
    ['exponent', '1e3'],
    ['hex', '0x1'],
    ['letters', 'abc'],
    ['Arabic-Indic digit', '١'],
    ['fullwidth digit', '１'],
    ['BIGINT max + 1', '9223372036854775808'],
    ['twenty digits', '99999999999999999999'],
  ])('rejects %s as malformed', (_label, value) => {
    expect(readEventTypeFence(raw(FENCE, value))).toEqual({ ok: false, defect: 'malformed' });
  });

  it('a missing header is missing (other headers are irrelevant)', () => {
    expect(readEventTypeFence(raw('X-Request-Id', 'r1', 'Content-Type', 'application/json'))).toEqual({ ok: false, defect: 'missing' });
    expect(readEventTypeFence([])).toEqual({ ok: false, defect: 'missing' });
  });

  it.each([
    ['same-case duplicate', raw(FENCE, '7', FENCE, '7')],
    ['differently cased duplicate', raw('x-orqentra-event-type-fence', '7', 'X-ORQENTRA-EVENT-TYPE-FENCE', '7')],
    ['duplicate with different values', raw(FENCE, '7', FENCE, '8')],
    ['proxy comma-joined', raw(FENCE, '7, 7')],
    ['comma-joined without space', raw(FENCE, '7,8')],
  ])('a %s is repeated — never "first" or "last"', (_label, headers) => {
    expect(readEventTypeFence(headers)).toEqual({ ok: false, defect: 'repeated' });
  });

  it('matches the header name case-insensitively, as HTTP field names are', () => {
    expect(readEventTypeFence(raw('x-orqentra-event-type-fence', '5'))).toEqual({ ok: true, generation: '5' });
  });

  it('accepts no alias', () => {
    for (const alias of ['X-Orqentra-Fence', 'X-Event-Type-Fence', 'event_type_fence_generation', 'X-Orqentra-Event-Type-Fence-Generation']) {
      expect(readEventTypeFence(raw(alias, '5'))).toEqual({ ok: false, defect: 'missing' });
    }
  });
});

describe('verifyEventTypeFence — exact equality with the PERSISTED generation', () => {
  it('current: the verified generation is the persisted value', () => {
    const v = verifyEventTypeFence(raw(FENCE, '9007199254740993'), '9007199254740993');
    expect(v.ok && v.fence.generation).toBe('9007199254740993');
  });

  it('stale and future are the SAME defect — nothing tells them apart', () => {
    expect(verifyEventTypeFence(raw(FENCE, '1'), '2')).toEqual({ ok: false, defect: 'mismatch' });
    expect(verifyEventTypeFence(raw(FENCE, '3'), '2')).toEqual({ ok: false, defect: 'mismatch' });
  });

  it('is exact above Number.MAX_SAFE_INTEGER (Number would call these equal)', () => {
    expect(Number('9007199254740993')).toBe(Number('9007199254740992')); // the trap this avoids
    expect(verifyEventTypeFence(raw(FENCE, '9007199254740993'), '9007199254740992')).toEqual({ ok: false, defect: 'mismatch' });
    expect(verifyEventTypeFence(raw(FENCE, '9223372036854775807'), '9223372036854775806')).toEqual({ ok: false, defect: 'mismatch' });
  });

  it('a request defect is reported before any comparison; a corrupt persisted value is a mismatch, never a pass', () => {
    expect(verifyEventTypeFence(raw(FENCE, '01'), '1')).toEqual({ ok: false, defect: 'malformed' });
    expect(verifyEventTypeFence([], '1')).toEqual({ ok: false, defect: 'missing' });
    expect(verifyEventTypeFence(raw(FENCE, '1'), '01')).toEqual({ ok: false, defect: 'mismatch' });
  });

  it('isCanonicalGeneration is the same rule for persisted values', () => {
    expect(isCanonicalGeneration('9223372036854775807')).toBe(true);
    expect(isCanonicalGeneration('9223372036854775808')).toBe(false);
    expect(isCanonicalGeneration(7)).toBe(false);
  });
});

describe('the 409 — one fixed answer', () => {
  it('is 409 with a closed body that names no generation', () => {
    const e = eventTypeFenceRejection();
    expect(e.getStatus()).toBe(409);
    expect(e.getResponse()).toEqual({ statusCode: 409, message: 'Conflict', error: 'event_type_fence_rejected' });
    expect(JSON.stringify(e.getResponse())).not.toMatch(/[0-9]{4}/);
  });
});

describe('the raw Kafka header survives producer serialization byte-for-byte', () => {
  // eslint-disable-next-line @typescript-eslint/no-var-requires
  const Record = require('kafkajs/src/protocol/recordBatch/record/v0');
  // eslint-disable-next-line @typescript-eslint/no-var-requires
  const Decoder = require('kafkajs/src/protocol/decoder');
  // eslint-disable-next-line @typescript-eslint/no-var-requires
  const decode = require('kafkajs/src/protocol/recordBatch/record/v0/decoder');

  it.each(['1', '9007199254740993', '9223372036854775807'])('%s → exact ASCII bytes on the wire, one header', async (generation) => {
    const producer = new KafkaProducerService();
    const send = jest.fn().mockResolvedValue(undefined);
    (producer as unknown as { producer: { send: jest.Mock } }).producer = { send } as never;

    await producer.publish({
      topic: 't', key: 'k', value: { a: 1 },
      headers: { schema_version: '1', event_id: 'e', [RAW_EVENT_TYPE_FENCE_HEADER]: generation },
    });

    const message = send.mock.calls[0][0].messages[0];
    expect(message.headers[RAW_EVENT_TYPE_FENCE_HEADER]).toBe(generation);

    const decoder = new Decoder(Record({ key: message.key, value: message.value, headers: message.headers }).buffer);
    decoder.readVarInt();
    const onWire = decode(decoder, { firstOffset: '0', firstTimestamp: '0', magicByte: 2 }).headers;
    expect(Object.keys(onWire).filter((k) => k === RAW_EVENT_TYPE_FENCE_HEADER)).toHaveLength(1);
    expect(Buffer.isBuffer(onWire[RAW_EVENT_TYPE_FENCE_HEADER])).toBe(true);
    expect((onWire[RAW_EVENT_TYPE_FENCE_HEADER] as Buffer).equals(Buffer.from(generation, 'ascii'))).toBe(true);
  });
});

// ── Permanent source guards ─────────────────────────────────────────────────────────────────────────

const SRC = join(__dirname, '..');
const productionFiles = (function walk(dir: string): string[] {
  return readdirSync(dir).flatMap((n) => {
    const p = join(dir, n);
    return statSync(p).isDirectory() ? walk(p) : n.endsWith('.ts') && !n.endsWith('.spec.ts') ? [p] : [];
  });
})(SRC);
const rel = (p: string) => relative(SRC, p).split(sep).join('/');
const read = (name: string) => readFileSync(join(SRC, name), 'utf8');
const code = (text: string) => text.replace(/\/\*[\s\S]*?\*\//g, ' ').replace(/\/\/[^\n]*/g, ' ');

describe('permanent guards — H1c-F4', () => {
  it('409 on POST /v1/events is reserved for the fence refusal: nothing else in ingest produces a 409', () => {
    const producers = productionFiles.filter((f) =>
      /ConflictException|HttpStatus\.CONFLICT|\b409\b/.test(code(readFileSync(f, 'utf8'))));
    expect(producers.map(rel)).toEqual(['events/event-type-fence.ts']);
  });

  it('never converts a generation through a JavaScript number', () => {
    const fence = code(read('events/event-type-fence.ts'));
    expect(fence).not.toMatch(/\bNumber\(|parseInt|parseFloat|\bMath\.|[^\w.]\+\s*(value|generation|requested)/);
    const lookup = code(read('auth/pg-connector-binding-lookup.ts'));
    expect(lookup).toContain('event_type_fence_generation::text AS event_type_fence_generation');
    expect(lookup).not.toMatch(/Number\(row\.event_type_fence_generation|parseInt/);
  });

  it('reads the current generation in the ONE binding statement, per event: no second query, no cache, no history', () => {
    const lookup = code(read('auth/pg-connector-binding-lookup.ts'));
    expect(lookup.match(/FROM connectors/g)).toHaveLength(1);
    for (const f of productionFiles) {
      const text = code(readFileSync(f, 'utf8'));
      expect(text).not.toMatch(/connector_event_type_declaration_generations/);
      if (/event_type_fence_generation|eventTypeFenceGeneration/.test(text)) {
        expect(text).not.toMatch(/new Map\(|\bcache\b|LRU|memoi[sz]e|setTimeout\(/i);
      }
    }
    const fenceReaders = productionFiles.filter((f) => /event_type_fence_generation\s+FROM|SELECT[^'"]*event_type_fence/i.test(readFileSync(f, 'utf8')));
    expect(fenceReaders.map(rel)).toEqual(['auth/pg-connector-binding-lookup.ts']);
  });

  it('checks the fence only after a successful binding, and publishes only a VERIFIED fence', () => {
    const controller = code(read('events/events.controller.ts'));
    const bindAt = controller.indexOf('this.binder.bind(');
    const refuseAt = controller.indexOf('throw bindingRefusal(');
    const fenceAt = controller.indexOf('verifyEventTypeFence(req.rawHeaders, bound.binding.eventTypeFenceGeneration)');
    const ingestAt = controller.indexOf('this.eventsService.ingest(bound.binding, dto, requestId, fence.fence)');
    expect(bindAt).toBeGreaterThan(0);
    expect(refuseAt).toBeGreaterThan(bindAt);
    expect(fenceAt).toBeGreaterThan(refuseAt);
    expect(ingestAt).toBeGreaterThan(fenceAt);
    expect(controller).not.toMatch(/req\.headers\[['"]x-orqentra-event-type-fence['"]\]/i);

    const service = code(read('events/events.service.ts'));
    expect(service).toContain('fence: VerifiedEventTypeFence,');
    expect(service).toContain('[RAW_EVENT_TYPE_FENCE_HEADER]: fence.generation,');
    expect(service.match(/RAW_EVENT_TYPE_FENCE_HEADER\]/g)).toHaveLength(1);
    expect(service).not.toMatch(/dto\.[a-z_]*fence|payload[^\n]*fence/i);
  });

  it('never logs a generation: the only fence log is a closed category', () => {
    for (const f of productionFiles) {
      for (const call of code(readFileSync(f, 'utf8')).match(/logger\.\w+\([^;]*\);/gs) ?? []) {
        expect(call).not.toMatch(/eventTypeFenceGeneration|fence\.generation|\.generation\b|rawHeaders/);
      }
    }
  });
});
