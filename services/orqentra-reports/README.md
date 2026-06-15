# orqentra-reports

**Layer:** Delivery  
**Language:** TypeScript / NestJS  
**Replicas:** 2–6

## Responsibility

Generates structured incident reports and PDF exports automatically after every significant incident. No human authoring required.

## Report Types

| Type | Trigger |
|------|---------|
| Incident Report | Auto-generated when an RCA is completed |
| Executive Weekly | Scheduled — weekly summary of org health, top incidents, forecast accuracy |
| Forecast Summary | On-demand or scheduled — active forecasts with evidence chains |
| SLA Compliance | Monthly — SLA breach count, MTTD/MTTR trends |
| Audit Export | On-demand — date-range audit log in CSV or JSON |
| GDPR Deletion Confirmation | On GDPR deletion workflow completion |

## PDF Generation

Uses Puppeteer (headless Chromium) to render structured report HTML into PDF. PDFs are uploaded to S3 and pre-signed URLs are returned (24-hour expiry). URLs are stored in `incident_reports` PostgreSQL table.

## Auto-Generated Incident Report Contents

- Incident title, date, duration, revenue impact, SLA breach flag
- Full event timeline (chronological, all source systems)
- Root cause (from `orqentra-correlate` RCA)
- Contributing factors
- Historical pattern matches
- Recommendations (priority-ordered)
- Recurrence forecast probability (if applicable)

## Consumed Topics

- `orqentra.ai.correlations.*` (RCA completion trigger)

## Primary Dependencies

- Kafka
- PostgreSQL (`incident_reports` table)
- ClickHouse (event history for report content)
- S3 (PDF storage)
- Puppeteer / headless Chromium

## Status

Structure placeholder. Implementation begins at Build Step 22 per `/docs/02_BUILD_ORDER.md`.
