import { useEffect, useRef, type ReactNode } from 'react';
import {
  Button,
  MessageBar,
  MessageBarActions,
  MessageBarBody,
  MessageBarTitle,
  Spinner,
  Table,
  TableBody,
  TableCell,
  TableHeader,
  TableHeaderCell,
  TableRow,
  Text,
  makeStyles,
  tokens,
} from '@fluentui/react-components';
import { ArrowClockwiseRegular, ArrowLeftRegular, OpenRegular } from '@fluentui/react-icons';
import { DetailDrawer } from '@/components/DetailDrawer';
import { useEntityDetail } from '@/hooks/useEntities';
import { EntityStatusBadge } from './EntityBadges';
import {
  entityTypeLabel,
  formatDateTime,
  formatScore,
  linkMethodLabel,
  shortId,
  sourceSystemLabel,
} from './entityFormat';

const useStyles = makeStyles({
  heading: {
    fontSize: '16px',
    fontWeight: '600',
    margin: '0 0 12px',
    color: tokens.colorNeutralForeground1,
    ':focus-visible': { outline: `2px solid ${tokens.colorStrokeFocus2}`, outlineOffset: '2px' },
  },
  grid: {
    display: 'grid',
    gridTemplateColumns: 'repeat(auto-fit, minmax(160px, 1fr))',
    gap: '12px 16px',
    margin: 0,
  },
  label: {
    fontSize: '11px',
    fontWeight: '600',
    color: tokens.colorNeutralForeground3,
    textTransform: 'uppercase',
    letterSpacing: '0.04em',
    marginBottom: '2px',
  },
  value: { fontSize: '13px', color: tokens.colorNeutralForeground1, margin: 0, wordBreak: 'break-word' },
  mono: { fontFamily: tokens.fontFamilyMonospace, fontSize: '12px', wordBreak: 'break-all' },
  section: {
    fontSize: '12px',
    fontWeight: '600',
    color: tokens.colorNeutralForeground2,
    textTransform: 'uppercase',
    letterSpacing: '0.06em',
    margin: '24px 0 12px',
    paddingBottom: '6px',
    borderBottom: `1px solid ${tokens.colorNeutralStroke2}`,
  },
  stack: { display: 'flex', flexDirection: 'column', gap: '12px' },
  tableRegion: { overflowX: 'auto' },
  muted: { color: tokens.colorNeutralForeground3, fontSize: '12px' },
  centre: { display: 'flex', justifyContent: 'center', padding: '40px 0' },
});

function Field({ label, children }: { label: string; children: ReactNode }) {
  const styles = useStyles();
  return (
    <div>
      <dt className={styles.label}>{label}</dt>
      <dd className={styles.value}>{children}</dd>
    </div>
  );
}

export interface EntityDetailDrawerProps {
  /** The entity currently shown; null closes the drawer. */
  entityId: string | null;
  /** Entities opened before this one inside the drawer (via "Open surviving entity"), most recent last. */
  canGoBack: boolean;
  onOpenEntity: (entityId: string) => void;
  onBack: () => void;
  onClose: () => void;
}

/**
 * The entity detail drawer: GET /v1/entities/{id} only. Nothing here contacts a connector or a vendor.
 *
 * A MERGED entity is shown as itself — historical, with its own name and aliases — and is NEVER silently replaced by
 * its survivor. Opening the survivor is an explicit action, and "Back" returns to the historical entity.
 */
export function EntityDetailDrawer({ entityId, canGoBack, onOpenEntity, onBack, onClose }: EntityDetailDrawerProps) {
  const styles = useStyles();
  const { entity, loading, error, reload } = useEntityDetail(entityId);
  const headingRef = useRef<HTMLHeadingElement>(null);
  const previousId = useRef<string | null>(null);

  // Moving between entities INSIDE the open drawer puts focus on the new entity's heading, so a keyboard user is not
  // left on a control that no longer exists.
  useEffect(() => {
    if (entity && previousId.current !== null && previousId.current !== entity.id) headingRef.current?.focus();
    if (entity) previousId.current = entity.id;
  }, [entity]);
  useEffect(() => {
    if (!entityId) previousId.current = null;
  }, [entityId]);

  return (
    <DetailDrawer
      open={entityId !== null}
      onClose={onClose}
      title={entity?.name ?? 'Entity details'}
      subtitle={entity ? `${entityTypeLabel(entity.type)} · ${entity.status === 'merged' ? 'Merged' : 'Active'}` : undefined}
    >
      <div data-testid="entity-detail" className={styles.stack}>
        {canGoBack && (
          <div>
            <Button appearance="subtle" icon={<ArrowLeftRegular />} onClick={onBack} data-testid="entity-detail-back">
              Back to previous entity
            </Button>
          </div>
        )}

        {loading && (
          <div className={styles.centre} data-testid="entity-detail-loading">
            <Spinner size="small" label="Loading entity…" />
          </div>
        )}

        {error?.kind === 'not_found' && (
          <MessageBar intent="warning" role="status" data-testid="entity-detail-not-found">
            <MessageBarBody>
              <MessageBarTitle>Entity not available</MessageBarTitle>
              This entity could not be found. It may not exist, or it is not available to you.
            </MessageBarBody>
          </MessageBar>
        )}

        {error && error.kind !== 'not_found' && (
          <MessageBar intent="error" role="alert" data-testid="entity-detail-error">
            <MessageBarBody>
              <MessageBarTitle>Entity details could not be loaded</MessageBarTitle>
              {error.kind === 'forbidden'
                ? "You don't have permission to view this entity."
                : 'Something went wrong while loading this entity. Try again.'}
            </MessageBarBody>
            {error.kind === 'failed' && (
              <MessageBarActions>
                <Button size="small" icon={<ArrowClockwiseRegular />} onClick={reload}>Retry</Button>
              </MessageBarActions>
            )}
          </MessageBar>
        )}

        {entity && (
          <>
            <h3 ref={headingRef} tabIndex={-1} className={styles.heading} data-testid="entity-detail-name">
              {entity.name}
            </h3>

            {entity.status === 'merged' && (
              <MessageBar intent="info" layout="multiline" data-testid="entity-merged-notice">
                <MessageBarBody>
                  <MessageBarTitle>Merged</MessageBarTitle>
                  This entity was merged into another entity{entity.merged_at ? ` on ${formatDateTime(entity.merged_at)}` : ''}.
                  It is kept here as history; the surviving entity is the canonical record.
                </MessageBarBody>
                {entity.merged_into_id && (
                  <MessageBarActions>
                    <Button
                      size="small"
                      icon={<OpenRegular />}
                      onClick={() => onOpenEntity(entity.merged_into_id!)}
                      data-testid="entity-open-survivor"
                    >
                      Open surviving entity
                    </Button>
                  </MessageBarActions>
                )}
              </MessageBar>
            )}

            <dl className={styles.grid}>
              <Field label="Type">{entityTypeLabel(entity.type)}</Field>
              <Field label="Status"><EntityStatusBadge status={entity.status} /></Field>
              <Field label="Created">{formatDateTime(entity.created_at)}</Field>
              <Field label="Aliases">{entity.alias_count}</Field>
              <Field label="Pending proposals">{entity.pending_proposal_count}</Field>
              {entity.merged_into_id && (
                <Field label="Merged into">
                  <span className={styles.mono} data-testid="entity-merged-into">{entity.merged_into_id}</span>
                </Field>
              )}
              <Field label="Entity ID">
                <span className={styles.mono} data-testid="entity-detail-id">{entity.id}</span>
              </Field>
            </dl>

            <h4 className={styles.section}>Aliases</h4>
            {entity.aliases_truncated && (
              <MessageBar intent="info" layout="multiline" data-testid="entity-aliases-truncated">
                <MessageBarBody>
                  Showing the first {entity.aliases.length} of {entity.alias_count} aliases. The remaining aliases are not
                  listed here.
                </MessageBarBody>
              </MessageBar>
            )}
            {entity.aliases.length === 0 ? (
              <Text className={styles.muted} data-testid="entity-aliases-empty">No aliases are linked to this entity.</Text>
            ) : (
              <div className={styles.tableRegion}>
                <Table aria-label={`Aliases of ${entity.name}`} size="small" data-testid="entity-aliases" style={{ minWidth: '560px' }}>
                  <TableHeader>
                    <TableRow>
                      <TableHeaderCell>Source</TableHeaderCell>
                      <TableHeaderCell>Model</TableHeaderCell>
                      <TableHeaderCell>Source record</TableHeaderCell>
                      <TableHeaderCell>Link method</TableHeaderCell>
                      <TableHeaderCell>Confidence</TableHeaderCell>
                      <TableHeaderCell>Linked</TableHeaderCell>
                    </TableRow>
                  </TableHeader>
                  <TableBody>
                    {entity.aliases.map(a => (
                      <TableRow key={`${a.connector_id}|${a.source_model}|${a.source_id}`} data-testid="entity-alias-row">
                        <TableCell>
                          <div>{sourceSystemLabel(a.source_system)}</div>
                          <div className={styles.muted} title={a.connector_id}>Connector {shortId(a.connector_id)}</div>
                        </TableCell>
                        <TableCell>{a.source_model}</TableCell>
                        <TableCell><span className={styles.mono}>{a.source_id}</span></TableCell>
                        <TableCell>{linkMethodLabel(a.link_method)}</TableCell>
                        <TableCell>{formatScore(a.confidence_score)}</TableCell>
                        <TableCell>{formatDateTime(a.created_at)}</TableCell>
                      </TableRow>
                    ))}
                  </TableBody>
                </Table>
              </div>
            )}
          </>
        )}
      </div>
    </DetailDrawer>
  );
}
