import { Badge } from '@fluentui/react-components';
import {
  CheckmarkCircleRegular,
  MergeRegular,
  ClockRegular,
  DismissCircleRegular,
  HistoryRegular,
  WarningRegular,
} from '@fluentui/react-icons';
import type { JSX } from 'react';
import { titleCase } from './entityFormat';

/**
 * Status badges. Every badge carries its meaning as TEXT (and an icon); colour is only reinforcement, never the sole
 * signal (WCAG 1.4.1).
 */

export function EntityStatusBadge({ status }: { status: string }) {
  if (status === 'merged') {
    return (
      <Badge appearance="tint" color="informative" icon={<MergeRegular />} data-testid="entity-status" data-status={status}>
        Merged
      </Badge>
    );
  }
  if (status === 'active') {
    return (
      <Badge appearance="tint" color="success" icon={<CheckmarkCircleRegular />} data-testid="entity-status" data-status={status}>
        Active
      </Badge>
    );
  }
  return (
    <Badge appearance="tint" color="subtle" data-testid="entity-status" data-status={status}>
      {titleCase(status)}
    </Badge>
  );
}

export function ProposalStatusBadge({ status }: { status: string }) {
  const config: Record<string, { label: string; color: 'warning' | 'success' | 'subtle' | 'informative'; icon: JSX.Element }> = {
    pending: { label: 'Pending review', color: 'warning', icon: <ClockRegular /> },
    approved: { label: 'Approved', color: 'success', icon: <CheckmarkCircleRegular /> },
    rejected: { label: 'Rejected', color: 'subtle', icon: <DismissCircleRegular /> },
    superseded: { label: 'Superseded', color: 'informative', icon: <HistoryRegular /> },
  };
  const c = config[status] ?? { label: titleCase(status), color: 'subtle' as const, icon: <HistoryRegular /> };
  return (
    <Badge appearance="tint" color={c.color} icon={c.icon} data-testid="proposal-status" data-status={status}>
      {c.label}
    </Badge>
  );
}

export function StaleBadge() {
  return (
    <Badge appearance="outline" color="warning" icon={<WarningRegular />} data-testid="proposal-stale">
      Merged since proposed
    </Badge>
  );
}
