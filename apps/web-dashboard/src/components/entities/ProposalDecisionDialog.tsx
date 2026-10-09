import { useEffect, useRef, useState } from 'react';
import {
  Button,
  Dialog,
  DialogActions,
  DialogBody,
  DialogContent,
  DialogSurface,
  DialogTitle,
  MessageBar,
  MessageBarBody,
  Spinner,
  Text,
  makeStyles,
  tokens,
} from '@fluentui/react-components';
import { approveEntityProposal, EntityApiError, rejectEntityProposal } from '@/services/entitiesApi';
import type { MergeProposal } from '@/types/entity';

export type DecisionAction = 'approve' | 'reject';

/**
 * What the server answered. Only `success` means the decision happened; `conflict` (409 ENTITY_MERGE_CONFLICT) and
 * `gone` (404) mean it did NOT, and the caller must re-read the queue. A 5xx, a 403 or a network failure is not an
 * outcome at all: the dialog stays open with the proposal unchanged, because the decision is unconfirmed.
 */
export type DecisionOutcome = 'success' | 'conflict' | 'gone';

const useStyles = makeStyles({
  content: { display: 'flex', flexDirection: 'column', gap: '12px' },
  strong: { fontWeight: '600', color: tokens.colorNeutralForeground1 },
});

export interface ProposalDecisionDialogProps {
  proposal: MergeProposal | null;
  action: DecisionAction | null;
  onCancel: () => void;
  onResolved: (outcome: DecisionOutcome) => void;
}

/**
 * The approve / reject confirmation. One modal at a time; Fluent traps focus inside it.
 *
 * DIRECTION IS FIXED BY THE SERVER'S FIELDS, never by sorting: `source` is merged INTO `target`, and the TARGET
 * SURVIVES. The copy names both, in that order, and the primary button names the survivor.
 *
 * SAFE INITIAL FOCUS: Cancel is the first focusable control, so Fluent's initial focus lands on it — Enter on open
 * never confirms a merge.
 *
 * ONE REQUEST: an in-flight ref refuses a second submit (a double click, Enter twice) before React re-renders, and both
 * buttons are `disabledFocusable` while it runs (the AF-5 rule: busy controls keep focus inside the dialog). Escape and
 * the backdrop cannot close the dialog mid-request: the outcome must be shown, not lost. The POST has no body.
 */
export function ProposalDecisionDialog({ proposal: requested, action: requestedAction, onCancel, onResolved }: ProposalDecisionDialogProps) {
  const styles = useStyles();
  const open = requested !== null && requestedAction !== null;
  // The last shown request is kept for Fluent's exit motion, so the closing surface does not flash other copy.
  const shown = useRef<{ proposal: MergeProposal | null; action: DecisionAction | null }>({ proposal: null, action: null });
  if (open) shown.current = { proposal: requested, action: requestedAction };
  const { proposal, action } = shown.current;
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const inFlight = useRef(false);

  useEffect(() => {
    if (!open) {
      setBusy(false);
      setError(null);
      inFlight.current = false;
    }
  }, [open]);

  async function confirm() {
    if (!open || !proposal || !action || inFlight.current) return;
    inFlight.current = true;
    setBusy(true);
    setError(null);
    try {
      if (action === 'approve') await approveEntityProposal(proposal.id);
      else await rejectEntityProposal(proposal.id);
      inFlight.current = false;
      onResolved('success');
    } catch (err) {
      inFlight.current = false;
      setBusy(false);
      if (err instanceof EntityApiError && err.status === 409) {
        onResolved('conflict');
        return;
      }
      if (err instanceof EntityApiError && err.status === 404) {
        onResolved('gone');
        return;
      }
      if (err instanceof EntityApiError && err.status === 403) {
        setError("You don't have permission to perform this action.");
        return;
      }
      // 5xx or no response at all: the decision is UNCONFIRMED. Nothing on screen changes, and nothing is retried
      // automatically. The person may try again; if the first attempt did land, the server answers 409 and the queue
      // is refreshed.
      setError(
        action === 'approve'
          ? 'The merge could not be confirmed. Nothing has been changed on this screen. Try again, or close and refresh the list.'
          : 'The rejection could not be confirmed. Nothing has been changed on this screen. Try again, or close and refresh the list.',
      );
    }
  }

  const source = proposal?.source.name ?? '';
  const target = proposal?.target.name ?? '';
  const describedBy = 'entity-decision-description';

  return (
    <Dialog
      open={open}
      modalType="modal"
      onOpenChange={(_, d) => {
        if (!d.open && !inFlight.current) onCancel();
      }}
    >
      <DialogSurface aria-describedby={describedBy} data-testid="entity-decision-dialog">
        <DialogBody>
          <DialogTitle>
            {action === 'approve' ? `Merge “${source}” into “${target}”?` : 'Reject this merge proposal?'}
          </DialogTitle>
          <DialogContent className={styles.content}>
            {action === 'approve' && proposal && (
              <div id={describedBy} data-testid="entity-decision-copy">
                <Text block>
                  <span className={styles.strong}>“{target}” will remain the canonical entity</span> and keep its ID.
                </Text>
                <Text block>
                  “{source}” will be marked as merged into “{target}”, and its {proposal.source.alias_count}{' '}
                  {proposal.source.alias_count === 1 ? 'alias moves' : 'aliases move'} to “{target}”. “{source}” stays
                  viewable as merged history.
                </Text>
                <Text block>Stored events are not rewritten. This cannot be undone from this screen.</Text>
              </div>
            )}
            {action === 'reject' && proposal && (
              <div id={describedBy} data-testid="entity-decision-copy">
                <Text block>
                  “{source}” and “{target}” stay separate entities. Neither entity, and none of their aliases, is
                  changed or deleted.
                </Text>
                <Text block>
                  This pair won’t be proposed again for the same evidence. It can come back only if a source renames one
                  of them.
                </Text>
              </div>
            )}
            {error && (
              <MessageBar intent="error" role="alert" layout="multiline" data-testid="entity-decision-error">
                <MessageBarBody>{error}</MessageBarBody>
              </MessageBar>
            )}
          </DialogContent>
          <DialogActions>
            {/* Cancel FIRST: the safe action receives initial focus. */}
            <Button appearance="secondary" disabledFocusable={busy} onClick={() => { if (!inFlight.current) onCancel(); }} data-testid="entity-decision-cancel">
              Cancel
            </Button>
            <Button
              appearance="primary"
              disabledFocusable={busy}
              onClick={() => { void confirm(); }}
              icon={busy ? <Spinner size="tiny" /> : undefined}
              data-testid="entity-decision-confirm"
            >
              {busy
                ? action === 'approve' ? 'Merging…' : 'Rejecting…'
                : action === 'approve' ? `Merge into “${target}”` : 'Reject proposal'}
            </Button>
          </DialogActions>
        </DialogBody>
      </DialogSurface>
    </Dialog>
  );
}
