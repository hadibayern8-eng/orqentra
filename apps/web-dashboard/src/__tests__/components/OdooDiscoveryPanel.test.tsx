import { describe, it, expect, vi } from 'vitest';
import { render, screen, within } from '@testing-library/react';
import { FluentProvider, createLightTheme } from '@fluentui/react-components';
import {
  OdooDiscoveryPanel, groupDiscoveredEntities,
} from '@/components/OdooDiscoveryPanel';
import type {
  ConnectorDiscoveredEntity, ConnectorDiscoverySnapshot, OdooDiscoveryDetail,
} from '@/types/connectorRead';

/**
 * THE DISCOVERY PANEL AFTER THE C+1-D CUTOVER.
 *
 * The panel used to consume one giant OdooDiscoverySnapshot carrying a nested
 * `sync_plan.domains[].models[]` tree, a `recommended_next_syncs` list and four Odoo metadata
 * fields. It now consumes two real contracts instead:
 *
 *   ConnectorDiscoverySnapshot  — generic: status, error, discovered_at, flat entities[]
 *   OdooDiscoveryDetail         — Odoo-only: odoo_version, api_mode, timezone, date_format
 *
 * Everything the old nested tree supplied is DERIVED from the flat entity list. These tests pin
 * those derivations, so nobody has to reconstruct a fake backend DTO to keep the panel rendering.
 */

const theme = createLightTheme({
  10: '#fff', 20: '#fff', 30: '#fff', 40: '#fff', 50: '#fff',
  60: '#fff', 70: '#fff', 80: '#3478F6', 90: '#fff', 100: '#fff',
  110: '#fff', 120: '#fff', 130: '#fff', 140: '#fff', 150: '#fff', 160: '#fff',
});

function entity(over: Partial<ConnectorDiscoveredEntity> = {}): ConnectorDiscoveredEntity {
  return {
    name: 'sale.order',
    group: 'sales',
    field_count: 3,
    available: true,
    accessible: true,
    recommended_for_sync: true,
    warnings: [],
    access_error: null,
    ...over,
  };
}

function snapshot(entities: ConnectorDiscoveredEntity[]): ConnectorDiscoverySnapshot {
  return {
    connector_id: 'aaaaaaaa-0000-4000-8000-00000000000a',
    organization_id: '00000000-0000-0000-0000-000000000001',
    status: 'success',
    error: null,
    discovered_at: '2026-09-01T10:00:00Z',
    entities,
  };
}

const detail: OdooDiscoveryDetail = {
  odoo_version: '17.0', api_mode: 'xmlrpc', timezone: 'UTC', date_format: '%Y-%m-%d',
};

function renderPanel(
  snap: ConnectorDiscoverySnapshot | null,
  det: OdooDiscoveryDetail | null = detail,
) {
  return render(
    <FluentProvider theme={theme}>
      <OdooDiscoveryPanel
        snapshot={snap}
        detail={det}
        loading={false}
        error={null}
        onRunDiscovery={vi.fn()}
      />
    </FluentProvider>,
  );
}

// ── The pure grouping helper ────────────────────────────────────────────────

describe('groupDiscoveredEntities', () => {
  it('groups by entity.group and keeps every member', () => {
    const groups = groupDiscoveredEntities([
      entity({ name: 'sale.order', group: 'sales' }),
      entity({ name: 'account.move', group: 'finance' }),
      entity({ name: 'res.partner', group: 'sales' }),
    ]);

    expect(groups.map(g => g.group)).toEqual(['sales', 'finance']);
    expect(groups[0].entities.map(e => e.name)).toEqual(['sale.order', 'res.partner']);
    expect(groups[1].entities.map(e => e.name)).toEqual(['account.move']);
  });

  it('preserves first-appearance order, reproducing the legacy domain order', () => {
    // The backend emits domains sorted by key with each domain's models consecutively, so grouping
    // in arrival order yields the same sequence the nested tree did — no client-side sort needed.
    const groups = groupDiscoveredEntities([
      entity({ name: 'a', group: 'zulu' }),
      entity({ name: 'b', group: 'alpha' }),
      entity({ name: 'c', group: 'zulu' }),
    ]);

    expect(groups.map(g => g.group)).toEqual(['zulu', 'alpha']);
  });

  it('reports "available" when EVERY member is accessible', () => {
    const groups = groupDiscoveredEntities([
      entity({ name: 'a', accessible: true }),
      entity({ name: 'b', accessible: true }),
    ]);
    expect(groups[0].status).toBe('available');
  });

  it('reports "partial" when SOME members are accessible', () => {
    const groups = groupDiscoveredEntities([
      entity({ name: 'a', accessible: true }),
      entity({ name: 'b', accessible: false }),
    ]);
    expect(groups[0].status).toBe('partial');
  });

  it('reports "unavailable" when NO member is accessible', () => {
    const groups = groupDiscoveredEntities([
      entity({ name: 'a', accessible: false }),
      entity({ name: 'b', accessible: false }),
    ]);
    expect(groups[0].status).toBe('unavailable');
  });

  it('retains a group whose every model is unavailable rather than dropping it', () => {
    // The legacy tree listed a not-installed domain with status "unavailable"; the generic
    // projection still emits those entities, so the group must survive.
    const groups = groupDiscoveredEntities([
      entity({ name: 'mrp.production', group: 'manufacturing', available: false, accessible: false }),
    ]);

    expect(groups).toHaveLength(1);
    expect(groups[0].group).toBe('manufacturing');
    expect(groups[0].status).toBe('unavailable');
  });

  it('returns an empty array for no entities', () => {
    expect(groupDiscoveredEntities([])).toEqual([]);
  });

  it('collects a null group under one key instead of throwing', () => {
    const groups = groupDiscoveredEntities([entity({ name: 'x', group: null })]);
    expect(groups).toHaveLength(1);
    expect(groups[0].entities.map(e => e.name)).toEqual(['x']);
  });
});

// ── Rendering ───────────────────────────────────────────────────────────────

describe('OdooDiscoveryPanel rendering', () => {
  it('renders one block per group, labelled and badged', () => {
    renderPanel(snapshot([
      entity({ name: 'sale.order', group: 'sales' }),
      entity({ name: 'account.move', group: 'finance', accessible: false }),
    ]));

    expect(screen.getByTestId('domain-sales')).toBeInTheDocument();
    expect(screen.getByTestId('domain-finance')).toBeInTheDocument();
    expect(screen.getByText('Sales')).toBeInTheDocument();
    expect(screen.getByText('Finance')).toBeInTheDocument();
    expect(screen.getByText('Available')).toBeInTheDocument();
    expect(screen.getByText('Not installed')).toBeInTheDocument();
  });

  it('renders a partial group badge', () => {
    renderPanel(snapshot([
      entity({ name: 'a', group: 'sales', accessible: true }),
      entity({ name: 'b', group: 'sales', accessible: false }),
    ]));
    expect(screen.getByText('Partial')).toBeInTheDocument();
  });

  it('renders each entity name', () => {
    renderPanel(snapshot([
      entity({ name: 'sale.order' }),
      entity({ name: 'res.partner' }),
    ]));
    // Scoped to the group block: a recommended entity's name also appears as a badge above, so an
    // unscoped query would be ambiguous rather than wrong.
    const sales = within(screen.getByTestId('domain-sales'));
    expect(sales.getByText('sale.order')).toBeInTheDocument();
    expect(sales.getByText('res.partner')).toBeInTheDocument();
  });

  it('derives recommended badges from recommended_for_sync', () => {
    renderPanel(snapshot([
      entity({ name: 'sale.order', recommended_for_sync: true }),
      entity({ name: 'ignored.model', recommended_for_sync: false }),
    ]));

    const recommended = screen.getByTestId('recommended-syncs');
    expect(recommended).toHaveTextContent('sale.order');
    expect(recommended).not.toHaveTextContent('ignored.model');
  });

  it('hides the recommended section when nothing is recommended', () => {
    renderPanel(snapshot([entity({ recommended_for_sync: false })]));
    expect(screen.queryByTestId('recommended-syncs')).not.toBeInTheDocument();
  });

  it('exposes warnings as the row tooltip', () => {
    renderPanel(snapshot([
      entity({ name: 'sale.order', warnings: ['Missing recommended fields: x_note'] }),
    ]));
    expect(screen.getByTitle('Missing recommended fields: x_note')).toBeInTheDocument();
  });

  it('prefers access_error over warnings in the row tooltip', () => {
    renderPanel(snapshot([
      entity({
        name: 'res.partner',
        accessible: false,
        warnings: ['some warning'],
        access_error: 'insufficient Odoo group permissions',
      }),
    ]));
    expect(screen.getByTitle('insufficient Odoo group permissions')).toBeInTheDocument();
  });

  it('renders status, discovered_at and the success banner', () => {
    renderPanel(snapshot([entity()]));
    expect(screen.getByTestId('discovery-status-banner'))
      .toHaveTextContent('Discovery completed successfully');
    expect(screen.getByText(/Discovered/)).toBeInTheDocument();
  });

  it('surfaces a failed status with its error text', () => {
    renderPanel({ ...snapshot([entity()]), status: 'failed', error: 'connection refused' });
    expect(screen.getByTestId('discovery-status-banner'))
      .toHaveTextContent('Discovery failed: connection refused');
  });
});

// ── Odoo detail, independently nullable ─────────────────────────────────────

describe('Odoo detail metadata', () => {
  it('renders exactly the four detail fields', () => {
    renderPanel(snapshot([entity()]), detail);

    const meta = screen.getByTestId('discovery-meta');
    expect(meta).toHaveTextContent('17.0');
    expect(meta).toHaveTextContent('xmlrpc');
    expect(meta).toHaveTextContent('UTC');
    expect(meta).toHaveTextContent('%Y-%m-%d');
  });

  it('falls back to an em dash for every field when detail is null', () => {
    // A detail read that 404d or failed must NOT blank a discovery result that arrived.
    renderPanel(snapshot([entity({ name: 'sale.order' })]), null);

    expect(within(screen.getByTestId('domain-sales')).getByText('sale.order')).toBeInTheDocument();
    expect(screen.getByTestId('discovery-meta').textContent).toContain('—');
    expect(screen.getByTestId('discovery-meta').textContent).not.toContain('17.0');
  });

  it('falls back per field when a single detail value is null', () => {
    renderPanel(snapshot([entity()]), { ...detail, timezone: null });

    const meta = screen.getByTestId('discovery-meta');
    expect(meta).toHaveTextContent('17.0');
    expect(meta.textContent).toContain('—');
  });

  it('renders the full entity breakdown with no detail at all', () => {
    renderPanel(snapshot([
      entity({ name: 'sale.order', group: 'sales' }),
      entity({ name: 'account.move', group: 'finance' }),
    ]), null);

    expect(screen.getByTestId('domain-sales')).toBeInTheDocument();
    expect(screen.getByTestId('domain-finance')).toBeInTheDocument();
    expect(screen.getByTestId('recommended-syncs')).toBeInTheDocument();
  });
});

// ── No snapshot ─────────────────────────────────────────────────────────────

describe('no persisted snapshot', () => {
  it('keeps the existing empty state and its Run Discovery action', () => {
    renderPanel(null, null);

    expect(screen.getByText(/No discovery snapshot found/)).toBeInTheDocument();
    expect(screen.getByTestId('run-discovery-inline-link')).toBeInTheDocument();
    // No synthetic "never run" status is invented for the absent case.
    expect(screen.queryByTestId('discovery-status-banner')).not.toBeInTheDocument();
    expect(screen.queryByTestId('discovery-meta')).not.toBeInTheDocument();
  });

  it('renders nothing group-shaped when there are no entities', () => {
    renderPanel(snapshot([]), detail);
    expect(screen.queryByTestId('recommended-syncs')).not.toBeInTheDocument();
    expect(screen.queryByText('Model Availability')).not.toBeInTheDocument();
  });
});
