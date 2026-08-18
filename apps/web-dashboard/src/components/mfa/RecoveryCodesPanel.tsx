import { useState } from 'react';
import {
  Body1,
  Button,
  Caption1,
  Checkbox,
  makeStyles,
  MessageBar,
  MessageBarBody,
  MessageBarTitle,
  tokens,
} from '@fluentui/react-components';
import { ArrowDownloadRegular, CheckmarkRegular, CopyRegular } from '@fluentui/react-icons';

const useStyles = makeStyles({
  root: { display: 'flex', flexDirection: 'column', rowGap: tokens.spacingVerticalL },
  grid: {
    display: 'grid',
    gridTemplateColumns: 'repeat(2, 1fr)',
    gap: tokens.spacingVerticalS,
    padding: tokens.spacingVerticalM,
    borderRadius: tokens.borderRadiusMedium,
    border: `1px solid ${tokens.colorNeutralStroke1}`,
    backgroundColor: tokens.colorNeutralBackground2,
    '@media (max-width: 520px)': { gridTemplateColumns: '1fr' },
  },
  // Monospace and selectable: these are transcribed and pasted, and 0/O ambiguity matters.
  code: {
    fontFamily: tokens.fontFamilyMonospace,
    fontSize: tokens.fontSizeBase300,
    letterSpacing: '0.06em',
    userSelect: 'text',
  },
  actions: { display: 'flex', columnGap: tokens.spacingHorizontalS, flexWrap: 'wrap' },
  hint: { color: tokens.colorNeutralForeground3 },
});

export interface RecoveryCodesPanelProps {
  codes: string[];
  onAcknowledge: () => void;
  acknowledgeLabel?: string;
  busy?: boolean;
}

/**
 * The one and only presentation of a user's recovery codes.
 *
 * <h3>Why the acknowledgement is a real gate</h3>
 * <p>
 * Only Argon2id verifiers are stored server-side, so these strings cannot be re-derived or shown
 * again by anyone, including an administrator. There is also no administrator reset in this
 * release: a user who loses both their authenticator and these codes is locked out. The
 * checkbox exists so that leaving this screen is a deliberate act rather than a stray click, and
 * the continue button stays disabled until it is ticked.
 * </p>
 *
 * <h3>What this component does not do</h3>
 * <p>
 * It does not write the codes to storage, does not put them in a URL, does not send them
 * anywhere, and does not touch the clipboard unless the user presses Copy. The download builds a
 * blob in memory from the array already on screen — no request is made for it.
 * </p>
 */
export function RecoveryCodesPanel({
  codes,
  onAcknowledge,
  acknowledgeLabel = 'Continue',
  busy = false,
}: RecoveryCodesPanelProps) {
  const styles = useStyles();
  const [acknowledged, setAcknowledged] = useState(false);
  const [copied, setCopied] = useState(false);
  const [copyFailed, setCopyFailed] = useState(false);

  async function copyAll(): Promise<void> {
    setCopyFailed(false);
    try {
      await navigator.clipboard.writeText(codes.join('\n'));
      setCopied(true);
      window.setTimeout(() => setCopied(false), 2000);
    } catch {
      setCopyFailed(true);
    }
  }

  /** Builds the file locally from what is already rendered; nothing is requested or uploaded. */
  function download(): void {
    const body = [
      'Orqentra recovery codes',
      '',
      'Each code can be used once to sign in if you lose access to your authenticator app.',
      'Store them somewhere safe. They cannot be shown again.',
      '',
      ...codes,
      '',
    ].join('\r\n');

    const url = URL.createObjectURL(new Blob([body], { type: 'text/plain;charset=utf-8' }));
    const anchor = document.createElement('a');
    anchor.href = url;
    anchor.download = 'orqentra-recovery-codes.txt';
    anchor.click();
    // Released immediately: a live object URL keeps the codes reachable in the page for as long
    // as the document lives.
    URL.revokeObjectURL(url);
  }

  return (
    <div className={styles.root}>
      <MessageBar intent="warning" role="status">
        <MessageBarBody>
          <MessageBarTitle>Save these now</MessageBarTitle>
          This is the only time these codes will be shown. Each one can be used once if you lose
          access to your authenticator app.
        </MessageBarBody>
      </MessageBar>

      {/* A list, so a screen reader announces the count and can step through the codes. */}
      <ul className={styles.grid} data-testid="recovery-codes" aria-label="Your recovery codes">
        {codes.map((code) => (
          <li key={code} className={styles.code}>
            {code}
          </li>
        ))}
      </ul>

      <div className={styles.actions}>
        <Button
          icon={copied ? <CheckmarkRegular /> : <CopyRegular />}
          onClick={() => void copyAll()}
          data-testid="copy-recovery-codes"
        >
          {copied ? 'Copied' : 'Copy all'}
        </Button>
        <Button icon={<ArrowDownloadRegular />} onClick={download} data-testid="download-recovery-codes">
          Download
        </Button>
      </div>

      <span role="status" aria-live="polite" data-testid="recovery-copy-status">
        {copied ? 'Recovery codes copied to the clipboard.' : ''}
      </span>

      {copyFailed && (
        <MessageBar intent="warning">
          <MessageBarBody>
            Couldn&rsquo;t copy automatically. Select the codes above and copy them manually.
          </MessageBarBody>
        </MessageBar>
      )}

      <Checkbox
        checked={acknowledged}
        onChange={(_, d) => setAcknowledged(Boolean(d.checked))}
        label="I saved my recovery codes"
        data-testid="acknowledge-recovery-codes"
      />

      <Body1 className={styles.hint}>
        You&rsquo;ll be signed out and asked to sign in again with your authenticator.
      </Body1>

      <Button
        appearance="primary"
        disabled={!acknowledged || busy}
        onClick={onAcknowledge}
        data-testid="confirm-recovery-codes"
      >
        {acknowledgeLabel}
      </Button>

      <Caption1 className={styles.hint}>
        Lost both your authenticator and these codes? Contact your administrator — account recovery
        is a manual process.
      </Caption1>
    </div>
  );
}
