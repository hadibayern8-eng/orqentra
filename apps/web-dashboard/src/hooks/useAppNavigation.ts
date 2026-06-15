import { useLocation, useNavigate } from 'react-router-dom';
import { navigationGroups } from '@/data/placeholderNavigation';
import type { NavItemId } from '@/types/navigation';

export function useAppNavigation() {
  const location = useLocation();
  const navigate = useNavigate();

  const activeItemId: NavItemId | null = (() => {
    for (const group of navigationGroups) {
      for (const item of group.items) {
        if (item.path === '/' ? location.pathname === '/' : location.pathname.startsWith(item.path)) {
          return item.id;
        }
      }
    }
    return null;
  })();

  function navigateTo(path: string) {
    navigate(path);
  }

  return { activeItemId, navigateTo, currentPath: location.pathname };
}
