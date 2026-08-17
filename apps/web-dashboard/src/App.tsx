import { FluentProvider } from '@fluentui/react-components';
import { RouterProvider } from 'react-router-dom';
import { orqentraLightTheme } from '@/theme/fluentTheme';
import { router } from '@/app/router';
import { AuthProvider } from '@/context/AuthContext';
import { AuthGate } from '@/app/AuthGate';
import { OrganizationProvider } from '@/context/OrganizationContext';

/**
 * Provider order is deliberate:
 *
 *   AuthProvider  — establishes the session (bootstrap refresh) before anything else runs
 *   AuthGate      — renders login / splash until that settles
 *   Organization  — only mounts once authenticated, so it never fetches anonymously
 *
 * OrganizationProvider sitting inside AuthGate is what removes the old anonymous bootstrap
 * fetch: the organization now comes from the authenticated identity, not a configured id.
 */
export function App() {
  return (
    <FluentProvider theme={orqentraLightTheme}>
      <AuthProvider>
        <AuthGate>
          <OrganizationProvider>
            <RouterProvider router={router} />
          </OrganizationProvider>
        </AuthGate>
      </AuthProvider>
    </FluentProvider>
  );
}
