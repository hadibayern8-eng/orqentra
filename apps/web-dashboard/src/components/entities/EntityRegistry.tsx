import { useCallback, useEffect, useRef, useState } from 'react';
import {
  Button,
  Field,
  Link,
  MessageBar,
  MessageBarActions,
  MessageBarBody,
  SearchBox,
  Select,
  Skeleton,
  SkeletonItem,
  Spinner,
  Table,
  TableBody,
  TableCell,
  TableHeader,
  TableHeaderCell,
  TableRow,
  Text,
  makeStyles,
  tokens,
} from '@fluentui/react-components';
import { ArrowClockwiseRegular, DismissRegular, OrganizationRegular, SearchRegular } from '@fluentui/react-icons';
import { EmptyState } from '@/components/EmptyState';
import { useEntityList, type EntityLoadError } from '@/hooks/useEntities';
import { ENTITY_TYPES, type EntityListFilters, type EntityStatus, type EntityType } from '@/types/entity';
import { EntityStatusBadge } from './EntityBadges';
import { EntityDetailDrawer } from './EntityDetailDrawer';
import { entityTypeLabel, formatDateTime, sourceSystemLabel } from './entityFormat';

/** The dashboard's existing search debounce (useGlobalSearch). Enter submits immediately. */
export const ENTITY_SEARCH_DEBOUNCE_MS = 300;
/** The backend's `q` bound: 1–100 characters. */
const MAX_SEARCH_LENGTH = 100;

const useStyles = makeStyles({
  filters: {
    display: 'flex',
    flexWrap: 'wrap',
    alignItems: 'flex-end',
    gap: '12px 16px',
    marginBottom: '16px',
  },
  search: { minWidth: '240px', flex: '1 1 260px', maxWidth: '420px' },
  select: { minWidth: '160px' },
  summary: {
    display: 'flex',
    alignItems: 'center',
    justifyContent: 'space-between',
    gap: '12px',
    marginBottom: '8px',
    minHeight: '24px',
  },
  muted: { color: tokens.colorNeutralForeground3, fontSize: '12px' },
  heading: { fontSize: '16px', fontWeight: '600', margin: '0 0 12px', color: tokens.colorNeutralForeground1 },
  tableRegion: {
    overflowX: 'auto',
    border: `1px solid ${tokens.colorNeutralStroke1}`,
    borderRadius: '6px',
  },
  nameButton: { fontWeight: '600', textAlign: 'start' },
  sources: { display: 'flex', flexWrap: 'wrap', gap: '4px' },
  footer: { display: 'flex', justifyContent: 'center', alignItems: 'center', gap: '12px', padding: '16px 0' },
  skeletonRow: { display: 'grid', gridTemplateColumns: '2fr 1fr 1fr 1fr 2fr 1fr', gap: '16px', padding: '12px' },
});

function errorText(error: EntityLoadError): string {
  if (error.kind === 'forbidden') return "You don't have permission to view entities.";
  return `Entities could not be loaded.${error.code ? ` (${error.code})` : ''}`;
}

export interface EntityRegistryProps {
  /** Bumped by the page after a merge decision; any change reloads page one under the current filters. */
  refreshToken: number;
}

/**
 * The entity list: server-side filters (`type`, `status`, `q`) only, cursor "Load more", and the detail drawer.
 *
 * NO TOTAL IS SHOWN, because the backend does not count. The summary says how many rows are LOADED and whether more
 * are available — never "N entities" as if the loaded page were the registry.
 */
export function EntityRegistry({ refreshToken }: EntityRegistryProps) {
  const styles = useStyles();
  const [type, setType] = useState<EntityType | ''>('');
  const [status, setStatus] = useState<EntityStatus>('active');
  const [searchInput, setSearchInput] = useState('');
  const [q, setQ] = useState('');

  // Debounced search: the server receives `q`; there is no local fuzzy matching.
  useEffect(() => {
    const trimmed = searchInput.trim();
    if (trimmed === q) return;
    const timer = setTimeout(() => setQ(trimmed), ENTITY_SEARCH_DEBOUNCE_MS);
    return () => clearTimeout(timer);
  }, [searchInput, q]);

  const filters: EntityListFilters = { type: type || undefined, status, q: q || undefined };
  const list = useEntityList(filters, true);

  // Refresh after a decision elsewhere on the page (the first render is the initial load, not a refresh).
  const firstToken = useRef(refreshToken);
  const { reload } = list;
  useEffect(() => {
    if (refreshToken !== firstToken.current) reload();
  }, [refreshToken, reload]);

  // ── detail drawer ──
  const [stack, setStack] = useState<string[]>([]);
  const trigger = useRef<HTMLElement | null>(null);
  const resultsHeading = useRef<HTMLHeadingElement>(null);
  const openId = stack.length > 0 ? stack[stack.length - 1] : null;

  const openEntity = useCallback((id: string, invoker: HTMLElement) => {
    trigger.current = invoker;
    setStack([id]);
  }, []);

  const closeDrawer = useCallback(() => {
    setStack([]);
    // Focus goes back to the row control that opened the drawer; if that row is gone, to the list heading — never BODY.
    const target = trigger.current;
    requestAnimationFrame(() => {
      if (target && target.isConnected) target.focus();
      else resultsHeading.current?.focus();
    });
  }, []);

  const filtered = type !== '' || status !== 'active' || q !== '';
  const clearFilters = () => {
    setType('');
    setStatus('active');
    setSearchInput('');
    setQ('');
  };

  const countText = list.loading
    ? ''
    : list.hasMore
      ? `${list.items.length} loaded · more entities are available`
      : `${list.items.length} ${list.items.length === 1 ? 'entity' : 'entities'}`;

  return (
    <section aria-labelledby="entity-list-heading">
      <h2 id="entity-list-heading" ref={resultsHeading} tabIndex={-1} className={styles.heading}>
        Entity registry
      </h2>

      <div className={styles.filters} role="search" aria-label="Filter entities">
        <Field label="Search by name" className={styles.search}>
          <SearchBox
            value={searchInput}
            maxLength={MAX_SEARCH_LENGTH}
            contentBefore={<SearchRegular />}
            placeholder="Entity name"
            onChange={(_, d) => setSearchInput(d.value)}
            onKeyDown={e => {
              if (e.key === 'Enter') setQ(searchInput.trim());
            }}
            data-testid="entity-search"
          />
        </Field>
        <Field label="Type">
          <Select
            className={styles.select}
            value={type}
            onChange={(_, d) => setType(d.value as EntityType | '')}
            data-testid="entity-type-filter"
          >
            <option value="">All types</option>
            {ENTITY_TYPES.map(t => (
              <option key={t} value={t}>{entityTypeLabel(t)}</option>
            ))}
          </Select>
        </Field>
        <Field label="Status">
          <Select
            className={styles.select}
            value={status}
            onChange={(_, d) => setStatus(d.value as EntityStatus)}
            data-testid="entity-status-filter"
          >
            <option value="active">Active</option>
            <option value="merged">Merged</option>
          </Select>
        </Field>
        {filtered && (
          <Button appearance="subtle" icon={<DismissRegular />} onClick={clearFilters} data-testid="entity-clear-filters">
            Clear filters
          </Button>
        )}
      </div>

      <div className={styles.summary}>
        <Text className={styles.muted} role="status" aria-live="polite" data-testid="entity-count">{countText}</Text>
      </div>

      {list.error && (
        <MessageBar intent="error" role="alert" data-testid="entity-list-error">
          <MessageBarBody>{errorText(list.error)}</MessageBarBody>
          <MessageBarActions>
            <Button size="small" icon={<ArrowClockwiseRegular />} onClick={list.reload}>Retry</Button>
          </MessageBarActions>
        </MessageBar>
      )}

      {list.loading && !list.error && (
        <div data-testid="entity-list-loading" aria-busy="true">
          <Spinner size="tiny" label="Loading entities…" />
          <Skeleton aria-hidden="true">
            {[0, 1, 2].map(i => (
              <div key={i} className={styles.skeletonRow}>
                {[0, 1, 2, 3, 4, 5].map(j => <SkeletonItem key={j} size={16} />)}
              </div>
            ))}
          </Skeleton>
        </div>
      )}

      {!list.loading && !list.error && list.items.length === 0 && (
        filtered ? (
          <EmptyState
            icon={<SearchRegular style={{ fontSize: 40 }} />}
            heading="No matching entities"
            body="No entities match the current search and filters."
            actionLabel="Clear filters"
            onAction={clearFilters}
          />
        ) : (
          <EmptyState
            icon={<OrganizationRegular style={{ fontSize: 40 }} />}
            heading="No entities yet"
            body="Entities appear when a connected source sends master-data records — customers, vendors, products."
          />
        )
      )}

      {!list.loading && !list.error && list.items.length > 0 && (
        <div className={styles.tableRegion} data-testid="entity-table-region">
          <Table aria-label="Entities" data-testid="entity-table" style={{ minWidth: '720px' }}>
            <TableHeader>
              <TableRow>
                <TableHeaderCell>Name</TableHeaderCell>
                <TableHeaderCell style={{ width: '120px' }}>Type</TableHeaderCell>
                <TableHeaderCell style={{ width: '120px' }}>Status</TableHeaderCell>
                <TableHeaderCell style={{ width: '90px' }}>Aliases</TableHeaderCell>
                <TableHeaderCell>Source systems</TableHeaderCell>
                <TableHeaderCell style={{ width: '170px' }}>Created</TableHeaderCell>
              </TableRow>
            </TableHeader>
            <TableBody>
              {list.items.map(e => (
                <TableRow key={e.id} data-testid="entity-row" data-entity-id={e.id}>
                  <TableCell>
                    {/* A real button: Tab reaches it, Enter and Space open the detail drawer. */}
                    <Link
                      as="button"
                      className={styles.nameButton}
                      onClick={ev => openEntity(e.id, ev.currentTarget)}
                      data-testid="entity-open"
                    >
                      {e.name}
                    </Link>
                  </TableCell>
                  <TableCell>{entityTypeLabel(e.type)}</TableCell>
                  <TableCell><EntityStatusBadge status={e.status} /></TableCell>
                  <TableCell>{e.alias_count}</TableCell>
                  <TableCell>
                    <span className={styles.sources} data-testid="entity-sources">
                      {e.source_systems.length === 0 ? '—' : e.source_systems.map(sourceSystemLabel).join(', ')}
                    </span>
                  </TableCell>
                  <TableCell>{formatDateTime(e.created_at)}</TableCell>
                </TableRow>
              ))}
            </TableBody>
          </Table>
        </div>
      )}

      {!list.loading && !list.error && (list.hasMore || list.loadMoreError) && (
        <div className={styles.footer}>
          {list.loadMoreError && (
            <MessageBar intent="error" role="alert" data-testid="entity-load-more-error">
              <MessageBarBody>More entities could not be loaded. The entities above are unchanged.</MessageBarBody>
            </MessageBar>
          )}
          <Button
            appearance="secondary"
            onClick={list.loadMore}
            disabledFocusable={list.loadingMore}
            icon={list.loadingMore ? <Spinner size="tiny" /> : undefined}
            data-testid="entity-load-more"
          >
            {list.loadingMore ? 'Loading…' : list.loadMoreError ? 'Try loading more again' : 'Load more'}
          </Button>
        </div>
      )}

      <EntityDetailDrawer
        entityId={openId}
        canGoBack={stack.length > 1}
        onOpenEntity={id => setStack(s => [...s, id])}
        onBack={() => setStack(s => s.slice(0, -1))}
        onClose={closeDrawer}
      />
    </section>
  );
}
