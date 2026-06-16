import {
  makeStyles,
  tokens,
  Text,
  Badge,
  Spinner,
  Table,
  TableHeader,
  TableHeaderCell,
  TableBody,
  TableRow,
  TableCell,
  TableCellLayout,
  MessageBar,
  Tooltip,
  Button,
} from '@fluentui/react-components';
import { PersonAddRegular, ShieldCheckmarkRegular } from '@fluentui/react-icons';
import { PageHeader } from '@/components/PageHeader';
import { useUsers } from '@/hooks/useUsers';

const useStyles = makeStyles({
  toolbar: {
    display: 'flex',
    alignItems: 'center',
    justifyContent: 'space-between',
    marginBottom: '16px',
  },
  tableWrap: {
    border: `1px solid ${tokens.colorNeutralStroke1}`,
    borderRadius: '6px',
    overflow: 'hidden',
  },
  emptyState: {
    padding: '48px 24px',
    textAlign: 'center',
    color: tokens.colorNeutralForeground3,
    fontSize: '13px',
  },
  roleBadge: {
    textTransform: 'capitalize',
  },
});

const ROLE_COLORS: Record<string, 'brand' | 'warning' | 'informative' | 'subtle'> = {
  admin:     'brand',
  executive: 'warning',
  manager:   'informative',
  analyst:   'informative',
  employee:  'subtle',
};

function roleBadgeColor(role: string): 'brand' | 'warning' | 'informative' | 'subtle' {
  return ROLE_COLORS[role] ?? 'subtle';
}

export function UsersRolesPage() {
  const styles = useStyles();
  const { users, loading, error } = useUsers();

  return (
    <>
      <PageHeader
        title="Users & Roles"
        subtitle="View team members and their access levels for this organization"
        breadcrumbs={[{ label: 'Overview', path: '/' }, { label: 'Users & Roles' }]}
      />

      {/* Toolbar */}
      <div className={styles.toolbar}>
        <Text size={200} style={{ color: tokens.colorNeutralForeground3 }}>
          {loading ? '' : `${users.length} member${users.length === 1 ? '' : 's'}`}
        </Text>
        <Tooltip content="User invitations coming soon" relationship="description">
          <Button
            appearance="primary"
            icon={<PersonAddRegular />}
            disabled
            data-testid="invite-user-btn"
          >
            Invite User
          </Button>
        </Tooltip>
      </div>

      {/* Error state */}
      {error && (
        <MessageBar intent="error" data-testid="users-error">
          {error}
        </MessageBar>
      )}

      {/* Loading state */}
      {loading && !error && (
        <div style={{ padding: '48px 0', textAlign: 'center' }} data-testid="users-loading">
          <Spinner label="Loading users…" />
        </div>
      )}

      {/* Table */}
      {!loading && !error && users.length > 0 && (
        <div className={styles.tableWrap} data-testid="users-table">
          <Table>
            <TableHeader>
              <TableRow>
                <TableHeaderCell>Email</TableHeaderCell>
                <TableHeaderCell style={{ width: 130 }}>Role</TableHeaderCell>
                <TableHeaderCell style={{ width: 80 }}>MFA</TableHeaderCell>
                <TableHeaderCell style={{ width: 100 }}>Status</TableHeaderCell>
              </TableRow>
            </TableHeader>
            <TableBody>
              {users.map(user => (
                <TableRow key={user.id} data-testid={`user-row-${user.id}`}>
                  <TableCell>
                    <TableCellLayout>{user.email}</TableCellLayout>
                  </TableCell>
                  <TableCell>
                    <Badge
                      appearance="tint"
                      color={roleBadgeColor(user.role)}
                      className={styles.roleBadge}
                      data-testid={`role-badge-${user.id}`}
                    >
                      {user.role}
                    </Badge>
                  </TableCell>
                  <TableCell>
                    {user.mfa_enabled ? (
                      <Tooltip content="MFA enabled" relationship="label">
                        <ShieldCheckmarkRegular
                          style={{ color: tokens.colorPaletteGreenForeground1 }}
                          aria-label="MFA enabled"
                          data-testid={`mfa-on-${user.id}`}
                        />
                      </Tooltip>
                    ) : (
                      <Text size={200} style={{ color: tokens.colorNeutralForeground3 }}
                            data-testid={`mfa-off-${user.id}`}>
                        Off
                      </Text>
                    )}
                  </TableCell>
                  <TableCell>
                    <Badge
                      appearance="tint"
                      color={user.deactivated_at ? 'severe' : 'success'}
                      data-testid={`status-badge-${user.id}`}
                    >
                      {user.deactivated_at ? 'Deactivated' : 'Active'}
                    </Badge>
                  </TableCell>
                </TableRow>
              ))}
            </TableBody>
          </Table>
        </div>
      )}

      {/* Empty state */}
      {!loading && !error && users.length === 0 && (
        <div className={styles.emptyState} data-testid="users-empty">
          <Text size={200}>No active users found for this organization.</Text>
        </div>
      )}
    </>
  );
}
