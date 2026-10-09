import { makeStyles } from '@fluentui/react-components';
import { Link, useLocation } from 'react-router-dom';
import { navigationGroups } from '@/data/placeholderNavigation';
import { useAuth } from '@/context/AuthContext';
import { entityPermissionsForRole } from '@/auth/entityPermissions';
import { orqentraColors, sidebarWidth, topBarHeight } from '@/theme/tokens';
import type { NavItem } from '@/types/navigation';

interface SidebarProps {
  collapsed: boolean;
}

const useStyles = makeStyles({
  sidebar: {
    position: 'fixed',
    top: `${topBarHeight}px`,
    left: 0,
    bottom: 0,
    display: 'flex',
    flexDirection: 'column',
    backgroundColor: orqentraColors.darkNavy,
    overflowX: 'hidden',
    overflowY: 'auto',
    transition: 'width 0.2s ease',
    zIndex: 100,
    // Custom scrollbar for dark surface
    scrollbarWidth: 'thin',
    scrollbarColor: 'rgba(255,255,255,0.1) transparent',
  },
  sidebarExpanded: {
    width: `${sidebarWidth.expanded}px`,
  },
  sidebarCollapsed: {
    width: `${sidebarWidth.collapsed}px`,
  },
  navContent: {
    flex: 1,
    padding: '8px 0',
  },
  group: {
    marginBottom: '4px',
  },
  groupLabel: {
    padding: '8px 16px 4px',
    fontSize: '10px',
    fontWeight: '600',
    color: 'rgba(255,255,255,0.35)',
    textTransform: 'uppercase',
    letterSpacing: '0.08em',
    whiteSpace: 'nowrap',
    overflow: 'hidden',
  },
  navItem: {
    display: 'flex',
    alignItems: 'center',
    gap: '10px',
    padding: '7px 12px',
    margin: '1px 6px',
    borderRadius: '4px',
    cursor: 'pointer',
    color: 'rgba(255,255,255,0.65)',
    textDecoration: 'none',
    fontSize: '13px',
    fontWeight: '400',
    whiteSpace: 'nowrap',
    overflow: 'hidden',
    transition: 'background 0.1s ease, color 0.1s ease',
    borderLeft: '2px solid transparent',
    ':hover': {
      backgroundColor: 'rgba(52, 120, 246, 0.12)',
      color: 'rgba(255,255,255,0.9)',
    },
  },
  navItemCollapsed: {
    justifyContent: 'center',
    padding: '9px 0',
    margin: '1px 4px',
  },
  navItemActive: {
    backgroundColor: 'rgba(52, 120, 246, 0.15)',
    color: orqentraColors.enterpriseBlue,
    fontWeight: '500',
    borderLeft: `2px solid ${orqentraColors.enterpriseBlue}`,
    ':hover': {
      backgroundColor: 'rgba(52, 120, 246, 0.2)',
      color: orqentraColors.enterpriseBlue,
    },
  },
  icon: {
    fontSize: '18px',
    flexShrink: 0,
    display: 'flex',
    alignItems: 'center',
    justifyContent: 'center',
    width: '20px',
  },
  label: {
    overflow: 'hidden',
    textOverflow: 'ellipsis',
  },
  divider: {
    height: '1px',
    backgroundColor: 'rgba(255,255,255,0.07)',
    margin: '6px 0',
  },
});

function NavItemRow({ item, collapsed, active }: { item: NavItem; collapsed: boolean; active: boolean }) {
  const styles = useStyles();
  const Icon = item.icon;

  return (
    <Link
      to={item.path}
      className={`${styles.navItem}${collapsed ? ` ${styles.navItemCollapsed}` : ''}${active ? ` ${styles.navItemActive}` : ''}`}
      aria-label={item.label}
      aria-current={active ? 'page' : undefined}
      title={collapsed ? item.label : undefined}
    >
      <span className={styles.icon}>
        <Icon />
      </span>
      {!collapsed && <span className={styles.label}>{item.label}</span>}
    </Link>
  );
}

export function Sidebar({ collapsed }: SidebarProps) {
  const styles = useStyles();
  const location = useLocation();
  const { user } = useAuth();

  /**
   * Hides platform-operator entries from users without `platform_role`.
   *
   * UX ONLY. The backend's PlatformAdminPolicy is the authority and answers 403 no matter what
   * the sidebar renders, so this never becomes the security control. It exists so an
   * organization admin is not shown a surface they cannot use — and, importantly, an
   * organization-level role of `super_admin` does NOT satisfy it: only the separate
   * platform_role claim does.
   */
  const canSee = (item: NavItem): boolean =>
    (!item.platformOnly || user?.platformRole === 'super_admin') &&
    // EntityRead (admin, analyst) from the ORGANIZATION role only; same UX-not-security rule as above.
    (!item.entityRead || entityPermissionsForRole(user?.role).canRead);

  function isActive(path: string) {
    return path === '/' ? location.pathname === '/' : location.pathname.startsWith(path);
  }

  return (
    <nav
      className={`${styles.sidebar} ${collapsed ? styles.sidebarCollapsed : styles.sidebarExpanded}`}
      aria-label="Main navigation"
    >
      <div className={styles.navContent}>
        {navigationGroups.map((group, gIndex) => (
          <div key={group.id} className={styles.group}>
            {!collapsed && <div className={styles.groupLabel}>{group.label}</div>}
            {group.items.filter(canSee).map((item) => (
              <NavItemRow
                key={item.id}
                item={item}
                collapsed={collapsed}
                active={isActive(item.path)}
              />
            ))}
            {gIndex < navigationGroups.length - 1 && collapsed && (
              <div className={styles.divider} />
            )}
          </div>
        ))}
      </div>
    </nav>
  );
}
