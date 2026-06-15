import { FluentProvider } from '@fluentui/react-components';
import { RouterProvider } from 'react-router-dom';
import { orqentraLightTheme } from '@/theme/fluentTheme';
import { router } from '@/app/router';
import { OrganizationProvider } from '@/context/OrganizationContext';

export function App() {
  return (
    <FluentProvider theme={orqentraLightTheme}>
      <OrganizationProvider>
        <RouterProvider router={router} />
      </OrganizationProvider>
    </FluentProvider>
  );
}
