import { useState, useEffect } from 'react';
import {
  makeStyles, tokens,
  Dialog, DialogTrigger, DialogSurface, DialogTitle, DialogBody,
  DialogActions, DialogContent,
  Button, Input, Field, Spinner, MessageBar, MessageBarBody,
  Select,
  Accordion, AccordionItem, AccordionHeader, AccordionPanel,
} from '@fluentui/react-components';
import { SettingsRegular } from '@fluentui/react-icons';
import { configureOdooConnector, getOdooConfig } from '@/services/connectorsApi';
import { useOrganization } from '@/context/OrganizationContext';
import type { OdooConfigureRequest, OdooApiMode } from '@/types/connector';

const useStyles = makeStyles({
  form: { display: 'flex', flexDirection: 'column', gap: '16px' },
  note: {
    fontSize: '12px',
    color: tokens.colorNeutralForeground3,
    marginTop: '4px',
  },
  noteWarning: {
    fontSize: '12px',
    color: tokens.colorBrandForeground1,
    marginTop: '4px',
  },
  advancedSection: {
    borderTop: `1px solid ${tokens.colorNeutralStroke2}`,
    paddingTop: '4px',
    marginTop: '4px',
  },
  modeNote: {
    fontSize: '11px',
    color: tokens.colorNeutralForeground3,
    marginTop: '4px',
    fontStyle: 'italic',
  },
});

interface Props {
  onConfigured?: () => void;
  credentialsConfigured?: boolean;
}

const API_MODE_OPTIONS: { value: OdooApiMode; label: string; description: string }[] = [
  { value: 'auto',
    label: 'Auto-detect (recommended)',
    description: 'Tries XML-RPC first, then JSON-2. Works with Odoo 14–19+ on any hosting.' },
  { value: 'xmlrpc',
    label: 'XML-RPC',
    description: 'Standard XML-RPC protocol. Compatible with all Odoo versions.' },
  { value: 'json2',
    label: 'JSON-2 (REST)',
    description: 'Odoo 17+ REST API with Bearer token authentication.' },
  { value: 'legacy_jsonrpc',
    label: 'Legacy JSON-RPC',
    description: 'Legacy /web/dataset/call_kw endpoint. Only for custom reverse proxy setups.' },
];

export function OdooConfigurePanel({ onConfigured, credentialsConfigured = false }: Props) {
  const styles = useStyles();
  const { organization } = useOrganization();
  const [open, setOpen]       = useState(false);
  const [saving, setSaving]   = useState(false);
  const [error, setError]     = useState<string | null>(null);
  const [success, setSuccess] = useState(false);

  const [form, setForm] = useState<OdooConfigureRequest>({
    url: '', database: '', username: '', api_key: '', api_mode: 'auto',
  });

  // Pre-fill form with existing config when dialog opens
  useEffect(() => {
    if (!open || !organization) return;
    getOdooConfig(organization.id).then(cfg => {
      if (cfg) {
        setForm(prev => ({
          ...prev,
          url:      cfg.url,
          database: cfg.database,
          username: cfg.username,
          api_mode: cfg.api_mode ?? 'auto',
          api_key:  '',
        }));
      }
    }).catch(() => { /* config not yet saved — form stays empty */ });
  }, [open, organization]);

  function handleChange(field: keyof OdooConfigureRequest) {
    return (e: React.ChangeEvent<HTMLInputElement | HTMLSelectElement>) =>
      setForm(prev => ({ ...prev, [field]: e.target.value }));
  }

  async function handleSubmit() {
    if (!organization) {
      setError('No organization selected.');
      return;
    }
    const apiKeyRequired = !credentialsConfigured;
    if (!form.url || !form.database || !form.username) {
      setError('URL, database, and username are required.');
      return;
    }
    if (apiKeyRequired && !form.api_key) {
      setError('API key is required for the initial configuration.');
      return;
    }
    setSaving(true);
    setError(null);
    try {
      await configureOdooConnector(form, organization.id);
      setSuccess(true);
      setForm(prev => ({ ...prev, api_key: '' }));
      onConfigured?.();
      setTimeout(() => { setOpen(false); setSuccess(false); }, 1200);
    } catch (err) {
      setError(err instanceof Error ? err.message : 'Configuration failed.');
    } finally {
      setSaving(false);
    }
  }

  function handleOpenChange(_: unknown, data: { open: boolean }) {
    setOpen(data.open);
    if (!data.open) {
      setError(null);
      setSuccess(false);
    }
  }

  const selectedMode = form.api_mode ?? 'auto';
  const selectedModeDescription = API_MODE_OPTIONS.find(o => o.value === selectedMode)?.description;

  return (
    <Dialog open={open} onOpenChange={handleOpenChange}>
      <DialogTrigger disableButtonEnhancement>
        <Button
          appearance="outline"
          size="small"
          icon={<SettingsRegular />}
          data-testid="odoo-configure-btn"
        >
          Configure
        </Button>
      </DialogTrigger>

      <DialogSurface>
        <DialogTitle>Configure Odoo ERP Connector</DialogTitle>
        <DialogBody>
          <DialogContent>
            {error && (
              <MessageBar intent="error" style={{ marginBottom: 12 }}>
                <MessageBarBody>{error}</MessageBarBody>
              </MessageBar>
            )}
            {success && (
              <MessageBar intent="success" style={{ marginBottom: 12 }}>
                <MessageBarBody>Connector configured successfully.</MessageBarBody>
              </MessageBar>
            )}

            <div className={styles.form}>
              <Field label="Odoo URL" required>
                <Input
                  placeholder="https://your-odoo.example.com"
                  value={form.url}
                  onChange={handleChange('url')}
                  data-testid="odoo-url-input"
                />
              </Field>

              <Field label="Database Name" required>
                <Input
                  placeholder="orqentra_prod"
                  value={form.database}
                  onChange={handleChange('database')}
                  data-testid="odoo-database-input"
                />
              </Field>

              <Field label="Username" required>
                <Input
                  placeholder="admin"
                  value={form.username}
                  onChange={handleChange('username')}
                  data-testid="odoo-username-input"
                />
              </Field>

              <Field
                label="API Key"
                required={!credentialsConfigured}
              >
                <Input
                  type="password"
                  placeholder={
                    credentialsConfigured
                      ? 'Leave blank to keep existing API key'
                      : 'Odoo API key'
                  }
                  value={form.api_key}
                  onChange={handleChange('api_key')}
                  data-testid="odoo-apikey-input"
                />
                {credentialsConfigured ? (
                  <p className={styles.noteWarning} data-testid="apikey-keep-note">
                    API key is stored securely. Leave blank to keep the existing key, or enter a new one to replace it.
                  </p>
                ) : (
                  <p className={styles.note}>
                    The API key is encrypted and stored securely. It is never returned in API responses.
                  </p>
                )}
              </Field>

              {/* Advanced section */}
              <div className={styles.advancedSection}>
                <Accordion collapsible>
                  <AccordionItem value="advanced">
                    <AccordionHeader size="small">Advanced settings</AccordionHeader>
                    <AccordionPanel>
                      <Field label="API Mode">
                        <Select
                          value={selectedMode}
                          onChange={handleChange('api_mode')}
                          data-testid="odoo-api-mode-select"
                        >
                          {API_MODE_OPTIONS.map(opt => (
                            <option key={opt.value} value={opt.value}>{opt.label}</option>
                          ))}
                        </Select>
                        {selectedModeDescription && (
                          <p className={styles.modeNote} data-testid="api-mode-description">
                            {selectedModeDescription}
                          </p>
                        )}
                      </Field>
                    </AccordionPanel>
                  </AccordionItem>
                </Accordion>
              </div>
            </div>
          </DialogContent>

          <DialogActions>
            <DialogTrigger disableButtonEnhancement>
              <Button appearance="secondary" disabled={saving}>Cancel</Button>
            </DialogTrigger>
            <Button
              appearance="primary"
              onClick={handleSubmit}
              disabled={saving}
              icon={saving ? <Spinner size="tiny" /> : undefined}
              data-testid="odoo-configure-save-btn"
            >
              {saving ? 'Saving…' : 'Save Configuration'}
            </Button>
          </DialogActions>
        </DialogBody>
      </DialogSurface>
    </Dialog>
  );
}
