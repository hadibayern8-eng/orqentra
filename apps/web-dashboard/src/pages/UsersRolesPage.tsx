import { PlaceholderPage } from './_PlaceholderPage';

export function UsersRolesPage() {
  return (
    <PlaceholderPage
      title="Users & Roles"
      subtitle="User management and role assignment"
      breadcrumbs={[{ label: 'Overview', path: '/' }, { label: 'Users & Roles' }]}
      description="Manage users, assign roles (Admin, Manager, Analyst, Executive), send invitations, and configure access. Organization ID is enforced on all queries — no cross-tenant data is accessible."
      columns={[
        { key: 'name',       label: 'Name' },
        { key: 'email',      label: 'Email',        width: '200px' },
        { key: 'role',       label: 'Role',         width: '120px' },
        { key: 'status',     label: 'Status',       width: '100px' },
        { key: 'last_login', label: 'Last Login',   width: '130px' },
        { key: 'mfa',        label: 'MFA',          width: '60px' },
        { key: 'actions',    label: 'Actions',      width: '100px' },
      ]}
    />
  );
}
