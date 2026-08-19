import { useState, type FormEvent } from 'react';
import {
  Body1,
  Button,
  Link,
  MessageBar,
  MessageBarBody,
  Spinner,
  Title2,
  makeStyles,
  tokens,
} from '@fluentui/react-components';
import { useAuth } from '@/context/AuthContext';
import { MfaUnavailableError, MfaVerificationError } from '@/auth/mfaApi';
import { SecondFactorField, type SecondFactorMode } from './SecondFactorField';

const useStyles = makeStyles({
  header: { display: 'flex', flexDirection: 'column', rowGap: tokens.spacingVerticalXS },
  subtitle: { color: tokens.colorNeutralForeground3 },
  form: { display: 'flex', flexDirection: 'column', rowGap: tokens.spacingVerticalM },
  actions: { marginTop: tokens.spacingVerticalS },
  back: { alignSelf: 'flex-start' },
});

export interface MfaChallengeCardProps {
  /** Held in the parent's memory only. Never persisted, and gone on reload by design. */
  challengeToken: string;
  /** Returns to the password step, discarding the challenge. */
  onRestart: (notice?: string) => void;
}

/**
 * The second leg of sign-in.
 *
 * <h3>This screen is not authenticated</h3>
 * <p>
 * The password proved one factor and produced a challenge; there is no session, no access token
 * and no refresh cookie yet. Only a successful verification creates them, which is why this
 * renders inside the sign-in page rather than anywhere behind the auth gate.
 * </p>
 *
 * <h3>Reload deliberately loses the challenge</h3>
 * <p>
 * The token lives in React state and nothing else. A reload therefore drops it and the user
 * starts from their password again. That is the intended trade: persisting it would mean putting
 * a live authentication credential into browser storage, where an XSS could read it, in exchange
 * for saving one password entry.
 * </p>
 */
export function MfaChallengeCard({ challengeToken, onRestart }: MfaChallengeCardProps) {
  const styles = useStyles();
  const { completeMfaChallenge } = useAuth();

  const [mode, setMode] = useState<SecondFactorMode>('authenticator');
  const [code, setCode] = useState('');
  const [submitting, setSubmitting] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [fieldError, setFieldError] = useState<string | null>(null);

  async function handleSubmit(e: FormEvent): Promise<void> {
    e.preventDefault();
    setError(null);
    setFieldError(null);

    const submitted = code.trim();
    if (!submitted) {
      setFieldError(
        mode === 'authenticator' ? 'Enter the 6-digit code.' : 'Enter one of your recovery codes.',
      );
      return;
    }

    setSubmitting(true);
    try {
      // Sends the challenge and the credential. NOT the mode: which factor verified is the
      // server's determination, and this component's mode is a presentation detail.
      await completeMfaChallenge(challengeToken, submitted);
      // Nothing else to do — the auth gate re-renders the application as soon as status flips.
    } catch (err) {
      if (err instanceof MfaUnavailableError) {
        // Explicitly distinguished from a rejected code. Telling the user their code was wrong
        // during a Vault or Redis outage would send them to burn a recovery code for nothing.
        setError('Verification is temporarily unavailable. Please try again in a moment.');
      } else if (err instanceof MfaVerificationError && err.kind === 'throttled') {
        onRestart('Too many attempts. Please sign in again.');
      } else {
        // One message for a wrong code, an old code, a replayed code and a spent recovery code.
        // The server does not distinguish them to the client, and neither should this.
        setFieldError('The verification code was not accepted.');
        setCode('');
      }
    } finally {
      setSubmitting(false);
    }
  }

  return (
    <>
      <div className={styles.header}>
        <Title2>Two-step verification</Title2>
        <Body1 className={styles.subtitle}>
          {mode === 'authenticator'
            ? 'Enter the code from your authenticator app to finish signing in.'
            : 'Enter one of your saved recovery codes to finish signing in.'}
        </Body1>
      </div>

      {error && (
        <MessageBar intent="error" role="alert" layout="multiline" data-testid="mfa-challenge-error">
          <MessageBarBody>{error}</MessageBarBody>
        </MessageBar>
      )}

      <form className={styles.form} onSubmit={handleSubmit} noValidate>
        <SecondFactorField
          mode={mode}
          onModeChange={setMode}
          value={code}
          onChange={setCode}
          error={fieldError}
          disabled={submitting}
          autoFocus
        />

        <div className={styles.actions}>
          <Button
            appearance="primary"
            type="submit"
            disabled={submitting}
            style={{ width: '100%' }}
            data-testid="mfa-verify-submit"
          >
            {submitting ? <Spinner size="tiny" label="Verifying" /> : 'Verify'}
          </Button>
        </div>
      </form>

      <Link
        as="button"
        type="button"
        className={styles.back}
        onClick={() => onRestart()}
        disabled={submitting}
        data-testid="mfa-challenge-cancel"
      >
        Back to sign in
      </Link>
    </>
  );
}
