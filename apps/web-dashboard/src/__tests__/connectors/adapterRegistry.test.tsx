import { describe, it, expect, vi } from 'vitest';
import { render, screen } from '@testing-library/react';
import { MemoryRouter } from 'react-router-dom';
import { FluentProvider, createLightTheme } from '@fluentui/react-components';

import {
  resolveAdapterComponents,
  resolveActionRow,
  type AdapterActionRowProps,
  type ConnectorAdapterRegistry,
} from '@/connectors/adapterRegistry';
import { CONNECTOR_ADAPTERS } from '@/connectors/connectorAdapters';
import { OdooActionRow } from '@/components/OdooActionRow';
import { GenericConnectorActionRow } from '@/components/GenericConnectorActionRow';
import type { Connector } from '@/types/connector';

/**
 * The adapter-component registry.
 *
 * The property under test is not "does Odoo render". It is that a value the SERVER controls -
 * `source_system` - can select from a compile-time table and can do nothing else: it cannot
 * introduce a component, and it cannot fall through to another adapter's UI.
 */

const theme = createLightTheme({
  10: '#061724', 20: '#082338', 30: '#0A2E4A', 40: '#0C3B5E', 50: '#0E4775', 60: '#0F548C',
  70: '#115EA3', 80: '#0F6CBD', 90: '#2886DE', 100: '#479EF5', 110: '#62ABF5', 120: '#77B7F7',
  130: '#96C6FA', 140: '#B4D6FA', 150: '#CFE4FA', 160: '#EBF3FC',
});

function connector(overrides: Partial<Connector> = {}): Connector {
  return {
    connector_id: '11111111-1111-1111-1111-111111111111',
    source_system: 'odoo',
    connector_type: 'erp',
    version: '17.0',
    health: {
      health_status: 'healthy',
      last_successful_sync_at: null,
      events_ingested_today: 0,
      records_fetched_today: 0,
      duplicates_skipped_today: 0,
    },
    ...overrides,
  } as Connector;
}

describe('resolveAdapterComponents', () => {
  const Fake = (_: AdapterActionRowProps) => <div data-testid="fake-adapter" />;
  const registry: ConnectorAdapterRegistry = Object.freeze({
    odoo: Object.freeze({ actionRow: Fake }),
  });

  it('resolves a registered adapter', () => {
    expect(resolveAdapterComponents(registry, 'odoo').actionRow).toBe(Fake);
  });

  // DETECTOR A — an unknown adapter must not inherit Odoo's UI.
  it('returns nothing for an unregistered adapter, never a default', () => {
    for (const s of ['sap', 'wincc', 'slack', 'ODOO', 'odoo ', '']) {
      expect(resolveAdapterComponents(registry, s).actionRow).toBeUndefined();
    }
  });

  it('returns nothing for a missing or non-string source system', () => {
    expect(resolveAdapterComponents(registry, null).actionRow).toBeUndefined();
    expect(resolveAdapterComponents(registry, undefined).actionRow).toBeUndefined();
    expect(resolveAdapterComponents(registry, 42 as unknown as string).actionRow).toBeUndefined();
  });

  // DETECTOR B — the registry must not be reachable through values the server controls.
  it('does not resolve inherited Object.prototype members as adapters', () => {
    // A server returning source_system: "constructor" would otherwise get a function back and
    // React would be asked to render Object itself.
    for (const s of ['constructor', 'toString', '__proto__', 'hasOwnProperty', 'valueOf']) {
      expect(resolveAdapterComponents(registry, s).actionRow).toBeUndefined();
    }
  });

  it('treats a server-supplied module path as an ordinary miss', () => {
    for (const s of ['../../evil', '/etc/passwd', 'http://evil.test/x.js', '@/components/OdooActionRow']) {
      expect(resolveAdapterComponents(registry, s).actionRow).toBeUndefined();
    }
  });

  it('never mutates the registry it was given', () => {
    const before = JSON.stringify(Object.keys(registry));
    resolveAdapterComponents(registry, 'sap');
    resolveAdapterComponents(registry, 'constructor');
    expect(JSON.stringify(Object.keys(registry))).toBe(before);
  });
});

describe('the shipped registry', () => {
  it('registers Odoo against the real Odoo action row', () => {
    expect(CONNECTOR_ADAPTERS.odoo?.actionRow).toBe(OdooActionRow);
  });

  it('registers nothing else, so no adapter is silently shared', () => {
    expect(Object.keys(CONNECTOR_ADAPTERS)).toEqual(['odoo']);
  });

  it('is frozen, so nothing can register an adapter at runtime', () => {
    // Runtime registration is what would let any imported module - or anything that could get a
    // reference to this object - introduce UI for an adapter after review.
    expect(Object.isFrozen(CONNECTOR_ADAPTERS)).toBe(true);
    expect(() => {
      (CONNECTOR_ADAPTERS as Record<string, unknown>)['sap'] = { actionRow: () => null };
    }).toThrow();
    expect(CONNECTOR_ADAPTERS['sap']).toBeUndefined();
  });
});

describe('adapter slots receive the exact connector instance', () => {
  // DETECTOR C — a component that lost connector identity would act on whichever instance it
  // happened to resolve, which is the whole failure mode multi-instance support exists to prevent.
  function renderWithRegistry(c: Connector, seen: string[]) {
    const Capture = (props: AdapterActionRowProps) => {
      seen.push(props.c.connector_id);
      return <div data-testid={`adapter-${props.c.connector_id}`} />;
    };
    const registry: ConnectorAdapterRegistry = Object.freeze({
      odoo: Object.freeze({ actionRow: Capture }),
    });
    const { actionRow: Row } = resolveAdapterComponents(registry, c.source_system);
    return (
      <FluentProvider theme={theme}>
        <MemoryRouter>
          {Row && <Row c={c} onRefresh={vi.fn()} onLatestSync={vi.fn()} />}
        </MemoryRouter>
      </FluentProvider>
    );
  }

  it('passes the connector id through to the adapter component', () => {
    const seen: string[] = [];
    const c = connector({ connector_id: 'aaaaaaaa-0000-0000-0000-00000000000a' });
    render(renderWithRegistry(c, seen));
    expect(seen).toEqual(['aaaaaaaa-0000-0000-0000-00000000000a']);
  });

  it('keeps two same-source instances independent', () => {
    // Two Odoo connectors in ONE tenant. Each adapter row must be told which one it is; nothing
    // may resolve a target from source_system, which is identical for both.
    const seen: string[] = [];
    const a = connector({ connector_id: 'aaaaaaaa-0000-0000-0000-00000000000a' });
    const b = connector({ connector_id: 'bbbbbbbb-0000-0000-0000-00000000000b' });

    render(
      <>
        {renderWithRegistry(a, seen)}
        {renderWithRegistry(b, seen)}
      </>,
    );

    expect(seen).toEqual([
      'aaaaaaaa-0000-0000-0000-00000000000a',
      'bbbbbbbb-0000-0000-0000-00000000000b',
    ]);
    expect(screen.getByTestId('adapter-aaaaaaaa-0000-0000-0000-00000000000a')).toBeInTheDocument();
    expect(screen.getByTestId('adapter-bbbbbbbb-0000-0000-0000-00000000000b')).toBeInTheDocument();
  });

  it('renders no adapter row at all for an unregistered source system', () => {
    const seen: string[] = [];
    const c = connector({ source_system: 'sap', connector_id: 'cccccccc-0000-0000-0000-00000000000c' });
    const { container } = render(renderWithRegistry(c, seen));

    expect(seen).toEqual([]);
    // No crash, no blank-page throw, and above all no Odoo markup.
    expect(container.innerHTML).not.toMatch(/odoo/i);
  });
});

// ── AF-4: the generic capability-driven fallback ──────────────────────────────

describe('resolveActionRow (AF-4)', () => {
  const Fake = (_: AdapterActionRowProps) => <div data-testid="fake-adapter" />;
  const Fallback = (_: AdapterActionRowProps) => <div data-testid="fallback" />;
  const registry: ConnectorAdapterRegistry = Object.freeze({ odoo: Object.freeze({ actionRow: Fake }) });

  it('a registered adapter keeps its own row', () => {
    expect(resolveActionRow(registry, 'odoo', Fallback)).toBe(Fake);
  });

  it('anything unregistered gets the supplied fallback — including prototype keys and junk', () => {
    for (const s of ['dynamics365_business_central', 'sap', 'ODOO', '', 'constructor', 'toString', '__proto__', '../../evil', null, undefined]) {
      expect(resolveActionRow(registry, s, Fallback), String(s)).toBe(Fallback);
    }
  });

  it('the real registry keeps Odoo on OdooActionRow and sends Business Central to the generic row', () => {
    expect(resolveActionRow(CONNECTOR_ADAPTERS, 'odoo', GenericConnectorActionRow)).toBe(OdooActionRow);
    expect(resolveActionRow(CONNECTOR_ADAPTERS, 'dynamics365_business_central', GenericConnectorActionRow))
      .toBe(GenericConnectorActionRow);
  });

  it('the generic row is never itself registered under a source system', () => {
    for (const entry of Object.values(CONNECTOR_ADAPTERS)) {
      expect(entry.actionRow).not.toBe(GenericConnectorActionRow);
    }
    expect(Object.keys(CONNECTOR_ADAPTERS)).toEqual(['odoo']);
  });
});
