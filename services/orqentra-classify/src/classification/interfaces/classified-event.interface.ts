import { ResolvedEvent } from './resolved-event.interface';
import { EventCategory, PreliminarySeverity } from '../../rules/classification-rule.interface';

/**
 * A resolved event that has passed classification.
 * Adds: category, subcategory, preliminary_severity, ai_tags,
 *       classification_time, classification_rule_id, classified_route.
 *
 * Does NOT include: anomaly_score, final_severity, severity_score,
 * downstream_entities — those are added by orqentra-enrich and orqentra-anomaly.
 */
export interface ClassifiedEvent extends ResolvedEvent {
  category: EventCategory;
  subcategory: string;
  preliminary_severity: PreliminarySeverity;
  ai_tags: string[];
  classification_time: string;
  classification_rule_id: string;
  classified_route: 'priority' | 'bulk';
}
