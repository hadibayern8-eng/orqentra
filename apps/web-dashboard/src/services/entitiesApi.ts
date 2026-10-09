import { apiFetch, ApiError, messageForStatus } from '@/auth/apiClient';
import type {
  EntityDetail,
  EntityListFilters,
  EntityListItem,
  EntityPage,
  MergeProposal,
  ProposalApproved,
  ProposalRejected,
  ProposalStatus,
} from '@/types/entity';

/**
 * The entity-registry client (S13-7). EXACTLY the five S13-6 routes — there is no create, update, delete, manual-alias,
 * manual-merge, proposal-detail or graph method, because no such route exists.
 *
 *   GET  /v1/entities                           listEntities
 *   GET  /v1/entities/{ent_<uuid>}              getEntity
 *   GET  /v1/entities/proposals                 listEntityProposals
 *   POST /v1/entities/proposals/{id}/approve    approveEntityProposal   (bodiless)
 *   POST /v1/entities/proposals/{id}/reject     rejectEntityProposal    (bodiless)
 *
 * The tenant is never a parameter: it comes from the token, server-side. The cursor is opaque — passed back exactly as
 * received and never decoded, parsed or constructed here.
 */

/** Page size requested from both lists: the backend default (50), well inside its 1–100 bound. */
export const ENTITY_PAGE_SIZE = 50;

/** A failed entity request, carrying the backend's stable error code when the envelope supplied one. */
export class EntityApiError extends ApiError {
  constructor(
    message: string,
    status: number,
    readonly code: string | null,
  ) {
    super(message, status);
    this.name = 'EntityApiError';
  }
}

/** The 409 the backend returns for a decision on a proposal that is no longer pending (or lost a race). */
export const ENTITY_MERGE_CONFLICT = 'ENTITY_MERGE_CONFLICT';

/**
 * Reads ONLY the first error's code from a failed envelope. The message text is never surfaced: the UI shows its own
 * fixed copy, so no server-side detail can reach the screen.
 */
async function failure(res: Response): Promise<EntityApiError> {
  let code: string | null = null;
  try {
    const body = (await res.json()) as { errors?: Array<{ code?: unknown }> };
    const first = body?.errors?.[0]?.code;
    if (typeof first === 'string') code = first;
  } catch {
    // Not JSON (a proxy page, an empty body): the status alone decides.
  }
  return new EntityApiError(messageForStatus(res.status), res.status, code);
}

async function readData<T>(res: Response): Promise<T> {
  if (!res.ok) throw await failure(res);
  const json = (await res.json()) as { data: T };
  return json.data;
}

interface WirePage<T> {
  items: T[];
  next_cursor: string | null;
}

function toPage<T>(data: WirePage<T>): EntityPage<T> {
  return { items: data?.items ?? [], nextCursor: data?.next_cursor ?? null };
}

export function buildEntityListPath(filters: EntityListFilters, cursor?: string | null): string {
  const params = new URLSearchParams();
  if (filters.type) params.set('type', filters.type);
  if (filters.status) params.set('status', filters.status);
  const q = filters.q?.trim();
  if (q) params.set('q', q);
  params.set('limit', String(ENTITY_PAGE_SIZE));
  if (cursor) params.set('cursor', cursor);
  return `/v1/entities?${params.toString()}`;
}

export function buildProposalListPath(status: ProposalStatus, cursor?: string | null): string {
  const params = new URLSearchParams({ status, limit: String(ENTITY_PAGE_SIZE) });
  if (cursor) params.set('cursor', cursor);
  return `/v1/entities/proposals?${params.toString()}`;
}

export async function listEntities(
  filters: EntityListFilters,
  cursor?: string | null,
): Promise<EntityPage<EntityListItem>> {
  return toPage(await readData<WirePage<EntityListItem>>(await apiFetch(buildEntityListPath(filters, cursor))));
}

export async function getEntity(entityId: string): Promise<EntityDetail> {
  return readData<EntityDetail>(await apiFetch(`/v1/entities/${encodeURIComponent(entityId)}`));
}

export async function listEntityProposals(
  status: ProposalStatus,
  cursor?: string | null,
): Promise<EntityPage<MergeProposal>> {
  return toPage(await readData<WirePage<MergeProposal>>(await apiFetch(buildProposalListPath(status, cursor))));
}

/**
 * Approves a pending proposal: the SOURCE is merged into the TARGET, and the target survives. The request has no body
 * — there is nothing a caller may choose, least of all the survivor; the backend refuses a body with 400.
 */
export async function approveEntityProposal(proposalId: string): Promise<ProposalApproved> {
  return readData<ProposalApproved>(
    await apiFetch(`/v1/entities/proposals/${encodeURIComponent(proposalId)}/approve`, { method: 'POST' }),
  );
}

/** Rejects a pending proposal. Bodiless. Neither entity changes. */
export async function rejectEntityProposal(proposalId: string): Promise<ProposalRejected> {
  return readData<ProposalRejected>(
    await apiFetch(`/v1/entities/proposals/${encodeURIComponent(proposalId)}/reject`, { method: 'POST' }),
  );
}
