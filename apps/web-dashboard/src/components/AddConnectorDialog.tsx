import { useEffect, useState } from 'react';
import {
  Badge, Button, Dialog, DialogActions, DialogBody, DialogContent, DialogSurface, DialogTitle,
  DialogTrigger, MessageBar, MessageBarBody, Radio, RadioGroup, Spinner, Text, makeStyles, tokens,
} from '@fluentui/react-components';
import { AddRegular } from '@fluentui/react-icons';
import { ApiError, messageForStatus } from '@/auth/apiClient';
import { fetchConnectorTypes } from '@/services/connectorTypesApi';
import type { ConnectorType } from '@/types/connectorType';

const useStyles = makeStyles({
  surface: { maxWidth: 'min(560px, calc(100vw - 32px))' },
  content: { display: 'flex', flexDirection: 'column', gap: '12px', maxHeight: '60vh', overflowY: 'auto' },
  option: { display: 'flex', alignItems: 'center', gap: '8px', flexWrap: 'wrap', overflowWrap: 'anywhere' },
  muted: { color: tokens.colorNeutralForeground3 },
});

type CatalogState =
  | { kind: 'loading' }
  | { kind: 'ready'; types: ConnectorType[] }
  | { kind: 'error'; message: string; retryable: boolean };

/**
 * AF-1 — ADD CONNECTOR: ENTRY + TYPE CHOICE.
 *
 * Opens the approved Fluent dialog, reads the server's registration catalog (`GET /v1/connector-types`) and lets an
 * administrator choose ONE connector type. Nothing is created: there is no registration request, no configuration and
 * no secret field in this step, and no forward action until registration exists (AF-2).
 *
 * THE CATALOG IS THE ONLY TYPE LIST. Every entry the server returns is offered, in the server's order; nothing is added,
 * dropped or re-sorted, and a type this bundle has never heard of renders like any other. `source_system` is the TYPE's
 * identity — the option value and list key here — and is never a module path, a component lookup or a connector-instance
 * identity (existing connectors stay keyed by `connector_id`).
 *
 * The selection lives only in this component's memory and is dropped when the dialog closes. The caller renders this
 * only for `canManage`; the API (`ConnectorManage`) remains the authorization boundary.
 */
export function AddConnectorDialog() {
  const styles = useStyles();
  const [open, setOpen] = useState(false);
  const [attempt, setAttempt] = useState(0);
  const [catalog, setCatalog] = useState<CatalogState>({ kind: 'loading' });
  const [selected, setSelected] = useState<string>('');

  useEffect(() => {
    if (!open) return;
    // Ignore a response that arrives after the dialog closed or a newer attempt started.
    let current = true;
    setCatalog({ kind: 'loading' });
    fetchConnectorTypes()
      .then(types => { if (current) setCatalog({ kind: 'ready', types }); })
      .catch((err: unknown) => {
        if (!current) return;
        const status = err instanceof ApiError ? err.status : 0;
        setCatalog(status === 403
          ? { kind: 'error', message: messageForStatus(403), retryable: false }
          : { kind: 'error', message: 'Connector types could not be loaded. Try again.', retryable: true });
      });
    return () => { current = false; };
  }, [open, attempt]);

  return (
    <Dialog
      open={open}
      onOpenChange={(_, d) => {
        setOpen(d.open);
        if (!d.open) {
          // Closing discards everything: the next open starts clean.
          setSelected('');
          setCatalog({ kind: 'loading' });
        }
      }}
    >
      <DialogTrigger disableButtonEnhancement>
        <Button appearance="primary" icon={<AddRegular />} data-testid="add-connector">
          Add Connector
        </Button>
      </DialogTrigger>
      <DialogSurface className={styles.surface} aria-describedby="add-connector-description">
        <DialogBody>
          <DialogTitle>Add Connector</DialogTitle>
          <DialogContent className={styles.content}>
            <Text id="add-connector-description">Choose the system you want to connect.</Text>

            {catalog.kind === 'loading' && (
              <div role="status" data-testid="connector-types-loading">
                <Spinner size="small" label="Loading connector types…" />
              </div>
            )}

            {catalog.kind === 'error' && (
              <MessageBar intent="error" role="alert" data-testid="connector-types-error">
                <MessageBarBody>{catalog.message}</MessageBarBody>
              </MessageBar>
            )}

            {catalog.kind === 'ready' && catalog.types.length === 0 && (
              <Text role="status" className={styles.muted} data-testid="connector-types-empty">
                No connector types are currently available.
              </Text>
            )}

            {catalog.kind === 'ready' && catalog.types.length > 0 && (
              <RadioGroup
                aria-label="Connector type"
                value={selected}
                onChange={(_, d) => setSelected(d.value)}
                data-testid="connector-type-options"
              >
                {catalog.types.map(t => (
                  <Radio
                    key={t.source_system}
                    value={t.source_system}
                    data-testid={`connector-type-option-${t.source_system}`}
                    label={
                      <span className={styles.option}>
                        <span>{t.display_name}</span>
                        <Badge appearance="ghost" color="brand" style={{ textTransform: 'uppercase' }}>
                          {t.connector_type.replace(/_/g, ' ')}
                        </Badge>
                      </span>
                    }
                  />
                ))}
              </RadioGroup>
            )}
          </DialogContent>
          <DialogActions>
            {catalog.kind === 'error' && catalog.retryable && (
              <Button appearance="secondary" onClick={() => setAttempt(a => a + 1)} data-testid="connector-types-retry">
                Retry
              </Button>
            )}
            <DialogTrigger disableButtonEnhancement>
              <Button appearance="secondary" data-testid="add-connector-close">Close</Button>
            </DialogTrigger>
          </DialogActions>
        </DialogBody>
      </DialogSurface>
    </Dialog>
  );
}
