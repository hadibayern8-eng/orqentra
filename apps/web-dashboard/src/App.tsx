import { FluentProvider } from '@fluentui/react-components';
import { RouterProvider } from 'react-router-dom';
import { orqentraLightTheme } from '@/theme/fluentTheme';
import { router } from '@/app/router';
import { AuthProvider } from '@/context/AuthContext';

/**
 * Provider order is deliberate:
 *
 *   AuthProvider — establishes the session (bootstrap refresh) before anything else runs
 *   Router       — ALWAYS mounted, so authentication state is expressed as navigation
 *
 * <p>
 * The router used to sit inside an AuthGate that rendered the sign-in page instead of it when
 * signed out. Nothing was insecure about that — the backend rejects unauthenticated requests
 * regardless — but it meant the URL took no part in the decision: signing out at `/connectors`
 * left the address bar reading `/connectors`, and a protected URL opened while signed out
 * rendered the login form at that URL. With no router mounted, no redirect was possible.
 * </p>
 *
 * <p>
 * The gate now lives inside the router as RequireAuth, and OrganizationProvider moved in with it
 * so it still mounts only once authenticated and never fetches anonymously.
 * </p>
 */
export function App() {
  return (
    <FluentProvider theme={orqentraLightTheme}>
      <AuthProvider>
        <RouterProvider router={router} />
      </AuthProvider>
    </FluentProvider>
  );
}
