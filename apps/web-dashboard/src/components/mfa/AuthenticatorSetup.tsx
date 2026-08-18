import { useState } from 'react';
import {
  Body1,
  Button,
  Caption1,
  Field,
  Input,
  Link,
  makeStyles,
  MessageBar,
  MessageBarBody,
  tokens,
} from '@fluentui/react-components';
import { CheckmarkRegular, CopyRegular } from '@fluentui/react-icons';
import { QRCodeSVG } from 'qrcode.react';

const useStyles = makeStyles({
  root: { display: 'flex', flexDirection: 'column', rowGap: tokens.spacingVerticalL },
  qrRow: {
    display: 'flex',
    columnGap: tokens.spacingHorizontalXL,
    rowGap: tokens.spacingVerticalL,
    alignItems: 'flex-start',
    flexWrap: 'wrap',
  },
  // A white plate behind the code: a dark theme would otherwise invert the modules and many
  // scanners fail on an inverted code.
  qrPlate: {
    backgroundColor: '#ffffff',
    padding: tokens.spacingVerticalM,
    borderRadius: tokens.borderRadiusMedium,
    border: `1px solid ${tokens.colorNeutralStroke1}`,
    lineHeight: 0,
  },
  steps: { display: 'flex', flexDirection: 'column', rowGap: tokens.spacingVerticalXS, minWidth: '260px', flex: 1 },
  step: { color: tokens.colorNeutralForeground2 },
  manualBlock: { display: 'flex', flexDirection: 'column', rowGap: tokens.spacingVerticalXS },
  manualRow: { display: 'flex', columnGap: tokens.spacingHorizontalS, alignItems: 'flex-end' },
  // Monospace and letter-spaced: a Base32 key is transcribed by hand, and 0/O and 1/I have to be
  // distinguishable.
  key: {
    fontFamily: tokens.fontFamilyMonospace,
    letterSpacing: '0.12em',
    fontSize: tokens.fontSizeBase300,
  },
  hint: { color: tokens.colorNeutralForeground3 },
});

export interface AuthenticatorSetupProps {
  otpauthUri: string;
  manualKey: string;
  /** Six-digit confirmation code, owned by the parent so it can be cleared on unmount. */
  code: string;
  onCodeChange: (code: string) => void;
  codeError: string | null;
  disabled?: boolean;
}

/**
 * The "scan this" step of enrollment.
 *
 * <h3>The QR code is generated in this browser</h3>
 * <p>
 * `QRCodeSVG` renders to inline SVG from the string it is given. Nothing is fetched, no image URL
 * is constructed, and the otpauth URI never leaves the page. That is not incidental: the URI
 * CONTAINS THE TOTP SEED, so handing it to a remote chart or QR service — the classic
 * `chart.googleapis.com/chart?cht=qr&chl=…` pattern — would publish the user's second factor to a
 * third party and put it in that party's request logs forever.
 * </p>
 *
 * <h3>Manual entry is a first-class path, not a fallback for failures</h3>
 * <p>
 * A camera is not always available, and a screen reader cannot describe a QR code usefully. The
 * Base32 key is therefore always visible rather than hidden behind a "having trouble?" link.
 * </p>
 */
export function AuthenticatorSetup({
  otpauthUri,
  manualKey,
  code,
  onCodeChange,
  codeError,
  disabled = false,
}: AuthenticatorSetupProps) {
  const styles = useStyles();
  const [copied, setCopied] = useState(false);
  const [copyFailed, setCopyFailed] = useState(false);

  /** Copy happens ONLY here, on an explicit click. Nothing writes to the clipboard implicitly. */
  async function copyKey(): Promise<void> {
    setCopyFailed(false);
    try {
      await navigator.clipboard.writeText(manualKey);
      setCopied(true);
      window.setTimeout(() => setCopied(false), 2000);
    } catch {
      // Clipboard access can be denied or unavailable (insecure context, permissions). The key is
      // on screen and selectable, so say so rather than failing silently.
      setCopyFailed(true);
    }
  }

  return (
    <div className={styles.root}>
      <div className={styles.qrRow}>
        <div className={styles.qrPlate}>
          {/*
            Level M error correction: the otpauth URI is long enough that H would push the version
            (and therefore the module count) high enough to hurt scanning on a modest screen,
            and M is what authenticator provisioning codes conventionally use.

            role="img" with a label, because the SVG is meaningless to a screen reader and the
            manual key below is the real accessible path.
          */}
          <QRCodeSVG
            value={otpauthUri}
            size={184}
            level="M"
            marginSize={2}
            role="img"
            aria-label="QR code for setting up your authenticator app. If you cannot scan it, use the setup key below."
            data-testid="mfa-qr"
          />
        </div>

        <ol className={styles.steps}>
          <li className={styles.step}>
            <Body1>Open your authenticator app.</Body1>
          </li>
          <li className={styles.step}>
            {/* Named because it is what most people here actually use, but the provisioning
                format is the standard one and works with any compliant app. */}
            <Body1>
              Choose to add an account — in Microsoft Authenticator this is{' '}
              <strong>Add account &rarr; Other account</strong>.
            </Body1>
          </li>
          <li className={styles.step}>
            <Body1>Scan the code, or enter the setup key below by hand.</Body1>
          </li>
        </ol>
      </div>

      <div className={styles.manualBlock}>
        <Caption1 className={styles.hint}>
          Can&rsquo;t scan? Enter this setup key in your authenticator app instead.
        </Caption1>
        <div className={styles.manualRow}>
          <Field label="Setup key" style={{ flex: 1 }}>
            {/*
              readOnly rather than disabled: a disabled input is skipped by keyboard navigation and
              its text cannot be selected, which would leave keyboard and screen-reader users with
              no way to transcribe the key at all.
            */}
            <Input
              readOnly
              value={manualKey}
              className={styles.key}
              data-testid="mfa-manual-key"
              onFocus={(e) => e.currentTarget.select()}
            />
          </Field>
          <Button
            icon={copied ? <CheckmarkRegular /> : <CopyRegular />}
            onClick={() => void copyKey()}
            disabled={disabled}
          >
            {copied ? 'Copied' : 'Copy'}
          </Button>
        </div>
        {/* Announced, so the confirmation is not visual-only. */}
        <span role="status" aria-live="polite" data-testid="mfa-key-copy-status">
          {copied ? 'Setup key copied to the clipboard.' : ''}
        </span>
        {copyFailed && (
          <MessageBar intent="warning">
            <MessageBarBody>
              Couldn&rsquo;t copy automatically. Select the key above and copy it manually.
            </MessageBarBody>
          </MessageBar>
        )}
      </div>

      <Field
        label="Enter the 6-digit code from your app"
        required
        validationState={codeError ? 'error' : 'none'}
        validationMessage={codeError ?? undefined}
      >
        <Input
          value={code}
          onChange={(_, d) => onCodeChange(d.value.replace(/\D/g, '').slice(0, 6))}
          placeholder="000000"
          inputMode="numeric"
          autoComplete="one-time-code"
          maxLength={6}
          disabled={disabled}
          data-testid="mfa-confirm-code"
        />
      </Field>

      <Caption1 className={styles.hint}>
        Codes change every 30 seconds. If one is rejected, wait for the next and try again.{' '}
        <Link href="https://www.microsoft.com/security/mobile-authenticator-app" target="_blank" rel="noreferrer">
          About authenticator apps
        </Link>
      </Caption1>
    </div>
  );
}
