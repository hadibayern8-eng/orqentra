import { useState, useEffect, useCallback } from 'react';
import type { Connector } from '@/types/connector';
import { fetchConnectors } from '@/services/connectorsApi';
import { useOrganization } from '@/context/OrganizationContext';

export interface UseConnectorsResult {
  connectors: Connector[];
  loading: boolean;
  error: string | null;
  reload: () => void;
}

export function useConnectors(): UseConnectorsResult {
  const { organization } = useOrganization();
  const [connectors, setConnectors] = useState<Connector[]>([]);
  const [loading, setLoading]       = useState(true);
  const [error, setError]           = useState<string | null>(null);
  const [tick, setTick]             = useState(0);

  const reload = useCallback(() => {
    setLoading(true);
    setError(null);
    setTick(t => t + 1);
  }, []);

  useEffect(() => {
    if (!organization) return;
    let cancelled = false;
    fetchConnectors(organization.id)
      .then(data => {
        if (!cancelled) { setConnectors(data); setLoading(false); }
      })
      .catch((err: Error) => {
        if (!cancelled) { setError(err.message); setLoading(false); }
      });
    return () => { cancelled = true; };
  }, [tick, organization]);

  return { connectors, loading, error, reload };
}
