import { describe, it, expect } from 'vitest';
import { entityPermissionsForRole } from '@/auth/entityPermissions';
import { ORGANIZATION_ROLES } from '@/auth/connectorPermissions';

/**
 * S13-7 — the entity permission model mirrors the S13-6 policies exactly: EntityRead = admin, analyst; EntityManage =
 * admin. UX only; the API is the authority. No rank arithmetic, no platform role, fail closed.
 */
describe('entityPermissionsForRole', () => {
  it('admin reads and manages', () => {
    expect(entityPermissionsForRole('admin')).toEqual({ canRead: true, canManage: true });
  });

  it('analyst reads but never manages', () => {
    expect(entityPermissionsForRole('analyst')).toEqual({ canRead: true, canManage: false });
  });

  it.each(['executive', 'manager', 'employee'])('%s gets nothing (no rank arithmetic)', role => {
    expect(entityPermissionsForRole(role)).toEqual({ canRead: false, canManage: false });
  });

  it('covers the whole V028 vocabulary', () => {
    const readers = ORGANIZATION_ROLES.filter(r => entityPermissionsForRole(r).canRead);
    const managers = ORGANIZATION_ROLES.filter(r => entityPermissionsForRole(r).canManage);
    expect(readers).toEqual(['admin', 'analyst']);
    expect(managers).toEqual(['admin']);
  });

  it.each([null, undefined, '', 'ADMIN', 'Admin', ' admin', 'admin ', 'super_admin', 'platform_admin', 'unknown'])(
    'fails closed for %j',
    role => {
      expect(entityPermissionsForRole(role)).toEqual({ canRead: false, canManage: false });
    },
  );
});
