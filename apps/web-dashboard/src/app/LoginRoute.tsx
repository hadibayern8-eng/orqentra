import { Navigate, useSearchParams } from 'react-router-dom';
import { useAuth } from '@/context/AuthContext';
import { LoginPage } from '@/pages/LoginPage';
import { safeReturnTo } from './returnTo';

/**
 * The `/login` route.
 *
 * <p>
 * Also handles the reverse direction: an authenticated user who lands here — by using Back, or a
 * bookmark — is sent on rather than shown a sign-in form for a session they already have.
 * </p>
 *
 * <p>
 * `returnTo` is honoured ONLY through {@link safeReturnTo}, which reduces it to an internal path
 * or discards it. It arrives from the query string, so it is attacker-controllable and is treated
 * as such: without that check `/login?returnTo=https://evil.example` would redirect a
 * freshly-authenticated user off-site, which is an open redirect wearing a helpful label.
 * </p>
 */
export function LoginRoute() {
  const { status } = useAuth();
  const [params] = useSearchParams();

  if (status === 'authenticated') {
    // Falls back to the dashboard root when returnTo is absent, unsafe, or points back here.
    return <Navigate to={safeReturnTo(params.get('returnTo')) ?? '/'} replace />;
  }

  // 'bootstrapping' deliberately renders the form rather than a splash: this route is reachable
  // directly, and a visitor who is genuinely signed out should not wait on a refresh that is
  // going to fail. If it succeeds, the branch above redirects them.
  return <LoginPage />;
}
