import { ClassificationRule } from './classification-rule.interface';

// Safely reads _source_record_model from an Odoo event payload
function erpModel(payload: unknown): string | null {
  if (typeof payload !== 'object' || payload === null) return null;
  const v = (payload as Record<string, unknown>)['_source_record_model'];
  return typeof v === 'string' ? v : null;
}

// Safely reads _source_event_type from an Odoo event payload
function erpEventType(payload: unknown): string | null {
  if (typeof payload !== 'object' || payload === null) return null;
  const v = (payload as Record<string, unknown>)['_source_event_type'];
  return typeof v === 'string' ? v : null;
}

/**
 * Default rule set loaded at startup.
 * Rules are evaluated in order; first match wins.
 * Production: rules will be loaded from PostgreSQL per organization,
 * merging org-specific overrides on top of these defaults.
 */
export const DEFAULT_RULES: ClassificationRule[] = [
  // ── Security ───────────────────────────────────────────────────────────────
  {
    id: 'security.auth_failure.critical',
    match: ({ source_category, source_raw }) =>
      source_category === 'security' &&
      /brute.?force|account.?lockout|credential.?stuffing/i.test(source_raw),
    category: 'security',
    subcategory: 'auth_failure',
    preliminary_severity: 'critical',
    ai_tags: ['brute_force', 'account_compromise_risk'],
  },
  {
    id: 'security.intrusion.critical',
    match: ({ source_category, source_raw }) =>
      source_category === 'security' &&
      /intrusion|lateral.?movement|privilege.?escalation/i.test(source_raw),
    category: 'security',
    subcategory: 'intrusion',
    preliminary_severity: 'critical',
    ai_tags: ['active_threat', 'escalation_needed'],
  },
  {
    id: 'security.policy_breach.high',
    match: ({ source_category, source_raw }) =>
      source_category === 'security' &&
      /policy.?breach|unauthorized.?access|data.?exfil/i.test(source_raw),
    category: 'security',
    subcategory: 'policy_breach',
    preliminary_severity: 'high',
    ai_tags: ['policy_violation', 'compliance_risk'],
  },
  {
    id: 'security.anomaly.warning',
    match: ({ source_category }) => source_category === 'security',
    category: 'security',
    subcategory: 'anomaly',
    preliminary_severity: 'warning',
    ai_tags: ['security_anomaly'],
  },

  // ── Infrastructure ─────────────────────────────────────────────────────────
  {
    id: 'infrastructure.connectivity.critical',
    match: ({ source_category, source_raw }) =>
      source_category === 'infrastructure' &&
      /wan.?down|link.?down|core.?switch.?fail|gateway.?unreachable/i.test(source_raw),
    category: 'infrastructure',
    subcategory: 'connectivity',
    preliminary_severity: 'critical',
    ai_tags: ['network_outage', 'escalation_needed'],
  },
  {
    id: 'infrastructure.connectivity.high',
    match: ({ source_category, source_raw }) =>
      source_category === 'infrastructure' &&
      /packet.?loss|latency.?spike|wan.?degraded/i.test(source_raw),
    category: 'infrastructure',
    subcategory: 'connectivity',
    preliminary_severity: 'high',
    ai_tags: ['network_degradation'],
  },
  {
    id: 'infrastructure.availability.high',
    match: ({ source_category, source_raw }) =>
      source_category === 'infrastructure' &&
      /server.?down|service.?unavailable|host.?unreachable/i.test(source_raw),
    category: 'infrastructure',
    subcategory: 'availability',
    preliminary_severity: 'high',
    ai_tags: ['service_outage'],
  },
  {
    id: 'infrastructure.performance.warning',
    match: ({ source_category, source_raw }) =>
      source_category === 'infrastructure' &&
      /cpu.?high|memory.?pressure|disk.?full|threshold/i.test(source_raw),
    category: 'infrastructure',
    subcategory: 'performance',
    preliminary_severity: 'warning',
    ai_tags: ['resource_pressure'],
  },
  {
    id: 'infrastructure.other.info',
    match: ({ source_category }) => source_category === 'infrastructure',
    category: 'infrastructure',
    subcategory: 'availability',
    preliminary_severity: 'info',
    ai_tags: [],
  },

  // ── Industrial / Operational ───────────────────────────────────────────────
  {
    id: 'operational.equipment.critical',
    match: ({ source_category, source_raw }) =>
      source_category === 'industrial' &&
      /equipment.?failure|line.?stop|production.?halt|emergency.?stop/i.test(source_raw),
    category: 'operational',
    subcategory: 'equipment',
    preliminary_severity: 'critical',
    ai_tags: ['production_loss', 'escalation_needed'],
  },
  {
    id: 'operational.equipment_threshold.warning',
    match: ({ source_category, source_raw }) =>
      source_category === 'industrial' &&
      /sensor|threshold|vibration|temperature|pressure/i.test(source_raw),
    category: 'operational',
    subcategory: 'equipment_threshold',
    preliminary_severity: 'warning',
    ai_tags: ['maintenance_risk'],
  },
  {
    id: 'operational.production.info',
    match: ({ source_category }) => source_category === 'industrial',
    category: 'operational',
    subcategory: 'production',
    preliminary_severity: 'info',
    ai_tags: [],
  },

  // ── ERP / Odoo — severity overrides (evaluated before model-specific rules) ──
  {
    id: 'erp.invoice.overdue.warning',
    match: ({ source_category, payload }) =>
      source_category === 'erp' && erpEventType(payload) === 'invoice_overdue',
    category: 'finance',
    subcategory: 'invoice',
    preliminary_severity: 'warning',
    ai_tags: ['revenue_risk', 'invoice_overdue'],
  },
  {
    id: 'erp.activity.overdue.warning',
    match: ({ source_category, payload }) =>
      source_category === 'erp' && erpEventType(payload) === 'activity_overdue',
    category: 'productivity',
    subcategory: 'activity',
    preliminary_severity: 'warning',
    ai_tags: ['activity_overdue'],
  },
  {
    id: 'erp.sale_order.cancelled.warning',
    match: ({ source_category, payload }) =>
      source_category === 'erp' && erpEventType(payload) === 'sale_order_cancelled',
    category: 'commercial',
    subcategory: 'sales',
    preliminary_severity: 'warning',
    ai_tags: ['order_cancelled'],
  },
  {
    id: 'erp.financial.revenue.high',
    match: ({ source_category, source_raw }) =>
      source_category === 'erp' &&
      /sla.?breach|payment.?fail/i.test(source_raw),
    category: 'financial',
    subcategory: 'revenue',
    preliminary_severity: 'high',
    ai_tags: ['revenue_risk', 'sla_breach_risk'],
  },
  {
    id: 'erp.inventory.supply_chain.warning',
    match: ({ source_category, source_raw }) =>
      source_category === 'erp' &&
      /shipment.?delay|warehouse.?sync.?fail|stock.?out/i.test(source_raw),
    category: 'inventory',
    subcategory: 'picking',
    preliminary_severity: 'warning',
    ai_tags: ['supply_chain_risk'],
  },

  // ── ERP / Odoo — per-model classification ────────────────────────────────
  {
    id: 'erp.commercial.sales',
    match: ({ source_category, payload }) =>
      source_category === 'erp' && erpModel(payload) === 'sale.order',
    category: 'commercial',
    subcategory: 'sales',
    preliminary_severity: 'info',
    ai_tags: [],
  },
  {
    id: 'erp.commercial.sales_line',
    match: ({ source_category, payload }) =>
      source_category === 'erp' && erpModel(payload) === 'sale.order.line',
    category: 'commercial',
    subcategory: 'sales_line',
    preliminary_severity: 'info',
    ai_tags: [],
  },
  {
    id: 'erp.commercial.crm',
    match: ({ source_category, payload }) =>
      source_category === 'erp' && erpModel(payload) === 'crm.lead',
    category: 'commercial',
    subcategory: 'crm',
    preliminary_severity: 'info',
    ai_tags: [],
  },
  {
    id: 'erp.commercial.pos',
    match: ({ source_category, payload }) =>
      source_category === 'erp' && erpModel(payload) === 'pos.order',
    category: 'commercial',
    subcategory: 'pos',
    preliminary_severity: 'info',
    ai_tags: [],
  },
  {
    id: 'erp.commercial.pricing',
    match: ({ source_category, payload }) =>
      source_category === 'erp' &&
      (erpModel(payload) === 'product.pricelist' || erpModel(payload) === 'product.pricelist.item'),
    category: 'commercial',
    subcategory: 'pricing',
    preliminary_severity: 'info',
    ai_tags: [],
  },
  {
    id: 'erp.master_data.partner',
    match: ({ source_category, payload }) =>
      source_category === 'erp' && erpModel(payload) === 'res.partner',
    category: 'master_data',
    subcategory: 'partner',
    preliminary_severity: 'info',
    ai_tags: [],
  },
  {
    id: 'erp.master_data.product',
    match: ({ source_category, payload }) =>
      source_category === 'erp' &&
      (erpModel(payload) === 'product.template' || erpModel(payload) === 'product.product'),
    category: 'master_data',
    subcategory: 'product',
    preliminary_severity: 'info',
    ai_tags: [],
  },
  {
    id: 'erp.finance.invoice',
    match: ({ source_category, payload }) =>
      source_category === 'erp' && erpModel(payload) === 'account.move',
    category: 'finance',
    subcategory: 'invoice',
    preliminary_severity: 'info',
    ai_tags: [],
  },
  {
    id: 'erp.finance.payment',
    match: ({ source_category, payload }) =>
      source_category === 'erp' && erpModel(payload) === 'account.payment',
    category: 'finance',
    subcategory: 'payment',
    preliminary_severity: 'info',
    ai_tags: [],
  },
  {
    id: 'erp.finance.journal_line',
    match: ({ source_category, payload }) =>
      source_category === 'erp' && erpModel(payload) === 'account.move.line',
    category: 'finance',
    subcategory: 'journal_line',
    preliminary_severity: 'info',
    ai_tags: [],
  },
  {
    id: 'erp.productivity.activity',
    match: ({ source_category, payload }) =>
      source_category === 'erp' && erpModel(payload) === 'mail.activity',
    category: 'productivity',
    subcategory: 'activity',
    preliminary_severity: 'info',
    ai_tags: [],
  },
  {
    id: 'erp.inventory.picking',
    match: ({ source_category, payload }) =>
      source_category === 'erp' && erpModel(payload) === 'stock.picking',
    category: 'inventory',
    subcategory: 'picking',
    preliminary_severity: 'info',
    ai_tags: [],
  },
  {
    id: 'erp.inventory.stock_move',
    match: ({ source_category, payload }) =>
      source_category === 'erp' && erpModel(payload) === 'stock.move',
    category: 'inventory',
    subcategory: 'stock_move',
    preliminary_severity: 'info',
    ai_tags: [],
  },
  {
    id: 'erp.procurement.purchase',
    match: ({ source_category, payload }) =>
      source_category === 'erp' && erpModel(payload) === 'purchase.order',
    category: 'procurement',
    subcategory: 'purchase',
    preliminary_severity: 'info',
    ai_tags: [],
  },
  {
    id: 'erp.manufacturing.production',
    match: ({ source_category, payload }) =>
      source_category === 'erp' && erpModel(payload) === 'mrp.production',
    category: 'manufacturing',
    subcategory: 'production',
    preliminary_severity: 'info',
    ai_tags: [],
  },
  {
    id: 'erp.projects.task',
    match: ({ source_category, payload }) =>
      source_category === 'erp' && erpModel(payload) === 'project.task',
    category: 'projects',
    subcategory: 'task',
    preliminary_severity: 'info',
    ai_tags: [],
  },
  {
    id: 'erp.service.ticket',
    match: ({ source_category, payload }) =>
      source_category === 'erp' && erpModel(payload) === 'helpdesk.ticket',
    category: 'service',
    subcategory: 'ticket',
    preliminary_severity: 'info',
    ai_tags: [],
  },
  {
    id: 'erp.operational.logistics.info',
    match: ({ source_category }) => source_category === 'erp',
    category: 'operational',
    subcategory: 'logistics',
    preliminary_severity: 'info',
    ai_tags: [],
  },

  // ── Collaboration ──────────────────────────────────────────────────────────
  {
    id: 'communication.escalation.high',
    match: ({ source_category, source_raw }) =>
      source_category === 'collaboration' &&
      /escalat|urgent|p0|p1|sev.?1|critical.?ticket/i.test(source_raw),
    category: 'communication',
    subcategory: 'escalation',
    preliminary_severity: 'high',
    ai_tags: ['escalation_needed'],
  },
  {
    id: 'communication.collaboration.info',
    match: ({ source_category }) => source_category === 'collaboration',
    category: 'communication',
    subcategory: 'collaboration',
    preliminary_severity: 'info',
    ai_tags: [],
  },

  // ── System sync / recovery ─────────────────────────────────────────────────
  {
    id: 'system.recovery.resolved',
    match: ({ source_raw }) =>
      /recover|restored|resolved|back.?online|sync.?success/i.test(source_raw),
    category: 'system',
    subcategory: 'recovery',
    preliminary_severity: 'resolved',
    ai_tags: ['system_recovery'],
  },
  {
    id: 'system.sync_failure.warning',
    match: ({ source_raw }) =>
      /sync.?fail|timeout|connection.?refused|retrying/i.test(source_raw),
    category: 'system',
    subcategory: 'sync_failure',
    preliminary_severity: 'warning',
    ai_tags: [],
  },
];
