import { createContext, useCallback, useContext, useEffect, useState, type ReactNode } from 'react';
import type { Organization } from '@/services/organizationsApi';
import { fetchCurrentOrganization } from '@/services/organizationsApi';
import { BOOTSTRAP_ORG_ID } from '@/config/org';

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
    fetchCurrentOrganization(BOOTSTRAP_ORG_ID)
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
