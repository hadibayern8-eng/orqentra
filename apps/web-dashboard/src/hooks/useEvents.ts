import { useState, useEffect } from 'react';
import type { OrqentraEvent } from '@/types/event';
import { fetchEvents } from '@/services/eventsApi';
import { useOrganization } from '@/context/OrganizationContext';

export interface UseEventsReturn {
  events: OrqentraEvent[];
  loading: boolean;
  error: string | null;
  refetch: () => void;
}

export function useEvents(limit = 10): UseEventsReturn {
  const { organization } = useOrganization();
  const [events, setEvents] = useState<OrqentraEvent[]>([]);
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState<string | null>(null);
  const [tick, setTick] = useState(0);

  useEffect(() => {
    if (!organization) return;
    let cancelled = false;
    setLoading(true);
    setError(null);
    fetchEvents(organization.id, limit)
      .then(data => {
        if (!cancelled) {
          const sorted = [...data].sort((a, b) =>
            (b.ingestion_time ?? b.event_time) > (a.ingestion_time ?? a.event_time) ? 1 : -1,
          );
          setEvents(sorted);
          setLoading(false);
        }
      })
      .catch((err: Error) => {
        if (!cancelled) { setError(err.message); setLoading(false); }
      });
    return () => { cancelled = true; };
  }, [tick, limit, organization]);

  const refetch = () => setTick(t => t + 1);

  return { events, loading, error, refetch };
}
