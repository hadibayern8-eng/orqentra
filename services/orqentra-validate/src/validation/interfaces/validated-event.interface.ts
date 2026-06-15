import { RawEvent } from './raw-event.interface';

/**
 * A raw event that has passed schema validation and deduplication.
 * Adds is_late_arrival and validation_time.
 * Does NOT include category, subcategory, severity, or entities —
 * those are added by downstream normalization stages (orqentra-resolve → classify → enrich).
 */
export interface ValidatedEvent extends RawEvent {
  is_late_arrival: boolean;
  validation_time: string;
}
