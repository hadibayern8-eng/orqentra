/**
 * Shared shell for placeholder pages that aren't yet connected to an API.
 * Each page imports this and provides its own column definitions.
 */
import type { ReactNode } from 'react';
import { makeStyles, tokens, Text } from '@fluentui/react-components';
import { WarningRegular } from '@fluentui/react-icons';
import { PageHeader } from '@/components/PageHeader';
import { PlaceholderTable } from '@/components/PlaceholderTable';
import type { PageMeta } from '@/types/ui';

interface PlaceholderPageProps extends PageMeta {
  description: string;
  columns: Array<{ key: string; label: string; width?: string }>;
  rowCount?: number;
  children?: ReactNode;
}

const useStyles = makeStyles({
  banner: {
    display: 'flex',
    alignItems: 'center',
    gap: '8px',
    padding: '8px 12px',
    background: 'rgba(217, 119, 6, 0.08)',
    border: '1px solid rgba(217, 119, 6, 0.3)',
    borderRadius: '4px',
    fontSize: '12px',
    color: '#92400E',
    marginBottom: '20px',
  },
  description: {
    fontSize: '13px',
    color: tokens.colorNeutralForeground3,
    marginBottom: '20px',
    lineHeight: '1.5',
  },
});

export function PlaceholderPage({
  title,
  subtitle,
  breadcrumbs,
  description,
  columns,
  rowCount = 6,
  children,
}: PlaceholderPageProps) {
  const styles = useStyles();
  return (
    <>
      <PageHeader title={title} subtitle={subtitle} breadcrumbs={breadcrumbs} />
      <div className={styles.banner}>
        <WarningRegular style={{ fontSize: 14 }} />
        PLACEHOLDER — Not connected to API. Structure only.
      </div>
      <Text className={styles.description}>{description}</Text>
      {children}
      <PlaceholderTable columns={columns} rowCount={rowCount} caption={`${title} placeholder table`} />
    </>
  );
}
