import { useState, useEffect, useCallback } from 'react';
import type { OrqentraEvent } from '@/types/event';
import { fetchEvents } from '@/services/eventsApi';
import { ROUTES } from '@/app/routes';
import { useOrganization } from '@/context/OrganizationContext';
import { useAuth } from '@/context/AuthContext';
import { entityPermissionsForRole } from '@/auth/entityPermissions';

export interface NavResult {
  label: string;
  path: string;
}

export const ALL_NAV_ITEMS: NavResult[] = [
  { label: 'Overview',          path: ROUTES.OVERVIEW },
  { label: 'Live Dashboard',    path: ROUTES.LIVE_DASHBOARD },
  { label: 'Events',            path: ROUTES.EVENTS },
  { label: 'Incidents',         path: ROUTES.INCIDENTS },
  { label: 'Correlations',      path: ROUTES.CORRELATIONS },
  { label: 'Forecasts',         path: ROUTES.FORECASTS },
  { label: 'Executive Console', path: ROUTES.EXECUTIVE_CONSOLE },
  { label: 'Reports',           path: ROUTES.REPORTS },
  { label: 'Knowledge Base',    path: ROUTES.KNOWLEDGE_BASE },
  { label: 'Entities',          path: ROUTES.ENTITIES },
  { label: 'Connectors',        path: ROUTES.CONNECTORS },
  { label: 'Alerts',            path: ROUTES.ALERTS },
  { label: 'Users & Roles',     path: ROUTES.USERS_ROLES },
];

export interface GlobalSearchState {
  query: string;
  setQuery: (q: string) => void;
  isOpen: boolean;
  close: () => void;
  navResults: NavResult[];
  eventResults: OrqentraEvent[];
  eventsLoading: boolean;
  eventsError: string | null;
}

export function useGlobalSearch(): GlobalSearchState {
  const { organization }           = useOrganization();
  const { user }                   = useAuth();
  // The Entities shortcut follows the sidebar: offered only to EntityRead roles (UX; the API is the authority).
  const canReadEntities            = entityPermissionsForRole(user?.role).canRead;
  const [query, setQueryState]     = useState('');
  const [isOpen, setIsOpen]        = useState(false);
  const [eventResults, setEvents]  = useState<OrqentraEvent[]>([]);
  const [eventsLoading, setLoading]= useState(false);
  const [eventsError, setError]    = useState<string | null>(null);

  const navResults = query.trim().length > 0
    ? ALL_NAV_ITEMS.filter(item =>
        item.label.toLowerCase().includes(query.toLowerCase()) &&
        (item.path !== ROUTES.ENTITIES || canReadEntities),
      )
    : [];

  useEffect(() => {
    const trimmed = query.trim();
    if (trimmed.length < 2) {
      setEvents([]);
      setLoading(false);
      setError(null);
      return;
    }

    if (!organization) return;
    setLoading(true);
    setError(null);
    let cancelled = false;

    const timer = setTimeout(() => {
      fetchEvents(10, trimmed)
        .then(data => {
          if (!cancelled) { setEvents(data); setLoading(false); }
        })
        .catch((err: Error) => {
          if (!cancelled) { setError(err.message); setLoading(false); }
        });
    }, 300);

    return () => {
      cancelled = true;
      clearTimeout(timer);
    };
  }, [query, organization]);

  const setQuery = useCallback((q: string) => {
    setQueryState(q);
    setIsOpen(q.length > 0);
  }, []);

  const close = useCallback(() => setIsOpen(false), []);

  return { query, setQuery, isOpen, close, navResults, eventResults, eventsLoading, eventsError };
}
