import { Injectable, Logger } from '@nestjs/common';
import { ClassifiedEvent } from '../interfaces/classified-event.interface';

/**
 * Placeholder for graph traversal.
 * In production this will query PostgreSQL+AGE or Neo4j to walk the
 * dependency graph from each entity in the event and return all
 * downstream canonical entity IDs that would be affected.
 *
 * Called only for priority-lane events (classified_route = "priority").
 * Bulk-lane events skip graph traversal entirely and receive downstream_entities: [].
 */
@Injectable()
export class GraphTraversalService {
  private readonly logger = new Logger(GraphTraversalService.name);

  async getDownstreamEntities(event: ClassifiedEvent): Promise<string[]> {
    this.logger.log(
      JSON.stringify({
        msg: 'Graph traversal placeholder — returning empty downstream entities',
        event_id: event.event_id,
        organization_id: event.organization_id,
        entity_count: event.entities.length,
      }),
    );

    // TODO: implement AGE / Neo4j traversal
    // Walk from each entity in event.entities (role: 'causal' | 'affected')
    // through the dependency graph to find all downstream canonical entity IDs.
    return [];
  }
}
