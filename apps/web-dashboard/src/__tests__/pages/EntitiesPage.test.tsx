import { describe, it, expect, vi, beforeEach } from 'vitest';
import type { ReactNode } from 'react';
import { act, render, screen, waitFor, within, fireEvent } from '@testing-library/react';
import { MemoryRouter } from 'react-router-dom';
import { FluentProvider, webLightTheme } from '@fluentui/react-components';
import { EntitiesPage } from '@/pages/EntitiesPage';
import * as AuthModule from '@/context/AuthContext';
import * as api from '@/services/entitiesApi';
import { EntityApiError } from '@/services/entitiesApi';
import type { EntityPage, MergeProposal } from '@/types/entity';
import { SENTINEL, deferred, detail, entId, listItem, propId, proposal, summary } from '../entities/entityFixtures';

/**
 * S13-7 — the Entities page against a mocked S13-6 client.
 *
 * UX TESTS, NOT SECURITY TESTS: the API's EntityRead / EntityManage policies are the authority. These prove the
 * dashboard offers exactly what the server allows, keeps the merge direction (target survives), never finalizes a
 * decision before the server confirms it, and never renders an internal field.
 */

vi.mock('@/services/entitiesApi', async importOriginal => ({
  ...(await importOriginal<typeof api>()),
  listEntities: vi.fn(),
  getEntity: vi.fn(),
  listEntityProposals: vi.fn(),
  approveEntityProposal: vi.fn(),
  rejectEntityProposal: vi.fn(),
}));

vi.mock('@/context/OrganizationContext', () => ({
  // A fresh object per render, as a careless provider might produce: the hooks must key on the id, not identity.
  useOrganization: () => ({
    organization: { id: 'org-test', name: 'Test Org', slug: 'test', timezone: 'UTC', region: 'test' },
    loading: false,
    error: null,
    refresh: () => {},
  }),
  OrganizationProvider: ({ children }: { children: ReactNode }) => children,
}));

vi.mock('@/context/AuthContext', async importOriginal => ({
  ...(await importOriginal<typeof AuthModule>()),
  useAuth: vi.fn(),
}));

const listEntities = vi.mocked(api.listEntities);
const getEntity = vi.mocked(api.getEntity);
const listProposals = vi.mocked(api.listEntityProposals);
const approve = vi.mocked(api.approveEntityProposal);
const reject = vi.mocked(api.rejectEntityProposal);

function asRole(role: string) {
  vi.mocked(AuthModule.useAuth).mockReturnValue({
    status: 'authenticated',
    user: { userId: 'u1', organizationId: 'org-test', role, platformRole: null },
  } as unknown as ReturnType<typeof AuthModule.useAuth>);
}

function page<T>(items: T[], nextCursor: string | null = null): EntityPage<T> {
  return { items, nextCursor };
}

const NW_TRADERS = summary(1, 'Northwind Traders');
const NW_TRADING = summary(2, 'Northwind Trading', { source_systems: ['dynamics365_business_central'], alias_count: 3 });
const AD_EAST = summary(6, 'Adatum East');
const AD_EASTERN = summary(7, 'Adatum Eastern');
// SOURCE Northwind Trading → TARGET Northwind Traders. Alphabetical order would put the target first; the UI must not.
const P1 = proposal(1, NW_TRADING, NW_TRADERS);
const P2 = proposal(2, AD_EASTERN, AD_EAST, { origin: 'evidence_change', confidence_score: 0.81 });

function proposalsBy(map: Partial<Record<string, MergeProposal[]>>) {
  listProposals.mockImplementation(async status => page(map[status] ?? []));
}

function renderPage() {
  return render(
    <FluentProvider theme={webLightTheme}>
      <MemoryRouter>
        <EntitiesPage />
      </MemoryRouter>
    </FluentProvider>,
  );
}

async function openReview() {
  fireEvent.click(screen.getByRole('tab', { name: 'Merge review' }));
  await waitFor(() => expect(screen.queryByTestId('proposal-list-loading')).toBeNull());
}

const cardOf = (id: string) => document.querySelector(`[data-testid="proposal-card"][data-proposal-id="${id}"]`) as HTMLElement | null;

beforeEach(() => {
  vi.clearAllMocks();
  asRole('admin');
  listEntities.mockResolvedValue(page([
    listItem(1, 'Northwind Traders'),
    listItem(2, 'Northwind Trading', { source_systems: ['dynamics365_business_central', 'odoo'] }),
  ]));
  proposalsBy({ pending: [P1, P2] });
  getEntity.mockResolvedValue(detail(1, 'Northwind Traders'));
});

// ── role gating ─────────────────────────────────────────────────────────────────────────────────────────────────

describe('S13-7 roles', () => {
  it.each(['manager', 'executive', 'employee', 'unknown'])('%s gets no functional entity surface and no request', async role => {
    asRole(role);
    renderPage();
    expect(screen.getByTestId('entities-no-access')).toBeInTheDocument();
    expect(screen.queryByRole('tab', { name: 'Merge review' })).toBeNull();
    expect(screen.queryByTestId('entity-table')).toBeNull();
    await new Promise(r => setTimeout(r, 20));
    expect(listEntities).not.toHaveBeenCalled();
    expect(listProposals).not.toHaveBeenCalled();
  });

  it('analyst reads the list and the queue, with no approve / reject controls', async () => {
    asRole('analyst');
    renderPage();
    expect(await screen.findAllByTestId('entity-row')).toHaveLength(2);
    await openReview();
    expect(screen.getAllByTestId('proposal-card')).toHaveLength(2);
    expect(screen.queryByTestId('proposal-approve')).toBeNull();
    expect(screen.queryByTestId('proposal-reject')).toBeNull();
    expect(screen.queryByRole('button', { name: /approve|reject/i })).toBeNull();
  });

  it('admin gets Approve and Reject on every pending proposal', async () => {
    renderPage();
    await openReview();
    expect(screen.getAllByTestId('proposal-approve')).toHaveLength(2);
    expect(screen.getAllByTestId('proposal-reject')).toHaveLength(2);
  });
});

// ── entity list ─────────────────────────────────────────────────────────────────────────────────────────────────

describe('S13-7 entity list', () => {
  it('loads active entities by default with a fresh cursor and safe columns', async () => {
    renderPage();
    const rows = await screen.findAllByTestId('entity-row');
    expect(listEntities).toHaveBeenCalledWith({ type: undefined, status: 'active', q: undefined }, null);
    expect(rows).toHaveLength(2);
    const table = screen.getByTestId('entity-table');
    for (const h of ['Name', 'Type', 'Status', 'Aliases', 'Source systems', 'Created']) {
      expect(within(table).getByRole('columnheader', { name: h })).toBeInTheDocument();
    }
    expect(within(rows[1]).getByTestId('entity-sources')).toHaveTextContent('Dynamics365 Business Central, Odoo');
    expect(within(rows[0]).getByText('Active')).toBeInTheDocument();
    expect(screen.getByTestId('entity-count')).toHaveTextContent('2 entities');
  });

  it('type and status filters go to the server and restart at page one', async () => {
    renderPage();
    await screen.findAllByTestId('entity-row');
    fireEvent.change(screen.getByTestId('entity-type-filter'), { target: { value: 'equipment' } });
    await waitFor(() => expect(listEntities).toHaveBeenLastCalledWith({ type: 'equipment', status: 'active', q: undefined }, null));
    fireEvent.change(screen.getByTestId('entity-status-filter'), { target: { value: 'merged' } });
    await waitFor(() => expect(listEntities).toHaveBeenLastCalledWith({ type: 'equipment', status: 'merged', q: undefined }, null));
    // Exactly the frozen vocabulary.
    const options = Array.from((screen.getByTestId('entity-type-filter') as HTMLSelectElement).options).map(o => o.value);
    expect(options).toEqual(['', 'equipment', 'team', 'location', 'system', 'person', 'party', 'product']);
  });

  it('search sends q (debounced) and Clear filters resets every filter', async () => {
    renderPage();
    await screen.findAllByTestId('entity-row');
    fireEvent.change(screen.getByTestId('entity-search'), { target: { value: '  north ' } });
    await waitFor(() => expect(listEntities).toHaveBeenLastCalledWith({ type: undefined, status: 'active', q: 'north' }, null));
    fireEvent.click(screen.getByTestId('entity-clear-filters'));
    await waitFor(() => expect(listEntities).toHaveBeenLastCalledWith({ type: undefined, status: 'active', q: undefined }, null));
    expect(screen.queryByTestId('entity-clear-filters')).toBeNull();
  });

  it('Load more sends the opaque cursor verbatim, appends without duplicates and shows no total', async () => {
    listEntities
      .mockResolvedValueOnce(page([listItem(1, 'Alpha'), listItem(2, 'Bravo')], 'opaque-c1=='))
      .mockResolvedValueOnce(page([listItem(2, 'Bravo'), listItem(3, 'Charlie')], null));
    renderPage();
    expect(await screen.findAllByTestId('entity-row')).toHaveLength(2);
    expect(screen.getByTestId('entity-count')).toHaveTextContent('2 loaded · more entities are available');
    expect(screen.getByTestId('entity-count').textContent).not.toMatch(/\bof\b|total/i);
    fireEvent.click(screen.getByTestId('entity-load-more'));
    await waitFor(() => expect(screen.getAllByTestId('entity-row')).toHaveLength(3));
    expect(listEntities).toHaveBeenLastCalledWith({ type: undefined, status: 'active', q: undefined }, 'opaque-c1==');
    const ids = screen.getAllByTestId('entity-row').map(r => r.getAttribute('data-entity-id'));
    expect(ids).toEqual([entId(1), entId(2), entId(3)]);
    expect(screen.queryByTestId('entity-load-more')).toBeNull();
  });

  it('a filter change discards loaded pages and the old cursor', async () => {
    listEntities
      .mockResolvedValueOnce(page([listItem(1, 'Alpha')], 'opaque-c1'))
      .mockResolvedValueOnce(page([listItem(2, 'Bravo')], 'opaque-c2'))
      .mockResolvedValueOnce(page([listItem(9, 'Zulu')], null));
    renderPage();
    await screen.findAllByTestId('entity-row');
    fireEvent.click(screen.getByTestId('entity-load-more'));
    await waitFor(() => expect(screen.getAllByTestId('entity-row')).toHaveLength(2));
    fireEvent.change(screen.getByTestId('entity-type-filter'), { target: { value: 'team' } });
    await waitFor(() => expect(screen.getAllByTestId('entity-row')).toHaveLength(1));
    expect(listEntities).toHaveBeenLastCalledWith({ type: 'team', status: 'active', q: undefined }, null);
    expect(screen.getAllByTestId('entity-row')[0]).toHaveAttribute('data-entity-id', entId(9));
  });

  it('a late answer for a superseded query is dropped', async () => {
    const slow = deferred<EntityPage<ReturnType<typeof listItem>>>();
    listEntities.mockReturnValueOnce(slow.promise).mockResolvedValueOnce(page([listItem(5, 'Fresh')]));
    renderPage();
    fireEvent.change(screen.getByTestId('entity-type-filter'), { target: { value: 'team' } });
    await waitFor(() => expect(screen.getAllByTestId('entity-row')).toHaveLength(1));
    await act(async () => slow.resolve(page([listItem(4, 'Stale')])));
    expect(screen.getAllByTestId('entity-row').map(r => r.textContent)).toEqual([expect.stringContaining('Fresh')]);
  });

  it('empty registry and empty filter result are different states', async () => {
    listEntities.mockResolvedValue(page([]));
    renderPage();
    expect(await screen.findByText('No entities yet')).toBeInTheDocument();
    fireEvent.change(screen.getByTestId('entity-status-filter'), { target: { value: 'merged' } });
    expect(await screen.findByText('No matching entities')).toBeInTheDocument();
  });

  it('a list failure shows a safe message with the code only', async () => {
    listEntities.mockRejectedValue(new EntityApiError('Request failed: 500', 500, 'INTERNAL_ERROR'));
    renderPage();
    const alert = await screen.findByTestId('entity-list-error');
    expect(alert).toHaveTextContent('Entities could not be loaded. (INTERNAL_ERROR)');
    expect(screen.queryByTestId('entity-table')).toBeNull();
  });

  it('a Load more failure keeps the loaded rows', async () => {
    listEntities
      .mockResolvedValueOnce(page([listItem(1, 'Alpha')], 'c1'))
      .mockRejectedValueOnce(new TypeError('Failed to fetch'));
    renderPage();
    await screen.findAllByTestId('entity-row');
    fireEvent.click(screen.getByTestId('entity-load-more'));
    expect(await screen.findByTestId('entity-load-more-error')).toBeInTheDocument();
    expect(screen.getAllByTestId('entity-row')).toHaveLength(1);
  });
});

// ── detail ──────────────────────────────────────────────────────────────────────────────────────────────────────

describe('S13-7 entity detail', () => {
  it('opens from the row, renders aliases and never an internal field', async () => {
    renderPage();
    fireEvent.click((await screen.findAllByTestId('entity-open'))[0]);
    expect(await screen.findByTestId('entity-detail-name')).toHaveTextContent('Northwind Traders');
    expect(getEntity).toHaveBeenCalledWith(entId(1));
    const aliases = screen.getByTestId('entity-aliases');
    expect(within(aliases).getByText('res.partner')).toBeInTheDocument();
    expect(within(aliases).getByText('1-source-record')).toBeInTheDocument();
    expect(within(aliases).getByText('Created')).toBeInTheDocument();
    expect(screen.queryByTestId('entity-aliases-truncated')).toBeNull();
    const html = document.body.innerHTML;
    for (const s of Object.values(SENTINEL)) expect(html).not.toContain(s);
  });

  it('a truncated alias list says only a subset is shown', async () => {
    getEntity.mockResolvedValue(detail(1, 'Northwind Traders', { alias_count: 240, aliases_truncated: true }));
    renderPage();
    fireEvent.click((await screen.findAllByTestId('entity-open'))[0]);
    expect(await screen.findByTestId('entity-aliases-truncated')).toHaveTextContent('Showing the first 1 of 240 aliases');
  });

  it('a merged entity is shown as history with its survivor, and the survivor opens only on request', async () => {
    getEntity.mockImplementation(async id => id === entId(2)
      ? detail(2, 'Northwind Trading', { status: 'merged', merged_into_id: entId(1), merged_at: '2026-10-08T10:00:00Z' })
      : detail(1, 'Northwind Traders'));
    renderPage();
    fireEvent.click((await screen.findAllByTestId('entity-open'))[1]);
    expect(await screen.findByTestId('entity-merged-notice')).toHaveTextContent('Merged');
    expect(screen.getByTestId('entity-detail-name')).toHaveTextContent('Northwind Trading');
    expect(screen.getByTestId('entity-merged-into')).toHaveTextContent(entId(1));
    expect(getEntity).toHaveBeenCalledTimes(1);
    fireEvent.click(screen.getByTestId('entity-open-survivor'));
    await waitFor(() => expect(screen.getByTestId('entity-detail-name')).toHaveTextContent('Northwind Traders'));
    fireEvent.click(screen.getByTestId('entity-detail-back'));
    await waitFor(() => expect(screen.getByTestId('entity-detail-name')).toHaveTextContent('Northwind Trading'));
  });

  it('404 is one neutral not-available message', async () => {
    getEntity.mockRejectedValue(new EntityApiError('Request failed: 404', 404, 'ENTITY_NOT_FOUND'));
    renderPage();
    fireEvent.click((await screen.findAllByTestId('entity-open'))[0]);
    const msg = await screen.findByTestId('entity-detail-not-found');
    expect(msg).toHaveTextContent('Entity not available');
    expect(msg.textContent).not.toMatch(/tenant|organization|foreign/i);
  });

  it('a server failure offers Retry and shows no raw detail', async () => {
    getEntity.mockRejectedValueOnce(new EntityApiError('Request failed: 500', 500, null)).mockResolvedValueOnce(detail(1, 'Northwind Traders'));
    renderPage();
    fireEvent.click((await screen.findAllByTestId('entity-open'))[0]);
    const err = await screen.findByTestId('entity-detail-error');
    fireEvent.click(within(err).getByRole('button', { name: 'Retry' }));
    expect(await screen.findByTestId('entity-detail-name')).toHaveTextContent('Northwind Traders');
  });
});

// ── proposals ───────────────────────────────────────────────────────────────────────────────────────────────────

describe('S13-7 proposal queue', () => {
  it('defaults to pending and shows direction, survivor, score with band, and origin', async () => {
    renderPage();
    await openReview();
    expect(listProposals).toHaveBeenCalledWith('pending', null);
    const card = cardOf(propId(1))!;
    expect(within(card).getByTestId('proposal-source')).toHaveTextContent('Source · will be merged');
    expect(within(card).getByTestId('proposal-source')).toHaveTextContent('Northwind Trading');
    expect(within(card).getByTestId('proposal-target')).toHaveTextContent('Target · survives');
    expect(within(card).getByTestId('proposal-target')).toHaveTextContent('Northwind Traders');
    expect(within(card).getByTestId('proposal-direction')).toHaveTextContent('will be merged into');
    expect(within(card).getByTestId('proposal-confidence')).toHaveTextContent('Name similarity 0.87 (review band 0.75–0.92)');
    expect(within(card).getByTestId('proposal-origin')).toHaveTextContent('Proposed when the entity was first seen');
    expect(within(cardOf(propId(2))!).getByTestId('proposal-origin')).toHaveTextContent('Re-proposed after a source-name change');
    expect(card.textContent).not.toMatch(/\bAI\b/);
    const html = document.body.innerHTML;
    for (const s of Object.values(SENTINEL)) expect(html).not.toContain(s);
  });

  it.each(['approved', 'rejected', 'superseded'])('%s history is read-only', async status => {
    proposalsBy({
      pending: [P1],
      approved: [proposal(3, NW_TRADING, NW_TRADERS, { status: 'approved', reviewed_at: '2026-10-08T10:00:00Z', reviewed_by: 'u1' })],
      rejected: [proposal(4, AD_EASTERN, AD_EAST, { status: 'rejected', reviewed_at: '2026-10-08T10:00:00Z', reviewed_by: 'u1' })],
      superseded: [
        proposal(5, AD_EASTERN, AD_EAST, { status: 'superseded', superseded_at: '2026-10-08T10:00:00Z', superseded_reason: 'evidence_changed' }),
        proposal(6, NW_TRADING, NW_TRADERS, { status: 'superseded', superseded_at: '2026-10-08T10:00:00Z', superseded_reason: 'entity_merged' }),
      ],
    });
    renderPage();
    await openReview();
    fireEvent.click(screen.getByTestId(`proposal-tab-${status}`));
    await waitFor(() => expect(listProposals).toHaveBeenLastCalledWith(status, null));
    await waitFor(() => expect(screen.getAllByTestId('proposal-card')[0]).toHaveAttribute('data-status', status));
    expect(screen.queryByTestId('proposal-approve')).toBeNull();
    expect(screen.queryByTestId('proposal-reject')).toBeNull();
    expect(screen.getAllByTestId('proposal-history').length).toBeGreaterThan(0);
    if (status === 'superseded') {
      expect(within(cardOf(propId(5))!).getByTestId('proposal-history')).toHaveTextContent('Replaced — source details changed');
      expect(within(cardOf(propId(6))!).getByTestId('proposal-history')).toHaveTextContent('Closed — one entity was merged elsewhere');
    }
  });

  it('a terminal row never gets actions even if it arrives in the pending list', async () => {
    proposalsBy({ pending: [proposal(8, NW_TRADING, NW_TRADERS, { status: 'approved' })] });
    renderPage();
    await openReview();
    expect(screen.getAllByTestId('proposal-card')).toHaveLength(1);
    expect(screen.queryByTestId('proposal-actions')).toBeNull();
  });

  it('a stale pending proposal offers Reject only', async () => {
    proposalsBy({ pending: [proposal(9, NW_TRADING, NW_TRADERS, { stale: true })] });
    renderPage();
    await openReview();
    expect(screen.getByTestId('proposal-stale')).toHaveTextContent('Merged since proposed');
    expect(screen.queryByTestId('proposal-approve')).toBeNull();
    expect(screen.getByTestId('proposal-reject')).toBeInTheDocument();
  });

  it('empty pending queue and empty history have their own copy', async () => {
    proposalsBy({});
    renderPage();
    await openReview();
    expect(screen.getByText('No pending proposals')).toBeInTheDocument();
    fireEvent.click(screen.getByTestId('proposal-tab-rejected'));
    expect(await screen.findByText('No rejected proposals')).toBeInTheDocument();
  });

  it('a queue failure is a safe error', async () => {
    listProposals.mockRejectedValue(new TypeError('Failed to fetch'));
    renderPage();
    fireEvent.click(screen.getByRole('tab', { name: 'Merge review' }));
    expect(await screen.findByTestId('proposal-list-error')).toHaveTextContent('Merge proposals could not be loaded.');
  });
});

// ── decisions ───────────────────────────────────────────────────────────────────────────────────────────────────

async function openDecision(action: 'approve' | 'reject', id = propId(1)) {
  renderPage();
  await openReview();
  fireEvent.click(within(cardOf(id)!).getByTestId(`proposal-${action}`));
  return screen.findByTestId('entity-decision-dialog');
}

describe('S13-7 approve', () => {
  it('states the direction and the survivor explicitly', async () => {
    const dialog = await openDecision('approve');
    expect(within(dialog).getByRole('heading')).toHaveTextContent('Merge “Northwind Trading” into “Northwind Traders”?');
    expect(within(dialog).getByTestId('entity-decision-copy')).toHaveTextContent('“Northwind Traders” will remain the canonical entity');
    expect(within(dialog).getByTestId('entity-decision-copy')).toHaveTextContent('its 3 aliases move to “Northwind Traders”');
    expect(within(dialog).getByTestId('entity-decision-confirm')).toHaveTextContent('Merge into “Northwind Traders”');
    // Cancel precedes the confirm button: the safe action is the initial focus.
    const buttons = within(dialog).getAllByRole('button');
    expect(buttons.indexOf(within(dialog).getByTestId('entity-decision-cancel')))
      .toBeLessThan(buttons.indexOf(within(dialog).getByTestId('entity-decision-confirm')));
  });

  it('Cancel sends nothing', async () => {
    const dialog = await openDecision('approve');
    fireEvent.click(within(dialog).getByTestId('entity-decision-cancel'));
    await waitFor(() => expect(screen.queryByTestId('entity-decision-dialog')).toBeNull());
    expect(approve).not.toHaveBeenCalled();
    expect(reject).not.toHaveBeenCalled();
  });

  it('one request only, nothing final until the server answers, then a re-read', async () => {
    const pending = deferred<Awaited<ReturnType<typeof approve>>>();
    approve.mockReturnValue(pending.promise);
    const dialog = await openDecision('approve');
    const confirm = within(dialog).getByTestId('entity-decision-confirm');
    fireEvent.click(confirm);
    fireEvent.click(confirm);
    fireEvent.click(confirm);
    expect(approve).toHaveBeenCalledTimes(1);
    expect(approve).toHaveBeenCalledWith(propId(1));
    expect(confirm).toHaveAttribute('aria-disabled', 'true');
    // Not optimistic: still pending, still on screen, no re-read yet.
    expect(cardOf(propId(1))).toHaveAttribute('data-status', 'pending');
    expect(listProposals).toHaveBeenCalledTimes(1);
    expect(screen.queryByTestId('proposal-notice')).toBeNull();

    proposalsBy({ pending: [P2] });
    const entityReads = listEntities.mock.calls.length;
    await act(async () => pending.resolve({ proposal_id: propId(1), status: 'approved', survivor_entity_id: entId(1), retired_entity_id: entId(2) }));
    expect(await screen.findByTestId('proposal-notice')).toHaveTextContent('“Northwind Trading” was merged into “Northwind Traders”. “Northwind Traders” remains the canonical entity.');
    await waitFor(() => expect(cardOf(propId(1))).toBeNull());
    expect(listProposals).toHaveBeenCalledTimes(2);
    // The entity list re-reads too (the source is now merged history).
    await waitFor(() => expect(listEntities.mock.calls.length).toBeGreaterThan(entityReads));
  });

  it('409 refreshes, says the proposal is no longer pending, and is not a success', async () => {
    approve.mockRejectedValue(new EntityApiError('Request failed: 409', 409, 'ENTITY_MERGE_CONFLICT'));
    const dialog = await openDecision('approve');
    proposalsBy({ pending: [P2] });
    fireEvent.click(within(dialog).getByTestId('entity-decision-confirm'));
    expect(await screen.findByTestId('proposal-notice')).toHaveTextContent('This proposal is no longer pending. The list has been refreshed.');
    expect(screen.getByTestId('proposal-notice').textContent).not.toMatch(/merged into/);
    await waitFor(() => expect(cardOf(propId(1))).toBeNull());
    expect(screen.queryByTestId('entity-decision-dialog')).toBeNull();
    expect(approve).toHaveBeenCalledTimes(1);
    expect(listProposals).toHaveBeenCalledTimes(2);
  });

  it('409 with a still-stale client row: the re-read decides, and the stale actions are gone', async () => {
    approve.mockRejectedValue(new EntityApiError('Request failed: 409', 409, 'ENTITY_MERGE_CONFLICT'));
    const dialog = await openDecision('approve');
    proposalsBy({ pending: [] });
    fireEvent.click(within(dialog).getByTestId('entity-decision-confirm'));
    expect(await screen.findByText('No pending proposals')).toBeInTheDocument();
    expect(screen.queryByTestId('proposal-approve')).toBeNull();
  });

  it('404 is a neutral not-available message', async () => {
    approve.mockRejectedValue(new EntityApiError('Request failed: 404', 404, 'ENTITY_PROPOSAL_NOT_FOUND'));
    const dialog = await openDecision('approve');
    fireEvent.click(within(dialog).getByTestId('entity-decision-confirm'));
    expect(await screen.findByTestId('proposal-notice')).toHaveTextContent('This proposal is no longer available. The list has been refreshed.');
  });

  it.each([
    ['5xx', new EntityApiError('Request failed: 500', 500, 'INTERNAL_ERROR')],
    ['network', new TypeError('Failed to fetch')],
  ])('%s keeps the dialog and the proposal unchanged, with no automatic retry', async (_label, failure) => {
    approve.mockRejectedValue(failure);
    const dialog = await openDecision('approve');
    fireEvent.click(within(dialog).getByTestId('entity-decision-confirm'));
    expect(await within(dialog).findByTestId('entity-decision-error')).toHaveTextContent('The merge could not be confirmed. Nothing has been changed on this screen.');
    expect(within(dialog).getByTestId('entity-decision-confirm')).not.toHaveAttribute('aria-disabled', 'true');
    await new Promise(r => setTimeout(r, 30));
    expect(approve).toHaveBeenCalledTimes(1);
    expect(listProposals).toHaveBeenCalledTimes(1);
    expect(cardOf(propId(1))).toHaveAttribute('data-status', 'pending');
    expect(screen.queryByTestId('proposal-notice')).toBeNull();
  });

  it('403 says permission, nothing more', async () => {
    approve.mockRejectedValue(new EntityApiError("You don't have permission to perform this action.", 403, null));
    const dialog = await openDecision('approve');
    fireEvent.click(within(dialog).getByTestId('entity-decision-confirm'));
    expect(await within(dialog).findByTestId('entity-decision-error')).toHaveTextContent("You don't have permission to perform this action.");
  });
});

describe('S13-7 reject', () => {
  it('plain confirmation: neither entity changes', async () => {
    const dialog = await openDecision('reject', propId(2));
    expect(within(dialog).getByRole('heading')).toHaveTextContent('Reject this merge proposal?');
    expect(within(dialog).getByTestId('entity-decision-copy')).toHaveTextContent('Neither entity, and none of their aliases, is changed or deleted');
    expect(within(dialog).getByTestId('entity-decision-copy').textContent).not.toMatch(/merged into|canonical/);
  });

  it('Cancel sends nothing', async () => {
    const dialog = await openDecision('reject', propId(2));
    fireEvent.click(within(dialog).getByTestId('entity-decision-cancel'));
    await waitFor(() => expect(screen.queryByTestId('entity-decision-dialog')).toBeNull());
    expect(reject).not.toHaveBeenCalled();
  });

  it('one request, not optimistic, then a re-read; the entity list is not touched', async () => {
    const pending = deferred<Awaited<ReturnType<typeof reject>>>();
    reject.mockReturnValue(pending.promise);
    const dialog = await openDecision('reject', propId(2));
    const confirm = within(dialog).getByTestId('entity-decision-confirm');
    fireEvent.click(confirm);
    fireEvent.click(confirm);
    expect(reject).toHaveBeenCalledTimes(1);
    expect(reject).toHaveBeenCalledWith(propId(2));
    expect(approve).not.toHaveBeenCalled();
    expect(cardOf(propId(2))).toHaveAttribute('data-status', 'pending');
    const entityReads = listEntities.mock.calls.length;
    proposalsBy({ pending: [P1], rejected: [{ ...P2, status: 'rejected', reviewed_at: '2026-10-09T10:00:00Z' }] });
    await act(async () => pending.resolve({ proposal_id: propId(2), status: 'rejected' }));
    expect(await screen.findByTestId('proposal-notice')).toHaveTextContent('was rejected. Both entities are unchanged.');
    await waitFor(() => expect(cardOf(propId(2))).toBeNull());
    expect(listEntities.mock.calls.length).toBe(entityReads);
    fireEvent.click(screen.getByTestId('proposal-tab-rejected'));
    await waitFor(() => expect(cardOf(propId(2))).toHaveAttribute('data-status', 'rejected'));
    expect(screen.queryByTestId('proposal-reject')).toBeNull();
  });

  it('409 refreshes and is not a success', async () => {
    reject.mockRejectedValue(new EntityApiError('Request failed: 409', 409, 'ENTITY_MERGE_CONFLICT'));
    const dialog = await openDecision('reject', propId(2));
    fireEvent.click(within(dialog).getByTestId('entity-decision-confirm'));
    expect(await screen.findByTestId('proposal-notice')).toHaveTextContent('This proposal is no longer pending. The list has been refreshed.');
    expect(listProposals).toHaveBeenCalledTimes(2);
  });

  it('404 is neutral', async () => {
    reject.mockRejectedValue(new EntityApiError('Request failed: 404', 404, 'ENTITY_PROPOSAL_NOT_FOUND'));
    const dialog = await openDecision('reject', propId(2));
    fireEvent.click(within(dialog).getByTestId('entity-decision-confirm'));
    expect(await screen.findByTestId('proposal-notice')).toHaveTextContent('This proposal is no longer available.');
  });

  it.each([
    ['5xx', new EntityApiError('Request failed: 503', 503, null)],
    ['network', new TypeError('Failed to fetch')],
  ])('%s keeps the proposal pending', async (_label, failure) => {
    reject.mockRejectedValue(failure);
    const dialog = await openDecision('reject', propId(2));
    fireEvent.click(within(dialog).getByTestId('entity-decision-confirm'));
    expect(await within(dialog).findByTestId('entity-decision-error')).toHaveTextContent('The rejection could not be confirmed.');
    expect(cardOf(propId(2))).toHaveAttribute('data-status', 'pending');
    expect(listProposals).toHaveBeenCalledTimes(1);
  });
});
