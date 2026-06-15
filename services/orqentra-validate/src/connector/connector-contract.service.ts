import { Injectable } from '@nestjs/common';

export interface ConnectorContract {
  connector_id: string;
  organization_id: string;
  /**
   * Source systems this connector is allowed to report events from.
   * Empty array = accept all source systems (no restriction).
   */
  allowed_source_systems: string[];
}

@Injectable()
export class ConnectorContractService {
  /**
   * Look up the registered contract for a connector.
   *
   * Returns null when the connector is unknown — the caller must reject the event
   * with CONNECTOR_UNKNOWN_EVENT_TYPE.
   *
   * Placeholder: in production this queries the PostgreSQL connectors table
   * (with a Redis cache layer) to fetch the connector's registered event type contract.
   * For now, any non-empty connector_id + organization_id pair is accepted,
   * with an empty allowed_source_systems list (accept all source systems).
   */
  async lookup(
    connectorId: string,
    organizationId: string,
  ): Promise<ConnectorContract | null> {
    if (!connectorId || !organizationId) {
      return null;
    }

    // Placeholder: PostgreSQL query goes here.
    return {
      connector_id: connectorId,
      organization_id: organizationId,
      allowed_source_systems: [],
    };
  }
}
