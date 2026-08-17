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

/** Matches the backend's IsPostgresUuid rule so the field rejects obvious typos client-side. */
const UUID_TEXT = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i;

export function LoginPage() {
  const styles = useStyles();
  const { signIn, signOutWarning } = useAuth();

  const [organizationId, setOrganizationId] = useState('');
  const [email, setEmail] = useState('');
  const [password, setPassword] = useState('');
  const [submitting, setSubmitting] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [fieldErrors, setFieldErrors] = useState<{ organizationId?: string; email?: string; password?: string }>({});

  function validate(): boolean {
    const next: typeof fieldErrors = {};
    if (!organizationId.trim()) next.organizationId = 'Organization ID is required';
    else if (!UUID_TEXT.test(organizationId.trim())) next.organizationId = 'Enter a valid organization ID';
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
      await signIn({ organizationId: organizationId.trim(), email: email.trim(), password });
      // No navigation call: the router renders the dashboard as soon as auth status flips.
    } catch {
      // One generic message for every failure. Distinguishing "no such user" from "wrong
      // password" here would rebuild the account-enumeration oracle that IAM deliberately avoids.
      setError('Sign-in failed. Check your details and try again.');
    } finally {
      setSubmitting(false);
    }
  }

  return (
    <div className={styles.page}>
      <div className={styles.card}>
        <div className={styles.header}>
          <Title2>Sign in to Orqentra</Title2>
          <Body1 className={styles.subtitle}>Organizational intelligence platform</Body1>
        </div>

        {/* Surfaced here because this is where a signed-out user lands. Local state was cleared
            either way, but the user must not be told the server revoked their session when it
            did not — their other devices may still hold a live one. */}
        {signOutWarning && !error && (
          <MessageBar intent="warning" role="status" data-testid="signout-warning">
            <MessageBarBody>{signOutWarning}</MessageBarBody>
          </MessageBar>
        )}

        {error && (
          <MessageBar intent="error" role="alert">
            <MessageBarBody>{error}</MessageBarBody>
          </MessageBar>
        )}

        {/* Native form so Enter submits without extra key handling. */}
        <form className={styles.form} onSubmit={handleSubmit} noValidate>
          <Field
            label="Organization ID"
            required
            validationState={fieldErrors.organizationId ? 'error' : 'none'}
            validationMessage={fieldErrors.organizationId}
            // Transitional: the organization is a selector today. Membership is what actually
            // authorizes, and this field disappears once tenant discovery is designed.
            hint="Provided by your Orqentra administrator"
          >
            <Input
              value={organizationId}
              onChange={(_, d) => setOrganizationId(d.value)}
              placeholder="00000000-0000-0000-0000-000000000000"
              autoComplete="off"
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
