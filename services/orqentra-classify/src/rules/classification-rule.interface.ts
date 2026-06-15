export type EventCategory =
  | 'operational'
  | 'infrastructure'
  | 'communication'
  | 'workforce'
  | 'financial'
  | 'customer'
  | 'security'
  | 'system'
  | 'commercial'
  | 'master_data'
  | 'finance'
  | 'productivity'
  | 'inventory'
  | 'procurement'
  | 'manufacturing'
  | 'projects'
  | 'service';

export type PreliminarySeverity = 'critical' | 'high' | 'warning' | 'info' | 'resolved';

export interface RuleMatchInput {
  source_category: string;
  source_system: string;
  source_raw: string;
  payload: unknown;
}

export interface ClassificationResult {
  rule_id: string;
  category: EventCategory;
  subcategory: string;
  preliminary_severity: PreliminarySeverity;
  ai_tags: string[];
}

export interface ClassificationRule {
  id: string;
  match: (input: RuleMatchInput) => boolean;
  category: EventCategory;
  subcategory: string;
  preliminary_severity: PreliminarySeverity;
  ai_tags: string[];
}
