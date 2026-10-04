import { useCallback, useEffect, useState, type Ref } from 'react';
import {
  makeStyles, tokens,
  Dialog, DialogTrigger, DialogSurface, DialogTitle, DialogBody,
  DialogActions, DialogContent,
  Button, Input, Field, Spinner, MessageBar, MessageBarBody,
  Select, Switch, Badge,
} from '@fluentui/react-components';
import { SettingsRegular } from '@fluentui/react-icons';
import {
  fetchConfiguration, fetchConfigurationSchema, saveConfiguration,
  ConfigurationConflictError, ConfigurationOwnershipError, ConfigurationValidationError,
} from '@/services/connectorConfigurationApi';
import {
  adoptionStateLabel, configurationUiState, isSecretConfigured,
  secretStateIsKnown, secretStatusMessage,
} from '@/auth/connectorConfigurationState';
import type {
  ConfigurationField, ConfigurationResponse, ConfigurationSchemaResponse,
  SecretAction, SecretWrite,
} from '@/types/connectorConfiguration';

/**
 * THE GENERIC CONNECTOR CONFIGURATION EDITOR.
 *
 * Built entirely from the schema the SERVER describes, which is what lets it replace the
 * Odoo-specific form rather than sit beside it: a second connector needs no change here at all.
 *
 * THREE THINGS THIS COMPONENT DELIBERATELY DOES NOT DO
 *
 *   It does not decide ownership.  The server names the state; `configurationUiState` maps it to
 *                                  what may be offered. Re-deriving it in React would be a second
 *                                  implementation of a rule that already exists once.
 *
 *   It does not enforce anything.  Every control here is UX. A caller with a token and curl
 *                                  bypasses all of it; the API is the boundary and refuses
 *                                  independently.
 *
 *   It does not know about Odoo.   No field key, label or rule below is source-specific.
 */

const useStyles = makeStyles({
  form: { display: 'flex', flexDirection: 'column', gap: '16px' },
  group: { display: 'flex', flexDirection: 'column', gap: '12px' },
  groupTitle: {
    fontSize: '12px', fontWeight: 600, textTransform: 'uppercase',
    letterSpacing: '0.04em', color: tokens.colorNeutralForeground3,
    marginBottom: '2px',
  },
  note: { fontSize: '12px', color: tokens.colorNeutralForeground3, margin: 0 },
  secretRow: { display: 'flex', gap: '8px', alignItems: 'flex-end' },
  secretActions: { display: 'flex', gap: '4px' },
  stateRow: { display: 'flex', gap: '8px', alignItems: 'center', marginBottom: '4px' },
});

interface Props {
  connectorId: string;
  /** Refreshes the surrounding connector view after a successful save. */
  onSaved?: () => void;
  /**
   * AF-2 — optional CONTROLLED opening, for a caller that opens this editor itself (the Add Connector workflow, right
   * after registration). Omitted, the panel owns its open state and its Configure button exactly as before.
   */
  open?: boolean;
  onOpenChange?: (open: boolean) => void;
  /** Renders no Configure button: the caller opens the editor. */
  hideTrigger?: boolean;
  /** A caller-supplied, non-sensitive note shown at the top of the editor. */
  intro?: string;
  /** AF-3 — lets a controlling caller observe when the editor's surface unmounts (to sequence the next dialog). */
  surfaceRef?: Ref<HTMLDivElement>;
}

/** A secret field's pending intent plus, for `set` only, the value the user just typed. */
interface SecretDraft {
  action: SecretAction;
  value: string;
}

export function ConnectorConfigurationPanel({
  connectorId, onSaved, open: controlledOpen, onOpenChange, hideTrigger = false, intro, surfaceRef,
}: Props) {
  const styles = useStyles();

  const [uncontrolledOpen, setUncontrolledOpen] = useState(false);
  const open = controlledOpen ?? uncontrolledOpen;
  const [loading, setLoading] = useState(false);
  const [saving, setSaving] = useState(false);
  const [loadError, setLoadError] = useState<string | null>(null);
  const [saveError, setSaveError] = useState<string | null>(null);
  const [fieldErrors, setFieldErrors] = useState<Record<string, string>>({});
  const [success, setSuccess] = useState(false);

  const [schema, setSchema] = useState<ConfigurationSchemaResponse | null>(null);
  const [configuration, setConfiguration] = useState<ConfigurationResponse | null>(null);
  const [etag, setETag] = useState<string | null>(null);
  const [values, setValues] = useState<Record<string, unknown>>({});
  const [secrets, setSecrets] = useState<Record<string, SecretDraft>>({});

  /**
   * Drops every secret plaintext the user typed.
   *
   * Called after a successful save and whenever the dialog closes. A secret value exists in this
   * component's state for exactly as long as it takes to send it once — it is never written to
   * localStorage, sessionStorage, the URL, a log line or a toast.
   */
  const clearSecretDrafts = useCallback(() => {
    setSecrets(prev => {
      const cleared: Record<string, SecretDraft> = {};
      for (const key of Object.keys(prev)) cleared[key] = { action: 'retain', value: '' };
      return cleared;
    });
  }, []);

  const load = useCallback(async () => {
    setLoading(true);
    setLoadError(null);
    setFieldErrors({});
    try {
      const [schemaResult, configResult] = await Promise.all([
        fetchConfigurationSchema(connectorId),
        fetchConfiguration(connectorId),
      ]);
      setSchema(schemaResult);
      setConfiguration(configResult.configuration);
      setETag(configResult.etag);
      setValues({ ...configResult.configuration.values });
      // Secret inputs start EMPTY and default to Retain. They are never prefilled — there is
      // nothing to prefill them with, and a masked placeholder of the right length would leak the
      // one property of a secret worth protecting.
      setSecrets(
        Object.fromEntries(
          schemaResult.fields
            .filter(f => f.secret)
            .map(f => [f.key, { action: 'retain' as SecretAction, value: '' }]),
        ),
      );
    } catch {
      setLoadError('This connector’s configuration could not be loaded.');
    } finally {
      setLoading(false);
    }
  }, [connectorId]);

  useEffect(() => {
    if (open) void load();
  }, [open, load]);

  // However the editor closes — its own Close / Esc, or a controlling caller — no typed secret outlives it.
  useEffect(() => {
    if (!open) clearSecretDrafts();
  }, [open, clearSecretDrafts]);

  const uiState = configuration ? configurationUiState(configuration) : null;

  async function handleSave() {
    if (!schema || !configuration || !etag) return;

    setSaving(true);
    setSaveError(null);
    setFieldErrors({});
    setSuccess(false);

    // Retain is the DEFAULT and is simply omitted: the server treats an absent secret as retain,
    // so sending one would only add a way to get it wrong.
    const secretWrites: SecretWrite[] = Object.entries(secrets)
      .filter(([, draft]) => draft.action !== 'retain')
      .map(([key, draft]) =>
        draft.action === 'set'
          ? { key, action: 'set', value: draft.value }
          : { key, action: 'clear' },
      );

    try {
      const result = await saveConfiguration(connectorId, etag, {
        schema_version: schema.schema_version,
        values,
        ...(secretWrites.length > 0 ? { secrets: secretWrites } : {}),
      });

      setConfiguration(result.configuration);
      setETag(result.etag);
      setValues({ ...result.configuration.values });
      clearSecretDrafts();
      setSuccess(true);
      onSaved?.();
    } catch (err) {
      if (err instanceof ConfigurationValidationError) {
        const byField: Record<string, string> = {};
        const general: string[] = [];
        for (const e of err.errors) {
          if (e.field) byField[e.field] = e.message;
          else general.push(e.message);
        }
        setFieldErrors(byField);
        if (general.length > 0) setSaveError(general.join(' '));
        else if (Object.keys(byField).length === 0) setSaveError(err.message);
      } else if (err instanceof ConfigurationConflictError) {
        // Reload rather than retry. A stale write would mean "apply this to whatever is current",
        // which is exactly what the precondition exists to refuse.
        setSaveError(err.message);
        await load();
      } else if (err instanceof ConfigurationOwnershipError) {
        setSaveError(err.message);
        await load();
      } else {
        setSaveError('The configuration could not be saved.');
      }
    } finally {
      setSaving(false);
    }
  }

  function renderField(field: ConfigurationField) {
    const editable = uiState?.editable ?? false;
    const error = fieldErrors[field.key];

    if (field.secret) {
      const draft = secrets[field.key] ?? { action: 'retain' as SecretAction, value: '' };
      const configured = configuration ? isSecretConfigured(configuration, field.key) : false;
      const known = configuration ? secretStateIsKnown(configuration) : false;
      const mutable = (uiState?.secretsMutable ?? false) && editable;

      return (
        <Field
          key={field.key}
          label={field.label}
          hint={field.description ?? undefined}
          validationState={error ? 'error' : 'none'}
          validationMessage={error}
        >
          <div className={styles.secretRow}>
            <div className={styles.secretActions}>
              <Badge
                appearance="outline"
                color={configured ? 'success' : 'informative'}
                data-testid={`secret-state-${field.key}`}
              >
                {!known ? 'Unknown' : configured ? 'Configured' : 'Not configured'}
              </Badge>
            </div>
            {/*
              READ-ONLY OWNERSHIP STATES RENDER NO MUTATION AFFORDANCE AT ALL.

              legacy_managed and legacy_adoption_candidate are not "you may edit this, later" —
              they are states in which the generic document does not own the credential. A
              disabled Replace/Clear still tells the operator that changing the secret is a thing
              this screen does, which is exactly the wrong model: the candidate is EXECUTING on
              its legacy configuration, and legacy execution and the generic document share one
              credential reference. The honest presentation is the state alone.

              Recovery is also non-mutable, and is explained by the state banner above.
            */}
            {mutable && draft.action === 'set' ? (
              <Input
                type="password"
                value={draft.value}
                autoComplete="new-password"
                placeholder="Enter a new value"
                data-testid={`secret-input-${field.key}`}
                onChange={(_, d) =>
                  setSecrets(p => ({ ...p, [field.key]: { action: 'set', value: d.value } }))
                }
              />
            ) : null}
            {mutable ? (
              <Button
                size="small"
                appearance={draft.action === 'set' ? 'primary' : 'secondary'}
                data-testid={`secret-set-${field.key}`}
                onClick={() =>
                  setSecrets(p => ({
                    ...p,
                    [field.key]:
                      draft.action === 'set'
                        ? { action: 'retain', value: '' }
                        : { action: 'set', value: '' },
                  }))
                }
              >
                {draft.action === 'set' ? 'Cancel' : configured ? 'Replace' : 'Set'}
              </Button>
            ) : null}
            {mutable && configured && !field.required ? (
              <Button
                size="small"
                appearance={draft.action === 'clear' ? 'primary' : 'secondary'}
                data-testid={`secret-clear-${field.key}`}
                onClick={() =>
                  setSecrets(p => ({
                    ...p,
                    [field.key]:
                      draft.action === 'clear'
                        ? { action: 'retain', value: '' }
                        : { action: 'clear', value: '' },
                  }))
                }
              >
                {draft.action === 'clear' ? 'Keep' : 'Clear'}
              </Button>
            ) : null}
          </div>
        </Field>
      );
    }

    const raw = values[field.key];

    if (field.type === 'Boolean') {
      return (
        <Field key={field.key} label={field.label} hint={field.description ?? undefined}>
          <Switch
            checked={raw === true}
            disabled={!editable}
            data-testid={`config-input-${field.key}`}
            onChange={(_, d) => setValues(p => ({ ...p, [field.key]: d.checked }))}
          />
        </Field>
      );
    }

    if (field.type === 'Enum' && field.allowed_values?.length) {
      return (
        <Field
          key={field.key}
          label={field.label}
          hint={field.description ?? undefined}
          required={field.required}
          validationState={error ? 'error' : 'none'}
          validationMessage={error}
        >
          <Select
            value={typeof raw === 'string' ? raw : ''}
            disabled={!editable}
            data-testid={`config-input-${field.key}`}
            onChange={(_, d) => setValues(p => ({ ...p, [field.key]: d.value }))}
          >
            <option value="">—</option>
            {field.allowed_values.map(v => (
              <option key={v} value={v}>{v}</option>
            ))}
          </Select>
        </Field>
      );
    }

    return (
      <Field
        key={field.key}
        label={field.label}
        hint={field.description ?? undefined}
        required={field.required}
        validationState={error ? 'error' : 'none'}
        validationMessage={error}
      >
        <Input
          type={field.type === 'Integer' ? 'number' : 'text'}
          value={raw == null ? '' : String(raw)}
          disabled={!editable}
          data-testid={`config-input-${field.key}`}
          onChange={(_, d) =>
            setValues(p => ({
              ...p,
              // Integers are sent as numbers; an unparseable entry is left as typed so the SERVER
              // reports it, rather than the form silently discarding what the user wrote.
              [field.key]:
                field.type === 'Integer' && d.value !== '' && !Number.isNaN(Number(d.value))
                  ? Number(d.value)
                  : d.value,
            }))
          }
        />
      </Field>
    );
  }

  const groups = schema
    ? [...new Set(schema.fields.map(f => f.group ?? 'Configuration'))]
    : [];

  function handleOpenChange(nextOpen: boolean) {
    setUncontrolledOpen(nextOpen);
    onOpenChange?.(nextOpen);
    if (!nextOpen) {
      // Leaving the dialog drops any typed secret immediately.
      clearSecretDrafts();
      setSuccess(false);
      setSaveError(null);
    }
  }

  const surface = (
    <DialogSurface ref={surfaceRef}>
      <DialogBody>
        <DialogTitle>Connector configuration</DialogTitle>
        <DialogContent>
          {intro ? (
            <MessageBar intent="info">
              <MessageBarBody data-testid="config-intro">{intro}</MessageBarBody>
            </MessageBar>
          ) : null}

          {loading ? <Spinner label="Loading configuration…" /> : null}

          {loadError ? (
            <MessageBar intent="error">
              <MessageBarBody data-testid="config-load-error">{loadError}</MessageBarBody>
            </MessageBar>
          ) : null}

          {configuration && uiState ? (
            <>
              <div className={styles.stateRow}>
                <Badge
                  appearance="filled"
                  color={
                    uiState.tone === 'warning'
                      ? 'warning'
                      : uiState.tone === 'info'
                        ? 'informative'
                        : 'success'
                  }
                  data-testid="config-adoption-state"
                >
                  {adoptionStateLabel(configuration.adoption_state)}
                </Badge>
              </div>

              <MessageBar intent={uiState.tone === 'warning' ? 'warning' : 'info'}>
                <MessageBarBody data-testid="config-state-headline">
                  {uiState.headline}
                  {uiState.detail ? ` — ${uiState.detail}` : ''}
                </MessageBarBody>
              </MessageBar>

              {secretStatusMessage(configuration) ? (
                <MessageBar intent="warning">
                  <MessageBarBody data-testid="config-secret-status">
                    {secretStatusMessage(configuration)}
                  </MessageBarBody>
                </MessageBar>
              ) : null}

              {saveError ? (
                <MessageBar intent="error">
                  <MessageBarBody data-testid="config-save-error">{saveError}</MessageBarBody>
                </MessageBar>
              ) : null}

              {success ? (
                <MessageBar intent="success">
                  <MessageBarBody data-testid="config-save-success">
                    Configuration saved.
                  </MessageBarBody>
                </MessageBar>
              ) : null}

              <div className={styles.form}>
                {groups.map(group => (
                  <div key={group} className={styles.group}>
                    <span className={styles.groupTitle}>{group}</span>
                    {schema?.fields
                      .filter(f => (f.group ?? 'Configuration') === group)
                      .sort((a, b) => (a.order ?? 0) - (b.order ?? 0))
                      .map(renderField)}
                  </div>
                ))}
              </div>
            </>
          ) : null}
        </DialogContent>
        <DialogActions>
          <DialogTrigger disableButtonEnhancement>
            <Button appearance="secondary">Close</Button>
          </DialogTrigger>
          <Button
            appearance="primary"
            disabled={!uiState?.editable || saving || loading}
            data-testid="config-save"
            onClick={handleSave}
          >
            {saving ? <Spinner size="tiny" /> : 'Save'}
          </Button>
        </DialogActions>
      </DialogBody>
    </DialogSurface>
  );

  // A caller that opens the editor itself (AF-2) gets no Configure button; the row keeps its trigger.
  if (hideTrigger) {
    return (
      <Dialog open={open} onOpenChange={(_, d) => handleOpenChange(d.open)}>
        {surface}
      </Dialog>
    );
  }

  return (
    <Dialog open={open} onOpenChange={(_, d) => handleOpenChange(d.open)}>
      <DialogTrigger disableButtonEnhancement>
        <Button appearance="secondary" icon={<SettingsRegular />} data-testid="configure-connector">
          Configure
        </Button>
      </DialogTrigger>
      {surface}
    </Dialog>
  );
}
