import { Injectable, Logger } from '@nestjs/common';
import {
  ClassificationRule,
  ClassificationResult,
  RuleMatchInput,
  EventCategory,
  PreliminarySeverity,
} from './classification-rule.interface';
import { DEFAULT_RULES } from './default-rules';

const UNCLASSIFIED_RESULT: ClassificationResult = {
  rule_id: 'system.unclassified',
  category: 'system' as EventCategory,
  subcategory: 'unclassified',
  preliminary_severity: 'info' as PreliminarySeverity,
  ai_tags: [],
};

@Injectable()
export class RuleEngineService {
  private readonly logger = new Logger(RuleEngineService.name);

  /**
   * Evaluates rules in order; returns the first match.
   * Returns the unclassified fallback when no rule matches.
   *
   * Production extension: loadRulesForOrg(organizationId) will merge
   * org-specific rules from PostgreSQL on top of DEFAULT_RULES.
   */
  evaluate(input: RuleMatchInput): ClassificationResult {
    const rules = this.loadRules();

    for (const rule of rules) {
      let matched = false;
      try {
        matched = rule.match(input);
      } catch (err) {
        this.logger.warn(
          JSON.stringify({
            msg: 'Rule match threw — skipping rule',
            rule_id: rule.id,
            error: (err as Error).message,
          }),
        );
        continue;
      }

      if (matched) {
        this.logger.log(
          JSON.stringify({
            msg: 'Rule matched',
            rule_id: rule.id,
            source_category: input.source_category,
            source_raw: input.source_raw,
          }),
        );
        return {
          rule_id: rule.id,
          category: rule.category,
          subcategory: rule.subcategory,
          preliminary_severity: rule.preliminary_severity,
          ai_tags: rule.ai_tags,
        };
      }
    }

    this.logger.log(
      JSON.stringify({
        msg: 'No rule matched — falling back to unclassified',
        source_category: input.source_category,
        source_raw: input.source_raw,
      }),
    );

    return { ...UNCLASSIFIED_RESULT };
  }

  private loadRules(): ClassificationRule[] {
    // Placeholder: returns default rules only.
    // Production: merge org-specific rules from PostgreSQL per organization_id.
    return DEFAULT_RULES;
  }
}
