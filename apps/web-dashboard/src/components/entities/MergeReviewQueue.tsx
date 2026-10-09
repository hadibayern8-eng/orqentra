import { useCallback, useEffect, useRef, useState } from 'react';
import {
  Button,
  MessageBar,
  MessageBarActions,
  MessageBarBody,
  Spinner,
  Tab,
  TabList,
  Text,
  makeStyles,
  mergeClasses,
  tokens,
} from '@fluentui/react-components';
import { ArrowClockwiseRegular, ArrowRightRegular, DismissRegular, MergeRegular } from '@fluentui/react-icons';
import { EmptyState } from '@/components/EmptyState';
import { useEntityProposals, type EntityLoadError } from '@/hooks/useEntities';
import type { EntitySummary, MergeProposal, ProposalStatus } from '@/types/entity';
import { EntityStatusBadge, ProposalStatusBadge, StaleBadge } from './EntityBadges';
import { ProposalDecisionDialog, type DecisionAction, type DecisionOutcome } from './ProposalDecisionDialog';
import {
  entityTypeLabel,
  formatDateTime,
  formatScore,
  originLabel,
  reviewBandText,
  sourceSystemLabel,
  supersededReasonLabel,
} from './entityFormat';

/**
 * Side-by-side source → target comparison. Below this content width the pair STACKS (source above, target below) and
 * the direction arrow turns downward, so "merged into" and "survives" stay explicit on a tablet.
 */
const STACK_BELOW = '1279px';

const useStyles = makeStyles({
  heading: {
    fontSize: '16px',
    fontWeight: '600',
    margin: '0 0 12px',
    color: tokens.colorNeutralForeground1,
  },
  intro: { color: tokens.colorNeutralForeground3, fontSize: '13px', marginBottom: '12px', display: 'block' },
  tabs: { marginBottom: '16px' },
  list: { listStyle: 'none', margin: 0, padding: 0, display: 'flex', flexDirection: 'column', gap: '16px' },
  card: {
    border: `1px solid ${tokens.colorNeutralStroke1}`,
    borderRadius: '6px',
    padding: '16px',
    backgroundColor: tokens.colorNeutralBackground1,
    display: 'flex',
    flexDirection: 'column',
    gap: '12px',
  },
  cardHeading: {
    fontSize: '14px',
    fontWeight: '600',
    margin: 0,
    color: tokens.colorNeutralForeground1,
    ':focus-visible': { outline: `2px solid ${tokens.colorStrokeFocus2}`, outlineOffset: '2px' },
  },
  meta: { display: 'flex', flexWrap: 'wrap', alignItems: 'center', gap: '8px 16px', fontSize: '12px', color: tokens.colorNeutralForeground2 },
  compare: {
    display: 'grid',
    gridTemplateColumns: 'minmax(0, 1fr) auto minmax(0, 1fr)',
    alignItems: 'stretch',
    gap: '12px',
    [`@media (max-width: ${STACK_BELOW})`]: { gridTemplateColumns: 'minmax(0, 1fr)' },
  },
  side: {
    border: `1px solid ${tokens.colorNeutralStroke2}`,
    borderRadius: '4px',
    padding: '12px',
    display: 'flex',
    flexDirection: 'column',
    gap: '6px',
    minWidth: 0,
  },
  target: { border: `2px solid ${tokens.colorBrandStroke1}` },
  sideLabel: { fontSize: '11px', fontWeight: '700', textTransform: 'uppercase', letterSpacing: '0.06em', color: tokens.colorNeutralForeground3 },
  sideName: { fontSize: '15px', fontWeight: '600', color: tokens.colorNeutralForeground1, wordBreak: 'break-word' },
  facts: { display: 'grid', gridTemplateColumns: 'auto 1fr', gap: '2px 12px', fontSize: '12px', margin: 0 },
  factLabel: { color: tokens.colorNeutralForeground3 },
  factValue: { margin: 0, color: tokens.colorNeutralForeground1, wordBreak: 'break-word' },
  direction: {
    display: 'flex',
    flexDirection: 'column',
    alignItems: 'center',
    justifyContent: 'center',
    gap: '4px',
    fontSize: '12px',
    color: tokens.colorNeutralForeground2,
    textAlign: 'center',
    maxWidth: '120px',
    [`@media (max-width: ${STACK_BELOW})`]: { flexDirection: 'row', maxWidth: 'none', justifyContent: 'flex-start' },
  },
  arrow: {
    fontSize: '20px',
    [`@media (max-width: ${STACK_BELOW})`]: { transform: 'rotate(90deg)' },
  },
  history: { fontSize: '12px', color: tokens.colorNeutralForeground2 },
  actions: { display: 'flex', flexWrap: 'wrap', gap: '8px', justifyContent: 'flex-end' },
  footer: { display: 'flex', justifyContent: 'center', alignItems: 'center', gap: '12px', padding: '16px 0' },
  notice: { marginBottom: '16px' },
});

const STATUS_TABS: { value: ProposalStatus; label: string }[] = [
  { value: 'pending', label: 'Pending' },
  { value: 'approved', label: 'Approved' },
  { value: 'rejected', label: 'Rejected' },
  { value: 'superseded', label: 'Superseded' },
];

function loadErrorText(error: EntityLoadError): string {
  if (error.kind === 'forbidden') return "You don't have permission to view merge proposals.";
  return `Merge proposals could not be loaded.${error.code ? ` (${error.code})` : ''}`;
}

function SideFacts({ entity }: { entity: EntitySummary }) {
  const styles = useStyles();
  return (
    <dl className={styles.facts}>
      <dt className={styles.factLabel}>Type</dt>
      <dd className={styles.factValue}>{entityTypeLabel(entity.type)}</dd>
      <dt className={styles.factLabel}>Status</dt>
      <dd className={styles.factValue}><EntityStatusBadge status={entity.status} /></dd>
      <dt className={styles.factLabel}>Aliases</dt>
      <dd className={styles.factValue}>{entity.alias_count}</dd>
      <dt className={styles.factLabel}>Sources</dt>
      <dd className={styles.factValue}>
        {entity.source_systems.length === 0 ? '—' : entity.source_systems.map(sourceSystemLabel).join(', ')}
      </dd>
    </dl>
  );
}

function historyText(p: MergeProposal): string | null {
  switch (p.status) {
    case 'approved':
      return `Approved ${formatDateTime(p.reviewed_at)}. “${p.source.name}” was merged into “${p.target.name}”, which remains the canonical entity.`;
    case 'rejected':
      return `Rejected ${formatDateTime(p.reviewed_at)}. Both entities were kept separate.`;
    case 'superseded':
      return `${supersededReasonLabel(p.superseded_reason)} (${formatDateTime(p.superseded_at)}).`;
    default:
      return null;
  }
}

interface ProposalCardProps {
  proposal: MergeProposal;
  canManage: boolean;
  onDecide: (proposal: MergeProposal, action: DecisionAction, trigger: HTMLElement) => void;
}

function ProposalCard({ proposal: p, canManage, onDecide }: ProposalCardProps) {
  const styles = useStyles();
  const headingId = `proposal-heading-${p.id}`;
  // ACTIONABLE ONLY WHEN THE SERVER SAYS PENDING, and only for EntityManage. Terminal rows are history. A stale pending
  // proposal (an entity retired since) can no longer merge, so it offers Reject only.
  const actionable = canManage && p.status === 'pending';

  return (
    <li>
      <article className={styles.card} aria-labelledby={headingId} data-testid="proposal-card" data-proposal-id={p.id} data-status={p.status}>
        <h3 id={headingId} className={styles.cardHeading} tabIndex={-1} data-proposal-heading="">
          Merge proposal: “{p.source.name}” into “{p.target.name}”
        </h3>

        <div className={styles.meta}>
          <ProposalStatusBadge status={p.status} />
          {p.stale && p.status === 'pending' && <StaleBadge />}
          <span data-testid="proposal-confidence">
            {p.evidence_type === 'name_similarity' ? 'Name similarity' : 'Score'} {formatScore(p.confidence_score)}
            {p.evidence_type === 'name_similarity' && ` (${reviewBandText()})`}
          </span>
          <span data-testid="proposal-origin">{originLabel(p.origin)}</span>
          <span>Proposed {formatDateTime(p.created_at)}</span>
        </div>

        <div className={styles.compare} data-testid="proposal-compare">
          <section className={styles.side} aria-label={`Source: ${p.source.name}`} data-testid="proposal-source">
            <span className={styles.sideLabel}>Source · will be merged</span>
            <span className={styles.sideName}>{p.source.name}</span>
            <SideFacts entity={p.source} />
          </section>
          <div className={styles.direction} data-testid="proposal-direction">
            <ArrowRightRegular className={styles.arrow} aria-hidden="true" />
            <span>will be merged into</span>
          </div>
          <section className={mergeClasses(styles.side, styles.target)} aria-label={`Target: ${p.target.name}`} data-testid="proposal-target">
            <span className={styles.sideLabel}>Target · survives</span>
            <span className={styles.sideName}>{p.target.name}</span>
            <SideFacts entity={p.target} />
          </section>
        </div>

        {historyText(p) && <Text className={styles.history} data-testid="proposal-history">{historyText(p)}</Text>}
        {p.stale && p.status === 'pending' && (
          <Text className={styles.history} data-testid="proposal-stale-note">
            One of these entities has been merged since this was proposed, so the pair can no longer be merged.
          </Text>
        )}

        {actionable && (
          <div className={styles.actions} data-testid="proposal-actions">
            <Button
              appearance="secondary"
              icon={<DismissRegular />}
              aria-label={`Reject merge proposal for “${p.source.name}” and “${p.target.name}”`}
              onClick={e => onDecide(p, 'reject', e.currentTarget)}
              data-testid="proposal-reject"
            >
              Reject
            </Button>
            {!p.stale && (
              <Button
                appearance="primary"
                icon={<MergeRegular />}
                aria-label={`Approve merge of “${p.source.name}” into “${p.target.name}”`}
                onClick={e => onDecide(p, 'approve', e.currentTarget)}
                data-testid="proposal-approve"
              >
                Approve merge
              </Button>
            )}
          </div>
        )}
      </article>
    </li>
  );
}

export interface MergeReviewQueueProps {
  canManage: boolean;
  /** Called after a confirmed approval, so the entity list re-reads (the source is now merged). */
  onEntitiesChanged: () => void;
}

interface Notice {
  intent: 'success' | 'warning';
  text: string;
}

/**
 * The merge-proposal queue. Pending by default — the only actionable status; Approved / Rejected / Superseded are
 * read-only history. After any decision outcome the queue RE-READS from the server: nothing is removed, marked or
 * merged locally.
 */
export function MergeReviewQueue({ canManage, onEntitiesChanged }: MergeReviewQueueProps) {
  const styles = useStyles();
  const [status, setStatus] = useState<ProposalStatus>('pending');
  const list = useEntityProposals(status, true);
  const [notice, setNotice] = useState<Notice | null>(null);
  const [decision, setDecision] = useState<{ proposal: MergeProposal; action: DecisionAction; index: number } | null>(null);
  const trigger = useRef<HTMLElement | null>(null);
  const headingRef = useRef<HTMLHeadingElement>(null);
  const listRef = useRef<HTMLUListElement>(null);
  const reloadStarted = useRef(false);
  /** After a decision, the list position whose card should receive focus once the re-read settles. */
  const [focusAfterReload, setFocusAfterReload] = useState<number | null>(null);

  const openDecision = useCallback((proposal: MergeProposal, action: DecisionAction, invoker: HTMLElement) => {
    trigger.current = invoker;
    setNotice(null);
    setDecision({ proposal, action, index: list.items.findIndex(i => i.id === proposal.id) });
  }, [list.items]);

  const cancelDecision = useCallback(() => {
    setDecision(null);
    const target = trigger.current;
    requestAnimationFrame(() => {
      if (target && target.isConnected) target.focus();
      else headingRef.current?.focus();
    });
  }, []);

  const resolveDecision = useCallback((outcome: DecisionOutcome) => {
    if (!decision) return;
    const { proposal, action, index } = decision;
    if (outcome === 'success') {
      setNotice(action === 'approve'
        ? { intent: 'success', text: `“${proposal.source.name}” was merged into “${proposal.target.name}”. “${proposal.target.name}” remains the canonical entity.` }
        : { intent: 'success', text: `The merge proposal for “${proposal.source.name}” and “${proposal.target.name}” was rejected. Both entities are unchanged.` });
      if (action === 'approve') onEntitiesChanged();
    } else if (outcome === 'conflict') {
      setNotice({ intent: 'warning', text: 'This proposal is no longer pending. The list has been refreshed.' });
    } else {
      setNotice({ intent: 'warning', text: 'This proposal is no longer available. The list has been refreshed.' });
    }
    setDecision(null);
    // Hold focus on the section heading while the queue re-reads, then hand it to the card now at the same position.
    requestAnimationFrame(() => headingRef.current?.focus());
    reloadStarted.current = false;
    setFocusAfterReload(Math.max(0, index));
    list.reload();
  }, [decision, list, onEntitiesChanged]);

  // Deterministic post-decision focus: the card that now occupies the decided card's position (the next one), else the
  // previous one, else the section heading. Never BODY.
  useEffect(() => {
    if (focusAfterReload === null) return;
    // Wait for the re-read to START and then FINISH: the cards on screen before it are the old, pre-decision list.
    if (list.loading) {
      reloadStarted.current = true;
      return;
    }
    if (!reloadStarted.current) return;
    reloadStarted.current = false;
    const headings = listRef.current?.querySelectorAll<HTMLElement>('[data-proposal-heading]') ?? [];
    const target = headings.length > 0 ? headings[Math.min(focusAfterReload, headings.length - 1)] : headingRef.current;
    target?.focus();
    setFocusAfterReload(null);
  }, [focusAfterReload, list.loading, list.items]);

  const isHistory = status !== 'pending';

  return (
    <section aria-labelledby="merge-review-heading" data-testid="merge-review">
      <h2 id="merge-review-heading" ref={headingRef} tabIndex={-1} className={styles.heading}>Merge proposals</h2>
      <Text className={styles.intro}>
        Potential duplicates found when entities were resolved. Approving a proposal merges the source entity into the
        target entity; the target survives. Only pending proposals can be reviewed — the other statuses are read-only
        history.
      </Text>

      <TabList
        className={styles.tabs}
        selectedValue={status}
        onTabSelect={(_, d) => { setNotice(null); setStatus(d.value as ProposalStatus); }}
        aria-label="Proposal status"
        size="small"
      >
        {STATUS_TABS.map(t => (
          <Tab key={t.value} value={t.value} data-testid={`proposal-tab-${t.value}`}>{t.label}</Tab>
        ))}
      </TabList>

      {notice && (
        <MessageBar intent={notice.intent} role="status" className={styles.notice} data-testid="proposal-notice">
          <MessageBarBody>{notice.text}</MessageBarBody>
          <MessageBarActions
            containerAction={<Button appearance="transparent" aria-label="Dismiss message" icon={<DismissRegular />} onClick={() => setNotice(null)} />}
          />
        </MessageBar>
      )}

      {list.error && (
        <MessageBar intent="error" role="alert" data-testid="proposal-list-error">
          <MessageBarBody>{loadErrorText(list.error)}</MessageBarBody>
          <MessageBarActions>
            <Button size="small" icon={<ArrowClockwiseRegular />} onClick={list.reload}>Retry</Button>
          </MessageBarActions>
        </MessageBar>
      )}

      {list.loading && !list.error && (
        <div data-testid="proposal-list-loading" aria-busy="true" style={{ padding: '32px 0', display: 'flex', justifyContent: 'center' }}>
          <Spinner size="small" label="Loading merge proposals…" />
        </div>
      )}

      {!list.loading && !list.error && list.items.length === 0 && (
        <EmptyState
          icon={<MergeRegular style={{ fontSize: 40 }} />}
          heading={isHistory ? `No ${status} proposals` : 'No pending proposals'}
          body={isHistory
            ? 'There is no history with this status yet.'
            : 'There are no potential duplicates waiting for review.'}
        />
      )}

      {!list.loading && !list.error && list.items.length > 0 && (
        <ul ref={listRef} className={styles.list} aria-label={`${STATUS_TABS.find(t => t.value === status)!.label} merge proposals`} data-testid="proposal-list">
          {list.items.map(p => (
            <ProposalCard key={p.id} proposal={p} canManage={canManage} onDecide={openDecision} />
          ))}
        </ul>
      )}

      {!list.loading && !list.error && (list.hasMore || list.loadMoreError) && (
        <div className={styles.footer}>
          {list.loadMoreError && (
            <MessageBar intent="error" role="alert" data-testid="proposal-load-more-error">
              <MessageBarBody>More proposals could not be loaded. The proposals above are unchanged.</MessageBarBody>
            </MessageBar>
          )}
          <Button
            appearance="secondary"
            onClick={list.loadMore}
            disabledFocusable={list.loadingMore}
            data-testid="proposal-load-more"
          >
            {list.loadingMore ? 'Loading…' : 'Load more'}
          </Button>
        </div>
      )}

      {canManage && (
        <ProposalDecisionDialog
          proposal={decision?.proposal ?? null}
          action={decision?.action ?? null}
          onCancel={cancelDecision}
          onResolved={resolveDecision}
        />
      )}
    </section>
  );
}
