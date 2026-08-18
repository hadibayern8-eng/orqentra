import { useCallback, useEffect, useState } from 'react';
import {
  Badge,
  Body1,
  Button,
  Caption1,
  MessageBar,
  MessageBarBody,
  Spinner,
  Text,
  makeStyles,
  tokens,
} from '@fluentui/react-components';
import { CheckmarkCircleRegular, ShieldKeyholeRegular } from '@fluentui/react-icons';
import { PageHeader } from '@/components/PageHeader';
import { MfaDisableDialog } from '@/components/mfa/MfaDisableDialog';
import { MfaEnrollDialog } from '@/components/mfa/MfaEnrollDialog';
import { getAccessToken } from '@/auth/accessTokenStore';
import { getMfaStatus, type MfaStatus } from '@/auth/mfaApi';
import { useAuth } from '@/context/AuthContext';

const useStyles = makeStyles({
  card: {
    backgroundColor: tokens.colorNeutralBackground2,
    border: `1px solid ${tokens.colorNeutralStroke1}`,
    borderRadius: '6px',
    padding: '20px',
    marginBottom: '20px',
    maxWidth: '720px',
  },
  header: {
    display: 'flex',
    alignItems: 'center',
    justifyContent: 'space-between',
    gap: '12px',
    marginBottom: '12px',
    flexWrap: 'wrap',
  },
  title: {
    fontSize: '14px',
    fontWeight: '600',
    display: 'flex',
    alignItems: 'center',
    gap: '8px',
    color: tokens.colorNeutralForeground1,
  },
  statusRow: { display: 'flex', alignItems: 'center', gap: '8px', marginBottom: '12px' },
  body: {
    fontSize: '13px',
    color: tokens.colorNeutralForeground3,
    lineHeight: '1.5',
    marginBottom: '16px',
  },
  detail: { display: 'flex', flexDirection: 'column', gap: '4px', marginBottom: '16px' },
  detailLabel: { fontSize: '12px', color: tokens.colorNeutralForeground3 },
});

/**
 * Settings -> Security. The user's own account security, not organization policy.
 *
 * <p>
 * Organization-wide policy (SSO, SCIM, enforced MFA) lives on the separate Security &amp;
 * Compliance page and is an administrator concern. This page is about the signed-in person's own
 * second factor, which is why it is reachable from the account menu.
 * </p>
 *
 * <h3>Where the status comes from</h3>
 * <p>
 * Always from `GET /v1/auth/mfa/status`, which reads the account's ACTIVE factor. Never from the
 * access token's `amr` claim or a session's recorded method: those say how the CURRENT SESSION
 * authenticated, which answers a different question and goes stale the moment the user changes
 * anything. A user who signed in with TOTP and then disabled MFA still holds a token saying
 * `["pwd","otp"]` — driving this screen from that would offer to "Disable" a factor that no
 * longer exists.
 * </p>
 */
export function SecurityPage() {
  const styles = useStyles();
  const { endSessionAfterSecurityChange } = useAuth();

  const [status, setStatus] = useState<MfaStatus | null>(null);
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState<string | null>(null);
  const [enrollOpen, setEnrollOpen] = useState(false);
  const [disableOpen, setDisableOpen] = useState(false);

  const load = useCallback(async () => {
    setLoading(true);
    setError(null);
    try {
      setStatus(await getMfaStatus(getAccessToken()));
    } catch {
      setError('Could not load your security settings. Refresh the page to try again.');
    } finally {
      setLoading(false);
    }
  }, []);

  useEffect(() => {
    void load();
  }, [load]);

  /**
   * Both state changes end the session, because the server has already revoked every refresh
   * family. Signing the user out here is not cosmetic: it drops the in-memory access token, which
   * is stateless and would otherwise stay usable until it expired.
   */
  const enabled = status?.enabled === true;

  return (
    <>
      <PageHeader
        title="Security"
        subtitle="Protect your account with a second sign-in step"
      />

      {error && (
        <MessageBar intent="error" role="alert" style={{ maxWidth: '720px', marginBottom: '16px' }}>
          <MessageBarBody>{error}</MessageBarBody>
        </MessageBar>
      )}

      <div className={styles.card}>
        <div className={styles.header}>
          <Text className={styles.title}>
            <ShieldKeyholeRegular /> Two-factor authentication
          </Text>

          {/* Badge carries an icon and a word, never colour alone. Suppressed while the state is
              unknown rather than defaulting to "Off". */}
          {!loading && status !== null && (
            <Badge
              appearance="filled"
              color={enabled ? 'success' : 'informative'}
              icon={enabled ? <CheckmarkCircleRegular /> : undefined}
              data-testid="mfa-status-badge"
            >
              {enabled ? 'On' : 'Off'}
            </Badge>
          )}
        </div>

        {loading ? (
          <div className={styles.statusRow}>
            <Spinner size="tiny" label="Loading your security settings" />
          </div>
        ) : status === null ? (
          // Status UNKNOWN, which is not the same as "off". Offering "Turn on" here would be a
          // guess, and the wrong one for anyone who already has MFA enabled — they would be
          // walked into a re-enrollment that silently replaces their working factor.
          <Body1 className={styles.body} data-testid="mfa-status-unknown">
            Your two-factor settings couldn&rsquo;t be loaded, so no changes can be made right now.
          </Body1>
        ) : (
          <>
            {enabled ? (
              <>
                <div className={styles.detail}>
                  <Caption1 className={styles.detailLabel}>Method</Caption1>
                  <Body1 data-testid="mfa-method">Authenticator app</Body1>
                </div>
                <Body1 className={styles.body}>
                  You&rsquo;ll be asked for a code from your authenticator app each time you sign
                  in. You can also use one of your saved recovery codes.
                </Body1>
                <Button
                  appearance="secondary"
                  onClick={() => setDisableOpen(true)}
                  data-testid="mfa-disable-button"
                >
                  Turn off
                </Button>
              </>
            ) : (
              <>
                <Body1 className={styles.body}>
                  Add a second step to your sign-in using a standard authenticator app such as
                  Microsoft Authenticator, Google Authenticator or 1Password. Your password alone
                  will no longer be enough to reach your account.
                </Body1>
                <Button
                  appearance="primary"
                  onClick={() => setEnrollOpen(true)}
                  data-testid="mfa-enable-button"
                >
                  Turn on
                </Button>
              </>
            )}
          </>
        )}
      </div>

      <MfaEnrollDialog
        open={enrollOpen}
        onDismiss={() => setEnrollOpen(false)}
        onCompleted={() => {
          setEnrollOpen(false);
          endSessionAfterSecurityChange(
            'Two-factor authentication is on. Sign in again with your authenticator app.',
          );
        }}
      />

      <MfaDisableDialog
        open={disableOpen}
        onDismiss={() => setDisableOpen(false)}
        onDisabled={() => {
          setDisableOpen(false);
          endSessionAfterSecurityChange(
            'Two-factor authentication is off. Sign in again to continue.',
          );
        }}
      />
    </>
  );
}
