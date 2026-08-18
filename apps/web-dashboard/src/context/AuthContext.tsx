import {
  createContext,
  useCallback,
  useContext,
  useEffect,
  useMemo,
  useState,
  type ReactNode,
} from 'react';
import {
  clearAccessToken,
  getAccessToken,
  setAccessToken,
  setOnAccessTokenCleared,
} from '@/auth/accessTokenStore';
import * as authApi from '@/auth/authApi';
import { AuthError } from '@/auth/authApi';
import { isMfaRequired, verifyMfaChallenge } from '@/auth/mfaApi';
import { refreshAccessTokenSingleFlight } from '@/auth/apiClient';

/**
 * Claims the UI is allowed to read from the access token.
 *
 * Decoded for display and route visibility ONLY. The token is signed by IAM and validated by
 * orqentra-api; decoding it here is a convenience, never an authorization decision. The backend
 * remains the sole authority — route hiding is UX.
 */
export interface AuthenticatedUser {
  userId: string;
  organizationId: string;
  role: string;
  /** Present only for platform operators. NOT implied by an organization role of super_admin. */
  platformRole: string | null;
}

export type AuthStatus = 'bootstrapping' | 'authenticated' | 'unauthenticated';

/**
 * What a password submission produced.
 *
 * A discriminated result rather than a boolean, so a caller cannot accidentally treat "a
 * challenge was issued" as "signed in". The challenge arm carries the token the caller must hold
 * IN MEMORY for the second leg — it is never stored by this context, and never persisted.
 */
export type SignInResult =
  | { authenticated: true }
  | { authenticated: false; challengeToken: string; expiresIn: number };

interface AuthContextValue {
  status: AuthStatus;
  user: AuthenticatedUser | null;
  signIn: (credentials: authApi.LoginCredentials) => Promise<SignInResult>;
  /** Second login leg: exchanges a challenge plus a second factor for a session. */
  completeMfaChallenge: (challengeToken: string, code: string) => Promise<void>;
  signOut: () => Promise<void>;
  /**
   * Ends the session LOCALLY after a change that the server has already acted on.
   *
   * Used after enabling or disabling MFA, where the backend has revoked every refresh family
   * itself. It deliberately does NOT call the logout endpoint: there is nothing left to revoke,
   * and pretending otherwise would misreport what happened.
   */
  endSessionAfterSecurityChange: (notice: string) => void;
  /** Set when server-side sign-out could not be confirmed. Local state is cleared regardless. */
  signOutWarning: string | null;
  /** Shown on the sign-in page after a deliberate, successful security change. */
  sessionNotice: string | null;
}

const AuthContext = createContext<AuthContextValue>({
  status: 'bootstrapping',
  user: null,
  signIn: async () => ({ authenticated: true }),
  completeMfaChallenge: async () => {},
  signOut: async () => {},
  endSessionAfterSecurityChange: () => {},
  signOutWarning: null,
  sessionNotice: null,
});

/**
 * Decodes the payload of a JWT without verifying it.
 *
 * Safe here precisely because nothing security-relevant depends on the result: the API
 * re-validates the signature and issuer on every request. Returns null on any malformed input
 * rather than throwing, so a bad token degrades to "signed out" instead of crashing the app.
 */
function decodeClaims(token: string): AuthenticatedUser | null {
  try {
    const payload = token.split('.')[1];
    if (!payload) return null;
    const normalized = payload.replace(/-/g, '+').replace(/_/g, '/');
    const json = JSON.parse(atob(normalized)) as Record<string, unknown>;

    const userId = typeof json.sub === 'string' ? json.sub : null;
    const organizationId = typeof json.org === 'string' ? json.org : null;
    const role = typeof json.role === 'string' ? json.role : null;
    if (!userId || !organizationId || !role) return null;

    return {
      userId,
      organizationId,
      role,
      // Absent for ordinary users. Read only from platform_role, never inferred from `role`.
      platformRole: typeof json.platform_role === 'string' ? json.platform_role : null,
    };
  } catch {
    return null;
  }
}

export function AuthProvider({ children }: { children: ReactNode }) {
  const [status, setStatus] = useState<AuthStatus>('bootstrapping');
  const [user, setUser] = useState<AuthenticatedUser | null>(null);
  const [signOutWarning, setSignOutWarning] = useState<string | null>(null);
  const [sessionNotice, setSessionNotice] = useState<string | null>(null);

  const applyToken = useCallback((token: string) => {
    setAccessToken(token);
    setUser(decodeClaims(token));
    setStatus('authenticated');
  }, []);

  const clearLocalAuth = useCallback(() => {
    clearAccessToken();
    setUser(null);
    setStatus('unauthenticated');
  }, []);

  /**
   * Bootstrap.
   *
   * The access token is memory-only, so a reload always starts with nothing. The HttpOnly
   * refresh cookie is the only thing that survives, and exchanging it here is what makes reload
   * transparent. Status stays 'bootstrapping' until this settles so protected pages cannot fire
   * anonymous requests in the gap.
   */
  useEffect(() => {
    let cancelled = false;

    void (async () => {
      try {
        // MUST go through the single-flight coordinator, not authApi.refresh() directly.
        //
        // React StrictMode deliberately mounts effects twice in development, so a direct call
        // fires two refreshes with the SAME cookie: the first rotates it, and the second
        // presents an already-consumed token. The backend correctly classifies that as a replay
        // and revokes the entire session family — the browser attacks itself and the user is
        // bounced to the login page on every reload.
        //
        // StrictMode only makes it reproducible; the hazard is real outside it too (a remount,
        // or several tabs waking together). Sharing one in-flight promise is the actual fix, not
        // removing StrictMode.
        const accessToken = await refreshAccessTokenSingleFlight();
        if (!cancelled) applyToken(accessToken);
      } catch {
        // No valid session — the ordinary first-visit case, not an error worth surfacing.
        if (!cancelled) {
          clearAccessToken();
          setUser(null);
          setStatus('unauthenticated');
        }
      }
    })();

    // No AbortController: aborting a refresh that the server has already processed would discard
    // the new token while the old one is spent, leaving the session unrecoverable. The cancelled
    // flag suppresses the state update only.
    return () => {
      cancelled = true;
    };
  }, [applyToken]);

  /**
   * Keeps React state consistent when the transport clears the token after an unrecoverable
   * refresh. Without this the UI would still believe it was signed in while every request 401s.
   */
  useEffect(() => {
    setOnAccessTokenCleared(() => {
      setUser(null);
      setStatus('unauthenticated');
    });
    return () => setOnAccessTokenCleared(null);
  }, []);

  /**
   * Submits a password.
   *
   * Discriminates on `mfaRequired`, NOT on whether a token came back. When MFA is required the
   * response has no token property at all, nothing is applied, and the caller stays
   * unauthenticated holding only a short-lived challenge.
   */
  const signIn = useCallback(
    async (credentials: authApi.LoginCredentials): Promise<SignInResult> => {
      setSessionNotice(null);
      const outcome = await authApi.login(credentials);

      if (isMfaRequired(outcome)) {
        // Deliberately applies NOTHING: no token, no user, no status change. The password proved
        // one factor and the session does not exist yet.
        return {
          authenticated: false,
          challengeToken: outcome.challengeToken,
          expiresIn: outcome.expiresIn,
        };
      }

      applyToken(outcome.accessToken);
      return { authenticated: true };
    },
    [applyToken],
  );

  /**
   * Second login leg.
   *
   * The refresh cookie arrives on this response, exactly as it would on a password-only login, so
   * from here the session is indistinguishable from any other — including for bootstrap on the
   * next reload.
   */
  const completeMfaChallenge = useCallback(
    async (challengeToken: string, code: string) => {
      const { accessToken } = await verifyMfaChallenge(challengeToken, code);
      applyToken(accessToken);
    },
    [applyToken],
  );

  /**
   * Ends the local session after enabling or disabling MFA.
   *
   * <p>
   * The backend has already revoked every refresh family, so the cookie is dead. The ACCESS token
   * is a different matter: it is stateless and stays cryptographically valid until it expires,
   * which is precisely why this clears it from memory immediately rather than leaving it usable
   * for the remainder of its lifetime. What this cannot do — and must not claim — is revoke it
   * server-side; that would need introspection or a denylist, which Orqentra does not have.
   * </p>
   */
  const endSessionAfterSecurityChange = useCallback(
    (notice: string) => {
      setSignOutWarning(null);
      setSessionNotice(notice);
      clearLocalAuth();
    },
    [clearLocalAuth],
  );

  const signOut = useCallback(async () => {
    setSignOutWarning(null);
    try {
      // Server-side family revocation is the authoritative half. Clearing memory alone would
      // leave every issued refresh token in the family usable.
      await authApi.logout(getAccessToken());
    } catch (err) {
      // Local state is still cleared, but we must not pretend the server revoked the session.
      setSignOutWarning(
        err instanceof AuthError
          ? 'Signed out locally, but the server could not confirm session revocation.'
          : 'Signed out locally, but the server could not be reached.',
      );
    } finally {
      clearLocalAuth();
    }
  }, [clearLocalAuth]);

  const value = useMemo(
    () => ({
      status,
      user,
      signIn,
      completeMfaChallenge,
      signOut,
      endSessionAfterSecurityChange,
      signOutWarning,
      sessionNotice,
    }),
    [
      status,
      user,
      signIn,
      completeMfaChallenge,
      signOut,
      endSessionAfterSecurityChange,
      signOutWarning,
      sessionNotice,
    ],
  );

  return <AuthContext.Provider value={value}>{children}</AuthContext.Provider>;
}

export function useAuth(): AuthContextValue {
  return useContext(AuthContext);
}
