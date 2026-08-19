import { describe, it, expect, vi, beforeEach, afterEach } from 'vitest';
import { render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import {
  MemoryRouter,
  Route,
  Routes,
  useLocation,
  useNavigate,
  useNavigationType,
} from 'react-router-dom';
import { FluentProvider, createLightTheme } from '@fluentui/react-components';
import { RequireAuth } from '@/app/RequireAuth';
import { LoginRoute } from '@/app/LoginRoute';
import { ROUTES } from '@/app/routes';
import { safeReturnTo } from '@/app/returnTo';

/**
 * Sign-out and protected-route navigation.
 *
 * <h3>The defect under test</h3>
 * <p>
 * Authentication was enforced by rendering the sign-in page INSTEAD of the router, so the URL took
 * no part in the decision. Signing out at `/connectors` left the address bar reading
 * `/connectors`, and opening a protected URL while signed out rendered the login form at that URL.
 * Never an access-control hole — the backend refuses unauthenticated requests either way — but the
 * location lied about what was on screen. These assert on the LOCATION, which is the thing that
 * was wrong; asserting only that a login form appears would have passed against the broken build.
 * </p>
 *
 * <h3>Why MemoryRouter and not createMemoryRouter</h3>
 * <p>
 * The data router cannot navigate under jsdom in this environment: `@remix-run/router` constructs
 * a `new Request(...)` carrying jsdom's AbortSignal, and undici rejects it as not being a native
 * AbortSignal, so every navigation rejects. The application still uses `createBrowserRouter` in
 * the browser, where no such mismatch exists. MemoryRouter exercises the same components and the
 * same `<Navigate>` semantics without constructing a Request.
 * </p>
 */

const theme = createLightTheme({
  10: '#fff', 20: '#fff', 30: '#fff', 40: '#fff', 50: '#fff', 60: '#fff', 70: '#fff', 80: '#3478F6',
  90: '#fff', 100: '#fff', 110: '#fff', 120: '#fff', 130: '#fff', 140: '#fff', 150: '#fff', 160: '#fff',
});

/**
 * vi.hoisted, because vi.mock is hoisted above ordinary declarations: a factory closing over a
 * plain `const` reads it inside the temporal dead zone.
 */
const auth = vi.hoisted(() => ({
  status: 'authenticated' as 'authenticated' | 'unauthenticated' | 'bootstrapping',
  signOut: vi.fn(),
}));

vi.mock('@/context/AuthContext', () => ({ useAuth: () => auth }));
vi.mock('@/context/OrganizationContext', () => ({
  OrganizationProvider: ({ children }: { children: React.ReactNode }) => children,
  useOrganization: () => ({ organization: null, loading: false, error: null, refresh: vi.fn() }),
}));

/** Surfaces the live location and navigation type, which is what the defect was about. */
function LocationProbe() {
  const location = useLocation();
  const navigationType = useNavigationType();
  return (
    <>
      <span data-testid="pathname">{location.pathname}</span>
      <span data-testid="search">{location.search}</span>
      <span data-testid="nav-type">{navigationType}</span>
    </>
  );
}

/** Stand-in protected page carrying the sign-out control, mirroring TopCommandBar's handler. */
function ProtectedPage() {
  const navigate = useNavigate();
  return (
    <div>
      <span data-testid="protected">connectors content</span>
      <button
        data-testid="sign-out"
        onClick={() => {
          void auth.signOut().finally(() => navigate(ROUTES.LOGIN, { replace: true }));
        }}
      >
        Sign Out
      </button>
    </div>
  );
}

function renderAt(path: string) {
  return render(
    <FluentProvider theme={theme}>
      <MemoryRouter initialEntries={[path]}>
        <LocationProbe />
        <Routes>
          <Route path={ROUTES.LOGIN} element={<LoginRoute />} />
          <Route path="/" element={<RequireAuth />}>
            <Route index element={<div data-testid="overview">overview</div>} />
            <Route path="connectors" element={<ProtectedPage />} />
          </Route>
        </Routes>
      </MemoryRouter>
    </FluentProvider>,
  );
}

const pathname = () => screen.getByTestId('pathname').textContent;
const search = () => screen.getByTestId('search').textContent;
const navType = () => screen.getByTestId('nav-type').textContent;

describe('explicit sign-out routing', () => {
  beforeEach(() => {
    auth.status = 'authenticated';
    // The real signOut clears auth state before the caller navigates. A mock that leaves the
    // status 'authenticated' makes LoginRoute correctly bounce the user back to '/', which looks
    // like a routing failure but is the mock lying about the world.
    auth.signOut.mockReset().mockImplementation(async () => {
      auth.status = 'unauthenticated';
    });
  });
  afterEach(() => vi.clearAllMocks());

  it('1-4. signing out at /connectors revokes, clears the page, and lands on /login', async () => {
    renderAt('/connectors');
    expect(screen.getByTestId('protected')).toBeInTheDocument();
    expect(pathname()).toBe('/connectors');

    await userEvent.click(screen.getByTestId('sign-out'));

    // Server-side revocation attempted.
    expect(auth.signOut).toHaveBeenCalledTimes(1);

    // The LOCATION moved — the assertion the old implementation could not satisfy.
    await waitFor(() => expect(pathname()).toBe('/login'));
    expect(screen.queryByTestId('protected')).not.toBeInTheDocument();

    // No returnTo on an explicit sign-out: leaving is intent, not an interrupted journey.
    expect(search()).toBe('');
  });

  it('3. the sign-in surface renders once auth state is cleared', async () => {
    renderAt('/connectors');
    await userEvent.click(screen.getByTestId('sign-out'));

    await waitFor(() => expect(pathname()).toBe('/login'));
    await waitFor(() => expect(screen.getByLabelText(/organization id/i)).toBeInTheDocument());
  });

  it('5. uses history REPLACEMENT so Back does not restore the protected route', async () => {
    renderAt('/connectors');
    await userEvent.click(screen.getByTestId('sign-out'));

    await waitFor(() => expect(pathname()).toBe('/login'));
    // REPLACE rather than PUSH: the protected location must not remain a history entry the user
    // can step back onto after signing out.
    expect(navType()).toBe('REPLACE');
  });
});

describe('protected route while unauthenticated', () => {
  beforeEach(() => { auth.status = 'unauthenticated'; });
  afterEach(() => vi.clearAllMocks());

  it('6. direct navigation to /connectors REDIRECTS rather than rendering login at that URL', async () => {
    renderAt('/connectors');

    // The precise defect: the pathname previously stayed /connectors while login rendered.
    await waitFor(() => expect(pathname()).toBe('/login'));
    expect(screen.queryByTestId('protected')).not.toBeInTheDocument();
  });

  it('6b. carries the attempted path as an internal returnTo', async () => {
    renderAt('/connectors');
    await waitFor(() => expect(pathname()).toBe('/login'));
    expect(new URLSearchParams(search() ?? '').get('returnTo')).toBe('/connectors');
  });

  it('6c. the redirect replaces, so Back does not re-trigger it', async () => {
    renderAt('/connectors');
    await waitFor(() => expect(pathname()).toBe('/login'));
    expect(navType()).toBe('REPLACE');
  });

  it('the root path redirects without a pointless returnTo', async () => {
    renderAt('/');
    await waitFor(() => expect(pathname()).toBe('/login'));
    expect(search()).toBe('');
  });

  it('bootstrapping renders neither the application nor a redirect', async () => {
    auth.status = 'bootstrapping';
    renderAt('/connectors');

    // Redirecting mid-bootstrap would flash a sign-in form at a signed-in user and lose the deep
    // link; rendering the application would fire anonymous protected requests.
    expect(pathname()).toBe('/connectors');
    expect(screen.queryByTestId('protected')).not.toBeInTheDocument();
    expect(screen.getByLabelText(/restoring your session/i)).toBeInTheDocument();
  });
});

describe('an authenticated visitor landing on /login', () => {
  beforeEach(() => { auth.status = 'authenticated'; });

  it('is sent to the dashboard rather than shown a sign-in form', async () => {
    renderAt('/login');
    await waitFor(() => expect(pathname()).toBe('/'));
  });

  it('follows a SAFE returnTo', async () => {
    renderAt('/login?returnTo=%2Fconnectors');
    await waitFor(() => expect(pathname()).toBe('/connectors'));
  });

  it('IGNORES an off-site returnTo and falls back to the dashboard', async () => {
    renderAt('/login?returnTo=https%3A%2F%2Fevil.example%2Fx');
    // Honouring this would be an open redirect handed out by our own sign-in flow.
    await waitFor(() => expect(pathname()).toBe('/'));
  });

  it('IGNORES a protocol-relative returnTo', async () => {
    renderAt('/login?returnTo=%2F%2Fevil.example%2Fx');
    await waitFor(() => expect(pathname()).toBe('/'));
  });
});

describe('safeReturnTo', () => {
  it.each([
    ['a plain internal path', '/connectors', '/connectors'],
    ['an internal path with a query', '/events?severity=high', '/events?severity=high'],
    ['a percent-encoded internal path', '%2Fconnectors', '/connectors'],
  ])('accepts %s', (_label, input, expected) => {
    expect(safeReturnTo(input)).toBe(expected);
  });

  it.each([
    ['an absolute https URL', 'https://evil.example/x'],
    ['an absolute http URL', 'http://evil.example/x'],
    ['a protocol-relative URL', '//evil.example/x'],
    ['an encoded protocol-relative URL', '%2F%2Fevil.example'],
    ['a backslash protocol-relative URL', '/\\evil.example'],
    ['a double-backslash URL', '\\\\evil.example'],
    ['a javascript scheme', 'javascript:alert(1)'],
    ['a scheme behind a slash', '/https://evil.example'],
    ['a bare host', 'evil.example'],
    ['a tab-obfuscated value', '/\t/evil.example'],
    ['a newline-obfuscated value', '/\n//evil.example'],
    ['the login path itself', '/login'],
    ['an empty string', ''],
    ['null', null],
    ['undefined', undefined],
  ])('rejects %s', (_label, input) => {
    expect(safeReturnTo(input as string | null | undefined)).toBeNull();
  });
});
