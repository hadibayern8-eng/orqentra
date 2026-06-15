import { Injectable, Logger } from '@nestjs/common';

export interface EventTypeContract {
  connector_id: string;
  organization_id: string;
  declared_event_types: string[]; // empty = accept all source_raw values
}

@Injectable()
export class EventTypeContractService {
  private readonly logger = new Logger(EventTypeContractService.name);

  /**
   * Check whether source_raw is declared in the connector's event type contract.
   *
   * Returns true  → event type is declared (proceed to classification).
   * Returns false → event type is undeclared (reject at this stage).
   *
   * Placeholder: always returns true until PostgreSQL connector_event_types
   * table is wired. Production query:
   *   SELECT declared_event_types FROM connector_contracts
   *   WHERE connector_id = $1 AND organization_id = $2
   */
  async isEventTypeDeclared(
    connectorId: string,
    organizationId: string,
    sourceRaw: string,
  ): Promise<boolean> {
    const contract = await this.lookupContract(connectorId, organizationId);

    if (!contract) {
      // Connector contract not found — treat as declared (validate already checked registration)
      this.logger.warn(
        JSON.stringify({
          msg: 'No event type contract found — permissive fallback applied',
          connector_id: connectorId,
          organization_id: organizationId,
          source_raw: sourceRaw,
        }),
      );
      return true;
    }

    // Empty declared_event_types means accept all
    if (contract.declared_event_types.length === 0) {
      return true;
    }

    return contract.declared_event_types.includes(sourceRaw);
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
