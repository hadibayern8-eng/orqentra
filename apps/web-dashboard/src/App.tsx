import { FluentProvider } from '@fluentui/react-components';
import { RouterProvider } from 'react-router-dom';
import { orqentraLightTheme } from '@/theme/fluentTheme';
import { router } from '@/app/router';

export function App() {
  return (
    <FluentProvider theme={orqentraLightTheme}>
      <RouterProvider router={router} />
    </FluentProvider>
  );
}
