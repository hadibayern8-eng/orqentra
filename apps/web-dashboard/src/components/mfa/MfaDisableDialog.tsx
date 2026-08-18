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
import { disableMfa, MfaUnavailableError, MfaVerificationError } from '@/auth/mfaApi';
import { SecondFactorField, type SecondFactorMode } from './SecondFactorField';

const useStyles = makeStyles({
  body: { display: 'flex', flexDirection: 'column', rowGap: tokens.spacingVerticalM, minWidth: '320px' },
});

export interface MfaDisableDialogProps {
  open: boolean;
  onDismiss: () => void;
  onDisabled: () => void;
}

/**
 * Turning MFA off. Requires the password AND a working second factor.
 *
 * <p>
 * Both, deliberately. If the password alone could remove MFA then MFA would protect nothing the
 * password does not already protect — an attacker who had the password would simply switch it off
 * and sign in. This is also why there is no "I lost my device" escape hatch here: that would be
 * the same bypass wearing a friendlier label.
 * </p>
 */
export function MfaDisableDialog({ open, onDismiss, onDisabled }: MfaDisableDialogProps) {
  const styles = useStyles();

  const [password, setPassword] = useState('');
  const [code, setCode] = useState('');
  const [mode, setMode] = useState<SecondFactorMode>('authenticator');
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [codeError, setCodeError] = useState<string | null>(null);

  const wipe = useCallback(() => {
    setPassword('');
    setCode('');
    setMode('authenticator');
    setBusy(false);
    setError(null);
    setCodeError(null);
  }, []);

  const wipeRef = useRef(wipe);
  wipeRef.current = wipe;
  useEffect(() => {
    if (!open) wipeRef.current();
    return () => wipeRef.current();
  }, [open]);

  async function submit(e: FormEvent): Promise<void> {
    e.preventDefault();
    setError(null);
    setCodeError(null);

    if (!password) {
      setError('Enter your current password.');
      return;
    }
    if (!code.trim()) {
      setCodeError('Enter a code from your authenticator app, or a recovery code.');
      return;
    }

    setBusy(true);
    try {
      // Sends the password and the credential — no factor type. Which one verified is the
      // server's determination.
      await disableMfa(getAccessToken(), password, code.trim());
      wipe();
      onDisabled();
    } catch (err) {
      if (err instanceof MfaUnavailableError) {
        // Explicitly NOT "your code was wrong": Vault, Redis or PostgreSQL was unavailable.
        setError('Verification is temporarily unavailable. Please try again shortly.');
      } else if (err instanceof MfaVerificationError && err.kind === 'throttled') {
        setError('Too many attempts. Please wait a few minutes and try again.');
      } else {
        // One message covering a wrong password and a wrong code alike, so this cannot be used
        // to test a password independently of the second factor.
        setError('That didn’t work. Check your password and code, then try again.');
      }
      setBusy(false);
    }
  }

  return (
    <Dialog open={open} onOpenChange={(_, d) => !d.open && onDismiss()}>
      <DialogSurface aria-describedby={undefined}>
        <DialogBody>
          <DialogTitle>Turn off two-factor authentication</DialogTitle>

          <DialogContent className={styles.body}>
            <MessageBar intent="warning" role="status">
              <MessageBarBody>
                Your account will be protected by your password alone. Your recovery codes will
                stop working.
              </MessageBarBody>
            </MessageBar>

            {error && (
              <MessageBar intent="error" role="alert">
                <MessageBarBody>{error}</MessageBarBody>
              </MessageBar>
            )}

            <form onSubmit={submit} noValidate id="mfa-disable-form">
              <Field label="Current password" required>
                <Input
                  type="password"
                  value={password}
                  onChange={(_, d) => setPassword(d.value)}
                  autoComplete="current-password"
                  disabled={busy}
                  data-testid="mfa-disable-password"
                />
              </Field>

              <SecondFactorField
                mode={mode}
                onModeChange={setMode}
                value={code}
                onChange={setCode}
                error={codeError}
                disabled={busy}
              />
            </form>
          </DialogContent>

          <DialogActions>
            <Button appearance="secondary" onClick={onDismiss} disabled={busy}>
              Cancel
            </Button>
            <Button
              appearance="primary"
              type="submit"
              form="mfa-disable-form"
              disabled={busy}
              data-testid="mfa-disable-submit"
            >
              {busy ? <Spinner size="tiny" label="Working" /> : 'Turn off'}
            </Button>
          </DialogActions>
        </DialogBody>
      </DialogSurface>
    </Dialog>
  );
}
