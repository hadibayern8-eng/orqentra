import { Caption1, Field, Input, Link, makeStyles, tokens } from '@fluentui/react-components';

const useStyles = makeStyles({
  root: { display: 'flex', flexDirection: 'column', rowGap: tokens.spacingVerticalXS },
  switcher: { alignSelf: 'flex-start' },
  hint: { color: tokens.colorNeutralForeground3 },
});

/**
 * Which input the user is looking at.
 *
 * <p>
 * This is a PRESENTATION concern only. It changes the label, the keyboard hint and the input
 * mask — it is never sent to the server and never influences how the credential is verified. The
 * backend decides which factor actually matched, from what actually matched, and reports that
 * back. If this flag and reality ever disagreed, the server would be right.
 * </p>
 */
export type SecondFactorMode = 'authenticator' | 'recovery';

export interface SecondFactorFieldProps {
  mode: SecondFactorMode;
  onModeChange: (mode: SecondFactorMode) => void;
  value: string;
  onChange: (value: string) => void;
  error?: string | null;
  disabled?: boolean;
  autoFocus?: boolean;
}

/**
 * The second-factor credential input, shared by the login challenge and by disabling MFA.
 *
 * One component so the two places cannot drift on masking, autocomplete hints or the wording of
 * the mode switch.
 */
export function SecondFactorField({
  mode,
  onModeChange,
  value,
  onChange,
  error,
  disabled = false,
  autoFocus = false,
}: SecondFactorFieldProps) {
  const styles = useStyles();
  const isAuthenticator = mode === 'authenticator';

  return (
    <div className={styles.root}>
      <Field
        label={isAuthenticator ? 'Authenticator code' : 'Recovery code'}
        required
        validationState={error ? 'error' : 'none'}
        validationMessage={error ?? undefined}
      >
        <Input
          value={value}
          onChange={(_, d) => {
            // Digits only for TOTP; recovery codes keep their grouping characters and are
            // normalised server-side, so the user can paste them exactly as they saved them.
            const next = isAuthenticator ? d.value.replace(/\D/g, '').slice(0, 6) : d.value.slice(0, 40);
            onChange(next);
          }}
          placeholder={isAuthenticator ? '000000' : 'XXXX-XXXX-XXXX-XXXX'}
          inputMode={isAuthenticator ? 'numeric' : 'text'}
          // one-time-code lets a password manager or the OS offer the right value; it is not a
          // storage mechanism and nothing is persisted by this app.
          autoComplete="one-time-code"
          maxLength={isAuthenticator ? 6 : 40}
          disabled={disabled}
          autoFocus={autoFocus}
          data-testid="second-factor-code"
        />
      </Field>

      <Link
        as="button"
        type="button"
        className={styles.switcher}
        onClick={() => {
          // Clear on switch: a half-typed TOTP is meaningless as a recovery code and would just
          // produce a confusing rejection.
          onChange('');
          onModeChange(isAuthenticator ? 'recovery' : 'authenticator');
        }}
        disabled={disabled}
        data-testid="toggle-second-factor-mode"
      >
        {isAuthenticator ? 'Use a recovery code instead' : 'Use your authenticator app instead'}
      </Link>

      <Caption1 className={styles.hint}>
        {isAuthenticator
          ? 'Open your authenticator app and enter the current 6-digit code.'
          : 'Enter one of the recovery codes you saved when you set up two-factor authentication. Each code works once.'}
      </Caption1>
    </div>
  );
}
