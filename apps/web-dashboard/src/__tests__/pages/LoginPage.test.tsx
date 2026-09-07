import { describe, it, expect, vi, beforeEach } from 'vitest';
import { screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { LoginPage } from '@/pages/LoginPage';
import { renderWithProviders } from '../mfa/testUtils';

/**
 * The sign-in form asks for a COMPANY NAME, not a tenant UUID.
 *
 * <p>
 * Two things are pinned here, and both are security properties rather than cosmetics.
 * </p>
 *
 * <p>
 * First, the field must not leak the customer list. There is no lookup, no autocomplete and no
 * "no such company" message: an unauthenticated visitor who could ask whether a name exists could
 * enumerate every organization on the platform, so the form validates only presence and length and
 * lets the server answer every wrong input identically.
 * </p>
 *
 * <p>
 * Second, the typed value is sent VERBATIM. Normalization is a rule that must hold identically in
 * TypeScript, C# and SQL; a browser that pre-normalized would be a fourth implementation, running
 * where nothing can enforce it, and a client that disagreed with the server would silently fail to
 * resolve a tenant that exists.
 * </p>
 */

const authState = {
  status: 'unauthenticated' as const,
  user: null,
  signIn: vi.fn(),
  completeMfaChallenge: vi.fn(),
  signOut: vi.fn(),
  endSessionAfterSecurityChange: vi.fn(),
  signOutWarning: null as string | null,
  sessionNotice: null as string | null,
};

vi.mock('@/context/AuthContext', async () => {
  const actual = await vi.importActual<typeof import('@/context/AuthContext')>('@/context/AuthContext');
  return { ...actual, useAuth: () => authState };
});

const companyField = () => screen.getByLabelText(/company name/i);

async function fillAndSubmit(company: string) {
  const user = userEvent.setup();
  await user.type(companyField(), company);
  await user.type(screen.getByLabelText(/^email/i), 'admin@contoso.test');
  await user.type(screen.getByLabelText(/^password/i), 'correct-horse');
  await user.click(screen.getByRole('button', { name: /sign in/i }));
}

describe('sign-in asks for a company name', () => {
  beforeEach(() => {
    authState.signIn.mockReset();
    authState.signIn.mockResolvedValue({ authenticated: true });
    authState.signOutWarning = null;
    authState.sessionNotice = null;
  });

  it('renders a company name field', () => {
    renderWithProviders(<LoginPage />);
    expect(companyField()).toBeInTheDocument();
  });

  it('no longer asks for an organization ID', () => {
    renderWithProviders(<LoginPage />);
    expect(screen.queryByLabelText(/organization id/i)).not.toBeInTheDocument();
    expect(screen.queryByText(/organization id/i)).not.toBeInTheDocument();
  });

  it('shows no tenant UUID anywhere on the page', () => {
    // The whole point of the change: an operator should never need to hold a UUID to sign in, and
    // the page should not teach them that one exists.
    const { container } = renderWithProviders(<LoginPage />);
    expect(container.innerHTML).not.toMatch(
      /[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}/i,
    );
  });

  it('accepts an ordinary company name', async () => {
    renderWithProviders(<LoginPage />);
    await fillAndSubmit('Contoso Global');

    await waitFor(() => expect(authState.signIn).toHaveBeenCalledTimes(1));
    expect(authState.signIn).toHaveBeenCalledWith(
      expect.objectContaining({ companyName: 'Contoso Global' }),
    );
  });

  it('sends the typed name verbatim, preserving case and inner spacing', async () => {
    // Only the outer whitespace is trimmed, because a trailing space is a slip rather than a
    // choice. Case folding and inner-run collapsing belong to the server.
    renderWithProviders(<LoginPage />);
    await fillAndSubmit('  CoNtOsO   GLOBAL  ');

    await waitFor(() => expect(authState.signIn).toHaveBeenCalledTimes(1));
    expect(authState.signIn).toHaveBeenCalledWith(
      expect.objectContaining({ companyName: 'CoNtOsO   GLOBAL' }),
    );
  });

  it('never sends an organizationId', async () => {
    renderWithProviders(<LoginPage />);
    await fillAndSubmit('Contoso Global');

    await waitFor(() => expect(authState.signIn).toHaveBeenCalledTimes(1));
    expect(authState.signIn.mock.calls[0][0]).not.toHaveProperty('organizationId');
  });

  it('requires a company name before it will submit', async () => {
    renderWithProviders(<LoginPage />);
    const user = userEvent.setup();
    await user.type(screen.getByLabelText(/^email/i), 'admin@contoso.test');
    await user.type(screen.getByLabelText(/^password/i), 'correct-horse');
    await user.click(screen.getByRole('button', { name: /sign in/i }));

    expect(await screen.findByText(/company name is required/i)).toBeInTheDocument();
    expect(authState.signIn).not.toHaveBeenCalled();
  });

  it('does not reject a name for failing to look like a UUID', async () => {
    // The old field enforced a UUID shape. If any of that validation survived, a real company
    // name would be refused before the request was ever made.
    renderWithProviders(<LoginPage />);
    await fillAndSubmit('Ürünler Ticaret A.S.');

    await waitFor(() => expect(authState.signIn).toHaveBeenCalledTimes(1));
  });

  it('caps the field length in the DOM', () => {
    renderWithProviders(<LoginPage />);
    expect(companyField()).toHaveAttribute('maxlength', '200');
  });

  it('offers no autocomplete of existing company names', () => {
    // autoComplete="organization" lets the BROWSER fill in what this user has typed before. It is
    // not a server lookup, and there must be no list, datalist or suggestion source behind it:
    // that would publish the tenant directory to anyone who opened the page.
    const { container } = renderWithProviders(<LoginPage />);
    expect(companyField()).toHaveAttribute('autocomplete', 'organization');
    expect(companyField()).not.toHaveAttribute('list');
    expect(container.querySelector('datalist')).toBeNull();
  });
});
