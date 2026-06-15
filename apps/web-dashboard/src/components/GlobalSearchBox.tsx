import { useRef, useEffect, useCallback } from 'react';
import { useNavigate } from 'react-router-dom';
import {
  makeStyles, tokens, Input, Text, Spinner, Badge,
} from '@fluentui/react-components';
import {
  SearchRegular,
  NavigationRegular,
} from '@fluentui/react-icons';
import { useGlobalSearch } from '@/hooks/useGlobalSearch';
import { SeverityBadge } from '@/components/SeverityBadge';
import { effectiveSeverity, effectiveSource, formatEventTime } from '@/utils/eventKpis';
import { ROUTES } from '@/app/routes';

const FUTURE_MODULES = ['Incidents', 'Entities', 'Connectors', 'Reports', 'Knowledge Base'];

const useStyles = makeStyles({
  container: {
    position: 'relative',
    flex: 1,
    minWidth: '200px',
  },
  input: {
    width: '100%',
  },
  dropdown: {
    position: 'absolute',
    top: 'calc(100% + 6px)',
    left: 0,
    minWidth: '500px',
    maxHeight: '520px',
    overflowY: 'auto',
    backgroundColor: tokens.colorNeutralBackground1,
    border: `1px solid ${tokens.colorNeutralStroke1}`,
    borderRadius: '6px',
    boxShadow: tokens.shadow16,
    zIndex: 1000,
    padding: '6px 0',
  },
  groupHeader: {
    padding: '8px 14px 4px',
    fontSize: '11px',
    fontWeight: '600',
    color: tokens.colorNeutralForeground3,
    textTransform: 'uppercase',
    letterSpacing: '0.06em',
  },
  resultBtn: {
    display: 'flex',
    alignItems: 'center',
    gap: '10px',
    width: '100%',
    padding: '7px 14px',
    background: 'none',
    border: 'none',
    cursor: 'pointer',
    textAlign: 'left',
    fontSize: '13px',
    color: tokens.colorNeutralForeground1,
    ':hover': { backgroundColor: tokens.colorNeutralBackground2 },
    ':focus-visible': {
      outline: `2px solid ${tokens.colorBrandStroke1}`,
      outlineOffset: '-2px',
    },
  },
  divider: {
    height: '1px',
    backgroundColor: tokens.colorNeutralStroke1,
    margin: '4px 0',
  },
  stateRow: {
    display: 'flex',
    alignItems: 'center',
    gap: '8px',
    padding: '8px 14px',
    fontSize: '13px',
    color: tokens.colorNeutralForeground3,
  },
  errorRow: {
    padding: '8px 14px',
    fontSize: '13px',
    color: '#991B1B',
  },
  eventInfo: {
    display: 'flex',
    flexDirection: 'column',
    gap: '2px',
    minWidth: 0,
    flex: 1,
  },
  eventSource: {
    fontSize: '13px',
    fontWeight: '500',
    color: tokens.colorNeutralForeground1,
    overflow: 'hidden',
    textOverflow: 'ellipsis',
    whiteSpace: 'nowrap',
  },
  eventMeta: {
    fontSize: '11px',
    color: tokens.colorNeutralForeground3,
    overflow: 'hidden',
    textOverflow: 'ellipsis',
    whiteSpace: 'nowrap',
  },
  comingSoonRow: {
    display: 'flex',
    alignItems: 'center',
    justifyContent: 'space-between',
    padding: '5px 14px',
    fontSize: '13px',
    color: tokens.colorNeutralForeground3,
  },
  footer: {
    borderTop: `1px solid ${tokens.colorNeutralStroke1}`,
    padding: '6px 14px 4px',
    fontSize: '11px',
    color: tokens.colorNeutralForeground3,
    fontStyle: 'italic',
  },
  emptyState: {
    padding: '20px 14px',
    fontSize: '13px',
    color: tokens.colorNeutralForeground3,
    textAlign: 'center',
  },
});

export function GlobalSearchBox() {
  const styles     = useStyles();
  const containerRef = useRef<HTMLDivElement>(null);
  const navigate   = useNavigate();

  const {
    query, setQuery, isOpen, close,
    navResults, eventResults, eventsLoading, eventsError,
  } = useGlobalSearch();

  // Close when the user clicks outside the search box + dropdown.
  useEffect(() => {
    function onMouseDown(e: MouseEvent) {
      if (containerRef.current && !containerRef.current.contains(e.target as Node)) {
        close();
      }
    }
    document.addEventListener('mousedown', onMouseDown);
    return () => document.removeEventListener('mousedown', onMouseDown);
  }, [close]);

  const handleKeyDown = useCallback((e: React.KeyboardEvent) => {
    if (e.key === 'Escape') close();
  }, [close]);

  const handleNavSelect = useCallback((path: string) => {
    navigate(path);
    close();
    setQuery('');
  }, [navigate, close, setQuery]);

  const handleEventSelect = useCallback((eventId: string) => {
    navigate(`${ROUTES.EVENTS}?event=${encodeURIComponent(eventId)}`);
    close();
    setQuery('');
  }, [navigate, close, setQuery]);

  const showEventsSection = query.trim().length >= 2;
  const showKeepTyping    = query.trim().length === 1 && navResults.length === 0;
  const hasNav            = navResults.length > 0;
  const hasEvents         = eventResults.length > 0;
  const noResultsAtAll    =
    showEventsSection && !eventsLoading && !eventsError && !hasNav && !hasEvents;

  return (
    <div ref={containerRef} className={styles.container} data-testid="global-search-box">
      <Input
        className={styles.input}
        contentBefore={<SearchRegular style={{ fontSize: 16 }} />}
        placeholder="Search events, incidents, entities…"
        size="small"
        value={query}
        onChange={(_, d) => setQuery(d.value)}
        onKeyDown={handleKeyDown}
        aria-label="Global search"
        aria-expanded={isOpen}
        aria-haspopup="listbox"
        input={{ 'data-testid': 'global-search-input' } as React.InputHTMLAttributes<HTMLInputElement>}
      />

      {isOpen && (
        <div
          className={styles.dropdown}
          role="listbox"
          aria-label="Search results"
          data-testid="global-search-dropdown"
        >
          {/* ── Navigation ─────────────────────────────────────────────── */}
          {hasNav && (
            <>
              <div className={styles.groupHeader}>Navigation</div>
              {navResults.map(item => (
                <button
                  key={item.path}
                  className={styles.resultBtn}
                  role="option"
                  aria-selected={false}
                  onClick={() => handleNavSelect(item.path)}
                >
                  <NavigationRegular style={{ fontSize: 15, color: tokens.colorNeutralForeground3, flexShrink: 0 }} />
                  <span>{item.label}</span>
                </button>
              ))}
            </>
          )}

          {/* ── Events ─────────────────────────────────────────────────── */}
          {showEventsSection && (
            <>
              {hasNav && <div className={styles.divider} />}
              <div className={styles.groupHeader}>Events</div>

              {eventsLoading && (
                <div className={styles.stateRow}>
                  <Spinner size="tiny" />
                  <Text size={200}>Searching events…</Text>
                </div>
              )}

              {eventsError && !eventsLoading && (
                <div className={styles.errorRow} role="alert">
                  Failed to search events: {eventsError}
                </div>
              )}

              {!eventsLoading && !eventsError && !hasEvents && (
                <div className={styles.stateRow}>No matching events found</div>
              )}

              {!eventsLoading && !eventsError && eventResults.map(ev => (
                <button
                  key={ev.event_id}
                  className={styles.resultBtn}
                  role="option"
                  aria-selected={false}
                  onClick={() => handleEventSelect(ev.event_id)}
                >
                  <SeverityBadge severity={effectiveSeverity(ev)} size="small" />
                  <div className={styles.eventInfo}>
                    <span className={styles.eventSource}>{effectiveSource(ev)}</span>
                    <span className={styles.eventMeta}>
                      {ev.source_system}
                      {ev.department ? ` · ${ev.department}` : ''}
                      {' · '}
                      {formatEventTime(ev.event_time || ev.ingestion_time)}
                    </span>
                  </div>
                </button>
              ))}
            </>
          )}

          {/* ── Keep-typing hint ───────────────────────────────────────── */}
          {showKeepTyping && (
            <div className={styles.stateRow}>Keep typing to search events…</div>
          )}

          {/* ── No results at all ──────────────────────────────────────── */}
          {noResultsAtAll && (
            <div className={styles.emptyState}>
              No results for &ldquo;{query}&rdquo;
            </div>
          )}

          {/* ── Future modules ─────────────────────────────────────────── */}
          <div className={styles.divider} />
          <div className={styles.groupHeader}>Coming Soon</div>
          {FUTURE_MODULES.map(name => (
            <div key={name} className={styles.comingSoonRow}>
              <span>{name}</span>
              <Badge size="small" appearance="ghost" color="informative">Soon</Badge>
            </div>
          ))}
        </div>
      )}
    </div>
  );
}
