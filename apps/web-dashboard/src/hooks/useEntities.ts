import { useCallback, useEffect, useRef, useState } from 'react';
import { useOrganization } from '@/context/OrganizationContext';
import { EntityApiError, getEntity, listEntities, listEntityProposals } from '@/services/entitiesApi';
import type {
  EntityDetail,
  EntityListFilters,
  EntityListItem,
  EntityPage,
  MergeProposal,
  ProposalStatus,
} from '@/types/entity';

/**
 * Data hooks for the Entities page (S13-7), in the dashboard's existing idiom: plain state + effect hooks with a
 * `reload` handle (see useConnectors / useEvents). There is no client-side cache library; "invalidation" is the page
 * calling `reload` on exactly the surfaces a decision affects.
 *
 * The server is the only authority for what a list contains. Nothing here edits an item, moves an alias or changes a
 * status locally — a refresh is the only way a row changes.
 */

/** A safe, display-ready error: a fixed category plus the backend's stable code, never server message text. */
export interface EntityLoadError {
  kind: 'forbidden' | 'not_found' | 'failed';
  code: string | null;
}

export function toLoadError(err: unknown): EntityLoadError {
  if (err instanceof EntityApiError) {
    if (err.status === 403) return { kind: 'forbidden', code: err.code };
    if (err.status === 404) return { kind: 'not_found', code: err.code };
    return { kind: 'failed', code: err.code };
  }
  return { kind: 'failed', code: null };
}

export interface CursorListState<T> {
  items: T[];
  /** True while the FIRST page of the current query loads. Existing rows are never shown under a new query. */
  loading: boolean;
  /** True while a further page loads. The rows already shown stay on screen. */
  loadingMore: boolean;
  error: EntityLoadError | null;
  loadMoreError: EntityLoadError | null;
  /** Whether the server reported another page. There is no total: the backend does not count. */
  hasMore: boolean;
  loadMore: () => void;
  reload: () => void;
}

/**
 * A cursor-paged list keyed by `queryKey`.
 *
 * A key change (a filter, a search, a status tab) DISCARDS every loaded page and the cursor, then loads page one: a
 * cursor is only valid for the query that produced it. A generation counter drops any answer that arrives for a
 * superseded query or a superseded load, so a slow old page can never be appended to a new list. Appended pages are
 * de-duplicated by id, so a row can never render twice.
 */
function useCursorList<T extends { id: string }>(
  queryKey: string,
  fetchPage: (cursor: string | null) => Promise<EntityPage<T>>,
  enabled: boolean,
): CursorListState<T> {
  const { organization } = useOrganization();
  // The id, not the object: a re-created organization object for the same tenant is not a new query.
  const organizationId = organization?.id ?? null;
  const [items, setItems] = useState<T[]>([]);
  const [cursor, setCursor] = useState<string | null>(null);
  const [loading, setLoading] = useState(true);
  const [loadingMore, setLoadingMore] = useState(false);
  const [error, setError] = useState<EntityLoadError | null>(null);
  const [loadMoreError, setLoadMoreError] = useState<EntityLoadError | null>(null);
  const [tick, setTick] = useState(0);
  const generation = useRef(0);
  const fetchRef = useRef(fetchPage);
  fetchRef.current = fetchPage;

  useEffect(() => {
    if (!enabled || !organizationId) return;
    const gen = ++generation.current;
    setItems([]);
    setCursor(null);
    setLoading(true);
    setLoadingMore(false);
    setError(null);
    setLoadMoreError(null);
    fetchRef.current(null)
      .then(page => {
        if (gen !== generation.current) return;
        setItems(page.items);
        setCursor(page.nextCursor);
        setLoading(false);
      })
      .catch((err: unknown) => {
        if (gen !== generation.current) return;
        setError(toLoadError(err));
        setLoading(false);
      });
  }, [queryKey, tick, enabled, organizationId]);

  const loadMore = useCallback(() => {
    if (!cursor || loadingMore) return;
    const gen = generation.current;
    setLoadingMore(true);
    setLoadMoreError(null);
    fetchRef.current(cursor)
      .then(page => {
        if (gen !== generation.current) return;
        setItems(prev => {
          const seen = new Set(prev.map(i => i.id));
          return [...prev, ...page.items.filter(i => !seen.has(i.id))];
        });
        setCursor(page.nextCursor);
        setLoadingMore(false);
      })
      .catch((err: unknown) => {
        if (gen !== generation.current) return;
        // The rows already loaded stay exactly as they were.
        setLoadMoreError(toLoadError(err));
        setLoadingMore(false);
      });
  }, [cursor, loadingMore]);

  const reload = useCallback(() => setTick(t => t + 1), []);

  return { items, loading, loadingMore, error, loadMoreError, hasMore: cursor !== null, loadMore, reload };
}

export function useEntityList(filters: EntityListFilters, enabled: boolean): CursorListState<EntityListItem> {
  const { type, status } = filters;
  const q = filters.q?.trim() || undefined;
  const key = JSON.stringify([type ?? null, status ?? null, q ?? null]);
  const fetchPage = useCallback(
    (cursor: string | null) => listEntities({ type, status, q }, cursor),
    [type, status, q],
  );
  return useCursorList(key, fetchPage, enabled);
}

export function useEntityProposals(status: ProposalStatus, enabled: boolean): CursorListState<MergeProposal> {
  const fetchPage = useCallback((cursor: string | null) => listEntityProposals(status, cursor), [status]);
  return useCursorList(status, fetchPage, enabled);
}

export interface EntityDetailState {
  entity: EntityDetail | null;
  loading: boolean;
  error: EntityLoadError | null;
  reload: () => void;
}

/** One entity's detail. `null` id means nothing is open and nothing is fetched. */
export function useEntityDetail(entityId: string | null): EntityDetailState {
  const [entity, setEntity] = useState<EntityDetail | null>(null);
  const [loading, setLoading] = useState(false);
  const [error, setError] = useState<EntityLoadError | null>(null);
  const [tick, setTick] = useState(0);
  const generation = useRef(0);

  useEffect(() => {
    const gen = ++generation.current;
    setEntity(null);
    setError(null);
    if (!entityId) {
      setLoading(false);
      return;
    }
    setLoading(true);
    getEntity(entityId)
      .then(e => {
        if (gen !== generation.current) return;
        setEntity(e);
        setLoading(false);
      })
      .catch((err: unknown) => {
        if (gen !== generation.current) return;
        setError(toLoadError(err));
        setLoading(false);
      });
  }, [entityId, tick]);

  const reload = useCallback(() => setTick(t => t + 1), []);
  return { entity, loading, error, reload };
}
