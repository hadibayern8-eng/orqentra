import { makeStyles, tokens } from '@fluentui/react-components';

/**
 * Styles shared by the connectors page and the adapter components it composes.
 *
 * Extracted when the Odoo action row moved behind the adapter registry: both files need the same
 * class set, and duplicating it would let the two drift until an adapter panel stopped matching
 * the page it renders inside.
 */
export const useConnectorStyles = makeStyles({
  toolbar: {
    display: 'flex',
    alignItems: 'center',
    justifyContent: 'space-between',
    marginBottom: '16px',
  },
  sectionTitle: {
    fontSize: '14px',
    fontWeight: '600',
    color: tokens.colorNeutralForeground1,
  },
  errorBanner: {
    display: 'flex',
    alignItems: 'center',
    gap: '10px',
    padding: '10px 14px',
    background: 'rgba(220, 38, 38, 0.08)',
    border: '1px solid rgba(220, 38, 38, 0.3)',
    borderRadius: '4px',
    marginBottom: '20px',
    color: '#991B1B',
    fontSize: '13px',
  },
  loadingContainer: {
    display: 'flex',
    flexDirection: 'column',
    alignItems: 'center',
    padding: '60px 0',
    gap: '12px',
  },
  muted: {
    color: tokens.colorNeutralForeground3,
    fontSize: '12px',
  },
  idCell: {
    fontFamily: 'monospace',
    fontSize: '11px',
    color: tokens.colorNeutralForeground3,
  },
  tableRow: {
    ':hover': { backgroundColor: tokens.colorNeutralBackground1Hover },
  },
  credCheck: {
    display: 'flex',
    alignItems: 'center',
    gap: '4px',
    fontSize: '12px',
  },
  actions: {
    display: 'flex',
    alignItems: 'center',
    gap: '6px',
    flexWrap: 'wrap',
  },
  actionFeedback: {
    marginTop: '12px',
    marginBottom: '4px',
  },
  // ── History summary cue + drawer ─────────────────────────────────────────
  historyCue: {
    display: 'flex',
    alignItems: 'center',
    gap: '6px',
    fontSize: '11px',
    color: tokens.colorNeutralForeground2,
    padding: '5px 8px',
    marginTop: '8px',
    border: `1px solid ${tokens.colorNeutralStroke2}`,
    borderRadius: '4px',
    cursor: 'pointer',
    background: tokens.colorNeutralBackground2,
    userSelect: 'none',
    ':hover': { background: tokens.colorNeutralBackground1Hover },
  },
  historyCueSep: {
    color: tokens.colorNeutralForeground4,
  },
  runDetailInline: {
    marginTop: '12px',
    paddingTop: '12px',
    borderTop: `1px solid ${tokens.colorNeutralStroke2}`,
  },
  historyRow: {
    display: 'grid',
    gridTemplateColumns: '80px 130px 65px 50px 60px 70px 60px 55px',
    alignItems: 'center',
    gap: '8px',
    fontSize: '11px',
    color: tokens.colorNeutralForeground3,
    padding: '5px 10px',
    borderBottom: `1px solid ${tokens.colorNeutralStroke2}`,
    cursor: 'pointer',
    ':hover': { background: tokens.colorNeutralBackground1Hover },
    ':last-child': { borderBottom: 'none' },
  },
  historyRowSelected: {
    background: tokens.colorBrandBackground2,
    ':hover': { background: tokens.colorBrandBackground2Hover },
  },
  historyHeaderRow: {
    display: 'grid',
    gridTemplateColumns: '80px 130px 65px 50px 60px 70px 60px 55px',
    gap: '8px',
    fontSize: '10px',
    fontWeight: '600',
    color: tokens.colorNeutralForeground3,
    padding: '4px 10px',
    background: tokens.colorNeutralBackground3,
    borderBottom: `1px solid ${tokens.colorNeutralStroke2}`,
    textTransform: 'uppercase',
    letterSpacing: '0.04em',
  },
  // ── Detail drawer fields ─────────────────────────────────────────────────
  detailGrid: {
    display: 'grid',
    gridTemplateColumns: '1fr 1fr',
    gap: '16px',
  },
  detailField: { marginBottom: '4px' },
  detailLabel: {
    fontSize: '11px',
    fontWeight: '600',
    color: tokens.colorNeutralForeground3,
    textTransform: 'uppercase',
    letterSpacing: '0.04em',
    marginBottom: '2px',
  },
  detailValue: {
    fontSize: '13px',
    color: tokens.colorNeutralForeground1,
    wordBreak: 'break-all',
  },
  detailValueMono: {
    fontSize: '11px',
    fontFamily: 'monospace',
    color: tokens.colorNeutralForeground2,
    wordBreak: 'break-all',
  },
  sectionHeading: {
    fontSize: '11px',
    fontWeight: '600',
    color: tokens.colorNeutralForeground2,
    textTransform: 'uppercase',
    letterSpacing: '0.06em',
    marginTop: '20px',
    marginBottom: '10px',
    paddingBottom: '5px',
    borderBottom: `1px solid ${tokens.colorNeutralStroke2}`,
  },
  summaryBanner: {
    padding: '10px 12px',
    borderRadius: '4px',
    fontSize: '12px',
    marginBottom: '16px',
  },
  backfillSection: {
    marginBottom: '16px',
  },
  backfillLabel: {
    fontSize: '11px',
    fontWeight: '600',
    color: tokens.colorNeutralForeground3,
    textTransform: 'uppercase',
    letterSpacing: '0.04em',
    marginBottom: '6px',
  },
  backfillResultRow: {
    display: 'grid',
    gridTemplateColumns: '140px 60px 60px 60px 60px 60px',
    gap: '8px',
    fontSize: '11px',
    color: tokens.colorNeutralForeground3,
    padding: '4px 0',
    borderBottom: `1px solid ${tokens.colorNeutralStroke2}`,
    ':last-child': { borderBottom: 'none' },
  },
  backfillResultHeader: {
    fontWeight: '600',
    color: tokens.colorNeutralForeground3,
    fontSize: '10px',
    textTransform: 'uppercase',
    letterSpacing: '0.04em',
    paddingBottom: '4px',
    borderBottom: `1px solid ${tokens.colorNeutralStroke2}`,
  },
});
