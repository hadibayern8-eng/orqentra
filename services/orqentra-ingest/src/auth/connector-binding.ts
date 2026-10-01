import { CANONICAL_ORGANIZATION_ID } from './service-token.contract';
import type { VerifiedServicePrincipal } from './service-token-verifier';

/**
 * WHY a binding was refused — a CLOSED internal classification (Item 12, S3b).
 *
 * Like ServiceTokenRejection it is not an HTTP status and not a client contract: the public mapping
 * belongs to the mounted boundary (binding-refusal.ts, S5a). It never carries a request value, a persisted value,
 * an organization id or database text.
 */
export const ConnectorBindingRejection = {
  /** The principal handed in is not a canonical S3a principal. A programming error, never input. */
  InvalidPrincipal: 'invalid_principal',
  /** The request's organization_id is not EXACTLY the token's organization. */
  OrganizationMismatch: 'organization_mismatch',
  /** connector_id is not canonical lowercase PostgreSQL UUID text. */
  MalformedConnectorId: 'malformed_connector_id',
  /** source_system is not a non-empty string. */
  MalformedSourceSystem: 'malformed_source_system',
  /**
   * No such connector IN THE AUTHENTICATED ORGANIZATION. A connector that exists in another
   * organization produces exactly this — the lookup runs under that organization's RLS context, so
   * a foreign row is never visible to be told apart from an absent one.
   */
  ConnectorNotFound: 'connector_not_found',
  ConnectorDisabled: 'connector_disabled',
  /** The request's source_system is not exactly the persisted one. */
  SourceSystemMismatch: 'source_system_mismatch',
  /** The lookup could not be completed. Never a success, never a guess. */
  Unavailable: 'unavailable',
} as const;

export type ConnectorBindingRejection =
  (typeof ConnectorBindingRejection)[keyof typeof ConnectorBindingRejection];

/**
 * The three identity values the EXISTING ingest request already carries (IngestEventDto). Typed
 * `unknown` on purpose: the binder re-checks each one rather than trusting an upstream validator.
 */
export interface ConnectorBindingRequest {
  readonly organizationId: unknown;
  readonly connectorId: unknown;
  readonly sourceSystem: unknown;
}

/** What a successful binding establishes. Every value is authenticated or persisted truth. */
export interface ConnectorBinding {
  /** The TOKEN's organization — the only tenant authority. */
  readonly organizationId: string;
  readonly connectorId: string;
  /** The PERSISTED source_system (equal to the request's, which is why the binding succeeded). */
  readonly sourceSystem: string;
  /**
   * RUNTIME EVENT-TYPE H1c-F4 — the connector's CURRENT V042 fence generation, read in the SAME statement that
   * proved this binding, as a canonical decimal string (never a JavaScript number). The events controller compares
   * the request fence with it; nothing else reads it.
   */
  readonly eventTypeFenceGeneration: string;
}

export type ConnectorBindingResult =
  | { readonly ok: true; readonly binding: ConnectorBinding }
  | { readonly ok: false; readonly rejection: ConnectorBindingRejection };

/** The persisted facts the binder decides on, read under the authenticated tenant's RLS context. */
export interface BoundConnectorRow {
  readonly enabled: boolean;
  readonly sourceSystem: string;
  /** H1c-F4: canonical decimal text of `connectors.event_type_fence_generation`, from the same row read. */
  readonly eventTypeFenceGeneration: string;
}

/**
 * Reads ONE connector under the given organization's RLS context, or returns null when that
 * organization has no such connector. Throws when the lookup cannot be completed.
 */
export interface ConnectorBindingLookup {
  findConnector(organizationId: string, connectorId: string): Promise<BoundConnectorRow | null>;
}

/**
 * Binds an authenticated service principal to ONE connector of its own organization (Item 12, S3b).
 *
 * <h3>MOUNTED (S5a)</h3>
 * <p>
 * IngestAuthModule constructs exactly one instance over PgConnectorBindingLookup, and the
 * POST /v1/events handler calls it after ServiceTokenGuard has verified the S3a principal and before
 * anything is published to Kafka. ingest-auth-mounted.spec.ts pins that order.
 * </p>
 *
 * <h3>The order is the security property</h3>
 * <ol>
 *   <li>Every check that needs no database runs first — including the organization EQUALITY
 *       check — so a request naming another organization, a malformed connector id or a missing
 *       source system never borrows a connection, let alone runs a query.</li>
 *   <li>The request's organization_id is NEVER authority. It is compared, exactly and ordinally,
 *       with the token's organization, and then discarded; the lookup is keyed ONLY on the token's
 *       organization.</li>
 *   <li>Persisted state decides existence, enabled and source_system. The request's source_system
 *       is only a value that must equal the persisted one.</li>
 * </ol>
 *
 * <p>Never throws, never logs. A lookup failure is {@link ConnectorBindingRejection.Unavailable}.</p>
 */
export class ConnectorBinder {
  constructor(private readonly lookup: ConnectorBindingLookup) {}

  async bind(
    principal: VerifiedServicePrincipal,
    request: ConnectorBindingRequest,
  ): Promise<ConnectorBindingResult> {
    const authority = principal?.organizationId;
    if (typeof authority !== 'string' || !CANONICAL_ORGANIZATION_ID.test(authority)) {
      return reject(ConnectorBindingRejection.InvalidPrincipal);
    }

    // ── Everything below this line up to the lookup needs NO database ─────────────────────────
    if (request.organizationId !== authority) {
      return reject(ConnectorBindingRejection.OrganizationMismatch);
    }
    const { connectorId, sourceSystem } = request;
    if (typeof connectorId !== 'string' || !CANONICAL_ORGANIZATION_ID.test(connectorId)) {
      return reject(ConnectorBindingRejection.MalformedConnectorId);
    }
    if (typeof sourceSystem !== 'string' || sourceSystem.length === 0) {
      return reject(ConnectorBindingRejection.MalformedSourceSystem);
    }

    // ── Persisted truth, read under the AUTHENTICATED organization only ───────────────────────
    let row: BoundConnectorRow | null;
    try {
      row = await this.lookup.findConnector(authority, connectorId);
    } catch {
      return reject(ConnectorBindingRejection.Unavailable);
    }

    if (row === null) {
      return reject(ConnectorBindingRejection.ConnectorNotFound);
    }
    if (row.enabled !== true) {
      return reject(ConnectorBindingRejection.ConnectorDisabled);
    }
    if (row.sourceSystem !== sourceSystem) {
      return reject(ConnectorBindingRejection.SourceSystemMismatch);
    }

    return {
      ok: true,
      binding: Object.freeze({
        organizationId: authority,
        connectorId,
        sourceSystem: row.sourceSystem,
        eventTypeFenceGeneration: row.eventTypeFenceGeneration,
      }),
    };
  }
}

function reject(rejection: ConnectorBindingRejection): ConnectorBindingResult {
  return { ok: false, rejection };
}
