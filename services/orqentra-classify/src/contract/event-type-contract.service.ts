import { Injectable, Logger } from '@nestjs/common';

export interface EventTypeContract {
  connector_id: string;
  organization_id: string;
  declared_event_types: string[]; // empty = accept all event types (current permissive behaviour)
}

@Injectable()
export class EventTypeContractService {
  private readonly logger = new Logger(EventTypeContractService.name);

  /**
   * Check whether an event's SOURCE EVENT TYPE is declared in the connector's event type contract.
   *
   * `eventType` is the canonical carrier `payload._source_event_type` (see readSourceEventType), or null
   * when the event carries none. It is never `source_raw`, which is a record reference, not a type.
   * Matching is exact and ordinal: no trimming, no case folding, no normalization.
   *
   * Returns true  → event type is declared (proceed to classification).
   * Returns false → event type is undeclared (reject at this stage).
   *
   * Placeholder: the lookup always returns null, so this always returns true until PostgreSQL
   * connector declarations are wired. Global rejection of undeclared types is separate, later work.
   * Production query:
   *   SELECT declared_event_types FROM connector_contracts
   *   WHERE connector_id = $1 AND organization_id = $2
   */
  async isEventTypeDeclared(
    connectorId: string,
    organizationId: string,
    eventType: string | null,
  ): Promise<boolean> {
    const contract = await this.lookupContract(connectorId, organizationId);

    if (!contract) {
      // Connector contract not found — treat as declared (validate already checked registration)
      this.logger.warn(
        JSON.stringify({
          msg: 'No event type contract found — permissive fallback applied',
          connector_id: connectorId,
          organization_id: organizationId,
          event_type: eventType,
        }),
      );
      return true;
    }

    // Empty declared_event_types means accept all
    if (contract.declared_event_types.length === 0) {
      return true;
    }

    // An event that carries no type cannot match a declaration.
    if (eventType === null) {
      return false;
    }

    return contract.declared_event_types.includes(eventType);
  }

  // eslint-disable-next-line @typescript-eslint/no-unused-vars
  private async lookupContract(
    _connectorId: string,
    _organizationId: string,
  ): Promise<EventTypeContract | null> {
    // Placeholder: returns null (permissive) until PostgreSQL is wired.
    return null;
  }
}
