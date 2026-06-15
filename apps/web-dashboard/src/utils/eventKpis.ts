import type { OrqentraEvent } from '@/types/event';
import type { Severity } from '@/types/ui';

export function toSeverity(raw: string | null | undefined): Severity {
  switch ((raw ?? '').toLowerCase()) {
    case 'critical': return 'critical';
    case 'high':     return 'high';
    case 'warning':
    case 'warn':     return 'warning';
    case 'info':     return 'info';
    case 'resolved': return 'resolved';
    default:         return 'unclassified';
  }
}

export function effectiveSeverity(event: OrqentraEvent): Severity {
  return toSeverity(event.final_severity ?? event.preliminary_severity);
}

export function effectiveSource(event: OrqentraEvent): string {
  const displayTitle = event.payload?.['_display_title'];
  if (typeof displayTitle === 'string' && displayTitle) return displayTitle;
  return (event.source_raw ?? event.source_system) || '—';
}

export function parseEventTimeMs(raw: string | null | undefined): number {
  if (!raw) return 0;
  const normalized =
    raw.includes('T') || raw.endsWith('Z') ? raw : raw.replace(' ', 'T') + 'Z';
  return Date.parse(normalized) || 0;
}

export function formatEventTime(raw: string | null | undefined): string {
  if (!raw) return '—';
  const ms = parseEventTimeMs(raw);
  if (!ms) return raw;
  return new Date(ms).toLocaleString('en-US', {
    month: 'short', day: 'numeric', hour: '2-digit', minute: '2-digit', hour12: true,
  });
}

export interface EventKpis {
  total: number;
  last24h: number;
  bySeverity: Record<Severity, number>;
  openCount: number;
  sourceSystemsCount: number;
  departmentsCount: number;
  latestEventTime: string | null;
}

const CLOSED_STATUSES = new Set(['resolved', 'closed']);

export function computeKpis(events: OrqentraEvent[]): EventKpis {
  const now = Date.now();
  const ms24h = 24 * 60 * 60 * 1000;

  const bySeverity: Record<Severity, number> = {
    critical: 0, high: 0, warning: 0, info: 0, resolved: 0, unclassified: 0,
  };
  const sourceSystems = new Set<string>();
  const departments   = new Set<string>();
  let openCount = 0;
  let last24h   = 0;
  let latestMs  = 0;
  let latestEventTime: string | null = null;

  for (const ev of events) {
    bySeverity[effectiveSeverity(ev)]++;

    if (ev.source_system) sourceSystems.add(ev.source_system);
    if (ev.department)    departments.add(ev.department);

    if (!CLOSED_STATUSES.has(ev.entity_resolution_status ?? '')) openCount++;

    const rawTime = ev.event_time || ev.ingestion_time;
    const ms = parseEventTimeMs(rawTime);
    if (ms) {
      if (now - ms <= ms24h) last24h++;
      if (ms > latestMs) { latestMs = ms; latestEventTime = rawTime; }
    }
  }

  return {
    total: events.length,
    last24h,
    bySeverity,
    openCount,
    sourceSystemsCount: sourceSystems.size,
    departmentsCount:   departments.size,
    latestEventTime,
  };
}

export interface TopCount { label: string; count: number; }

export function topCounts(
  events: OrqentraEvent[],
  extract: (e: OrqentraEvent) => string | null | undefined,
  n = 5,
): TopCount[] {
  const counts = new Map<string, number>();
  for (const ev of events) {
    const key = extract(ev);
    if (key) counts.set(key, (counts.get(key) ?? 0) + 1);
  }
  return [...counts.entries()]
    .sort((a, b) => b[1] - a[1])
    .slice(0, n)
    .map(([label, count]) => ({ label, count }));
}
