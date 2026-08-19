import { useState } from 'react';
import { useNavigate } from 'react-router-dom';
import {
  makeStyles,
  tokens,
  Button,
  Avatar,
  Badge,
  Menu,
  MenuTrigger,
  MenuPopover,
  MenuList,
  MenuItem,
  MenuDivider,
  Text,
} from '@fluentui/react-components';
import {
  AlertRegular,
  QuestionCircleRegular,
  ChevronDownRegular,
  NavigationRegular,
  PersonRegular,
  SignOutRegular,
  SettingsRegular,
  ShieldKeyholeRegular,
} from '@fluentui/react-icons';
import { topBarHeight } from '@/theme/tokens';
import logoHorizontal from '@/assets/logo-horizontal.svg?url';
import { GlobalSearchBox } from '@/components/GlobalSearchBox';
import { useOrganization } from '@/context/OrganizationContext';
import { useAuth } from '@/context/AuthContext';
import { ROUTES } from '@/app/routes';

interface TopCommandBarProps {
  sidebarCollapsed: boolean;
  onToggleSidebar: () => void;
}

const useStyles = makeStyles({
  bar: {
    position: 'fixed',
    top: 0,
    left: 0,
    right: 0,
    height: `${topBarHeight}px`,
    zIndex: 200,
    display: 'flex',
    alignItems: 'center',
    gap: '8px',
    padding: '0 16px',
    backgroundColor: tokens.colorNeutralBackground2,
    borderBottom: `1px solid ${tokens.colorNeutralStroke1}`,
  },
  logoArea: {
    display: 'flex',
    alignItems: 'center',
    gap: '8px',
    minWidth: '192px',
    transition: 'min-width 0.2s ease',
  },
  logoAreaCollapsed: {
    minWidth: '0px',
  },
  logoImg: {
    height: '44px',
    width: 'auto',
    pointerEvents: 'none',
    flexShrink: 0,
  },
  center: {
    display: 'flex',
    alignItems: 'center',
    gap: '8px',
    flex: 1,
    maxWidth: '600px',
  },
  orgSelector: {
    display: 'flex',
    alignItems: 'center',
    gap: '6px',
    padding: '4px 10px',
    border: `1px solid ${tokens.colorNeutralStroke1}`,
    borderRadius: '4px',
    cursor: 'pointer',
    backgroundColor: tokens.colorNeutralBackground1,
    whiteSpace: 'nowrap',
    ':hover': {
      backgroundColor: tokens.colorNeutralBackground3,
    },
  },
  orgName: {
    fontSize: '13px',
    fontWeight: '500',
    color: tokens.colorNeutralForeground1,
  },
  right: {
    display: 'flex',
    alignItems: 'center',
    gap: '4px',
    marginLeft: 'auto',
  },
  notificationWrapper: {
    position: 'relative',
    display: 'inline-flex',
  },
});

export function TopCommandBar({ sidebarCollapsed, onToggleSidebar }: TopCommandBarProps) {
  const styles = useStyles();
  const { organization, loading: orgLoading } = useOrganization();
  const { user, signOut } = useAuth();
  const navigate = useNavigate();
  const [signingOut, setSigningOut] = useState(false);
  const orgName = orgLoading ? '…' : (organization?.name ?? 'Organization');

  return (
    <header className={styles.bar} role="banner">
      {/* Hamburger + Logo */}
      <div className={`${styles.logoArea}${sidebarCollapsed ? ` ${styles.logoAreaCollapsed}` : ''}`}>
        <Button
          appearance="subtle"
          icon={<NavigationRegular />}
          onClick={onToggleSidebar}
          aria-label={sidebarCollapsed ? 'Expand sidebar' : 'Collapse sidebar'}
        />
        <img
          src={logoHorizontal}
          alt="Orqentra"
          className={styles.logoImg}
        />
      </div>

      {/* Center: org selector + search */}
      <div className={styles.center}>
        {/* Placeholder org selector */}
        <Menu>
          <MenuTrigger disableButtonEnhancement>
            <button className={styles.orgSelector} aria-label="Select organization">
              <Text className={styles.orgName} data-testid="org-name">{orgName}</Text>
              <ChevronDownRegular style={{ fontSize: 12, color: '#6B7280' }} />
            </button>
          </MenuTrigger>
          <MenuPopover>
            <MenuList>
              {/* Single-org display: the current organization, shown as a
                  disabled/current item. Org switching is not implemented yet. */}
              <MenuItem disabled data-testid="org-menu-current">
                <Text size={200}>{orgName}</Text>
              </MenuItem>
            </MenuList>
          </MenuPopover>
        </Menu>

        {/* Global search */}
        <GlobalSearchBox />
      </div>

      {/* Right: actions */}
      <div className={styles.right}>
        {/* Notifications */}
        <div className={styles.notificationWrapper}>
          <Button
            appearance="subtle"
            icon={<AlertRegular />}
            aria-label="Notifications (placeholder)"
          />
          <Badge
            appearance="filled"
            color="danger"
            size="extra-small"
            style={{ position: 'absolute', top: 4, right: 4 }}
          >
            3
          </Badge>
        </div>

        {/* Help */}
        <Button
          appearance="subtle"
          icon={<QuestionCircleRegular />}
          aria-label="Help"
        />

        {/* User menu */}
        <Menu>
          <MenuTrigger disableButtonEnhancement>
            <button
              style={{ background: 'none', border: 'none', cursor: 'pointer', padding: '0 4px', display: 'flex', alignItems: 'center', gap: 6 }}
              aria-label="User menu"
            >
              <Avatar
                size={28}
                icon={<PersonRegular />}
                aria-hidden="true"
              />
            </button>
          </MenuTrigger>
          <MenuPopover>
            <MenuList>
              {/* The access token carries sub/org/role but no display name or email, so the
                  signed-in identity is shown by role rather than inventing a name. */}
              <MenuItem icon={<PersonRegular />} disabled data-testid="user-menu-role">
                {user ? `Signed in as ${user.role}` : 'Not signed in'}
              </MenuItem>
              <MenuDivider />
              {/* The user's own account security — distinct from the organization-wide policy
                  page, which is an administrator surface. */}
              <MenuItem
                icon={<ShieldKeyholeRegular />}
                data-testid="account-security"
                onClick={() => navigate(ROUTES.ACCOUNT_SECURITY)}
              >
                Security
              </MenuItem>
              <MenuItem icon={<SettingsRegular />} disabled>
                Profile Settings
              </MenuItem>
              {/* Calls the real IAM logout endpoint, which revokes the session family
                  server-side. Clearing local memory alone would leave every issued refresh
                  token in the family usable. */}
              <MenuItem
                icon={<SignOutRegular />}
                data-testid="sign-out"
                disabled={signingOut}
                onClick={() => {
                  setSigningOut(true);
                  void signOut().finally(() => {
                    setSigningOut(false);
                    // An EXPLICIT sign-out navigates, so the address bar stops showing the
                    // protected page the user just left. `replace` keeps that page out of
                    // history: pressing Back must not make a location the user can no longer
                    // reach the current route again.
                    //
                    // No returnTo is carried. Signing out is a statement of intent to leave, not
                    // an interrupted journey to resume — that distinction is why RequireAuth
                    // attaches returnTo and this does not.
                    navigate(ROUTES.LOGIN, { replace: true });
                  });
                }}
              >
                {signingOut ? 'Signing out…' : 'Sign Out'}
              </MenuItem>
            </MenuList>
          </MenuPopover>
        </Menu>
      </div>
    </header>
  );
}
