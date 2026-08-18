import { useCallback, useEffect, useRef, useState, type FormEvent } from 'react';
import {
  Button,
  Dialog,
  DialogActions,
  DialogBody,
  DialogContent,
  DialogSurface,
  DialogTitle,
  Field,
  Input,
  MessageBar,
  MessageBarBody,
  Spinner,
  makeStyles,
  tokens,
} from '@fluentui/react-components';
import { getAccessToken } from '@/auth/accessTokenStore';
import {
  beginMfaEnrollment,
  confirmMfaEnrollment,
  MfaUnavailableError,
  MfaVerificationError,
  type MfaEnrollment,
} from '@/auth/mfaApi';
import { AuthenticatorSetup } from './AuthenticatorSetup';
import { RecoveryCodesPanel } from './RecoveryCodesPanel';

const useStyles = makeStyles({
  body: { display: 'flex', flexDirection: 'column', rowGap: tokens.spacingVerticalM, minWidth: '320px' },
});

type Step = 'password' | 'setup' | 'codes';

export interface MfaEnrollDialogProps {
  open: boolean;
  onDismiss: () => void;
  /** Called once the user has acknowledged their recovery codes. */
  onCompleted: () => void;
}

/**
 * The enable-MFA wizard: password -> scan -> confirm -> save codes.
 *
 * <h3>Sensitive state lives here and nowhere else</h3>
 * <p>
 * The password, the provisioning material (which contains the seed) and the recovery codes are
 * all component state. They are never written to storage, never put in a URL, and never logged.
 * A cleanup effect wipes them when the dialog closes or the component unmounts, so an abandoned
 * enrollment does not leave the seed sitting in a mounted React tree for the rest of the session.
 * </p>
 *
 * <h3>The flow is deliberately not resumable</h3>
 * <p>
 * Closing the dialog discards everything. That is correct rather than unhelpful: the pending
 * factor expires server-side, and restarting enrollment supersedes it and issues a fresh seed.
 * Persisting anything to make this resumable would mean storing the seed.
 * </p>
 */
export function MfaEnrollDialog({ open, onDismiss, onCompleted }: MfaEnrollDialogProps) {
  const styles = useStyles();

  const [step, setStep] = useState<Step>('password');
  const [password, setPassword] = useState('');
  const [code, setCode] = useState('');
  const [enrollment, setEnrollment] = useState<MfaEnrollment | null>(null);
  const [recoveryCodes, setRecoveryCodes] = useState<string[]>([]);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [codeError, setCodeError] = useState<string | null>(null);

  /** Drops every sensitive value. Called on close, on unmount, and after completion. */
  const wipe = useCallback(() => {
    setStep('password');
    setPassword('');
    setCode('');
    setEnrollment(null);
    setRecoveryCodes([]);
    setBusy(false);
    setError(null);
    setCodeError(null);
  }, []);

  // Wipe whenever the dialog is not open, which also covers unmount.
  const wipeRef = useRef(wipe);
  wipeRef.current = wipe;
  useEffect(() => {
    if (!open) wipeRef.current();
    return () => wipeRef.current();
  }, [open]);

  function describe(err: unknown): string {
    // An outage is not a wrong password, and telling the user it was would send them to reset a
    // password that is perfectly correct.
    if (err instanceof MfaUnavailableError) {
      return 'Two-factor setup is temporarily unavailable. Please try again shortly.';
    }
    if (err instanceof MfaVerificationError && err.kind === 'throttled') {
      return 'Too many attempts. Please wait a few minutes and try again.';
    }
    return 'That didn’t work. Check your details and try again.';
  }

  async function submitPassword(e: FormEvent): Promise<void> {
    e.preventDefault();
    if (!password) {
      setError('Enter your current password.');
      return;
    }

    setBusy(true);
    setError(null);
    try {
      const provisioning = await beginMfaEnrollment(getAccessToken(), password);
      setEnrollment(provisioning);
      // Cleared the moment it is no longer needed rather than at the end of the flow.
      setPassword('');
      setStep('setup');
    } catch (err) {
      setError(describe(err));
    } finally {
      setBusy(false);
    }
  }

  async function submitCode(e: FormEvent): Promise<void> {
    e.preventDefault();
    if (!enrollment) return;
    if (code.length !== 6) {
      setCodeError('Enter the 6-digit code from your authenticator app.');
      return;
    }

    setBusy(true);
    setError(null);
    setCodeError(null);
    try {
      const { recoveryCodes: issued } = await confirmMfaEnrollment(
        getAccessToken(),
        enrollment.enrollmentId,
        code,
      );
      setRecoveryCodes(issued);
      setCode('');
      // The seed has served its purpose; drop it before rendering the next step.
      setEnrollment(null);
      setStep('codes');
    } catch (err) {
      if (err instanceof MfaUnavailableError || (err instanceof MfaVerificationError && err.kind === 'throttled')) {
        setError(describe(err));
      } else {
        // One generic message. The server does not distinguish a wrong code from an expired
        // enrollment, and neither should this.
        setCodeError('That code wasn’t accepted. Try the next one your app shows.');
      }
    } finally {
      setBusy(false);
    }
  }

  function finish(): void {
    // Hand control to the parent BEFORE wiping, so the sign-out it triggers is not racing a
    // state reset in an unmounting tree.
    onCompleted();
    wipe();
  }

  const title =
    step === 'password'
      ? 'Confirm your password'
      : step === 'setup'
        ? 'Set up your authenticator app'
        : 'Save your recovery codes';

  return (
    <Dialog
      open={open}
      // The final step must not be dismissible by clicking away: the codes are unrecoverable and
      // an accidental dismissal would lose them permanently.
      modalType={step === 'codes' ? 'alert' : 'modal'}
      onOpenChange={(_, d) => {
        if (!d.open && step !== 'codes') onDismiss();
      }}
    >
      <DialogSurface aria-describedby={undefined}>
        <DialogBody>
          <DialogTitle>{title}</DialogTitle>

          <DialogContent className={styles.body}>
            {error && (
              <MessageBar intent="error" role="alert">
                <MessageBarBody>{error}</MessageBarBody>
              </MessageBar>
            )}

            {step === 'password' && (
              <form onSubmit={submitPassword} noValidate id="mfa-password-form">
                <Field label="Current password" required>
                  <Input
                    type="password"
                    value={password}
                    onChange={(_, d) => setPassword(d.value)}
                    autoComplete="current-password"
                    disabled={busy}
                    data-testid="mfa-enroll-password"
                  />
                </Field>
              </form>
            )}

            {step === 'setup' && enrollment && (
              <form onSubmit={submitCode} noValidate id="mfa-confirm-form">
                <AuthenticatorSetup
                  otpauthUri={enrollment.otpauthUri}
                  manualKey={enrollment.manualKey}
                  code={code}
                  onCodeChange={setCode}
                  codeError={codeError}
                  disabled={busy}
                />
              </form>
            )}

            {step === 'codes' && (
              <RecoveryCodesPanel
                codes={recoveryCodes}
                onAcknowledge={finish}
                acknowledgeLabel="Done — sign me in again"
                busy={busy}
              />
            )}
          </DialogContent>

          {/* The codes step supplies its own gated action, so no footer there. */}
          {step !== 'codes' && (
            <DialogActions>
              <Button appearance="secondary" onClick={onDismiss} disabled={busy}>
                Cancel
              </Button>
              <Button
                appearance="primary"
                type="submit"
                form={step === 'password' ? 'mfa-password-form' : 'mfa-confirm-form'}
                disabled={busy}
                data-testid="mfa-enroll-submit"
              >
                {busy ? <Spinner size="tiny" label="Working" /> : step === 'password' ? 'Continue' : 'Verify'}
              </Button>
            </DialogActions>
          )}
        </DialogBody>
      </DialogSurface>
    </Dialog>
  );
}
