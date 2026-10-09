import { useMemo } from 'react';
import { useAuth } from '@/context/AuthContext';
import { entityPermissionsForRole, type EntityPermissions } from '@/auth/entityPermissions';

/**
 * The entity permissions of the signed-in user. Reads `user.role` and nothing else (never `platformRole`); signed out
 * or bootstrapping means every capability is false. UX only — the API remains the authorization boundary.
 */
export function useEntityPermissions(): EntityPermissions {
  const { user } = useAuth();
  return useMemo(() => entityPermissionsForRole(user?.role), [user?.role]);
}
