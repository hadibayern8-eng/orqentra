import { useEffect, useState } from 'react';
import {
  makeStyles,
  tokens,
  Text,
  Input,
  Button,
  Divider,
  Spinner,
  MessageBar,
} from '@fluentui/react-components';
import { PageHeader } from '@/components/PageHeader';
import { useOrganization } from '@/context/OrganizationContext';
import { updateOrganization } from '@/services/organizationsApi';
import { ApiError } from '@/auth/apiClient';

const useStyles = makeStyles({
  card: {
    backgroundColor: tokens.colorNeutralBackground2,
    border: `1px solid ${tokens.colorNeutralStroke1}`,
    borderRadius: '6px',
    padding: '20px',
    marginBottom: '20px',
  },
  sectionTitle: {
    fontSize: '14px',
    fontWeight: '600',
    color: tokens.colorNeutralForeground1,
    marginBottom: '16px',
    display: 'block',
  },
  fieldGrid: {
    display: 'grid',
    gridTemplateColumns: '1fr 1fr',
    gap: '16px',
    marginBottom: '16px',
    '@media (max-width: 700px)': {
      gridTemplateColumns: '1fr',
    },
  },
  fieldLabel: {
    fontSize: '12px',
    fontWeight: '500',
    color: tokens.colorNeutralForeground2,
    marginBottom: '4px',
    display: 'block',
  },
  readOnlyNote: {
    fontSize: '11px',
    color: tokens.colorNeutralForeground3,
    marginTop: '2px',
  },
  actions: {
    display: 'flex',
    gap: '8px',
    justifyContent: 'flex-end',
    marginTop: '4px',
  },
  statusBar: {
    marginBottom: '16px',
  },
});

export function OrganizationSettingsPage() {
  const styles = useStyles();
  const { organization, loading: orgLoading, error: orgError, refresh } = useOrganization();

  const [name,        setName]        = useState('');
  const [timezone,    setTimezone]    = useState('');
  const [saving,      setSaving]      = useState(false);
  const [saveError,   setSaveError]   = useState<string | null>(null);
  const [saveSuccess, setSaveSuccess] = useState(false);

  useEffect(() => {
    if (organization) {
      setName(organization.name);
      setTimezone(organization.timezone);
    }
  }, [organization?.id]);

  const isDirty = organization
    ? name !== organization.name || timezone !== organization.timezone
    : false;

  const handleCancel = () => {
    if (!organization) return;
    setName(organization.name);
    setTimezone(organization.timezone);
    setSaveError(null);
    setSaveSuccess(false);
  };

  const handleSave = async () => {
    if (!organization) return;
    setSaving(true);
    setSaveError(null);
    setSaveSuccess(false);
    try {
      await updateOrganization({ name, timezone });
      setSaveSuccess(true);
      refresh();
    } catch (err) {
      // 409 is the one failure here an admin can actually act on: another organization already
      // uses that company name. Since login resolves a tenant BY name, allowing the collision
      // would make the name ambiguous and lock both companies out - so the server refuses it, and
      // the generic "Request failed: 409" would leave the admin with no idea what to change.
      //
      // Deliberately does not say WHICH organization holds the name.
      if (err instanceof ApiError && err.status === 409) {
        setSaveError('Another organization already uses that company name. Choose a different name.');
      } else {
        setSaveError(err instanceof Error ? err.message : 'Failed to save changes');
      }
    } finally {
      setSaving(false);
    }
  };

  return (
    <>
      <PageHeader
        title="Organization Settings"
        subtitle="Organization profile, timezone, and configuration"
        breadcrumbs={[{ label: 'Overview', path: '/' }, { label: 'Organization Settings' }]}
      />

      {orgLoading && (
        <div style={{ padding: '48px 0', textAlign: 'center' }} data-testid="org-settings-loading">
          <Spinner label="Loading organization…" />
        </div>
      )}

      {orgError && !orgLoading && (
        <MessageBar intent="error" data-testid="org-settings-error">
          {orgError}
        </MessageBar>
      )}

      {organization && !orgLoading && (
        <>
          <div className={styles.card}>
            <Text className={styles.sectionTitle}>Organization Profile</Text>

            {saveSuccess && (
              <div className={styles.statusBar}>
                <MessageBar intent="success" data-testid="save-success">
                  Changes saved successfully.
                </MessageBar>
              </div>
            )}
            {saveError && (
              <div className={styles.statusBar}>
                <MessageBar intent="error" data-testid="save-error">
                  {saveError}
                </MessageBar>
              </div>
            )}

            <div className={styles.fieldGrid}>
              <div>
                <label className={styles.fieldLabel} htmlFor="org-name">
                  Organization Name
                </label>
                <Input
                  id="org-name"
                  data-testid="org-name-input"
                  value={name}
                  onChange={(_, d) => { setName(d.value); setSaveSuccess(false); }}
                  style={{ width: '100%' }}
                />
              </div>
              <div>
                <label className={styles.fieldLabel} htmlFor="org-slug">
                  Slug
                </label>
                <Input
                  id="org-slug"
                  data-testid="org-slug-input"
                  value={organization.slug}
                  disabled
                  style={{ width: '100%' }}
                />
                <Text className={styles.readOnlyNote}>Read-only — contact support to change</Text>
              </div>
              <div>
                <label className={styles.fieldLabel} htmlFor="org-timezone">
                  Timezone
                </label>
                <Input
                  id="org-timezone"
                  data-testid="org-timezone-input"
                  value={timezone}
                  onChange={(_, d) => { setTimezone(d.value); setSaveSuccess(false); }}
                  style={{ width: '100%' }}
                />
              </div>
              <div>
                <label className={styles.fieldLabel} htmlFor="org-region">
                  Region
                </label>
                <Input
                  id="org-region"
                  data-testid="org-region-input"
                  value={organization.region}
                  disabled
                  style={{ width: '100%' }}
                />
                <Text className={styles.readOnlyNote}>Data residency — not changeable after provisioning</Text>
              </div>
            </div>

            <div className={styles.actions}>
              <Button
                appearance="subtle"
                data-testid="cancel-btn"
                onClick={handleCancel}
                disabled={!isDirty || saving}
              >
                Cancel
              </Button>
              <Button
                appearance="primary"
                data-testid="save-changes-btn"
                onClick={handleSave}
                disabled={!isDirty || saving}
              >
                {saving ? 'Saving…' : 'Save Changes'}
              </Button>
            </div>
          </div>

          <Divider />

          <div className={styles.card} style={{ marginTop: 20 }}>
            <Text className={styles.sectionTitle}>Departments</Text>
            <Text style={{ fontSize: 13, color: tokens.colorNeutralForeground3 }}>
              Department management will appear here. Used for event routing, alert targeting, and executive reports.
            </Text>
          </div>
        </>
      )}
    </>
  );
}
