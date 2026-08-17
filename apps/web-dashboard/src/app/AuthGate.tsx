import type { ReactNode } from 'react';
import { Spinner, makeStyles, tokens } from '@fluentui/react-components';
import { useAuth } from '@/context/AuthContext';
import { LoginPage } from '@/pages/LoginPage';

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
 * Decides between the sign-in page and the authenticated application.
 *
 * The 'bootstrapping' branch matters: the access token is memory-only, so on every reload there
 * is a window where we do not yet know whether the HttpOnly refresh cookie will produce a
 * session. Rendering the dashboard during that window would fire protected requests with no
 * Authorization header and flash an error state before recovering. Rendering the login page
 * would flash a sign-in form at an already-signed-in user. So it renders neither.
 *
 * This is UX, not security: the backend rejects unauthenticated requests regardless of what the
 * router chooses to show.
 */
export function AuthGate({ children }: { children: ReactNode }) {
  const styles = useStyles();
  const { status } = useAuth();

  if (status === 'bootstrapping') {
    return (
      <div className={styles.splash}>
        <Spinner size="large" label="Restoring your session" />
      </div>
    );
  }

  if (status === 'unauthenticated') return <LoginPage />;

  return <>{children}</>;
}
