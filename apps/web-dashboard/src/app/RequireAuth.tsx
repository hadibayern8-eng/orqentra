import { Navigate, Outlet, useLocation } from 'react-router-dom';
import { Spinner, makeStyles, tokens } from '@fluentui/react-components';
import { useAuth } from '@/context/AuthContext';
import { OrganizationProvider } from '@/context/OrganizationContext';
import { LOGIN_PATH } from './returnTo';

const useStyles = makeStyles({
  splash: {
    minHeight: '100vh',
    display: 'flex',
    alignItems: 'center',
    justifyContent: 'center',
    backgroundColor: tokens.colorNeutralBackground2,
  },
});

/**
 * The authenticated half of the application, as a ROUTE rather than a wrapper.
 *
 * <h3>What this replaces, and why</h3>
 * <p>
 * Authentication used to be enforced by rendering {@code <LoginPage />} instead of the router
 * when signed out. That worked visually and was never an access-control hole — the backend
 * rejects unauthenticated requests regardless — but it meant the URL was never part of the
 * decision. Signing out at `/connectors` swapped the content for the sign-in form and left the
 * address bar reading `/connectors`, and an unauthenticated visit to a protected URL rendered the
 * login form *at that URL* rather than redirecting. The router simply was not mounted in the
 * signed-out state, so no navigation could occur.
 * </p>
 *
 * <p>
 * Making the gate a route element fixes that at the cause: an unauthenticated visitor is
 * genuinely REDIRECTED, so the location always reflects what is on screen.
 * </p>
 *
 * <h3>Bootstrapping renders neither</h3>
 * <p>
 * The access token is memory-only, so every reload begins with nothing and the HttpOnly refresh
 * cookie decides whether a session exists. Redirecting to `/login` during that window would flash
 * a sign-in form at an already-signed-in user and destroy their deep link; rendering the
 * application would fire protected requests with no Authorization header. So it renders a splash
 * and waits.
 * </p>
 *
 * <p>
 * OrganizationProvider stays inside the authenticated branch, so it still never fetches
 * anonymously.
 * </p>
 */
export function RequireAuth() {
  const styles = useStyles();
  const { status } = useAuth();
  const location = useLocation();

  if (status === 'bootstrapping') {
    return (
      <div className={styles.splash}>
        <Spinner size="large" label="Restoring your session" />
      </div>
    );
  }

  if (status === 'unauthenticated') {
    // Where the user was actually trying to go, so a session that expired mid-use — or a deep
    // link opened cold — can resume after signing in. Only the internal path and query are
    // carried, and the value is re-validated on the way out; see safeReturnTo.
    const attempted = `${location.pathname}${location.search}`;
    const search =
      attempted && attempted !== '/'
        ? `?returnTo=${encodeURIComponent(attempted)}`
        : '';

    // replace: the protected location the user could not reach must not become a history entry,
    // or Back would bounce them straight into another redirect.
    return <Navigate to={`${LOGIN_PATH}${search}`} replace />;
  }

  return (
    <OrganizationProvider>
      <Outlet />
    </OrganizationProvider>
  );
}
