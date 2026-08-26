import { describe, it, expect } from 'vitest';
import {
  connectorPermissionsForRole,
  ORGANIZATION_ROLES,
} from '@/auth/connectorPermissions';

/**
 * Phase D3D-C — the connector permission model.
 *
 * THESE ARE UX TESTS, NOT SECURITY TESTS. They prove the dashboard offers the right controls to the
 * right role. They prove nothing about enforcement: `orqentra-api` denies these routes regardless of
 * what the UI renders, and that is verified by the backend suites committed in D3D-B
 * (ConnectorRoleMatrixTests, ConnectorAuthorizationGuardTests,
 * ConnectorPolicyCrossTenantRlsTests).
 *
 * The correct reading of a hidden control is "the backend denies this role, so the frontend does not
 * offer it" — never "this role cannot do it because the button is hidden".
 *
 * The function is pure, so the whole vocabulary can be covered exhaustively without rendering.
 */
describe('connectorPermissionsForRole', () => {
  // ── The approved matrix ───────────────────────────────────────────────────

  it.each([
    ['employee',  { canRead: true,  canOperate: false, canManage: false }],
    ['analyst',   { canRead: true,  canOperate: false, canManage: false }],
    ['manager',   { canRead: true,  canOperate: true,  canManage: false }],
    ['executive', { canRead: true,  canOperate: true,  canManage: false }],
    ['admin',     { canRead: true,  canOperate: true,  canManage: true  }],
  ])('grants %s exactly the approved capabilities', (role, expected) => {
    expect(connectorPermissionsForRole(role)).toEqual(expected);
  });

  it('mirrors the backend sets: Read is every approved role', () => {
    for (const role of ORGANIZATION_ROLES) {
      expect(connectorPermissionsForRole(role).canRead).toBe(true);
    }
  });

  it('mirrors the backend sets: Operate is exactly admin, executive, manager', () => {
    const operators = ORGANIZATION_ROLES.filter(
      r => connectorPermissionsForRole(r).canOperate,
    );
    expect([...operators].sort()).toEqual(['admin', 'executive', 'manager']);
  });

  it('mirrors the backend sets: Manage is exactly admin', () => {
    const managers = ORGANIZATION_ROLES.filter(
      r => connectorPermissionsForRole(r).canManage,
    );
    expect(managers).toEqual(['admin']);
  });

  // ── Fail closed ───────────────────────────────────────────────────────────

  /**
   * Anything outside the vocabulary grants nothing. There is deliberately no fallback to
   * `employee`: granting the lowest capability on the strength of an ABSENCE is exactly the mistake
   * the backend handler also refuses to make.
   */
  it.each([
    ['null',            null],
    ['undefined',       undefined],
    ['empty string',    ''],
    ['whitespace',      '   '],
    ['ADMIN',           'ADMIN'],
    ['Admin',           'Admin'],
    ['trailing space',  'admin '],
    ['leading space',   ' admin'],
    ['Administrator',   'Administrator'],
    ['adminn',          'adminn'],
    ['super_admin',     'super_admin'],
    ['unknown role',    'contractor'],
  ])('fails closed for %s', (_label, role) => {
    expect(connectorPermissionsForRole(role as string | null | undefined)).toEqual({
      canRead: false,
      canOperate: false,
      canManage: false,
    });
  });

  /**
   * The two whitespace cases differ from the accepted value by exactly one character, so their
   * length is asserted rather than left to the eye — the same trap the backend matrix hit.
   */
  it('treats the whitespace variants as genuinely different strings', () => {
    expect('admin '.length).toBe(6);
    expect(' admin'.length).toBe(6);
    expect('admin'.length).toBe(5);
    expect(connectorPermissionsForRole('admin').canManage).toBe(true);
  });

  // ── platform_role must not participate ────────────────────────────────────

  /**
   * `platform_role` carries no organization, so it is not tenant authority. The function's signature
   * is the primary control here — it accepts a role and nothing else, so there is no platform claim
   * available to consult even by mistake. This records the intent that the signature protects.
   */
  it('cannot be influenced by a platform role, because it never receives one', () => {
    expect(connectorPermissionsForRole.length).toBe(1);
    // Passed AS an organization role, super_admin is simply not in the vocabulary.
    expect(connectorPermissionsForRole('super_admin').canOperate).toBe(false);
    expect(connectorPermissionsForRole('super_admin').canManage).toBe(false);
  });

  // ── No hierarchy arithmetic ───────────────────────────────────────────────

  /**
   * Executive sits above manager in the documented ordering and receives exactly the same connector
   * capabilities. If a rank comparison ever replaced the explicit sets, executive would silently
   * gain Manage.
   */
  it('gives executive the same capabilities as manager, not more', () => {
    expect(connectorPermissionsForRole('executive'))
      .toEqual(connectorPermissionsForRole('manager'));
    expect(connectorPermissionsForRole('executive').canManage).toBe(false);
  });
});
