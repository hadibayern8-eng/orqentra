import { ValidatedEvent } from './validated-event.interface';
import { ResolvedEntity } from './resolved-entity.interface';
import { RoutingConfig } from '../../routing/routing-config.service';

export type EntityResolutionStatus = 'resolved' | 'unresolved' | 'new';

/**
 * A validated event that has passed entity resolution.
 * Adds: entities[], entity_resolution_status, routing_config, resolution_time.
 * Does NOT include category, subcategory, severity, or AI tags —
 * those are added by downstream stages (orqentra-classify → enrich).
 */
export interface ResolvedEvent extends ValidatedEvent {
  entities: ResolvedEntity[];
  entity_resolution_status: EntityResolutionStatus;
  routing_config: RoutingConfig;
  resolution_time: string;
}
