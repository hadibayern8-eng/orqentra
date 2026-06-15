import { createContext, useContext, useEffect, useState, type ReactNode } from 'react';
import type { Organization } from '@/services/organizationsApi';
import { fetchCurrentOrganization } from '@/services/organizationsApi';
import { BOOTSTRAP_ORG_ID } from '@/config/org';

interface OrganizationContextValue {
  organization: Organization | null;
  loading: boolean;
  error: string | null;
}

const OrganizationContext = createContext<OrganizationContextValue>({
  organization: null,
  loading: true,
  error: null,
});

export function OrganizationProvider({ children }: { children: ReactNode }) {
  const [organization, setOrganization] = useState<Organization | null>(null);
  const [loading, setLoading]           = useState(true);
  const [error, setError]               = useState<string | null>(null);

  useEffect(() => {
    let cancelled = false;
    fetchCurrentOrganization(BOOTSTRAP_ORG_ID)
      .then(org => {
        if (!cancelled) { setOrganization(org); setLoading(false); }
      })
      .catch((err: Error) => {
        if (!cancelled) { setError(err.message); setLoading(false); }
      });
    return () => { cancelled = true; };
  }, []);

  return (
    <OrganizationContext.Provider value={{ organization, loading, error }}>
      {children}
    </OrganizationContext.Provider>
  );
}

export function useOrganization(): OrganizationContextValue {
  return useContext(OrganizationContext);
}
