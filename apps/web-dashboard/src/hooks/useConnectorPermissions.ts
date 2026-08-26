import { useMemo } from 'react';
import { useAuth } from '@/context/AuthContext';
import {
  connectorPermissionsForRole,
  type ConnectorPermissions,
} from '@/auth/connectorPermissions';

/**
 * The connector permissions of the currently authenticated user.
 *
 * A thin adapter, deliberately: all the logic lives in `connectorPermissionsForRole`, which is a
 * pure function and can therefore be exhaustively tested against the role vocabulary without
 * rendering anything. This hook only supplies the role.
 *
 * IT READS `user.role` AND NOTHING ELSE. Not `platformRole` — that carries no organization, so it is
 * not tenant authority, and the backend refuses it too. Passing only the role to the pure function
 * means a later edit cannot quietly widen the input.
 *
 * Signed out, still bootstrapping, or holding a token with no usable role: every capability is
 * false, so the UI offers nothing rather than guessing.
 *
 * UX ONLY. The API remains the authorization boundary.
 */
export function useConnectorPermissions(): ConnectorPermissions {
  const { user } = useAuth();

  return useMemo(
    () => connectorPermissionsForRole(user?.role),
    [user?.role],
  );
}
