# orqentra-forecast

**Layer:** Intelligence  
**Language:** C# / .NET 8 (Quartz.NET scheduler)  
**Replicas:** 2–6

## Responsibility

Evaluates active forecast models every 15 minutes and fires probability alerts when configured thresholds are exceeded. Detects recurring patterns and predicts failures before they occur.

The forecast engine does not claim certainty. All predictions are probabilistic, explainable, and evidence-backed.

## Forecast Timeline

| Stage | Timeline | Accuracy |
|-------|----------|---------|
| Early weak signals | Day 30+ | Low-confidence leading indicators |
| Production-grade | Day 90+ | Target >75% confirmed accuracy |

## Evaluation Cycle

1. Quartz.NET fires every 15 minutes
2. For each active `forecast_model` in PostgreSQL, fetch antecedent signals from ClickHouse
3. Calculate probability from historical co-occurrence patterns
4. If probability exceeds model threshold, publish forecast alert to `orqentra.ai.forecasts.*`
5. `orqentra-notify` and `orqentra-realtime` consume and deliver to users

## Weekly Auto-Discovery

A weekly job scans ClickHouse for recurring incident patterns across all orgs and proposes new forecast models to admins for review. Proposed models must be explicitly approved before they fire alerts.

## Forecast Output Example

```json
{
  "forecast_id": "fcast_uuid",
  "organization_id": "org_abc123",
  "model_id": "fcast_production_risk_v2",
  "category": "operational",
  "title": "Production delay risk — Line 2",
  "probability": 0.74,
  "confidence": "high",
  "timeframe_days": 12,
  "evidence": [
    { "signal": "Supplier A delivery reliability -34%", "source": "ERP", "weight": "HIGH" },
    { "signal": "Inventory buffer 8 days (below 14-day threshold)", "source": "ERP", "weight": "HIGH" },
    { "signal": "Maintenance ticket #4421 unassigned 7 days", "source": "Jira", "weight": "MEDIUM" }
  ],
  "historical_matches": [
    { "date": "2025-03-15", "outcome": "production delay 10 days later", "confirmed": true }
  ],
  "recommended_actions": [
    "Assign maintenance ticket #4421 immediately",
    "Contact Supplier B for emergency inventory buffer",
    "Schedule Machine 3 inspection within 48 hours"
  ]
}
```

## Consumed Topics

- `orqentra.normalized.events.*` (for real-time signal monitoring)

## Published Topics

- `orqentra.ai.forecasts.*`

## Primary Dependencies

- Kafka
- ClickHouse (antecedent signal queries, historical co-occurrence)
- PostgreSQL (`forecast_models` table)
- Redis (active forecast index per entity — read by `orqentra-classify` for routing decisions)

## Status

Structure placeholder. Implementation begins at Build Step 19 per `/docs/02_BUILD_ORDER.md`.
