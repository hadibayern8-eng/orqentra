import { createContext, useCallback, useContext, useEffect, useState, type ReactNode } from 'react';
import type { Organization } from '@/services/organizationsApi';
import { fetchCurrentOrganization } from '@/services/organizationsApi';

interface OrganizationContextValue {
  organization: Organization | null;
  loading: boolean;
  error: string | null;
  refresh: () => void;
}

const OrganizationContext = createContext<OrganizationContextValue>({
  organization: null,
  loading: true,
  error: null,
  refresh: () => {},
});

export function OrganizationProvider({ children }: { children: ReactNode }) {
  const [organization, setOrganization] = useState<Organization | null>(null);
  const [loading, setLoading]           = useState(true);
  const [error, setError]               = useState<string | null>(null);
  const [refreshKey, setRefreshKey]     = useState(0);

  const refresh = useCallback(() => setRefreshKey(k => k + 1), []);

  useEffect(() => {
    let cancelled = false;
    setLoading(true);
    setError(null);
    // No organization id is passed: the server resolves the tenant from the authenticated
    // token. This provider only mounts once AuthGate reports an established session, so the
    // request is never made anonymously.
    fetchCurrentOrganization()
      .then(org => {
        if (!cancelled) { setOrganization(org); setLoading(false); }
      })
      .catch((err: Error) => {
        if (!cancelled) { setError(err.message); setLoading(false); }
      });
    return () => { cancelled = true; };
  }, [refreshKey]);

  return (
    <OrganizationContext.Provider value={{ organization, loading, error, refresh }}>
      {children}
    </OrganizationContext.Provider>
  );
}

export function useOrganization(): OrganizationContextValue {
  return useContext(OrganizationContext);
}
