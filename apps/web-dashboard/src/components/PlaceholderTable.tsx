import {
  makeStyles,
  tokens,
  Table,
  TableHeader,
  TableHeaderCell,
  TableBody,
  TableRow,
  TableCell,
  SkeletonItem,
  Skeleton,
} from '@fluentui/react-components';

interface Column {
  key: string;
  label: string;
  width?: string;
}

interface PlaceholderTableProps {
  columns: Column[];
  rowCount?: number;
  caption?: string;
}

const useStyles = makeStyles({
  wrapper: {
    backgroundColor: tokens.colorNeutralBackground2,
    border: `1px solid ${tokens.colorNeutralStroke1}`,
    borderRadius: '6px',
    overflow: 'hidden',
  },
  headerCell: {
    fontSize: '12px',
    fontWeight: '600',
    color: tokens.colorNeutralForeground3,
    textTransform: 'uppercase',
    letterSpacing: '0.04em',
    padding: '10px 16px',
    backgroundColor: tokens.colorNeutralBackground3,
  },
  cell: {
    padding: '12px 16px',
    borderTop: `1px solid ${tokens.colorNeutralStroke1}`,
  },
});

export function PlaceholderTable({ columns, rowCount = 5, caption }: PlaceholderTableProps) {
  const styles = useStyles();

  return (
    <div className={styles.wrapper}>
      <Table aria-label={caption ?? 'Placeholder data table'}>
        <TableHeader>
          <TableRow>
            {columns.map((col) => (
              <TableHeaderCell
                key={col.key}
                className={styles.headerCell}
                style={col.width ? { width: col.width } : undefined}
              >
                {col.label}
              </TableHeaderCell>
            ))}
          </TableRow>
        </TableHeader>
        <TableBody>
          {Array.from({ length: rowCount }).map((_, rowIdx) => (
            <TableRow key={rowIdx}>
              {columns.map((col, colIdx) => (
                <TableCell key={col.key} className={styles.cell}>
                  <Skeleton aria-label="Loading">
                    <SkeletonItem
                      style={{
                        width: colIdx === 0 ? '160px' : colIdx === columns.length - 1 ? '80px' : '120px',
                        height: '14px',
                      }}
                    />
                  </Skeleton>
                </TableCell>
              ))}
            </TableRow>
          ))}
        </TableBody>
      </Table>
    </div>
  );
}
