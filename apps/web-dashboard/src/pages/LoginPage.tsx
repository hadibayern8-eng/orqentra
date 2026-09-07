import { useState, type FormEvent } from 'react';
import {
  Button,
  Field,
  Input,
  MessageBar,
  MessageBarBody,
  Spinner,
  Title2,
  Body1,
  makeStyles,
  tokens,
} from '@fluentui/react-components';
import { useAuth } from '@/context/AuthContext';
import { MfaChallengeCard } from '@/components/mfa/MfaChallengeCard';

const useStyles = makeStyles({
  page: {
    minHeight: '100vh',
    display: 'flex',
    alignItems: 'center',
    justifyContent: 'center',
    backgroundColor: tokens.colorNeutralBackground2,
    padding: tokens.spacingVerticalXXL,
  },
  card: {
    width: '100%',
    maxWidth: '400px',
    backgroundColor: tokens.colorNeutralBackground1,
    borderRadius: tokens.borderRadiusLarge,
    boxShadow: tokens.shadow16,
    padding: tokens.spacingVerticalXXL,
    display: 'flex',
    flexDirection: 'column',
    rowGap: tokens.spacingVerticalL,
  },
  header: { display: 'flex', flexDirection: 'column', rowGap: tokens.spacingVerticalXS },
  subtitle: { color: tokens.colorNeutralForeground3 },
  form: { display: 'flex', flexDirection: 'column', rowGap: tokens.spacingVerticalM },
  actions: { marginTop: tokens.spacingVerticalS },
  hint: { color: tokens.colorNeutralForeground3, fontSize: tokens.fontSizeBase200 },
});

/** Mirrors COMPANY_NAME_MAX_LENGTH in the IAM DTO so an absurd paste is caught before the network. */
const COMPANY_NAME_MAX_LENGTH = 200;

export function LoginPage() {
  const styles = useStyles();
  const { signIn, signOutWarning, sessionNotice } = useAuth();

  const [companyName, setCompanyName] = useState('');
  const [email, setEmail] = useState('');
  const [password, setPassword] = useState('');
  const [submitting, setSubmitting] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [fieldErrors, setFieldErrors] = useState<{ companyName?: string; email?: string; password?: string }>({});

  /**
   * The live MFA challenge, held in component state ONLY.
   *
   * Not in localStorage, not in sessionStorage, not in the URL. It is a short-lived credential
   * that completes an authentication, so persisting it would put a live auth secret somewhere an
   * XSS could read — to save the user one password entry after a reload. Losing it on reload is
   * the intended behaviour; see MfaChallengeCard.
   */
  const [challengeToken, setChallengeToken] = useState<string | null>(null);
  const [challengeNotice, setChallengeNotice] = useState<string | null>(null);

  function validate(): boolean {
    const next: typeof fieldErrors = {};
    // Presence and length only. Whether the company EXISTS is deliberately not knowable here:
    // an unauthenticated existence check would turn this form into a customer directory.
    if (!companyName.trim()) next.companyName = 'Company name is required';
    else if (companyName.trim().length > COMPANY_NAME_MAX_LENGTH)
      next.companyName = `Company name must be ${COMPANY_NAME_MAX_LENGTH} characters or fewer`;
    if (!email.trim()) next.email = 'Email is required';
    if (!password) next.password = 'Password is required';
    setFieldErrors(next);
    return Object.keys(next).length === 0;
  }

  async function handleSubmit(e: FormEvent) {
    e.preventDefault();
    setError(null);
    if (!validate()) return;

    setSubmitting(true);
    try {
      const result = await signIn({ companyName: companyName.trim(), email: email.trim(), password });

      if (!result.authenticated) {
        // A correct password on an MFA account. This is NOT a sign-in: no session exists yet, and
        // auth status is deliberately unchanged. Hold the challenge and show the second step.
        setChallengeToken(result.challengeToken);
        setChallengeNotice(null);
        // The password has done its job; drop it rather than leaving it in state behind the
        // second-factor screen.
        setPassword('');
        return;
      }
      // No navigation call: the router renders the dashboard as soon as auth status flips.
    } catch {
      // One generic message for every failure. Distinguishing "no such user" from "wrong
      // password" here would rebuild the account-enumeration oracle that IAM deliberately avoids.
      setError('Sign-in failed. Check your details and try again.');
    } finally {
      setSubmitting(false);
    }
  }

  /** Returns to the password step and discards the challenge. */
  function restartSignIn(notice?: string): void {
    setChallengeToken(null);
    setChallengeNotice(notice ?? null);
    setPassword('');
    setError(null);
  }

  // The second factor replaces the whole card body: the password step is finished and showing
  // both at once would invite the user to re-submit credentials that are already spent.
  if (challengeToken) {
    return (
      <div className={styles.page}>
        <div className={styles.card}>
          <MfaChallengeCard challengeToken={challengeToken} onRestart={restartSignIn} />
        </div>
      </div>
    );
  }

  return (
    <div className={styles.page}>
      <div className={styles.card}>
        <div className={styles.header}>
          <Title2>Sign in to Orqentra</Title2>
          <Body1 className={styles.subtitle}>Organizational intelligence platform</Body1>
        </div>

        {/* Confirms a deliberate security change the user just made, so landing back on the
            sign-in page reads as the expected next step rather than as a failure. */}
        {sessionNotice && !error && (
          <MessageBar intent="success" role="status" layout="multiline" data-testid="session-notice">
            <MessageBarBody>{sessionNotice}</MessageBarBody>
          </MessageBar>
        )}

        {/* An abandoned or exhausted MFA challenge. Deliberately vague about why. */}
        {challengeNotice && !error && (
          <MessageBar intent="warning" role="status" layout="multiline" data-testid="challenge-notice">
            <MessageBarBody>{challengeNotice}</MessageBarBody>
          </MessageBar>
        )}

        {/* Surfaced here because this is where a signed-out user lands. Local state was cleared
            either way, but the user must not be told the server revoked their session when it
            did not — their other devices may still hold a live one. */}
        {signOutWarning && !error && (
          <MessageBar intent="warning" role="status" layout="multiline" data-testid="signout-warning">
            <MessageBarBody>{signOutWarning}</MessageBarBody>
          </MessageBar>
        )}

        {error && (
          <MessageBar intent="error" role="alert" layout="multiline" data-testid="login-error">
            <MessageBarBody>{error}</MessageBarBody>
          </MessageBar>
        )}

        {/* Native form so Enter submits without extra key handling. */}
        <form className={styles.form} onSubmit={handleSubmit} noValidate>
          <Field
            label="Company name"
            required
            validationState={fieldErrors.companyName ? 'error' : 'none'}
            validationMessage={fieldErrors.companyName}
            // The organization is still a selector - membership is what actually authorizes - but
            // it is now the name the operator already knows rather than a UUID they had to be
            // given. There is deliberately no autocomplete or lookup behind this field: suggesting
            // company names to an unauthenticated visitor would publish the customer list.
            hint="The company name you registered with"
          >
            <Input
              value={companyName}
              onChange={(_, d) => setCompanyName(d.value)}
              placeholder="Contoso Global"
              autoComplete="organization"
              maxLength={COMPANY_NAME_MAX_LENGTH}
              disabled={submitting}
            />
          </Field>

          <Field
            label="Email"
            required
            validationState={fieldErrors.email ? 'error' : 'none'}
            validationMessage={fieldErrors.email}
          >
            <Input
              type="email"
              value={email}
              onChange={(_, d) => setEmail(d.value)}
              autoComplete="username"
              disabled={submitting}
            />
          </Field>

          <Field
            label="Password"
            required
            validationState={fieldErrors.password ? 'error' : 'none'}
            validationMessage={fieldErrors.password}
          >
            {/* type="password" masks input; the value is never logged or persisted. */}
            <Input
              type="password"
              value={password}
              onChange={(_, d) => setPassword(d.value)}
              autoComplete="current-password"
              disabled={submitting}
            />
          </Field>

          <div className={styles.actions}>
            <Button appearance="primary" type="submit" disabled={submitting} style={{ width: '100%' }}>
              {submitting ? <Spinner size="tiny" label="Signing in" /> : 'Sign in'}
            </Button>
          </div>
        </form>

        {/* No self-registration link: account provisioning is an operator function until a
            product decision approves public sign-up. */}
        <Body1 className={styles.hint}>
          Access is provisioned by your administrator.
        </Body1>
      </div>
    </div>
  );
}
