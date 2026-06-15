export type EntityRole = 'causal' | 'affected' | 'notified';
export type EntityResolutionMethod = 'exact' | 'fuzzy' | 'proposed';

export interface ResolvedEntity {
  canonical_id: string;
  type: string;
  name: string;
  role: EntityRole;
  resolution_method: EntityResolutionMethod;
  similarity?: number;
}
