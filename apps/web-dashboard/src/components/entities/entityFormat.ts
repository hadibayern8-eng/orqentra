/**
 * Presentation helpers for the Entities page (S13-7). Pure formatting of server-provided values — no matching, no
 * scoring, no decision logic. The browser never computes a similarity, a threshold outcome or a merge survivor.
 */

/**
 * The FROZEN proposal-review band (`docs/03_BACKEND_RULES.md`, the master text): a match scoring 0.75–0.92 becomes a
 * proposal; auto-link needs > 0.92 from a different source. Shown only as an explanation beside the server's score —
 * it never decides anything here.
 */
export const REVIEW_BAND_LOW = 0.75;
export const REVIEW_BAND_HIGH = 0.92;

export function titleCase(value: string): string {
  return value.replace(/[-_]+/g, ' ').replace(/(^|\s)\w/g, c => c.toUpperCase());
}

export function entityTypeLabel(type: string): string {
  return titleCase(type);
}

export function sourceSystemLabel(sourceSystem: string): string {
  return titleCase(sourceSystem);
}

export function formatDateTime(iso: string | null | undefined): string {
  if (!iso) return '—';
  const d = new Date(iso);
  if (Number.isNaN(d.getTime())) return iso;
  return d.toLocaleString(undefined, { year: 'numeric', month: 'short', day: 'numeric', hour: '2-digit', minute: '2-digit' });
}

export function formatScore(score: number): string {
  return Number.isFinite(score) ? score.toFixed(2) : '—';
}

export function reviewBandText(): string {
  return `review band ${formatScore(REVIEW_BAND_LOW)}–${formatScore(REVIEW_BAND_HIGH)}`;
}

export function linkMethodLabel(method: string): string {
  switch (method) {
    case 'created': return 'Created';
    case 'auto_linked': return 'Auto-linked';
    default: return titleCase(method);
  }
}

export function originLabel(origin: string): string {
  switch (origin) {
    case 'canonical_birth': return 'Proposed when the entity was first seen';
    case 'evidence_change': return 'Re-proposed after a source-name change';
    default: return titleCase(origin);
  }
}

/** Product copy for a superseded proposal. Never names an internal role or transition. */
export function supersededReasonLabel(reason: string | null): string {
  switch (reason) {
    case 'evidence_changed': return 'Replaced — source details changed';
    case 'entity_merged': return 'Closed — one entity was merged elsewhere';
    default: return 'No longer current';
  }
}

export function shortId(id: string): string {
  return id.length > 8 ? `${id.slice(0, 8)}…` : id;
}
