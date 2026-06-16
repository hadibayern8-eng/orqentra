import { useState, useEffect } from 'react';
import type { User } from '@/services/usersApi';
import { fetchUsers } from '@/services/usersApi';
import { useOrganization } from '@/context/OrganizationContext';

export interface UseUsersResult {
  users:   User[];
  loading: boolean;
  error:   string | null;
}

export function useUsers(): UseUsersResult {
  const { organization } = useOrganization();
  const [users,   setUsers]   = useState<User[]>([]);
  const [loading, setLoading] = useState(true);
  const [error,   setError]   = useState<string | null>(null);

  useEffect(() => {
    if (!organization) return;
    let cancelled = false;
    setLoading(true);
    setError(null);
    fetchUsers(organization.id)
      .then(data => {
        if (!cancelled) { setUsers(data); setLoading(false); }
      })
      .catch((err: Error) => {
        if (!cancelled) { setError(err.message); setLoading(false); }
      });
    return () => { cancelled = true; };
  }, [organization?.id]);

  return { users, loading, error };
}
