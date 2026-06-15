import 'reflect-metadata';
import { validate } from 'class-validator';
import { plainToInstance } from 'class-transformer';
import { IngestEventDto } from './ingest-event.dto';

function buildValid(overrides: Partial<Record<string, unknown>> = {}): object {
  return {
    organization_id: 'org-abc123',
    connector_id: 'conn-xyz789',
    event_time: '2026-01-15T10:30:00.000Z',
    source_category: 'erp',
    source_system: 'scada',
    source_raw: 'machine_3_sensor',
    payload: { metric: 'vibration', value: 87 },
    ...overrides,
  };
}

async function getErrors(raw: object) {
  const dto = plainToInstance(IngestEventDto, raw);
  return validate(dto);
}

describe('IngestEventDto validation', () => {
  describe('organization_id', () => {
    it('is required — rejects when missing', async () => {
      const { organization_id: _omit, ...rest } = buildValid() as any;
      const errors = await getErrors(rest);
      const field = errors.find((e) => e.property === 'organization_id');
      expect(field).toBeDefined();
    });

    it('is required — rejects when empty string', async () => {
      const errors = await getErrors(buildValid({ organization_id: '' }));
      const field = errors.find((e) => e.property === 'organization_id');
      expect(field).toBeDefined();
    });

    it('accepts a valid non-empty string', async () => {
      const errors = await getErrors(buildValid({ organization_id: 'org-1' }));
      expect(errors.find((e) => e.property === 'organization_id')).toBeUndefined();
    });
  });

  describe('connector_id', () => {
    it('is required — rejects when missing', async () => {
      const { connector_id: _omit, ...rest } = buildValid() as any;
      const errors = await getErrors(rest);
      const field = errors.find((e) => e.property === 'connector_id');
      expect(field).toBeDefined();
    });

    it('is required — rejects when empty string', async () => {
      const errors = await getErrors(buildValid({ connector_id: '' }));
      const field = errors.find((e) => e.property === 'connector_id');
      expect(field).toBeDefined();
    });

    it('accepts a valid non-empty string', async () => {
      const errors = await getErrors(buildValid({ connector_id: 'conn-1' }));
      expect(errors.find((e) => e.property === 'connector_id')).toBeUndefined();
    });
  });

  describe('source_category', () => {
    it('rejects an unknown category', async () => {
      const errors = await getErrors(buildValid({ source_category: 'unknown' }));
      expect(errors.find((e) => e.property === 'source_category')).toBeDefined();
    });

    it('rejects an empty string', async () => {
      const errors = await getErrors(buildValid({ source_category: '' }));
      expect(errors.find((e) => e.property === 'source_category')).toBeDefined();
    });

    it('accepts "erp"', async () => {
      const errors = await getErrors(buildValid({ source_category: 'erp' }));
      expect(errors.find((e) => e.property === 'source_category')).toBeUndefined();
    });

    it('accepts "collaboration"', async () => {
      const errors = await getErrors(buildValid({ source_category: 'collaboration' }));
      expect(errors.find((e) => e.property === 'source_category')).toBeUndefined();
    });

    it('accepts "security"', async () => {
      const errors = await getErrors(buildValid({ source_category: 'security' }));
      expect(errors.find((e) => e.property === 'source_category')).toBeUndefined();
    });

    it('accepts "infrastructure"', async () => {
      const errors = await getErrors(buildValid({ source_category: 'infrastructure' }));
      expect(errors.find((e) => e.property === 'source_category')).toBeUndefined();
    });

    it('accepts "industrial"', async () => {
      const errors = await getErrors(buildValid({ source_category: 'industrial' }));
      expect(errors.find((e) => e.property === 'source_category')).toBeUndefined();
    });
  });

  describe('event_time', () => {
    it('rejects a non-ISO8601 string', async () => {
      const errors = await getErrors(buildValid({ event_time: 'not-a-date' }));
      expect(errors.find((e) => e.property === 'event_time')).toBeDefined();
    });

    it('accepts a valid ISO8601 timestamp', async () => {
      const errors = await getErrors(buildValid({ event_time: '2026-06-01T00:00:00Z' }));
      expect(errors.find((e) => e.property === 'event_time')).toBeUndefined();
    });
  });

  describe('payload', () => {
    it('rejects a non-object payload', async () => {
      const errors = await getErrors(buildValid({ payload: 'not-an-object' }));
      expect(errors.find((e) => e.property === 'payload')).toBeDefined();
    });

    it('accepts an object payload', async () => {
      const errors = await getErrors(buildValid({ payload: { x: 1 } }));
      expect(errors.find((e) => e.property === 'payload')).toBeUndefined();
    });
  });

  it('passes with all required fields present', async () => {
    const errors = await getErrors(buildValid());
    expect(errors).toHaveLength(0);
  });

  it('passes with optional fields included', async () => {
    const errors = await getErrors(
      buildValid({
        department: 'production',
        location: 'line_2',
        correlation_id: 'a1b2c3d4-e5f6-7890-abcd-ef1234567890',
      }),
    );
    expect(errors).toHaveLength(0);
  });
});
