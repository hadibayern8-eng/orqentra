# orqentra-notify

**Layer:** Delivery  
**Language:** TypeScript / NestJS  
**Replicas:** 2–10

## Responsibility

Evaluates alert rules against incoming events and delivers AI-enriched notifications via all supported channels. Manages escalation chains — re-alerts additional channels if an event remains unacknowledged.

## Notification Philosophy

Orqentra does not send raw technical alerts. Every notification is AI-enriched with business context before delivery.

| | |
|--|--|
| **Raw alert** | `ALERT: Server CPU 94% — Host: prod-db-01` |
| **Orqentra notification** | Production database under severe load. Current processing time 11.8 min (180% above baseline). 3 customer orders at risk of SLA breach in 14 minutes. ERP sync degrading. Recommended: review DB query load immediately. Tap to assign. |

## Delivery Channels

| Channel | Notes |
|---------|-------|
| `email` | HTML with AI context via AWS SES |
| `slack` | Rich Slack message (Block Kit) |
| `sms` | Plain text, 160 chars via Twilio |
| `phone_call` | Enterprise only via Twilio |
| `webhook` | Full event JSON payload |
| `teams` | Adaptive Card |
| `mobile_push` | All registered devices via FCM |
| `pagerduty` | Enterprise only |

## Escalation Chains

When an event is not acknowledged within the configured delay window, `orqentra-notify` fires to the next channel in the escalation chain. Escalation continues until acknowledged or all channels exhausted.

## Consumed Topics

- `orqentra.ai.anomalies.*`
- `orqentra.ai.correlations.*`
- `orqentra.ai.forecasts.*`

## Published Topics

- `orqentra.notifications.dispatch`

## Primary Dependencies

- Kafka
- PostgreSQL (`alert_rules`, notification delivery log)
- Redis (acknowledgment state, escalation timers)
- AWS SES (email)
- Twilio (SMS, phone)
- FCM (mobile push)

## Status

Structure placeholder. Implementation begins at Build Step 21 per `/docs/02_BUILD_ORDER.md`.
