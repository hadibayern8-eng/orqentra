# Orqentra — Organizational Intelligence Platform
> Master Documentation · v2.0 Enterprise Draft

**Every system. Every signal. One intelligence.**

> **Technology Stack Summary:** Orqentra is a polyglot microservices platform. Event streaming and AI pipeline services are built in **TypeScript / Node.js 20 + NestJS**. Compute-intensive analytics services and the REST API server are built in **C# / .NET 8**. The Native Agent deployed inside client networks is a **Go 1.22** static binary. All services communicate via Kafka message contracts — the language split is invisible at every integration boundary.

---

## Table of Contents

1. [Executive Summary](#1-executive-summary)
2. [Platform Architecture](#2-platform-architecture)
3. [Data Sources & Integrations](#3-data-sources--integrations)
4. [Universal Event Schema](#4-universal-event-schema)
5. [AI Intelligence Layer](#5-ai-intelligence-layer)
6. [Business Flow — End to End](#6-business-flow--end-to-end)
7. [User Roles & Journeys](#7-user-roles--journeys)
8. [Live Dashboard & Executive Console](#8-live-dashboard--executive-console)
9. [Mobile Intelligence App](#9-mobile-intelligence-app)
10. [Organizational Memory & Knowledge Base](#10-organizational-memory--knowledge-base)
11. [Microservices Architecture](#11-microservices-architecture)
12. [Database Architecture](#12-database-architecture)
13. [API Architecture](#13-api-architecture)
14. [Security & Compliance](#14-security--compliance)
15. [Tenant Lifecycle](#15-tenant-lifecycle)
16. [Go-To-Market Strategy](#16-go-to-market-strategy)
17. [Competitive Advantage](#17-competitive-advantage)
18. [Key Business Metrics](#18-key-business-metrics)
19. [Enterprise Build Execution Plan](#19-enterprise-build-execution-plan)
20. [UX/UI and Product Experience Direction](#20-uxui-and-product-experience-direction)

---

## 1. Executive Summary

Orqentra is a next-generation AI-powered Organizational Intelligence Platform that acts as the nervous system of a company. Unlike traditional monitoring, ERP, or analytics tools, Orqentra connects every system an organization runs — business, industrial, and IT infrastructure — normalizes all data into a universal event format, and applies AI reasoning to detect problems, diagnose root causes, forecast risks, and advise leadership in real time.

The platform does not replace existing systems. It connects to them, learns from them, and builds an intelligence layer on top that no single system — or team of humans — could replicate.

### Core Value Proposition

| | |
|---|---|
| **Problem** | When something breaks in an organization, the root cause is almost never visible inside a single system. It is spread across ERP, SCADA, network infrastructure, Slack, email, and Jira simultaneously. Diagnosing it takes days of manual investigation across multiple teams. |
| **Solution** | Orqentra connects all systems, normalizes every signal into a universal event, and uses AI to trace the full causal chain across all layers in minutes — then forecasts what will happen next and recommends corrective action. |

### The Three Pillars

| Pillar | What It Does |
|--------|-------------|
| **Detect** | Root cause analysis across all systems — cross-system correlation in seconds |
| **Forecast** | Predict failures before they happen — days before incidents occur |
| **Advise** | AI-driven operational intelligence — natural language queries and auto-reports |

### Platform Identity

| Dimension | Description |
|-----------|-------------|
| What it is | An AI Operating System for organizational intelligence |
| What it is NOT | ERP, CRM, HR software, BI dashboard, or AI chatbot |
| Core philosophy | Connect everything. Normalize everything. Understand everything. |
| Primary output | Root cause diagnosis, risk forecasting, and operational intelligence |
| Deployment | Cloud SaaS, multi-tenant, globally available |

### Concrete Example — Production Shutdown

Without Orqentra, finding the cause of an incident takes hours. With Orqentra, it takes 4 seconds:

```
What the SCADA team sees:   "SCADA lost connectivity to PLCs on Lines 2 and 3"
What the IT team sees:      "WAN1 packet loss — ISP routing issue"
What the ERP team sees:     "Warehouse sync failed — 3 customer orders delayed"
What management sees:       "Production is down. Why? Who is responsible?"

What Orqentra reconstructs in 4 seconds:
  09:14  ISP routing failure → WAN1 packet loss 40%
  09:15  Core switch spanning tree reconfiguration
  09:15  SCADA lost PLC connectivity → Lines 2 and 3 stopped
  09:18  ERP warehouse sync failed
  09:22  3 customer orders missed SLA

Root cause:   ISP-side routing failure on primary WAN
Contributing: No automatic WAN failover configured (known gap since March 2025)
Cost:         $47,000 estimated operational impact
```

---

## 2. Platform Architecture

Orqentra is built on a layered architecture where every layer depends on the one below it.

### High-Level Data Flow

```
┌─────────────────────────────────────────────────────────┐
│                      DATA SOURCES                       │
│     ERP │ Email │ Meetings │ Jira │ Slack │ SCADA │ IT  │
└──────────────────────┬──────────────────────────────────┘
                       │
┌──────────────────────▼──────────────────────────────────┐
│            INGESTION & CONNECTOR LAYER                  │
│     Native agents + API connectors + Wazuh integration  │
└──────────────────────┬──────────────────────────────────┘
                       │
┌──────────────────────▼──────────────────────────────────┐
│                NORMALIZATION ENGINE                     │
│          All raw data → Universal Event Schema          │
└──────────────────────┬──────────────────────────────────┘
                       │
┌──────────────────────▼──────────────────────────────────┐
│                IMMUTABLE EVENT STORE                    │
│     Time-series │ Graph DB │ Vector DB │ Analytics      │
└────────────────┬───────────────────┬────────────────────┘
                 │                   │
  ┌──────────────▼──────┐  ┌────────▼────────────────────┐
  │   AI INTELLIGENCE   │  │       LIVE DASHBOARD        │
  │ Root Cause│Forecast │  │  Real-time pulse + alerts   │
  │ Anomaly │Simulation │  │  Correlation surface        │
  └──────────────┬──────┘  └─────────────────────────────┘
                 │
  ┌──────────────▼──────────────────────────────────────┐
  │          EXECUTIVE INTELLIGENCE CONSOLE             │
  │     Conversational AI │ Reports │ Mobile App        │
  └─────────────────────────────────────────────────────┘
```

### Five-Layer Microservices Architecture

```
┌───────────────────────────────────────────────────────────────────┐
│  INGESTION LAYER                                                  │
│  orqentra-gateway · orqentra-iam · orqentra-ingest                │
│  "Accept, authenticate, and queue all incoming signals"           │
└──────────────────────────────┬────────────────────────────────────┘
                               │ Kafka: raw.events
┌──────────────────────────────▼────────────────────────────────────┐
│  NORMALIZATION PIPELINE (4 single-purpose stages)                 │
│  orqentra-validate · orqentra-resolve · orqentra-classify         │
│  orqentra-enrich                                                  │
│  "Validate, deduplicate, resolve entities, classify, enrich"      │
└──────────────────────────────┬────────────────────────────────────┘
                               │ Kafka: normalized.events
┌──────────────────────────────▼────────────────────────────────────┐
│  PROCESSING LAYER                                                 │
│  orqentra-store · orqentra-graph · orqentra-vector                │
│  orqentra-anomaly                                                 │
│  "Score, embed, store, and build graph from every event"          │
└──────────────────────────────┬────────────────────────────────────┘
                               │ Kafka
┌──────────────────────────────▼────────────────────────────────────┐
│  INTELLIGENCE LAYER                                               │
│  orqentra-correlate · orqentra-forecast                           │
│  "Reason across events — root cause, forecast, knowledge"         │
└──────────────────────────────┬────────────────────────────────────┘
                               │ Kafka + Redis
┌──────────────────────────────▼────────────────────────────────────┐
│  DELIVERY LAYER                                                   │
│  orqentra-api · orqentra-realtime · orqentra-notify               │
│  orqentra-reports · orqentra-provision                            │
│  "Surface intelligence to every client and stakeholder"           │
└───────────────────────────────────────────────────────────────────┘
```

### Architecture Layer Breakdown

| Layer | Purpose | What Breaks Without It |
|-------|---------|----------------------|
| Ingestion | Accept, authenticate, and queue all incoming signals | No data enters the platform |

> **INGESTION AUTHENTICATION IS DELIVERED (Item 12, closed; live in real development since the S5
> cutover, 2026-09-29).** `POST /v1/events` on `orqentra-ingest` requires an IAM organization-scoped
> service token: connector → `orqentra-api` raw-event dispatcher → IAM `POST /v1/auth/service-token`
> (cached per organization) → `Authorization: Bearer` → ingest verifies the token (RS256, exact issuer,
> audience, `token_use`, scope) → the body `organization_id` must equal the token's organization (the
> token is the only tenant authority) → the connector is bound (exists in that organization, enabled,
> exact `source_system`) under PostgreSQL RLS as the read-only `orqentra_ingest` role → Kafka
> publication. Anonymous requests are refused `401`; binding refusals are `403`. No auth-bypass mode
> exists. Security rules: `docs/08_SECURITY_RULES.md`; contract: `docs/05_API_SPEC.md`; Item 12
> closeout: `docs/06_CONNECTOR_FRAMEWORK.md`.
| Normalization | Validate, deduplicate, resolve entities, classify, enrich | AI cannot correlate across systems — events are raw noise |
| Processing | Score anomalies, embed, store, build dependency graph | No baseline intelligence, no semantic search, no persistent record |
| Intelligence | Root cause analysis, forecasting, knowledge reasoning | Platform detects events but cannot explain or predict them |
| Delivery | Surface intelligence to every client and stakeholder | Insights exist in databases but nobody acts on them |

### Technology Stack

| Layer | Technology |
|-------|-----------|
| Primary Runtime (TypeScript services) | Node.js 20 LTS |
| Primary Runtime (.NET services) | .NET 8 (ASP.NET Core) |
| Native Agent Runtime | Go 1.22 |
| Framework (TypeScript) | NestJS 10 |
| Framework (.NET) | ASP.NET Core 8 + MassTransit (Kafka) |
| Languages | TypeScript 5.x (strict) · C# 12 / .NET 8 · Go 1.22 · Lua (Kong) |
| Messaging | KafkaJS 2.x (consumer groups, idempotent producer) |
| ORM / Query (TS) | Knex.js, @clickhouse/client, neo4j-driver |
| ORM / Query (.NET) | Dapper, ClickHouse.Client, Neo4j.Driver |
| Containerization | Docker + Kubernetes (EKS) |
| Service Mesh | Istio (mTLS, traffic management, observability) |
| Observability | OpenTelemetry + Prometheus + Grafana + Loki |

---

## 3. Data Sources & Integrations

Orqentra connects to three categories of organizational systems. Each category requires different connector types but produces the same normalized event output. No category is treated as more important than another.

### Category 1 — Business Systems

| System | What Orqentra Collects |
|--------|----------------------|
| ERP (SAP, Odoo, Oracle, Dynamics 365) | Order status, inventory levels, supplier delays, sync failures, financial anomalies |
| Email (Gmail, Exchange) | Volume patterns, sentiment indicators, response time anomalies, complaint signals |
| Meetings (Zoom, Teams, Meet) | Cancellations, attendance drops, post-meeting sentiment, action items |
| Jira / Agile tools | Unassigned tickets, overdue items, sprint failures, workload imbalances |
| Slack / Teams | Communication pattern changes, escalation signals, after-hours activity |

**Example events extracted from ERP:**

| Event Type | Example Trigger |
|-----------|----------------|
| `order_created` | New sales order placed |
| `inventory_threshold` | Stock level drops below minimum |
| `supplier_delay` | Purchase order delivery overdue |
| `payment_failed` | Customer payment processing error |
| `sync_failure` | ERP lost connection to warehouse system |

### Category 2 — Industrial Systems

| System | What Orqentra Collects |
|--------|----------------------|
| SCADA | Equipment readings, threshold violations, process deviations |
| MES | Production order status, yield rates, quality failures |
| PLC / Sensors | Raw equipment telemetry — vibration, temperature, pressure, flow |
| Industrial IoT | Asset tracking, environmental sensors, energy consumption |

**Example SCADA events generated:**

| Signal Type | Event Generated |
|------------|----------------|
| Vibration threshold exceeded | `equipment_warning` — Machine 3, Line 2 |
| Temperature out of range | `process_anomaly` — Furnace 1, Zone B |
| PLC connectivity lost | `control_system_failure` — Line 1 offline |
| Output rate deviation | `production_anomaly` — 23% below baseline |
| Emergency stop triggered | `critical_halt` — Line 3, Shift B |

### Category 3 — IT Infrastructure

IT Infrastructure is a critical differentiator of Orqentra. Many operational failures originate in IT infrastructure but are invisible to business systems. Orqentra bridges this gap.

**Option A — Wazuh Integration:** For clients who already have Wazuh deployed, Orqentra consumes Wazuh alerts via REST API or syslog, normalizes them into the universal event schema, and enriches them with business context. This is non-competitive with Wazuh — Orqentra makes Wazuh more valuable by connecting its alerts to business impact.

**Option B — Native Orqentra Agent:** For clients without existing monitoring infrastructure, Orqentra deploys a lightweight Go binary that connects to network equipment and servers directly.

| System | What Orqentra Collects |
|--------|----------------------|
| Wazuh (existing SIEM) | Security alerts, authentication anomalies, file integrity, vulnerability detections |
| Orqentra Native Agent | Network interface stats, CPU/memory, connection counts, routing tables, log streams |
| Firewalls / Routers | Interface status, packet loss, routing changes, policy violations |
| Servers | Resource utilization, service health, log anomalies |

**Monitored devices (Native Agent):** Firewalls (Cisco ASA, Fortinet, Palo Alto, pfSense), Routers (Cisco, Juniper, MikroTik), Switches, Wireless Controllers, VPN Gateways, Windows/Linux Servers, Hypervisors (VMware, Proxmox), Containers (Docker, Kubernetes).

---

## 4. Universal Event Schema

The Universal Event Schema (UES) is the architectural foundation of Orqentra. Every signal from every system — regardless of source, format, or protocol — is normalized into a single consistent event structure before being stored or processed by the AI. This normalization is what enables cross-system correlation.

### Schema Definition

```json
{
  "event_id":                   "uuid-v4",
  "correlation_id":             "uuid-v4-or-null",
  "source_idempotency_key":     "sha256-of-source+connector+time+payload",
  "organization_id":            "org_abc123",
  "event_time":                 "2026-05-13T14:32:00Z",
  "processing_time":            "2026-05-13T14:32:00.318Z",
  "arrival_lag_sec":            0,
  "is_late_arrival":            false,
  "source_system":              "SCADA",
  "source_raw":                 "machine_3_sensor_feed",
  "source_category":            "industrial_system",
  "connector_id":               "conn_uuid",
  "department":                 "production",
  "location":                   "line_2",
  "category":                   "operational",
  "subcategory":                "equipment_threshold",
  "preliminary_severity":       "warning",
  "final_severity":             "high",
  "severity_score":             0.76,
  "entities": [
    { "type": "equipment", "canonical_id": "ent_machine_003", "name": "Machine 3",   "role": "affected" },
    { "type": "team",      "canonical_id": "ent_shift_b",     "name": "Shift Team B","role": "notified" },
    { "type": "location",  "canonical_id": "ent_line_2",      "name": "Line 2",      "role": "affected" }
  ],
  "entity_resolution_status":   "resolved",
  "payload": {
    "metric": "vibration", "value": 87, "threshold": 75, "unit": "Hz"
  },
  "business_impact": {
    "affected_services":        ["Line 2 output", "ERP warehouse sync"],
    "downstream_entities":      ["ent_erp_warehouse", "ent_order_fulfillment"],
    "estimated_cost_usd":       null,
    "sla_breach_risk":          false,
    "customers_at_risk":        []
  },
  "related_event_ids":          ["evt_4418", "evt_4390"],
  "parent_event_id":            null,
  "causal_chain_id":            null,
  "ai_tags":                    ["maintenance_risk", "escalation_needed"],
  "anomaly_score":              0.76,
  "embedding_stored":           true,
  "embedding_decided_at":       "2026-05-13T14:32:01.420Z",
  "embedding_score_at_decision":0.76,
  "forecast_model_ids":         ["fcast_production_risk_v2"],
  "resolution": {
    "status":            "open",
    "assigned_to":       null,
    "resolved_at":       null,
    "resolution":        null,
    "time_to_detect_sec":null,
    "time_to_resolve_sec":null
  }
}
```

### Key Schema Fields

```
Identity:        event_id, correlation_id (nullable), organization_id, source_idempotency_key
Timing:          event_time, processing_time, arrival_lag_sec, is_late_arrival
Source:          source_system, source_raw, source_category, connector_id
Classification:  category, subcategory, preliminary_severity, final_severity, severity_score
Entities:        entities[] (canonical_id, type, name, role: causal/affected/notified),
                 entity_resolution_status (resolved | unresolved | new)
Payload:         payload (raw metric data from source — structure varies by connector)
Business Impact: affected_services[], downstream_entities[], estimated_cost_usd,
                 sla_breach_risk, customers_at_risk[]
Relationships:   related_event_ids[], parent_event_id (nullable), causal_chain_id (nullable)
AI:              ai_tags[], anomaly_score (nullable until orqentra-anomaly scores),
                 embedding_stored, embedding_decided_at, embedding_score_at_decision,
                 forecast_model_ids[]
Resolution:      status, assigned_to, resolved_at, resolution (notes),
                 time_to_detect_sec, time_to_resolve_sec
```

> **`anomaly_score` vs `severity_score`:** These are distinct and serve different purposes. `anomaly_score` (0.0–1.0) measures statistical deviation from the entity's learned baseline — it is purely mathematical, computed by `orqentra-anomaly`, and reflects how unusual this reading is relative to historical norms. `severity_score` (0.0–1.0) measures final business and operational seriousness — it is computed by `orqentra-classify` and combines rule-based severity, anomaly score, entity criticality (is this a production-critical asset or a test system?), and downstream business impact. Two events can have identical `anomaly_score` values but very different `severity_score` values — for example, the same vibration deviation on a critical production machine vs. a backup generator in standby.

> **Context fields removed from stored event:** `open_tickets`, `on_shift`, and `assigned_to_at_time` are no longer stored in the event. They are ephemeral joins computed at query time via the `event_with_context` ClickHouse view, which returns event-time state (what was true when the event occurred) alongside current state (for recommendation accuracy). This prevents stale context and is GDPR-friendly — deleted user data disappears from context naturally without rewriting historical events.

### Event Categories

| Category | Subcategories | Example Sources |
|----------|--------------|----------------|
| `operational` | equipment, production, process, logistics | SCADA, MES, ERP |
| `infrastructure` | connectivity, security, performance, availability | Network agents, Wazuh |
| `communication` | escalation, conflict, sentiment, collaboration | Slack, Email, Meetings |
| `workforce` | workload, attendance, performance, burnout | HR, Jira, Slack |
| `financial` | revenue, expense, cashflow, margin | ERP, CRM |
| `customer` | complaint, churn_signal, satisfaction, refund | CRM, Email, Support |
| `security` | auth_failure, intrusion, anomaly, policy_breach | Wazuh, Network agents |
| `system` | sync_failure, timeout, degradation, recovery | All connected systems |

### Severity Levels

| Severity | Definition |
|----------|-----------|
| `critical` | Immediate business impact. Revenue loss or safety risk occurring now. |
| `high` | Significant risk developing. Action required within minutes to hours. |
| `warning` | Deviation from baseline detected. Monitoring and review required. |
| `info` | Normal operational event recorded for historical context. |
| `resolved` | Previously elevated event returned to normal state. |

### Normalization Flow

```
Raw event from source system
         │
         ▼ (orqentra-ingest attaches source_idempotency_key)
Kafka: raw.events
         │
         ▼
orqentra-validate
  1. Schema validation against connector contract
  2. Deduplication check → Redis EXISTS on source_idempotency_key; the key (TTL 3600s) is written
     only AFTER the event is published to its next Kafka destination (validated topic or DLQ)
  3. Late arrival detection → compute arrival_lag_sec, set is_late_arrival
         │
         ▼ Kafka: validated.events
orqentra-resolve
  4. Entity resolution → fuzzy match against entity_canonical + entity_aliases
     (exact match → cache hit; similarity match → auto-link or create proposal)
  5. Routing config lookup → determines graph_engine, kafka_topic_mode per org
         │
         ▼ Kafka: resolved.events
orqentra-classify
  6. Connector contract enforcement → reject undeclared event types
  7. Rule engine → assigns category, subcategory, preliminary_severity, ai_tags
  8. Priority routing decision → classified.events.priority or .bulk
         │
         ▼ Kafka: classified.events.priority / classified.events.bulk
orqentra-enrich
  9. Graph traversal (priority events only) → compute downstream_entities
 10. UES assembly → build complete normalized event
         │
         ▼ Kafka: normalized.events (consumed by all downstream services)

orqentra-anomaly (consumes normalized.events — sole anomaly scoring authority)
  → computes anomaly_score using event_time-of-day baseline
  → sets final_severity = max(preliminary_severity, derived_from_score)
  → publishes ai.anomalies

orqentra-store (consumes normalized.events + ai.anomalies, joins on event_id)
  → writes complete row to ClickHouse after join completes (max 60s window)

orqentra-vector (consumes normalized.events + ai.anomalies, joins on event_id)
  → makes embedding decision with final anomaly_score
  → embeds if eligible, updates embedding_stored in ClickHouse
```

---

## 5. AI Intelligence Layer

The AI Intelligence Layer transforms raw normalized events into organizational intelligence through five core engines. The Executive AI Console is a separate capability in the Delivery Layer that surfaces this intelligence to leadership via natural language.

### 5.1 Anomaly Detection Engine

Establishes behavioral baselines for every system, device, team, and process — then detects deviations before they generate formal alerts. `orqentra-anomaly` is the sole anomaly scoring authority — no other service computes or stores anomaly scores.

**How it works:**
1. Baseline learning: builds per-entity baselines from 90 days of ClickHouse history, refreshed every 24h into Redis
2. Event-time scoring: uses `event_time` hour-of-day and day-of-week multipliers — a SCADA event from 03:00 arriving at 09:00 is scored against the 03:00 baseline, not the current time
3. Final severity: computes `final_severity = max(preliminary_severity, derived_from_anomaly_score)`
4. Score updates: when a baseline rebuild changes a stored score by >0.15, publishes to `ai.anomaly_score_updates` — `orqentra-vector` retroactively embeds events that newly cross the threshold

**Example — Machine vibration anomaly:**
```
Machine 3 vibration baseline: mean=62.3 Hz, stddev=8.1 Hz
event_time: 14:32 (shift peak, hour multiplier=1.18): adjusted_mean=73.5 Hz
Observed value: 87.0 Hz
Z-score: (87.0 - 73.5) / 8.1 = 1.67 → anomaly_score = 0.76

preliminary_severity (rule-based): warning
final_severity (anomaly-derived):  high     ← max wins
Result: Event elevated to high → triggers RCA + Pinecone embedding
```

### 5.2 Root Cause Correlation Engine

The core diagnostic capability of Orqentra. When a problem is detected, the engine traces the full causal chain across all connected systems simultaneously.

**SLA: Root cause available within 5 seconds of incident detection.**

**How it works:**
1. New critical/high event arrives
2. ClickHouse retrieves all significant events in a ±2-hour window
3. Neo4j/AGE traverses dependency graph to find related entities (up to 5 hops)
4. Pinecone searches for semantically similar past incidents
5. Claude receives all context and generates a structured RCA with ordered causal chain, contributing factors, and recommendations

**Real-World Example — Production Shutdown ($47,000 impact):**
```
09:14:00  [NETWORK]  Firewall WAN1 — packet loss exceeded 40% threshold
09:14:52  [NETWORK]  Core switch spanning tree reconfiguration detected
09:15:03  [SCADA]    PLC controller lost connectivity — Line 2
09:15:11  [SCADA]    PLC controller lost connectivity — Line 3
09:16:22  [ERP]      Warehouse sync failed — connection timeout
09:17:45  [SLACK]    Message: 'system is down anyone know why?' — ops channel
09:18:10  [JIRA]     P1 ticket auto-created: production system outage
09:32:00  [ERP]      3 customer orders stuck in processing queue
09:41:00  [EMAIL]    Support inbox volume spike: +340% above baseline
11:28:00  [NETWORK]  WAN1 restored — ISP routing issue resolved
11:29:30  [SCADA]    PLC connectivity restored — Lines 2 and 3
11:31:00  [ERP]      Warehouse sync recovered

ROOT CAUSE: Packet loss on WAN1 firewall interface (ISP routing failure) triggered
spanning tree reconfiguration on core switch, causing 8-minute network partition.
SCADA lost PLC connectivity, ERP lost warehouse sync, 3 orders frozen.
No automatic failover configured on edge router.
Estimated revenue impact: $47,000.
```

### 5.3 Forecast Engine

Detects recurring patterns and predicts future failures before they occur. Activates in two stages: early weak signals from Day 30, production-grade accuracy from Day 90.

| Stage | Timeline | What's Available |
|-------|----------|-----------------|
| Early signals | Day 30+ | Low-confidence forecasts from limited history. Useful as leading indicators but not yet reliable for operational decisions. |
| Production-grade | Day 90+ | Full forecast engine active. Models trained on confirmed incident history with measurable accuracy targets (>75%). |

**Philosophy:** The system never claims certainty. All predictions are probabilistic, explainable, and evidence-backed.

| Forecast Category | Example Prediction |
|------------------|-------------------|
| Operational Risk | Production delay 74% likely within 12 days based on supplier pattern |
| Infrastructure Risk | WAN1 failure recurrence 67% likely within 90 days without remediation |
| Workforce Risk | Operations team burnout probability increased 32% over 30 days |
| Financial Risk | Cash flow stress likely within next quarter based on AR aging pattern |
| Customer Risk | Churn signal detected for 3 enterprise accounts based on support pattern |

**Example Forecast Output:**
```
FORECAST ALERT — Production Risk
─────────────────────────────────────────
Probability:  74%
Timeframe:    Within 12 days
Confidence:   High

Evidence chain:
  [HIGH]   Supplier A delivery reliability: -34% over 6 weeks (ERP)
  [HIGH]   Current inventory buffer: 8 days (below 14-day safety threshold)
  [MEDIUM] Maintenance ticket #4421 unassigned for 7 days (Jira)
  [MEDIUM] Machine 3 vibration readings elevated for 4 days (SCADA)

Historical matches:
  March 2025:   Same pattern → production delay 10 days later (confirmed)
  October 2024: Same pattern → production delay 8 days later (confirmed)

Recommended actions:
  1. Assign maintenance ticket #4421 immediately
  2. Contact Supplier B for emergency inventory buffer
  3. Schedule Machine 3 inspection within 48 hours
```

### 5.4 Knowledge Base Engine

Auto-builds an organizational memory from every resolved incident. Enables AI-assisted answer synthesis from real organizational history.

**How it works:**
1. When a manager resolves an event with notes, Orqentra creates a KB entry
2. KB entry includes: problem, root cause, resolution steps, resolution time, tags
3. Entry is embedded and stored in Pinecone `orqentra-knowledge` index
4. Knowledge base is used for: RCA context, executive console answers, analyst search

### 5.5 Dependency Mapping Engine

Automatically discovers how systems, teams, processes, and people depend on each other — without manual configuration.

**How it works:**
1. Nightly batch job queries ClickHouse for 90-day event co-occurrence patterns
2. Identifies entity pairs whose high-severity events consistently co-occur within 5 minutes
3. Calculates relationship weight and average lag time
4. Writes `DEPENDS_ON` relationships to Neo4j/AGE with confidence scores
5. Graph used in real-time at normalization to pre-compute `downstream_entities`

**Example auto-discovered dependency map:**
```
SCADA (Line 2) ──────────► ERP Warehouse Sync
       │                          │
       │                          ▼
       │                  Order Fulfillment API
       │                          │
       ▼                          ▼
Shift Team B reports ──► Customer Delivery Promise

Network WAN1 ────────────► SCADA (all lines)
       │                   ERP connectivity
       │                   Email gateway
       └────────────────► VoIP systems
```

### Executive AI Console *(Delivery Layer capability — powered by the five engines above)*

Answers any natural language question about the organization, grounded in actual event history and knowledge base. It is not an AI engine itself — it is the conversational interface that queries the five engines above (anomaly scores, RCA results, forecasts, knowledge base, dependency graph) and synthesizes a response. Every factual claim is cited to a specific event or KB entry — not general knowledge.

| Executive Query | What Orqentra Answers With |
|----------------|--------------------------|
| "Why did profitability drop last quarter?" | Causal chain from SCADA + ERP + Supplier events with financial correlation |
| "Which department creates the most operational risk?" | Risk scoring across all departments based on event history |
| "What is likely to fail next quarter?" | Top 5 forecast risks with evidence chains and confidence levels |
| "Can we safely expand to another city?" | Simulation based on current capacity, risk profile, and historical patterns |
| "What happened the week before our biggest client churned?" | Full event timeline across all systems for that period |

---

## 6. Business Flow — End to End

### Phase 1: Onboarding (Day 1)
```
Admin registers organization
  → Plan selected (Starter/Growth/Enterprise)
  → PostgreSQL: org + tenant_plan + org_quotas created
  → ClickHouse: per-org user + row policy created
  → Neo4j/AGE: graph initialized
  → Kafka: topics created (shared or dedicated per tier)
  → Redis: routing config populated

Admin invites users (roles assigned)
Admin registers connectors (credentials stored in Vault)
Admin registers Orqentra Agent (if IT infrastructure monitoring needed)
  → mTLS certificate issued, install command generated
```

### Phase 2: First Data Ingestion (Day 1–7)
```
Connectors begin polling / agents begin streaming
  → Events flow into Kafka raw.events
  → Normalization pipeline (validate → resolve → classify → enrich) builds Universal Events
  → ClickHouse populated with first events
  → Entity registry built, merge proposals surfaced for admin review
  → Dependency graph begins seeding from connector declarations (Day 0)
    and accelerated co-occurrence inference (every 6 hours)

AI baselines begin learning:
  → orqentra-anomaly builds baselines from incoming data
  → Baselines mature after 7–14 days of steady data
  → Anomaly scores become meaningful after ~30 days
```

### Phase 3: Active Intelligence (Day 30+)
```
Anomaly detection:
  → Every event scored against learned baselines
  → Anomaly scores > 0.7 trigger alerts and Pinecone embedding

Early forecast signals:
  → Low-confidence forecast patterns begin surfacing (leading indicators only)
  → Labelled clearly as early signals — not yet production-grade

Root cause analysis:
  → Every critical/high event triggers RCA automatically
  → Dashboard shows causal chain within 5 seconds
  → Knowledge base begins building from resolved incidents
```

### Phase 4: Organizational Intelligence (Day 90+)
```
Production-grade forecasting active:
  → Full forecast engine trained on confirmed incident history
  → Accuracy target >75% — measurable and reportable
  → Auto-discovered forecast models proposed to admins

Dependency map mature:
  → All significant entity relationships discovered
  → Downstream impact pre-computed for every event
  → Knowledge concentration risks surfaced

Forecast accuracy improving:
  → Models trained on 90+ days of confirmed incidents
  → Accuracy typically 75–85% at this stage
  → Auto-discovered forecast models proposed to admins

Knowledge base active:
  → 50+ resolved incidents documented automatically
  → Similar incident retrieval highly accurate
  → Executive console answers become highly specific and cited
```

### A Typical Day — Operations Manager
```
08:00  Opens mobile app → sees daily digest
       3 open events from overnight (1 high, 2 warnings)
       1 active forecast (74% production failure risk in 12 days)

08:02  Taps the forecast → sees 3 active signals:
       - Machine 3 vibration elevated (SCADA)
       - Supplier A delivery reliability down 34% (ERP)
       - Maintenance ticket #4421 unassigned 3 days (Jira)

08:04  Assigns ticket #4421 to maintenance engineer
       Sends message to procurement about Supplier A backup

09:14  Critical alert: "SCADA connectivity lost — Lines 2&3"
       App shows causal chain already populated:
       WAN1 packet loss → switch reconfiguration → SCADA disconnect

09:15  Assigns event to IT engineer — begins WAN investigation

11:28  WAN1 restored — event resolved
       Manager marks resolved with notes

11:29  Knowledge base entry auto-created
       Incident report auto-generated (PDF available in dashboard)

11:30  Dashboard shows: MTTD 18min, MTTR 2h16m, Cost $47K
       Recommendation: configure WAN failover → added to sprint backlog
```

### End-to-End Event Timeline (Growth Tier, SCADA event)
```
T+0ms      SCADA sensor threshold exceeded
T+100ms    orqentra-ingest attaches source_idempotency_key, publishes raw.events
T+110ms    orqentra-validate: dedup check PASS, schema valid, arrival_lag=100ms
T+120ms    orqentra-resolve: entity cache HIT → canonical_id resolved
T+130ms    orqentra-classify: rule match → preliminary_severity=warning, tags=[maintenance_risk]
           → routed to classified.events.priority (warning + entity has active forecast)
T+180ms    orqentra-enrich: AGE graph traversal → downstream_entities computed
T+300ms    Kafka: normalized.events published (preliminary_severity=warning, anomaly_score=null)
T+310ms    orqentra-realtime → Redis ZADD + PUBLISH → dashboard displays event
T+318ms    ← DASHBOARD DISPLAYS EVENT (318ms end-to-end, preliminary data)
T+360ms    orqentra-anomaly: scores event using event_time baseline
           → anomaly_score=0.76, final_severity=high
           → publishes ai.anomalies
T+370ms    orqentra-store: join complete → writes full row to ClickHouse
T+375ms    orqentra-vector: embedding decision with final score → EMBED
T+380ms    ← DASHBOARD UPDATES with final_severity=high
T+420ms    orqentra-vector → Pinecone upsert (async, OpenAI ~100ms)
T+600ms    orqentra-correlate begins RCA (triggered by final_severity=high)
T+4.1s     Claude API returns RCA
T+4.4s     Dashboard RCA panel updates
T+15min    orqentra-forecast evaluates → probability 74% → forecast alert fired
```

---

## 7. User Roles & Journeys

### Role Hierarchy
```
super_admin   → full platform access (Orqentra internal)
  └── admin       → full org access (users, connectors, settings)
      └── executive   → full read + AI console + KPIs (no admin)
          └── manager     → dept read + alert rules + assign/resolve
              └── analyst     → read events + trigger RCA + KB search
                  └── employee    → own dept events only
```

### Admin
Primary workflows: register and manage connectors and agents, invite and manage users, manage machine tokens, review alert rules and delivery failures, manage org settings and plan.

### Executive
Primary workflows: monitor daily org health score and top risks, ask natural language questions via AI console, review executive KPI dashboard (MTTD, MTTR, SLA compliance, cost), acknowledge incident reports, export reports as PDF for board reporting.

> Example: "Why did costs increase by 18% last month?" → Orqentra traces: 3 production incidents + 2 supplier delays + 1 IT outage → Total impact: $284K in production losses + $47K IT restoration.

### Manager
Primary workflows: monitor department health dashboard, configure alert rules for their team, assign events to team members, resolve events with notes (builds knowledge base), review active forecasts for their department.

### Analyst
Primary workflows: monitor live event feed, trigger root cause analysis on significant events, search knowledge base for similar past incidents, acknowledge events and escalate when needed, review anomaly scores and baselines.

### Employee
Primary workflows: view events assigned to them, update resolution status, view their own notifications.

---

## 8. Live Dashboard & Executive Console

### Dashboard Layers

**Layer 1 — Live Pulse:** The real-time event feed showing organizational activity as it happens. Events flow in from all connected systems, color-coded by severity and department. No manual refresh required. Severity coding: red (critical), orange (high), yellow (warning), blue (info).

**Layer 2 — Correlation Surface:** When the AI detects that multiple events from different systems are forming a pattern, the Correlation Surface highlights the emerging relationship before it becomes a confirmed incident:

```
CORRELATION FORMING — 3 signals detected
────────────────────────────────────────
Signal 1: Machine 3 vibration elevated [SCADA] 09:14
Signal 2: Maintenance ticket #4421 aging [Jira] 3 days
Signal 3: Shift Team B at 94% capacity [HR/Slack] current

Pattern match confidence: 71%
Similar pattern preceded March 2025 incident.
Recommended: Review maintenance queue immediately.
```

**Layer 3 — Forecast Horizon:** A forward-looking view showing active forecasts, confidence levels, evidence chains, and recommended actions. Updated continuously as new events arrive.

### Dashboard Design Principles

| Principle | Implementation |
|-----------|---------------|
| Signal over noise | AI decides what surfaces — not widget configuration |
| Context always visible | Every alert is one click from its full event chain |
| Time as a dimension | Slide through past events and project forward into forecasts |
| Explainable by default | Every number shows its evidence. No unexplained scores. |
| Role-appropriate views | Executive view differs from operations team view |

### AI-Enriched Alerts

Orqentra does not send raw technical alerts. Every notification is AI-enriched with business context before delivery:

| | |
|--|--|
| **Traditional alert** | `ALERT: Server CPU 94% — Host: prod-db-01` |
| **Orqentra alert** | Production database under severe load. Current processing time 11.8 min (180% above baseline). 3 customer orders at risk of SLA breach in 14 minutes. ERP sync degrading. Recommended: review DB query load immediately. Tap to assign. |

### Auto-Generated Incident Reports

After every significant incident, Orqentra automatically generates a complete post-mortem without any human authoring:

```
ORQENTRA INCIDENT REPORT — AUTO GENERATED
═══════════════════════════════════════════════════

Incident:        Production Line 2 & 3 Shutdown
Date:            2026-05-13
Duration:        2 hours 14 minutes
Revenue Impact:  Estimated $47,000
SLA Breach:      Yes — 3 customer orders delayed

TIMELINE
  09:14  WAN1 packet loss exceeded threshold
  09:15  SCADA lost PLC connectivity — Lines 2 and 3
  09:16  ERP warehouse sync failed
  09:32  3 customer orders stuck in processing
  09:41  Support inbox spike +340%
  11:28  WAN1 restored — ISP routing issue resolved
  11:31  All systems recovered

ROOT CAUSE
  ISP-side routing failure on primary WAN interface.
  No automatic failover configured on edge router.

CONTRIBUTING FACTORS
  - WAN failover not configured (IT infrastructure gap)
  - 23 minutes between failure and first IT ticket
  - No automated escalation triggered

HISTORICAL PATTERN
  - Similar incident: March 2025 (3h duration)
  - Similar incident: November 2024 (auto-recovered)

RECOMMENDATIONS
  1. Configure WAN2 automatic failover — Priority: Critical
  2. Implement auto-escalation for WAN degradation events
  3. Schedule quarterly ISP redundancy review

RECURRENCE FORECAST
  Without remediation: 67% probability within 90 days
```

---

## 9. Mobile Intelligence App

The Orqentra Mobile App extends organizational intelligence to executives and operations managers wherever they are.

### Core Capabilities
- AI-enriched push notifications — not raw alerts but fully contextualized intelligence summaries
- Conversational AI query — ask questions about current organizational status via voice or text
- Live dashboard — mobile-optimized real-time event feed
- One-tap escalation — assign incidents directly from the notification
- Incident approval — acknowledge or escalate AI recommendations
- Offline incident history — review past incidents without connectivity

### Intelligent Notification Example

> Production risk forming — SCADA losing sync with ERP on Line 2. Similar pattern caused 4-hour shutdown in March 2025. Machine 3 vibration elevated. Recommend immediate maintenance check. Estimated impact if unaddressed: $35,000–$80,000. Tap to assign to Maintenance Team.

---

## 10. Organizational Memory & Knowledge Base

Every incident diagnosed and resolved by Orqentra is automatically added to a searchable organizational knowledge base — without any manual documentation effort.

### What Gets Captured

| Knowledge Type | Source |
|---------------|--------|
| Incident root cause and resolution | Auto-generated from correlation engine |
| Who resolved what and how | Assignment and resolution tracking |
| Time to detect and resolve | Event timeline analysis |
| Recurring patterns and their triggers | Forecast engine pattern library |
| Meeting decisions and action items | Meeting intelligence module |
| Supplier reliability history | ERP and email event correlation |

### AI Knowledge Search Examples
- "Has this database timeout issue happened before?"
- "Who has the most experience with Cisco infrastructure failures?"
- "How did we resolve the warehouse sync issue in March?"
- "Show all incidents where a Slack warning was ignored and led to a failure"
- "What is our average resolution time for SCADA connectivity issues?"

The knowledge base compounds in value over time. After 2 years, Orqentra knows the organization's operational patterns better than any individual employee — and that knowledge never walks out the door.

---

## 11. Microservices Architecture

### Design Principles

| Principle | Implementation |
|-----------|---------------|
| Single Responsibility | Each service owns one domain. `orqentra-store` writes to ClickHouse. `orqentra-correlate` does RCA. Never both in one service. |
| Async First | Services communicate via Kafka by default. Synchronous HTTP only when a response is required in the same request path. |
| Stateless Services | All service state lives in databases. Pods can be replaced or scaled horizontally without data loss. |
| Fail Fast, Recover Gracefully | Services crash on unrecoverable errors. Kubernetes restarts them. Kafka retains messages — no events lost during restarts. |
| Independent Deployability | Each service has its own Docker image, deployment spec, and release cycle. |
| Tenant Isolation at Every Layer | Every service receives `organization_id` in message headers (the header is `organization_id`, never `org_id`) and enforces isolation on every database query. Every consumer stage (`orqentra-validate`, `orqentra-resolve`, `orqentra-classify`, `orqentra-enrich`) verifies the five envelope headers and header/body `organization_id` equality, refusing terminal defects to the canonical pipeline DLQ — see `/contracts/kafka-message-headers.md`. |
| Observable by Default | Every service emits structured logs (JSON), metrics (Prometheus), and traces (OpenTelemetry). |

### Service Inventory

| Service | Layer | Language | Replicas | Primary Dependencies |
|---------|-------|----------|---------|---------------------|
| `orqentra-gateway` | Ingestion | Kong (Lua) | 3 | Redis, orqentra-iam |
| `orqentra-iam` | Ingestion | TypeScript / NestJS | 3 | PostgreSQL, Redis |
| `orqentra-ingest` | Ingestion | TypeScript / NestJS | 3–20 | Kafka, Redis, PostgreSQL |
| `orqentra-validate` | Normalization | TypeScript / NestJS | 3–20 | Kafka, Redis |
| `orqentra-resolve` | Normalization | TypeScript / NestJS | 3–20 | Kafka, Redis, PostgreSQL |
| `orqentra-classify` | Normalization | TypeScript / NestJS | 3–20 | Kafka, Redis, PostgreSQL |
| `orqentra-enrich` | Normalization | TypeScript / NestJS | 3–20 | Kafka (CURRENT); Redis, AGE/Neo4j are TARGET — not yet implemented |
| `orqentra-store` | Processing | TypeScript / NestJS | 3–15 | Kafka, ClickHouse |
| `orqentra-graph` | Processing | TypeScript / NestJS | 2–10 | Kafka, PostgreSQL+AGE or Neo4j |
| `orqentra-vector` | Processing | TypeScript / NestJS | 2–10 | Kafka, Pinecone, OpenAI, ClickHouse |
| `orqentra-anomaly` | Processing | C# / .NET 8 | 2–10 | Kafka, ClickHouse, Redis |
| `orqentra-correlate` | Intelligence | TypeScript / NestJS | 2–10 | Kafka, ClickHouse, Neo4j/AGE, Pinecone, Claude API |
| `orqentra-forecast` | Intelligence | C# / .NET 8 | 2–6 | Kafka, ClickHouse, Redis, PostgreSQL |
| `orqentra-realtime` | Delivery | TypeScript / NestJS | 3–20 | Kafka, Redis |
| `orqentra-notify` | Delivery | TypeScript / NestJS | 2–10 | Kafka, PostgreSQL, Redis |
| `orqentra-api` | Delivery | C# / .NET 8 | 3–20 | ClickHouse, PostgreSQL, Redis, Pinecone |
| `orqentra-reports` | Delivery | TypeScript / NestJS | 2–6 | Kafka, PostgreSQL, ClickHouse |
| `orqentra-provision` | Delivery | TypeScript / NestJS | 2 | PostgreSQL, Kafka, Redis, ClickHouse |

### Service Descriptions

**orqentra-gateway** — Single entry point for all external traffic. Kong Gateway configuration providing TLS termination, JWT RS256 validation, OPA authorization, per-org rate limiting, request ID injection, and Kafka audit logging. Fails closed (DENY) if OPA is unavailable. Kong + OPA are the primary production edge authorization boundary; backend services (`orqentra-iam`, `orqentra-api`) still independently enforce JWT validation, tenant isolation, and resource authorization as mandatory defense in depth.

**orqentra-iam** — Sole owner of authentication and identity/session writes. Issues JWT RS256 access tokens (15-min expiry); verification keys are distributed as a static PEM today, with a JWKS endpoint as the approved target for production key distribution (not yet implemented). Validates credentials with Argon2id, owns TOTP MFA enrollment and verification, and owns the refresh-token/session lifecycle. The only service that writes identity and session records — `users` (including user activation/deactivation), `user_sessions`, organization-membership rows, and invitation acceptance. (Approved target refresh model — not yet implemented — is a session family plus an append-only refresh-token history keyed by a selector with an Argon2id verifier, with replay detection, idle expiry, and absolute expiry; the current schema through V030 stores a single per-session Argon2id hash.)

**orqentra-ingest** — Accepts raw events from all data source connectors and the Native Agent. Authenticates the IAM service token and binds the connector to the token's organization (Item 12). Validates quotas (via Redis throttle flag), determines Kafka topic routing, publishes events. Receives events via: HTTP POST (polling connectors), HMAC-signed webhooks (Slack, Jira), bidirectional gRPC stream (Native Agent, mTLS).

**orqentra-validate** — First normalization stage. Schema validation against the connector's registered event type contract. Deduplication on `source_idempotency_key` in Redis (TTL 3600s): the key suppresses an idempotency key ONLY AFTER the event has been successfully handed to its next durable Kafka destination, so a failed publish, a Redis failure or a crash leaves the source offset uncommitted and the record is redelivered and republished — never skipped as a "duplicate". This is at-least-once, not exactly-once: after an ambiguous publish or a failed mark, a redelivery may add a bounded duplicate carrying the SAME `event_id`, which is accepted in preference to silent loss. Late arrival detection — computes `arrival_lag_sec` and sets `is_late_arrival`. **TARGET (approved D1/D2):**
- validate is the **single** declaration decision point;
- events whose type the connector has not declared are rejected with `CONNECTOR_UNKNOWN_EVENT_TYPE`;
- the refusal is recorded on the canonical pipeline DLQ with closed operational logging, with no connector sync-log write and no pipeline database write authority;
- a database failure during the lookup is transient (throw, no commit), never a DLQ refusal.

Its read identity is the column-scoped `orqentra_validate` role (E1: grant script delivered; E5: provisioning and runtime tooling delivered; NOT provisioned in real development). The lookup and the pure decision core (E2: `services/orqentra-validate/src/contract/`) are MOUNTED in validate's committed source (E3): startup requires the `orqentra_validate` database configuration and a verified posture, and every non-duplicate event is checked. **CURRENT:** E3 is NOT DEPLOYED — the validate running in real development is the pre-E3 build with the permissive placeholder, so this rejection is NOT live there; what IS live is structural/envelope verification (five headers, header/body `organization_id` authority, schema) with terminal refusals written to the canonical pipeline DLQ `orqentra.dlq.pipeline`. Scales on `raw.events` consumer lag.

**orqentra-resolve** — Second normalization stage. Entity resolution using exact match on `(org_id, source_system, source_id)` against the canonical entity registry (Redis-cached, PostgreSQL fallback). On cache miss, runs Jaro-Winkler fuzzy matching against existing aliases — auto-links at similarity >0.92, creates merge proposals at 0.75–0.92, creates new canonical entities below 0.75. Also resolves org routing config (graph engine, Kafka topic mode). Scales on `validated.events` lag. **CURRENT implementation (target above):** the PostgreSQL exact lookup and the fuzzy match are placeholders that always miss, so every event gets a non-persisted `ent_proposed_<uuid>` (type `unknown`). Resolve has no PostgreSQL access or role. **Build Order Step 13 design (2026-10-05, approved design, NOT implemented; `docs/03_BACKEND_RULES.md` → "Build Order Step 13") corrects the exact identity to `(organization_id, connector_id, source_model, source_id)`:** `source_system` is not instance-unique (several connectors per source system per organization), and Odoo record ids are per model. Resolution uses catalog-owned entity-subject carriers (the Step 13 prerequisite slice S13-1). The thresholds are frozen as **auto-link `> 0.92`** (exactly 0.92 is a proposal), **proposal `0.75 <= s <= 0.92`**, **new `< 0.75`**. Auto-link happens only across sources: never between two records of the same connector, never across entity types, never on a tie. Infrastructure failure is never "no match". Historical `ent_proposed_*` events are FORWARD ONLY. **Operator decisions (2026-10-05, product truth):** D-S13-2 APPROVED: the entity vocabulary is `equipment`, `team`, `location`, `system`, `person`, `party`, `product` (no customer/vendor split, no `company` type). The planned Odoo subjects are `res.partner` → `party` and `product.template` → `product`; other models and Business Central have no entity subject unless separately approved. D-S13-12 APPROVED: PostgreSQL `pg_trgm` (future V044) is used **only for bounded candidate retrieval** (`LIMIT 50`). **Jaro-Winkler remains the final similarity score**, and the thresholds are unchanged. **Merge proposals are evidence-versioned.** A rejected pair is suppressed for the same effective evidence fingerprint (versioned, tenant- and pair-bound SHA-256 over the normalized names, type and matching-policy version). It may be re-proposed exactly once when that evidence materially changes and the current match again falls in the proposal band. It never reopens because of redelivery, event identity or timestamps. **Pending proposals stay current (2026-10-06):** each proposal is attributed to the source alias whose evidence produced it. When that alias's evidence changes, its pending proposal is superseded (`evidence_changed`) and is never left approvable. A replacement is created only for a proposal-band result, and an existing alias is never silently re-linked. Terminal proposals (approved, rejected, superseded) are immutable history. The database binds automatic supersession to the resolver identity and approve / reject to the API identity. **S13-1 DONE (2026-10-06):** Odoo now stamps the adapter-owned, catalog-driven `_source_entity_type` / `_source_entity_name` carriers for `res.partner` → `party` and `product.template` → `product` only (none for `product.product`, the other models or Business Central). The resolver does not consume them yet. **S13-2 DONE (2026-10-06):** V044 (entity registry database authority) exists in source, frozen, and is NOT applied to real development. pg_trgm is a V044-owned prerequisite for candidate bounding only, proved disposable only. The `orqentra_resolve` bootstrap and grants are source tooling only (not provisioned; no credential). FORCE RLS is retained. **S13-3 DONE (2026-10-07), NOT MOUNTED:** the persistent registry core (`services/orqentra-resolve/src/entity-registry/`) implements the subject reader, the exact identity, the shared company-name normalizer, Jaro-Winkler, bounded pg_trgm candidate retrieval, the frozen classifier, the evidence digests, the PostgreSQL-authoritative birth / auto-link / proposal / evidence-change transactions, single-retry alias concurrency and a positive-only cache contract. It is proved on disposable PostgreSQL as `orqentra_resolve` only and is unreachable from the running service, whose behaviour (including `ent_proposed_<uuid>`) is unchanged. *(Superseded: "S13-4 (the mount) is next".)* **S13-4 DONE (2026-10-07), mounted in source, activation checked in OFF:** behind `ENTITY_REGISTRY_PERSISTENT_ENABLED` (default `false`; disabled = the legacy resolver, no database, no new variable), an enabled resolver verifies its `orqentra_resolve` posture and the frozen V044 contract at startup (fail closed), resolves every event that carries a valid approved entity subject through PostgreSQL (the cache is only a PostgreSQL-confirmed hint, so a merged canonical can never be emitted from a TTL), never degrades an eligible subject to the legacy placeholder on an infrastructure failure, keeps the legacy path for all other events, and emits within the unchanged resolved-event contract. Proved on disposable Kafka + Redis + PostgreSQL only; nothing deployed, no live credential. *(Superseded: "S13-5 (credential + runtime tooling) is next".)* **S13-5 DONE (2026-10-07), disposable-proven, nothing live:** `scripts/resolve-db-credential.ps1` manages ONLY the password of the bootstrapped `orqentra_resolve` role (CurrentUser-DPAPI store outside the repository, 48-character CSPRNG password, fail-closed posture / grant / V044 verification, a real scram proof, rotation with old-password refusal), and `scripts/resolve-runtime.ps1` with the resolver-only `docker-compose.resolve-db.yml` overlay is the ONE explicit activation path (child-only secret injection, readiness must prove the persistent registry healthy; `deactivate` returns to legacy). A stored credential never activates anything; tracked configuration stays disabled. No real credential was created and nothing was activated. **S13-5 DONE + VERIFIED (verification closeout 2026-10-08):** the least-privilege resolver grant gate is DIRECTLY proved non-vacuous (an unauthorized resolver privilege is refused with the closed `[refusal: GRANT_DRIFT]` class before anything starts; removing only that comparison is caught by the targeted grant-drift assertion itself, not by a follow-on failure); the earlier indirect grant-mutation evidence is superseded. **S13-6 DONE + PUSHED (2026-10-08), implemented in source, disposable-proven, NOT deployed:** the five frozen entity / proposal routes (`EntityRead` admin + analyst, `EntityManage` admin) run as `orqentra_api` under FORCE RLS with privacy-safe 404s, minimized DTOs (no evidence fingerprint, digest or attribution) and the row-locked, pending-only, target-survives merge transaction (alias move, one-hop retirement, sibling `entity_merged` supersession, in-transaction audit); V044 stays frozen and NOT applied live. **S13-7 DONE + PUSHED (2026-10-09), frontend only, NOT deployed:** the Entities page (filters, cursor Load more without a fake total, detail drawer with aliases and merged history) and the merge-review surface (admin-only, pending-only, direction-safe Approve / Reject with confirmation; analysts read-only) consume the unchanged S13-6 routes; no internal evidence field reaches the browser. **S13-8 DONE + VERIFIED + PUSHED (2026-10-10):** the whole path (S13-1 carriers → real Kafka → the real persistent resolver as `orqentra_resolve` → PostgreSQL V044 → the real API as `orqentra_api` → the real browser → approve / reject → resolver replay after the merge) is DISPOSABLE-PROVEN, with tenant isolation, a real 409, outage / redelivery and exact final counts; no production code changed and nothing live was touched. S13-9 (real-development cutover) is next, separately authorized.

**orqentra-classify** — Third normalization stage. **TARGET (approved D1):** classify is **not** a declaration authority.
- It keeps structural / envelope verification and rule execution.
- Declaration enforcement happens once, in `orqentra-validate`. No declaration version travels with events, so a second lookup could refuse an event validate had already accepted.
- Its permissive contract-lookup placeholder and the `CONNECTOR_UNDECLARED_EVENT_TYPE` synonym are retired (E4, done).

**CURRENT:**
- It verifies the resolved-topic envelope (terminal refusals to the canonical pipeline DLQ) and has no declaration lookup, membership check, database or declaration refusal (E4). Its rule set reads the canonical carrier `payload._source_event_type` only to classify.
- Validate is the sole declaration authority in committed source; E3/E4 are not deployed, so undeclared types are NOT yet rejected in real development. Runs the rule engine to assign `category`, `subcategory`, `preliminary_severity`, and `ai_tags`. Unmatched events are tagged `unclassified` and routed to the admin review queue rather than dropped. Determines priority vs bulk routing — critical/high events and events on active entities go to `classified.events.priority`; all others go to `classified.events.bulk`. Scales on `resolved.events` lag.

**orqentra-enrich** — Fourth and final normalization stage. Runs full graph traversal (up to 5 hops, Neo4j or AGE per tier) for priority events only — bulk events skip graph traversal and receive `downstream_entities: []`. Assembles the complete Universal Event and publishes to `normalized.events`. When a bulk event is later promoted into a causal chain by `orqentra-correlate`, a backfill message triggers retroactive enrichment for that specific event. Scales on `classified.events.priority` lag. **CURRENT implementation (target above):** enrich consumes the one `orqentra.pipeline.classified` topic and publishes to `orqentra.normalized.events`; the graph step is a placeholder that returns `downstream_entities: []` for priority events too, and there is no Redis cache, no AGE/Neo4j query and no backfill consumer yet.

**orqentra-store** — Consumes both `normalized.events` and `ai.anomalies`, joining on `event_id` within a 60-second Redis window before writing to ClickHouse. Batch-writes 500 events or every 100ms, whichever comes first. Commits Kafka offsets only as a per-partition CONTIGUOUS watermark of records whose rows are durably in ClickHouse (or deliberately skipped), fenced by consumer-group epoch, so a record that finishes first never commits past an earlier one still pending, failed or waiting in the join window; a failed write is retained and retried, never dropped. Delivery is at-least-once, not exactly-once: a replay can write the same `event_id` again, and `orqentra.events` (`ReplacingMergeTree(processing_time) ORDER BY (organization_id, category, event_time, event_id)`) converges such copies by `event_id` on merge and under `FINAL` — it does not deduplicate on `source_idempotency_key`. An anomaly whose event never arrives within 60 s of the anomaly's own arrival is skipped. Also writes RCA results and forecast evaluations from their respective AI topics.

**orqentra-graph** — Builds and maintains the entity dependency graph (Neo4j for Enterprise, PostgreSQL+AGE for Starter/Growth). Three-phase bootstrapping: (1) declarative dependencies seeded at connector registration, (2) co-occurrence inference run every 6 hours from available ClickHouse data, (3) retroactive backfill when new edges are discovered. All inferred edges carry `confidence_score` and `evidence_count`. The org-level `graph_maturity_score` (0.0–1.0) reflects overall graph reliability and is read by `orqentra-correlate` to weight graph context in RCA prompts. **CURRENT:** not implemented (`services/orqentra-graph` holds a README only), and no graph engine (AGE / Neo4j) is provisioned. Step 13's dependency-graph bootstrapping is **DEFERRED until the Step 12 graph engine exists**. The Step 13 registry supplies the stable inputs it will need: canonical ids, types, aliases and merge outcomes.

**orqentra-vector** — Makes the final embedding decision after consuming both `normalized.events` and `ai.anomalies`, joining on `event_id` within a 60-second Redis window. Embedding policy applied with the final anomaly score — not the preliminary score. Listens to `ai.anomaly_score_updates` to retroactively embed events whose scores later cross the threshold. Writes embeddings to Pinecone. The selective policy (critical/high always; warning only if `anomaly_score > 0.5`; all events for Enterprise) reduces embedding costs by 85%.

**orqentra-anomaly** — C# service and the sole anomaly scoring authority. Consumes `normalized.events`, computes `anomaly_score` using `event_time` hour-of-day and day-of-week multipliers from Redis baselines (rebuilt from ClickHouse every 24h). Sets `final_severity = max(preliminary_severity, derived_from_score)`. Publishes to `ai.anomalies`. On baseline rebuilds, publishes score deltas >0.15 to `ai.anomaly_score_updates` for retroactive embedding evaluation.

**orqentra-correlate** — The AI reasoning engine. Triggered by `final_severity = critical/high` events. Queries `event_with_context` ClickHouse view (not raw events) to get event-time context alongside current org state. Traverses Neo4j/AGE for entity neighborhood, searches Pinecone for similar past incidents, then calls Claude (`claude-sonnet-4-20250514`) for structured RCA within 5 seconds. Downweights graph context when `graph_maturity_score < 0.5`. Deduplicated via Redis lock per `correlation_id`. When a bulk-tier event is referenced in a causal chain, triggers backfill enrichment via `orqentra-enrich`.

**orqentra-forecast** — C# service evaluating active forecast models every 15 minutes (Quartz.NET scheduler). Checks antecedent signals in ClickHouse, calculates probability from historical co-occurrence, fires alerts when probability exceeds threshold. Weekly auto-discovery job proposes new models from recurring incident patterns.

**orqentra-realtime** — Manages all WebSocket connections and SSE streams. Subscribes to Redis pub/sub channels for every active org. Applies per-client filters and pushes events to connected dashboard clients. Uses Redis connection registry for horizontal scaling (no sticky sessions required).

**orqentra-notify** — Evaluates alert rules against incoming events. Delivers notifications via email (AWS SES), Slack, SMS (Twilio), mobile push (FCM), webhook, Teams, or PagerDuty. Manages escalation chains — re-alerts additional channels if event remains unacknowledged after a configured delay.

**orqentra-api** — C# / .NET 8 REST API server and a protected resource API. It validates IAM-issued JWTs independently, sets PostgreSQL tenant (RLS) context from the token, and applies resource authorization before serving tenant-facing data. It never hashes passwords, issues JWTs, or writes `user_sessions`/refresh tokens, and it does not directly mutate IAM-owned identity records (it may expose read-only identity views). Serves 112 tenant-facing REST endpoints, plus 2 super-admin/provisioning endpoints, for 114 total HTTP endpoints. WebSocket, SSE, and Agent gRPC are separate protocols and are not counted as REST endpoints. Cache-aside pattern on all reads (Redis → ClickHouse/PostgreSQL fallback). Also serves SSE streaming for the executive console using `Anthropic.SDK`.

**orqentra-reports** — Consumes RCA results from Kafka. Generates structured incident reports (PostgreSQL) and PDF exports (Puppeteer headless Chrome). Uploads PDFs to S3 and returns pre-signed URLs (24-hour expiry).

**orqentra-provision** — Orchestrates all tenant lifecycle events: onboarding, plan upgrades, GDPR deletion. Uses saga pattern with compensation — if any provisioning step fails, all prior steps are reversed. Touches PostgreSQL, ClickHouse, Kafka, Redis, Neo4j/AGE, and Pinecone.

### Inter-Service Communication

| Pattern | When Used |
|---------|-----------|
| Kafka (async) | Default inter-service communication — events, AI results, notifications |
| HTTP (sync) | Gateway → orqentra-api and orqentra-iam for real-time API responses; and connector execution inside `orqentra-api` → `orqentra-ingest`, where an acknowledgement is required before a dispatch claim and checkpoint may advance |
| Redis Pub/Sub | orqentra-realtime pushing to WebSocket clients |
| gRPC (sync, mTLS) | Native Agent → orqentra-ingest for high-throughput streaming |

All Kafka messages must include the five envelope headers `schema_version`, `organization_id`, `request_id`, `service_name` and `produced_at` (see `/contracts/kafka-message-headers.md`). The `schema_version` header is the Kafka envelope version `"1"`, distinct from the UES body version `"1.0.0"`; `service_name` names the service that published the record and `produced_at` is that publication's time. The five pipeline producers emit them. `orqentra-validate` verifies all five on every raw record (requiring `service_name = orqentra-ingest`, an integrity check rather than authentication, and header `organization_id` equal to the body's) and refuses a broken envelope, a null value or malformed JSON to the DLQ before any other work, loss-safely; `orqentra-resolve` does the same on the validated topic (requiring `service_name = orqentra-validate`) before any entity or routing lookup, and throws — never DLQs — on a dependency or publish failure; `orqentra-classify` applies the same five-header verification to the resolved topic (requiring `service_name = orqentra-resolve`), refusing structural and body defects and a header/body organization mismatch before its event-type contract check or rule engine, and throws — never DLQs — on a rule-engine or classified-publish failure; `orqentra-enrich` applies the same five-header verification to the classified topic (requiring `service_name = orqentra-classify`), refusing structural and ingress-body defects and a header/body organization mismatch before its graph step, refusing a final Universal Event that fails the UES schema as `UES_VALIDATION_FAILURE`, and throws — never DLQs — on a graph-step or normalized-publish failure. Refusals go to the one pipeline DLQ `orqentra.dlq.pipeline`, whose canonical metadata-only record (`contracts/pipeline-dlq-record.schema.json`: no raw event, source coordinates, organization only when verified) is delivered for validate, resolve, classify and enrich. `request_id` is tracing metadata only: one bounded opaque id (`^[A-Za-z0-9._:-]{1,128}$`) per HTTP connector operation, carried on every event that operation dispatches (each event keeps its own `event_id`), sent to `orqentra-ingest` as `X-Request-Id` and canonicalized there before Kafka; invalid or missing ids are replaced, never rejected, and non-HTTP execution lets ingest mint one. There is no OpenTelemetry trace propagation today. Services discover each other via Kubernetes DNS — URLs are never hardcoded.

### Observability

All services emit: structured JSON logs (pino, shipped to CloudWatch → Loki), Prometheus metrics (exposed on `/metrics:9090`), and OpenTelemetry traces (Jaeger in dev, AWS X-Ray in production).

**Key Grafana/CloudWatch alerts:**

| Alert | Condition | Severity |
|-------|-----------|---------|
| Kafka consumer lag | >30s on any shared topic | P1 |
| RCA generation failure rate | >10% in 5-minute window | P1 |
| Claude API error rate | >20% in 5-minute window | P2 |
| ClickHouse write failure | Any batch write failure | P1 |
| Pod restart loop | CrashLoopBackOff any service | P1 |

### Deployment

- **Kubernetes namespaces:** `orqentra-prod`, `orqentra-staging`, `orqentra-monitoring`, `orqentra-infra`
- **Strategy:** RollingUpdate with `maxUnavailable: 0` — zero-downtime deployments guaranteed
- **Autoscaling:** HPA on Kafka consumer lag and CPU utilization per service
- **Release gate:** Automated rollback if error rate >5% within 5 minutes of deployment

---

## 12. Database Architecture

### Why Polyglot Persistence

Orqentra uses five specialized databases plus two infrastructure components — each chosen for a specific data type and access pattern. Kafka is an event streaming platform, not a database; S3 is object storage used as the warm/cold/archive tier behind ClickHouse, not a standalone database. The true database count is five.

| System | Category | Role | Key Optimization |
|--------|----------|------|-----------------|
| **PostgreSQL 16** | Relational database | Orgs, users, config, entity registry, tenant plans | Row-level security per tenant |
| **ClickHouse** | Columnar analytics database | Event store — 4-tier tiered storage | 30d hot NVMe → 180d warm S3 → 2yr cold S3 → Glacier |
| **Neo4j** (Enterprise) / **PostgreSQL + AGE** (Starter/Growth) | Graph database | Entity dependency graphs — tier-conditional | Neo4j for Enterprise only; AGE reuses existing PostgreSQL at zero extra cost |
| **Redis 7** | In-memory cache | Cache + real-time pub/sub | Per-tenant memory quotas and key namespacing |
| **Pinecone** | Vector database | Semantic similarity search | Selective embedding policy — 15% of events only (85% cost reduction) |
| **Apache Kafka** | Event streaming platform *(not a database)* | Durable inter-service message bus | Tenant-weighted partitioning, byte-rate quotas |
| **S3 + Parquet** | Object storage *(ClickHouse archive tier, not a standalone DB)* | Warm/cold/archive event storage | Auto-tiered by ClickHouse TTL + S3 lifecycle rules |

### Scale Projections

| Metric | Year 1 | Year 2 | Year 3 |
|--------|--------|--------|--------|
| Tenants | 50 | 200 | 500 |
| Avg events/tenant/day | 500K | 1M | 2M |
| Total events/day | 25M | 200M | 1B |
| Hot NVMe needed | ~150 GB | ~1.2 TB | ~6 TB |
| Naive storage cost | ~$2K/mo | ~$16K/mo | ~$40K/mo |
| **Optimized storage cost** | **~$400/mo** | **~$1.6K/mo** | **~$3K/mo** |

### ClickHouse 4-Tier Storage

```
TIER 1 — HOT (0–30 days)
  Storage:  NVMe SSD (local)
  Speed:    Sub-second on any filter · Cost: ~$0.10/GB/month
  Use:      Live dashboard, active RCA, real-time alerts
            │ TTL: 30 days → auto-migrated by ClickHouse storage policy
            ▼
TIER 2 — WARM (30–180 days)
  Storage:  S3 Standard (ClickHouse S3 engine — direct query)
  Speed:    1–5 seconds · Cost: ~$0.023/GB/month
  Use:      Forecast patterns, historical RCA context
            │ TTL: 180 days → S3 lifecycle transitions
            ▼
TIER 3 — COLD (180 days – 2 years)
  Storage:  S3 Standard-IA, queried via AWS Athena
  Speed:    5–30 seconds · Cost: ~$0.0125/GB/month
  Use:      Compliance, long-range trends
            │ TTL: 2 years → S3 lifecycle transitions
            ▼
TIER 4 — ARCHIVE (2+ years)
  Storage:  S3 Glacier Instant Retrieval
  Speed:    Minutes (restore first) · Cost: ~$0.004/GB/month
  Use:      Legal holds, regulatory compliance
  Delete:   After configured legal retention period, default 7 years pending jurisdiction-specific legal review.
```

**Cost savings:** 90–95% vs naive all-NVMe design.

### Tenant Tier Model

| Feature | Starter | Growth | Enterprise |
|---------|---------|--------|-----------|
| Events/day limit | 100,000 | 2,000,000 | Unlimited |
| ClickHouse | Shared cluster | Shared cluster | Dedicated namespace |
| Graph engine | PostgreSQL + AGE | PostgreSQL + AGE | Dedicated Neo4j |
| Embedding policy | Critical/High only | Critical/High only | Full (all events) |
| Kafka | Shared partitions | Shared partitions | Dedicated topics |
| Redis quota | 512 MB | 2 GB | 8 GB |
| Hot retention | 30 days | 90 days | 365 days (configurable) |
| Max concurrent CH queries | 2 | 10 | Unlimited |
| Query timeout | 30s | 60s | 120s |
| SLA uptime | 99.5% | 99.9% | 99.95% |

### PostgreSQL Key Tables

| Table | Purpose |
|-------|---------|
| `organizations` | Tenant registry — top of all FK chains |
| `tenant_plans` | Plan definitions with all tier limits and routing config |
| `org_quotas` | Per-org enforced limits — drives all routing decisions |
| `users` | Accounts, roles, MFA state |
| `user_sessions` | Active refresh token store |
| `connectors` | Data source registrations with event type contracts (no credentials — stored in Vault) |
| `entity_canonical` | Master canonical entity record per org |
| `entity_aliases` | Every source-side identifier mapped to a canonical entity with confidence score |
| `entity_merge_proposals` | Pending entity merge suggestions for admin review |
| `alert_rules` | Event routing and notification rules |
| `forecast_models` | AI forecast model definitions |
| `incident_reports` | Auto-generated post-incident reports |
| `audit_log` | Immutable 7-year action record |

### Redis Key Namespace Map

```
orqentra:routing:{org_id}                    → DB routing config (TTL 300s)
orqentra:health:{org_id}                     → Org health snapshot (TTL 30s)
orqentra:events:live:{org_id}                → Live event feed sorted set (TTL 15min)
orqentra:forecasts:active:{org_id}           → Active forecasts (TTL 300s)
orqentra:session:{session_id}                → User session hash (TTL 900s sliding)
orqentra:ws:clients:{org_id}                 → Active WebSocket connection IDs
orqentra:ratelimit:{org_id}:{ep}:{win}       → API rate limit counter
orqentra:entity:{org_id}:{entity_id}         → Cached entity metadata (TTL 600s)
orqentra:graph:impact:{org_id}:{entity_id}   → Downstream impact result (TTL 300s)
orqentra:baseline:{org_id}:{entity}:{metric} → Anomaly baseline model (TTL 86400s)
orqentra:throttle:{org_id}                   → Ingestion throttle flag (TTL to midnight UTC)
```

### Pinecone — Selective Embedding Policy

```
Embed:
  severity == 'critical'             → always
  severity == 'high'                 → always
  severity == 'warning'              → only if anomaly_score > 0.5
  category == 'security'             → always (regardless of severity)
  org embedding_policy == 'full'     → all events (Enterprise override)

Skip:
  severity == 'info'                 → never embed
  severity == 'warning'              → skip if anomaly_score ≤ 0.5

Cost impact (500 tenants):
  All events:    ~$690K/month
  Selective 15%: ~$63K/month   → 91% savings
```

### Kafka Topics

| Topic | Retention | Producers | Consumers |
|-------|-----------|-----------|----------|
| `orqentra.raw.events.*` | 7 days | Connectors/agents via orqentra-ingest | orqentra-validate |
| `orqentra.validated.events.*` | 3 days | orqentra-validate | orqentra-resolve |
| `orqentra.resolved.events.*` | 3 days | orqentra-resolve | orqentra-classify |
| `orqentra.classified.events.priority.*` | 3 days | orqentra-classify | orqentra-enrich (full graph) |
| `orqentra.classified.events.bulk.*` | 3 days | orqentra-classify | orqentra-enrich (no graph) |
| `orqentra.normalized.events.*` | 30 days | orqentra-enrich | orqentra-store, orqentra-graph, orqentra-vector, orqentra-anomaly, orqentra-correlate, orqentra-realtime |
| `orqentra.ai.anomalies.*` | 90 days | orqentra-anomaly | orqentra-store, orqentra-vector, orqentra-realtime, orqentra-notify |
| `orqentra.ai.anomaly_score_updates.*` | 30 days | orqentra-anomaly | orqentra-vector (retroactive embedding) |
| `orqentra.ai.correlations.*` | 90 days | orqentra-correlate | orqentra-store, orqentra-realtime, orqentra-notify, orqentra-reports |
| `orqentra.ai.forecasts.*` | 365 days | orqentra-forecast | orqentra-store, orqentra-realtime, orqentra-notify |
| `orqentra.alerts.outbound.*` | 7 days | orqentra-notify | Delivery gateways |
| `orqentra.enrich.backfill` | 7 days | orqentra-correlate | orqentra-enrich (retroactive graph enrichment) |
| `orqentra.audit.log` | 7 years | All services | S3 sink |
| `orqentra.embedding.dlq` | 30 days | orqentra-vector | Retry processor |
| `orqentra.dlq.pipeline` | 30 days | orqentra-validate, orqentra-resolve, orqentra-classify, orqentra-enrich | None — operator review/replay NOT IMPLEMENTED. Canonical record (`contracts/pipeline-dlq-record.schema.json`) delivered for validate, resolve, classify and enrich |

### Database Communication Rules

> **Rule 1:** Databases never talk to each other directly. Only services communicate with databases.
> **Rule 2:** Kafka is always written first — before any database.
> **Rule 3:** Redis is always written last — after all durable database writes are confirmed.
> **Rule 4:** PostgreSQL drives all routing decisions — all other databases follow its configuration.

**Write Order (for consistency):**
1. Kafka first — delivery guarantee before any DB write
2. ClickHouse second — primary event store confirmed
3. Neo4j/AGE third — graph enrichment (references event_ids that must exist)
4. Pinecone fourth — semantic index (rebuildable if missing)
5. PostgreSQL fifth — operational metadata
6. Redis last — always derived from confirmed durable data

**Source of Truth Hierarchy:**
1. ClickHouse → absolute truth for event data
2. PostgreSQL → truth for org config and identity
3. Neo4j/AGE → truth for entity relationships (derivable from ClickHouse)
4. Pinecone → derived from ClickHouse events (rebuildable)
5. Redis → derived cache (rebuildable from all above)

### Noisy Neighbor Protections

| Layer | Mechanism |
|-------|-----------|
| ClickHouse | Per-org user with `max_concurrent_queries` + `max_execution_time` |
| Kafka | Per-org byte-rate quota (1 MB/s Starter, 10 MB/s Growth) |
| Redis | Per-org memory budget with key TTL discipline |
| Pinecone | Per-org vector count limit in `org_quotas` |
| API Gateway | Per-org rate limits per endpoint group per tier |

---

## 13. API Architecture

### API Protocols

| Layer | Protocol | Purpose | Clients |
|-------|----------|---------|---------|
| REST API | HTTPS/JSON | Synchronous request-response | Web, mobile, .NET SDK, integrations |
| WebSocket | WSS | Bidirectional real-time | Live dashboard |
| SSE | HTTPS | Server-to-client streaming | Executive console, event streams |
| Webhook Receiver | HTTPS POST | Inbound events from source systems | Slack, Jira, Zoom, GitHub |
| Agent gRPC | gRPC + mTLS | High-throughput infrastructure events | Orqentra Native Agent |

### Base URLs

```
REST:      https://api.{region}.orqentraiq.io/v1
WebSocket: wss://realtime.{region}.orqentraiq.io/v1
SSE:       https://stream.{region}.orqentraiq.io/v1
Webhooks:  https://webhooks.{region}.orqentraiq.io/v1
Agent:     orqentra-agent.{region}.orqentraiq.io:443

Regions: me-south (Bahrain) · eu-west (Frankfurt) · us-east (Virginia)
```

### Gateway Flow

```
Client Request
    │
    ▼
API Gateway (Kong)
    ├── TLS 1.3 termination
    ├── JWT RS256 validation (15-min tokens)
    ├── OPA authorization (role + org + resource)
    ├── Rate limit check (per org, per endpoint, per tier)
    ├── Request ID injection (traced through all services)
    ├── Audit log write (Kafka audit.log topic)
    └── Route to target microservice
```

### Standard Response Envelope

```json
{
  "data": {},
  "meta": {
    "request_id":      "req_uuid",
    "timestamp":       "2026-05-13T14:32:00.000Z",
    "api_version":     "1",
    "organization_id": "org_abc123"
  },
  "pagination": {
    "total": 1847, "limit": 50,
    "cursor": "eyJ...", "has_more": true
  },
  "errors": []
}
```

### Design Conventions

| Convention | Rule |
|-----------|------|
| Resource naming | Plural nouns, lowercase, hyphens: `/v1/alert-rules` |
| Pagination | Cursor-based — stable for time-series data |
| Timestamps | ISO 8601 UTC always |
| IDs | UUID v4 lowercase with hyphens |
| Idempotency | All POST requests accept `Idempotency-Key` header |
| Versioning | Path-based `/v1/...` + `X-Orqentra-API-Version: 1` header |

### Authentication

| Token | Format | Expiry | Storage |
|-------|--------|--------|---------|
| Access Token | JWT RS256 | 15 minutes | Memory only |
| Refresh Token | Opaque `selector.secret`, Argon2id verifier (approved target — not yet implemented) | 7 days sliding | HttpOnly Secure cookie |
| Machine Token | JWT RS256 | 1–730 days | Environment / Key Vault |
| Agent Certificate | X.509 mTLS | 1 year | Agent binary (pinned) |

**Authentication flow:**
```
1. POST /v1/auth/login      → { access_token, expires_in: 900 } + Set-Cookie: orqentra_refresh
2. GET  /v1/events          → Authorization: Bearer {access_token}
3. POST /v1/auth/refresh    → { access_token } (cookie auto-sent, token rotated)
4. POST /v1/auth/logout     → session revoked and refresh cookie cleared
```

All `/v1/auth/*` endpoints are served by `orqentra-iam` and routed to it by Kong. The resource API (`orqentra-api`) issues no tokens; it only validates IAM-issued access tokens on `/v1/...` resource requests.

**Tenant selection at sign-in.**

`POST /v1/auth/login` takes `companyName`, `email` and `password`. It does not take an organization
UUID: requiring one meant every new user had to be handed a 36-character identifier out of band
before they could sign in for the first time.

The company name is a SELECTOR, not authority — exactly as the UUID was. Naming an organization
proves nothing; an active `organization_memberships` row is what authorizes the tenant claim.

Three rules make the selector safe:

1. **Resolution is all-or-nothing, and never disclosed.** A name that matches no active
   organization and a name that matches more than one both produce the same generic `401` as a
   wrong password, and login spends the same Argon2id work either way. There is no endpoint,
   autocomplete or error message that reveals whether a company exists — one would turn the sign-in
   form into a customer directory.
2. **Comparison is normalized, identically in three places.** NFKC, whitespace runs collapsed to a
   single space, trimmed, lowercased, with the Greek final sigma and `U+0130` folded explicitly
   because JavaScript's full case mapping and .NET's simple case mapping otherwise disagree.
   TypeScript (IAM) and C# (API) are pinned against a shared vector set in
   `contracts/company-name-normalization.vectors.json`; the SQL form is a pre-filter only, and a
   disagreement there can only drop a candidate, which fails login closed.
3. **The rename cannot create an ambiguity.** Two active organizations whose names normalize alike
   would lock BOTH tenants out, which made renaming a cross-tenant weapon. `PATCH
   /v1/organizations/me` is therefore admin-only, serializes on a PostgreSQL advisory lock keyed on
   the normalized target name, refuses a colliding rename with `409 ORGANIZATION_NAME_CONFLICT`,
   and writes a fail-closed audit row in the same transaction. An organization may always restyle
   the case or spacing of its own name.

The rate-limit bucket for a password attempt is keyed on the account alone, not on
(tenant, account): the bucket is charged before the company name is resolved, so no tenant is known
yet, and keying it by tenant would hand an attacker a fresh budget for every name they typed.

### Role Permission Matrix

| Endpoint Group | Admin | Executive | Manager | Analyst | Employee |
|---------------|:-----:|:---------:|:-------:|:-------:|:--------:|
| GET /v1/events (all depts) | ✓ | ✓ | Own dept | ✓ | ✗ |
| POST /v1/ai/rca | ✓ | ✓ | ✓ | ✓ | ✗ |
| POST /v1/ai/query (console) | ✓ | ✓ | ✗ | ✗ | ✗ |
| GET /v1/dashboard/kpis | ✓ | ✓ | ✗ | ✗ | ✗ |
| POST /v1/connectors | ✓ | ✗ | ✗ | ✗ | ✗ |
| POST /v1/alert-rules | ✓ | ✗ | ✓ | ✗ | ✗ |
| GET /v1/audit-log | ✓ | ✓ | ✗ | ✗ | ✗ |

### Rate Limits by Tier

| Endpoint Group | Starter | Growth | Enterprise |
|---------------|---------|--------|-----------|
| General API (GET) | 100/min | 500/min | 2,000/min |
| Write operations | 20/min | 100/min | 500/min |
| AI endpoints | 5/min | 20/min | 100/min |
| Dashboard/health | 60/min | 300/min | Unlimited |
| WebSocket connections | 2 | 10 | 50 |

### Complete Endpoint Index

| Group | REST Endpoints |
|-------|--------------|
| Auth | 14 |
| Events | 13 |
| Dashboard & Health | 11 |
| AI & Intelligence | 15 |
| Connectors & Agents | 15 |
| Organizations & Users | 18 |
| Alerts & Notifications | 18 |
| Entities | 8 |
| **Total REST** | **112** |

> **Additional protocols** (not counted as REST): WebSocket (`WSS /v1/realtime`), SSE (`GET /v1/events/stream`, `POST /v1/ai/query` with `stream:true`), and Agent gRPC (`EventStream`, `Heartbeat`) are separate real-time protocols served alongside the REST API. The 112 REST endpoint count is the authoritative number for the `orqentra-api` service. The 2 additional endpoints in the Entities group that route to admin-only provisioning flows bring the accessible total to **114 across all client types** when including super-admin routes.

### Key Endpoint Groups

**Events API** — `GET /v1/events`, `GET /v1/events/{id}/causal-chain`, `GET /v1/events/{id}/similar`, `PATCH /v1/events/{id}/resolve`, `GET /v1/events/stream` (SSE), `GET /v1/events/unclassified` (admin review queue)

**Entities API** — `GET /v1/entities`, `GET /v1/entities/{id}`, `PATCH /v1/entities/{id}`, `GET /v1/entities/proposals`, `POST /v1/entities/proposals/{id}/approve`, `POST /v1/entities/proposals/{id}/reject`

**AI & Intelligence API** — `POST /v1/ai/rca` (202 async, 2–5 seconds), `GET /v1/ai/forecasts`, `POST /v1/ai/query` (executive console, SSE streaming), `GET /v1/ai/knowledge`

**Dashboard API** — `GET /v1/dashboard/health` (Redis cached, ~3ms), `GET /v1/dashboard/kpis`, `GET /v1/dashboard/forecasts`, `WSS /v1/realtime`

**WebSocket Server → Client Messages:**
```json
{ "type": "event.new",         "payload": { /* OrqentraEvent */ }}
{ "type": "health.updated",    "payload": { /* OrgHealth */ }}
{ "type": "anomaly.detected",  "payload": { "entity_name": "Machine 3", "anomaly_score": 0.76 }}
{ "type": "correlation.formed","payload": { "root_cause": "WAN1 failure", "confidence": 0.94 }}
{ "type": "forecast.updated",  "payload": { "probability": 0.74, "timeframe_days": 12 }}
```

### Supported Connector Types

| Type | Category | Transport |
|------|----------|---------|
| `odoo`, `sap`, `dynamics365_business_central` | business_system | REST polling |
| `slack`, `jira`, `zoom`, `microsoft_teams` | business_system | Webhook + API |
| `gmail`, `exchange` | business_system | IMAP/Graph API |
| `siemens_s7`, `scada_generic` | industrial_system | gRPC Agent / MQTT |
| `wazuh` | it_infrastructure | REST polling |
| `orqentra_agent` | it_infrastructure | gRPC mTLS |

### Notification Delivery Channels

| Type | Notes |
|------|-------|
| `email` | HTML with AI context (AWS SES) |
| `slack` | Rich Slack message |
| `sms` | Plain text, 160 chars (Twilio) |
| `phone_call` | Enterprise only (Twilio) |
| `webhook` | Full event JSON payload |
| `teams` | Adaptive Card |
| `mobile_push` | All registered devices (FCM) |
| `pagerduty` | Enterprise only |

---

## 14. Security & Compliance

### Security Architecture

- **Encryption in transit and at rest:** All data encrypted in transit using TLS 1.3 and at rest using AES-256. Orqentra manages encryption keys on behalf of tenants — clients do not hold their own keys by default. Bring-your-own-key (BYOK) via AWS KMS is planned for Enterprise tier.
- **Multi-tenant isolation:** Complete data separation between organizations at database level (PostgreSQL RLS, ClickHouse per-org users with row policies, dedicated Neo4j for Enterprise)
- **Role-based access control:** Granular permissions by role, department, and data category
- **Multi-factor authentication:** Mandatory for all executive and admin accounts (TOTP)
- **Audit logging:** Every data access, query, and configuration change logged immutably to ClickHouse (retention period subject to legal review — see GDPR note below)
- **Zero-trust network:** No implicit trust between internal services (Istio mTLS)
- **Credentials:** All connector credentials stored in HashiCorp Vault, never in application databases

### Compliance Targets

| Framework | Applicability |
|-----------|--------------|
| GDPR | European Union clients — data residency, right to deletion, consent management |
| SOC 2 Type II | US enterprise clients — security, availability, confidentiality controls |
| ISO 27001 | Global enterprise standard — information security management |
| PDPL (Saudi Arabia) | Gulf region clients — personal data protection compliance |
| DIFC / ADGM | UAE financial services clients — data governance requirements |
| HIPAA | Healthcare clients — protected health information handling |

### AI Governance

- **Explainable AI:** Every AI output includes an evidence chain, confidence level, and the specific event IDs that contributed to the conclusion
- **Human oversight:** All critical AI recommendations require human acknowledgment before action
- **AI auditability:** Every AI inference is logged with: input event IDs, retrieved KB entries, graph context summary, model name and version, prompt template version, confidence score, and full output. This log is immutable and available for compliance review.
- **Ethical safeguards:** Employee intelligence features require explicit org-level consent and per-employee transparency notifications
- **No black-box outputs:** The system cannot produce a score or prediction without storing the evidence that generated it

### GDPR Deletion SLA

```
Deletion order (target: 72-hour SLA from request receipt):
  1. PostgreSQL  → DELETE WHERE organization_id = $org
  2. ClickHouse  → DROP PARTITION per-org per-month
  3. Neo4j/AGE   → DETACH DELETE all nodes for org
  4. Redis       → SCAN + DEL all orqentra:*:{org_id}:* keys
  5. Pinecone    → deleteMany by organization_id filter
  6. S3          → aws s3 rm prefix --recursive
  7. Kafka       → log compaction removes org records within retention window

Audit trail of the deletion operation itself is retained.
```

> **Retention period note:** The retention period for audit logs and the deletion audit trail (currently implemented as 7 years) should be validated with qualified legal counsel for each jurisdiction in which Orqentra operates. GDPR Article 17 establishes a right to erasure, but Article 17(3) provides exceptions for legal obligations — the appropriate retention period depends on the specific legal obligations applicable to each deployment. This document does not constitute legal advice, and the 7-year figure is an engineering implementation choice pending formal legal review.

---

## 15. Tenant Lifecycle

### Onboarding Flow

```
1. Sales → account created in Orqentra (admin invited)
2. Admin logs in → sets up org profile (timezone, settings)
3. Admin registers connectors (1–3 per category recommended to start)
4. Data starts flowing → first dashboard populated
5. Admin invites team (executives, managers, analysts)
6. Alert rules configured (default rules provided as templates)
7. Early anomaly insights and low-confidence forecast signals available after 30 days
8. Production-grade forecast engine active at 90 days — full intelligence operational
```

### Plan Upgrade Flow (Growth → Enterprise)

```
Admin requests upgrade → /v1/organizations/me/plan/upgrade
  → Sales contacted for custom pricing
  → Plan updated in PostgreSQL tenant_plans + org_quotas
  → Graph engine migration triggered (AGE → Neo4j):
      1. Neo4j AuraDB provisioned
      2. Graph data migrated (dual-write period)
      3. graph_engine column updated to 'neo4j'
      4. AGE graph retained 30 days for rollback
      5. AGE graph dropped after 30 days
  → Kafka dedicated topics provisioned
  → ClickHouse dedicated namespace created
  → Redis memory budget increased
```

### Offboarding / GDPR Deletion

See Section 14 — GDPR Deletion SLA.

---

## 16. Go-To-Market Strategy

### Beachhead Market — Gulf Region (Year 1)

**Target:** UAE and KSA manufacturing and logistics companies with 500–5,000 employees.

**Why Gulf manufacturing:**
- High operational complexity — SCADA + ERP + IT all running simultaneously
- Low existing correlation capability (siloed teams)
- High willingness to pay for AI-driven operational intelligence
- Regulatory push for digital transformation (Saudi Vision 2030, UAE AI Strategy)
- Less competition from established Western enterprise vendors
- Quantifiable downtime costs create clear ROI narrative

**Typical customer:** A UAE manufacturing conglomerate with 3 production facilities, SAP ERP, multiple SCADA systems, a Wazuh SIEM already deployed, and an IT team managing 200+ network devices. They currently spend 2–6 hours per major incident manually correlating signals across 5 systems.

### Expansion Sequence

| Phase | Region | Target Segment |
|-------|--------|---------------|
| Year 1 | Lebanon + Gulf (UAE, KSA) | Manufacturing, logistics, facility management |
| Year 2 | Europe (Germany, Netherlands, UK) | Industrial manufacturing, mid-market enterprise |
| Year 3+ | North America + Southeast Asia | Enterprise, healthcare, financial services |

### Pricing Model

| Tier | Target Customer | Pricing | Value Metric |
|------|----------------|---------|-------------|
| Starter | SMB, <100K events/day | $500–2K/mo | Event volume |
| Growth | Mid-market, <2M events/day | $2K–8K/mo | Event volume + users |
| Enterprise | Large enterprise | $8K–50K+/mo | Custom — value-based |

### Sales Motion

- **Design partner program:** 3–5 anchor clients given heavy discount in exchange for deep collaboration and case study rights
- **Demo-led sales:** The root cause correlation demo is the primary sales tool — one real incident traced in real time closes deals
- **ROI calculator:** Quantify downtime cost reduction based on client's historical incident frequency
- **Land and expand:** Enter with 3–4 integrations, expand to full platform as trust builds
- **Channel:** Direct enterprise sales + channel partners (IT integrators in Gulf region)

### Value Proposition by Stakeholder

| Stakeholder | ROI Driver |
|-------------|-----------|
| CTO / IT Director | Reduce MTTR by 60–80%. Single pane of glass across all systems. Automated post-mortem reports. |
| Operations Director | Prevent 30–50% of unplanned production shutdowns. Forecast engine acts before damage occurs. |
| CFO / CEO | Quantify operational risk in financial terms. Natural language queries — no SQL, no dashboards. |
| Security Team | Wazuh alerts correlated with operational context — full picture, not isolated security events. |

---

## 17. Competitive Advantage

### Competitive Landscape

| Competitor Type | What They Do | What They Miss |
|----------------|-------------|---------------|
| IT Monitoring (Splunk, Datadog) | Monitor tech infrastructure | No business context, no cross-layer correlation |
| ERP Analytics | Analyze business data inside ERP | Blind to infrastructure and communication layers |
| BI Tools (Power BI, Tableau) | Visualize historical data | No real-time correlation, no causation, no forecasting |
| SCADA Historians | Record industrial data | Isolated from business and IT context |
| AIOps (Moogsoft, BigPanda) | IT-centric event correlation | IT + IT only — no industrial or business layer |
| AI Chatbots (generic) | Answer questions from general knowledge | No organizational event data or memory |

### vs. Traditional OT Monitoring (Claroty, Dragos)

| | Traditional OT Tools | Orqentra |
|--|---|---|
| Scope | Industrial systems only | All three categories: industrial + IT + business |
| Root cause | Within OT environment | Across all systems simultaneously |
| Business context | None | Full ERP/financial/customer impact |
| AI capability | Rule-based alerts | LLM-powered root cause + natural language |
| Forecast | None | Predictive failure models from historical patterns |

### vs. SIEM Platforms (Splunk, Elastic)

| | SIEM Platforms | Orqentra |
|--|---|---|
| Focus | Security events | Operational intelligence (security is one input) |
| Correlation | Log-based | Semantic AI correlation across structured + unstructured |
| Audience | Security analysts | Operations, IT, management, executives |
| Query interface | SPL/KQL (technical) | Natural language (executive-friendly) |

### The Orqentra Moat

**Primary moat — The Universal Event Store:** After 12 months of operation, Orqentra contains a normalized, cross-system event history of the entire organization that no competitor can replicate without starting from zero.

**Secondary moats:**
- Normalization engine depth — years of integration work across dozens of system types
- Dependency map accuracy — improves continuously as more events are processed
- Forecast model calibration — becomes more accurate with each passing month
- Knowledge base breadth — every incident adds to irreplaceable institutional memory
- Switching cost — replacing Orqentra means losing years of organizational intelligence

---

## 18. Key Business Metrics

### Product Health Metrics

| Metric | Target | Measurement |
|--------|--------|-------------|
| Time to first insight | < 30 days from onboarding | Days until first forecast model fires |
| RCA accuracy | > 80% confirmed correct | User confirmation rate on RCA results |
| Forecast accuracy | > 75% | Forecasts where predicted event occurred |
| MTTD improvement | 60%+ vs baseline | Avg MTTD at 90d vs MTTD at day 1 |
| MTTR improvement | 50%+ vs baseline | Avg MTTR at 90d vs MTTR at day 1 |
| KB utilization | > 20% of RCAs use KB | KB entries cited in RCA similar incidents |

### Platform Performance Targets

Performance is broken into five distinct stages. Each has a different latency profile. These are targets, not contractual guarantees at launch — early production deployments should instrument and validate against these baselines.

**Stage 1 — Raw event display (source → dashboard, preliminary severity)**

| Metric | Target | Notes |
|--------|--------|-------|
| P95 source-to-dashboard latency | < 400ms | Preliminary event visible before anomaly scoring completes |
| P99 source-to-dashboard latency | < 800ms | Includes pipeline backpressure spikes |

The dashboard displays a preliminary event at ~318ms with rule-based severity. This is clearly labeled as "preliminary" in the UI until Stage 2 completes.

**Stage 2 — Anomaly-scored event (final severity, embedding decision)**

| Metric | Target | Notes |
|--------|--------|-------|
| Anomaly score available | < 500ms after ingestion | P95 — `orqentra-anomaly` join completes |
| Final severity update on dashboard | < 600ms after ingestion | Includes Redis pub/sub fan-out |

**Stage 3 — Graph-enriched event (downstream entities populated)**

| Metric | Target | Notes |
|--------|--------|-------|
| Downstream entities available | < 300ms for priority events (cache hit) | P95 — AGE/Neo4j with warm cache |
| Downstream entities available | < 800ms for priority events (cache miss) | P95 — cold graph traversal |
| Bulk events (info/warning) | Not enriched synchronously | Enriched retroactively only if promoted into causal chain |

**Stage 4 — RCA completion (LLM-based root cause analysis)**

| Metric | Target | Notes |
|--------|--------|-------|
| RCA available after trigger | < 5 seconds | P95 — ClickHouse + graph + Pinecone + Claude |
| RCA available after trigger | < 10 seconds | P99 — includes Claude API variance |
| RCA accuracy | > 80% user-confirmed correct | Measured at 90+ days of org history |

RCA is triggered only on `final_severity = critical/high`. The 5-second target assumes ClickHouse hot-tier access, a warm graph cache, and Claude API response time < 3.5 seconds. This target should be re-evaluated if Claude API P95 latency exceeds 4 seconds.

**Stage 5 — Forecast evaluation**

| Metric | Target | Notes |
|--------|--------|-------|
| Forecast model cycle | Every 15 minutes | Scheduled — not real-time |
| Forecast accuracy | > 75% | Forecasts where predicted event occurred, at 90+ days history |

**Platform availability and data integrity**

| SLA | Target | Measured By |
|-----|--------|------------|
| Platform uptime | 99.9% (Growth) / 99.95% (Enterprise) | Monthly availability |
| Dashboard API response (cached) | < 100ms P95 | Redis-served health snapshot |
| Data completeness | > 99.9% events stored | ClickHouse vs Kafka offset comparison |

> **Note on data completeness:** The target is > 99.9%, not 99.99%. The 0.1% loss budget accounts for the `arrival_lag_sec > 86400` discard policy (events older than 24 hours are stored but not anomaly-scored) and intentional deduplication drops. 99.99% would imply zero tolerance for any processing decision that discards events, which is inconsistent with the deduplication design.

### Unit Economics

| Metric | Starter | Growth | Enterprise |
|--------|---------|--------|-----------|
| Infra cost/tenant/month | ~$85 | ~$340 | ~$2,400 |
| Target gross margin | 70%+ | 75%+ | 80%+ |
| Key cost driver | ClickHouse hot storage | Pinecone embeddings | Neo4j + dedicated infra |

### Cost Optimization Summary

| Lever | Mechanism | Savings |
|-------|-----------|---------|
| 4-tier ClickHouse storage | 30d hot vs 2yr NVMe | 80–90% storage cost |
| Selective Pinecone embedding | 15% of events only | 85% embedding cost |
| PostgreSQL+AGE for Starter/Growth | No Neo4j for 80% of tenants | ~$240K/mo at 200 tenants |
| Tenant-weighted Kafka | Byte-rate throttles | No noisy neighbor overprovisioning |
| **Total at 500 tenants Year 3** | | **~$557K+/month saved** |

---

## 19. Enterprise Build Execution Plan

### 19.1 Build Philosophy

Orqentra is built as a full enterprise SaaS platform from day one. There is no throwaway MVP architecture, no prototype layer that gets discarded, and no "start small and redesign later" approach. Every service is designed from the beginning for scale, tenant isolation, security, and enterprise deployment.

Development follows a strict dependency order: you cannot build intelligence without a data platform; you cannot build a data platform without a normalization pipeline; you cannot build a normalization pipeline without connectors; you cannot build connectors without an API contract and identity layer; and you cannot build any of that without cloud infrastructure and DevOps tooling. Each stream unblocks the next.

| Principle | What It Means in Practice |
|-----------|--------------------------|
| Enterprise architecture from day one | Every service deployed to Kubernetes with Istio, observability, and CI/CD from the first commit |
| Modular delivery streams | 22 independent build streams that can progress in parallel where dependencies allow |
| No throwaway architecture | The connector built in month 2 is the connector running in production year 3 |
| Scale and isolation by default | Tenant isolation, quotas, and per-org namespacing built into every layer before the first customer |
| Early modules support later modules | Identity, API contracts, and UES are finalized before connectors are built — connectors finalized before the pipeline is built — pipeline finalized before AI engines are built |

---

### 19.2 Enterprise Build Streams Overview

| # | Stream | Purpose | Main Components | Dependencies | Expected Output |
|---|--------|---------|----------------|-------------|----------------|
| 1 | Core Platform Foundation | Cloud infrastructure, DevOps, networking, Kubernetes base | AWS EKS, VPC, RDS, ElastiCache, MSK, Route 53, ACM, CI/CD pipelines, Istio, Prometheus, Grafana, Loki | None | Running Kubernetes cluster, all infrastructure-as-code, observability stack live |
| 2 | Identity, Tenant, and Security Layer | Authentication, authorization, multi-tenancy, org management | orqentra-iam, orqentra-gateway (Kong), PostgreSQL org/user/plan/quota schema, Vault, OPA | Stream 1 | Working login, JWT issuance, RBAC, multi-tenant org isolation, rate limiting |
| 3 | Public API and Developer Contract Layer | REST API contracts, response envelopes, versioning, error standards | orqentra-api skeleton, OpenAPI spec, Postman collection, API versioning policy | Stream 2 | Published API spec, working health endpoints, authenticated request-response cycle |
| 4 | Connector Framework | Standard connector interface all connectors must implement | Registration schema, event contract declaration, Vault credential storage, polling/webhook/gRPC mode, sync logs, health status, retry/rate limit policy | Stream 3 | Connector framework library, registration endpoints, test connection endpoint |
| 5 | ERP Connector Suite | Business truth layer: orders, inventory, finance, suppliers | Odoo, Microsoft Dynamics 365, SAP, Oracle ERP Cloud connectors | Stream 4 | Normalized operational events flowing from ERP systems into Kafka |
| 6 | Collaboration and Workflow Connector Suite | Communication signals: tickets, messages, meetings | Jira, Slack, Microsoft Teams, Gmail, Exchange, Zoom connectors | Stream 4 | Collaboration events flowing into Kafka |
| 7 | IT Infrastructure Connector Suite | Network, server, security signals | Wazuh, Native Orqentra Agent (Go), firewall/router/switch/server/hypervisor integrations | Stream 4 | IT infrastructure events flowing into Kafka |
| 8 | Industrial and SCADA Connector Suite | Equipment, production, process signals | SCADA, MES, PLC, OPC-UA, MQTT, Siemens S7, Industrial IoT connectors | Stream 4 | Industrial events flowing into Kafka |
| 9 | Event Ingestion and Normalization Pipeline | Transform all raw events into Universal Event Schema | orqentra-validate, orqentra-resolve, orqentra-classify, orqentra-enrich | Streams 5–8 (at least one connector producing events) | Normalized events on `orqentra.normalized.events.*` Kafka topic |
| 10 | Entity Resolution and Dependency Graph | Canonical entity registry, alias matching, graph bootstrapping | entity_canonical, entity_aliases, entity_merge_proposals tables; orqentra-graph; Neo4j/AGE | Stream 9 | Entity merge proposals surfacing, dependency graph populating from Day 1 |
| 11 | Data Platform and Storage Layer | Durable, tiered, queryable event store | ClickHouse 4-tier storage, Pinecone setup, Redis quota configuration, S3 lifecycle policies | Stream 9 | Events durably stored, queryable from API, tiering rules active |
| 12 | Live Dashboard and Admin Portal | Real-time event feed, org management UI | orqentra-realtime (WebSocket), dashboard frontend, admin portal frontend | Streams 9, 11 | Live event feed visible, connectors manageable from UI |
| 13 | Executive Console | Natural language operational query interface | SSE streaming, Anthropic SDK integration in orqentra-api, executive console frontend | Streams 10, 11, 14 | Executives can ask natural language questions grounded in event history |
| 14 | AI Intelligence Engines | Anomaly detection, RCA, forecasting, knowledge base, dependency mapping | orqentra-anomaly, orqentra-correlate, orqentra-forecast; Pinecone KB index | Streams 10, 11 | Anomaly scores on events, RCA on critical incidents, forecast alerts active |
| 15 | Notification and Incident Workflow Layer | Alert rules, escalation chains, multi-channel delivery | orqentra-notify, alert_rules schema, PagerDuty/Slack/email/SMS/Teams/FCM integrations | Stream 14 | Alerts delivered, escalation chains firing, acknowledgment tracking working |
| 16 | Reports and Organizational Memory | Auto-generated incident reports, knowledge base | orqentra-reports, PDF generation, Pinecone KB index, knowledge base search API | Stream 14 | Incident PDFs auto-generated, KB searchable from analyst workspace |
| 17 | Mobile Intelligence App | iOS and Android operational intelligence | React Native app, FCM push notifications, mobile-optimized API responses | Streams 12, 14, 15 | App in TestFlight/internal track, push notifications working, RCA viewable on mobile |
| 18 | Enterprise Governance and Compliance | SSO, SCIM, audit logs, data residency, BYOK-ready design | SAML/OIDC integration in orqentra-iam, SCIM endpoints, audit log API, data residency routing | Stream 2 | Enterprise customers can federate identity, provision users via SCIM, export audit logs |
| 19 | SDKs, Developer Portal, and Integration Marketplace | .NET SDK, developer docs, connector marketplace | .NET SDK package, developer portal site, connector registry UI | Stream 3 | SDK published to NuGet, developer portal live, connector marketplace browsable |
| 20 | Billing, Usage Metering, and Commercial Operations | Event-volume metering, plan enforcement, billing integration | Usage metering service, Stripe/billing integration, plan upgrade/downgrade flows | Stream 2 | Tenants billed by event volume, plan limits enforced, upgrade flows working |
| 21 | Production Hardening, Scale, and Reliability | Load testing, DR, security audit, compliance evidence | k6/Gatling load tests, disaster recovery runbooks, penetration test, SOC 2 evidence collection | All streams | Platform passes load targets, DR tested, security audit complete |
| 22 | Marketing Website and Go-To-Market Assets | Public presence, demand generation, demo booking | Landing page, integration showcase, pricing page, CTA flows | Stream 12 (dashboard concept complete) | Marketing site live, demo booking working, brand message consistent |

---

### 19.3 Recommended Build Order

The following sequence ensures every build dependency is resolved before work begins on the next item. Streams that share no dependencies may run in parallel.

| Step | Work Item | Depends On |
|------|-----------|-----------|
| 1 | Finalize architecture blueprint — all schemas, Kafka topics, API contracts, UES v1 locked | — |
| 2 | Build DevOps and cloud foundation — EKS, VPC, CI/CD, Istio, observability | Step 1 |
| 3 | Build IAM, organizations, roles, tenant plans, and quotas | Step 2 |
| 4 | Build core REST API skeleton — health endpoints, auth endpoints, response envelopes, OpenAPI spec | Step 3 |
| 5 | Finalize Universal Event Schema v1 — all fields agreed, ClickHouse table created, Kafka topics defined | Steps 3, 4 |
| 6 | Build connector framework — registration, Vault credential storage, event contract declaration, sync logs, health status | Steps 4, 5 |
| 7 | Build ERP connectors — Odoo, Microsoft Dynamics 365, SAP, Oracle ERP Cloud | Step 6 |
| 8 | Build collaboration connectors — Jira, Slack, Microsoft Teams, Gmail, Exchange, Zoom | Step 6 |
| 9 | Build IT infrastructure connectors — Wazuh, Native Orqentra Agent, firewalls, routers, switches, servers, hypervisors | Step 6 |
| 10 | Build industrial connectors — SCADA, MES, PLC, OPC-UA, MQTT, Siemens S7, Industrial IoT | Step 6 |
| 11 | Build Kafka ingestion and normalization pipeline — orqentra-validate, orqentra-resolve, orqentra-classify, orqentra-enrich | Steps 6–10 |
| 12 | Build data platform — ClickHouse tiered storage, PostgreSQL schema, Redis quotas, Neo4j/AGE, Pinecone, S3 lifecycle | Step 11 |
| 13 | Build entity registry, alias matching, merge proposals, and dependency graph bootstrapping | Step 12 |
| 14 | Build admin portal — connector management, user management, org settings, quota display | Steps 3, 4 |
| 15 | Build live dashboard — real-time event feed, severity filtering, entity correlation surface | Steps 11, 12 |
| 16 | Build marketing website — hero, problem/solution, integrations, pricing, demo CTA | Step 15 (dashboard concept proven) |
| 17 | Build anomaly detection engine — baselines, event-time scoring, anomaly_score, final_severity | Step 12 |
| 18 | Build root cause correlation engine — ClickHouse event window, graph traversal, Pinecone search, Claude RCA | Steps 13, 17 |
| 19 | Build forecast engine — pattern detection, co-occurrence models, probability scoring, early signals (Day 30), production accuracy (Day 90) | Steps 13, 17 |
| 20 | Build knowledge base and organizational memory — KB entry creation from resolved incidents, Pinecone KB index, KB search API | Step 18 |
| 21 | Build notifications and escalation workflows — alert rules engine, PagerDuty/Slack/email/SMS/Teams/FCM delivery, escalation chains | Steps 17, 18 |
| 22 | Build incident reports and PDF exports — auto-generated post-mortems, S3 pre-signed URLs | Step 18 |
| 23 | Build mobile app — iOS and Android, push notifications, live feed, RCA viewer, one-tap assign | Steps 15, 21 |
| 24 | Build enterprise governance — SSO/SAML/OIDC, SCIM provisioning, MFA enforcement, audit log API, data residency routing, BYOK-ready encryption design | Step 3 |
| 25 | Build .NET SDK and developer portal — SDK package, OpenAPI-generated client, connector marketplace | Step 4 |
| 26 | Build usage metering and billing — event volume counters, plan limit enforcement, billing integration, upgrade/downgrade flows | Steps 3, 12 |
| 27 | Production hardening — load testing (k6/Gatling), chaos engineering, disaster recovery drills, penetration test, compliance evidence collection | All prior steps |

> **Execution note (2026-10-05):** this table is the target sequence; live status lives in
> `docs/ORQENTRA_MASTER_CLAUDE_CODE_ROADMAP.md`. **Step 13 is the current named frontier (IN PROGRESS at its design
> checkpoint).** Its registry / alias / merge-proposal part is designed. Its dependency-graph bootstrapping stays blocked
> on Step 12's graph engine, which is not yet provisioned, so registry work proceeds ahead of Step 12's graph portion
> by explicit operator selection.
>
> **S13-9A (2026-10-11, read only): PRE-CUTOVER READINESS GO.** Real development was verified ready for the Step 13
> cutover (head V043, empty entity tables, pg_trgm already present, restricted roles exact, image supply restored,
> durable Vault unsealed by the operator, backup / restore rehearsed). The forward-only S13-9B order — resolver first,
> then the API with Polling off, then the frontend, a controlled smoke, then Polling — is frozen in
> `docs/03_BACKEND_RULES.md` → "S13-9A". *(Superseded: "S13-9B requires separate explicit authorization. V044 is still NOT applied live.")*
>
> **S13-9B1 (2026-10-11): DATABASE + RESOLVER CUTOVER DONE + VERIFIED.** Frozen V044 is APPLIED LIVE (exactly once; pg_trgm
> pre-existed from database bootstrap); the restricted `orqentra_resolve` identity, its exact grants and its CurrentUser-DPAPI
> credential are live and SCRAM-verified; the HEAD persistent resolver is ACTIVE and healthy. API, IAM, frontend and Polling
> remain OFF. *(Superseded: "S13-9B2 (API + frontend + live smoke + Polling) requires separate explicit authorization.")*
>
> **S13-9B2A (2026-10-12): API + IAM + FRONTEND ACTIVATION DONE + VERIFIED.** The HEAD IAM / API and the S13-7 frontend are LIVE
> and stable against frozen V044 and the persistent resolver; Polling is OFF, the entity registry is EMPTY and no vendor
> operation has run. *(Superseded: "S13-9B2B requires separate explicit authorization.")*
>
> **S13-9 (2026-10-12): REAL-DEVELOPMENT ENTITY REGISTRY CUTOVER DONE + VERIFIED.** A controlled real Odoo `res.partner` change
> produced a persistent `party` canonical and a second re-emission resolved `exact` to the same canonical; admin / analyst
> authorization was verified live without a bypass; scheduled Odoo Polling is restored (checked-in default still false).
> **Step 13 entity-registry delivery is live and verified.** Dependency-graph bootstrapping (S13-G) remains BLOCKED on the
> Step 12 graph engine.
>
> **S12-G0 (2026-10-12): Step 12 graph-engine gap audit + design DONE (documentation only).** No graph engine exists; the
> official `postgres:16-alpine` cannot load AGE (an AGE-capable server image is needed); both development orgs are on the
> `enterprise` plan (`neo4j`). The Starter / Growth AGE + Enterprise Neo4j target is retained unchanged; the frozen design,
> the S13-G prerequisites and operator decisions D-G1…D-G7 are in `docs/03_BACKEND_RULES.md` → "S12-G0". The next
> proposed slice (S12-G1, disposable only) is NOT authorized.
>
> **S12-G1 (2026-10-12): AGE engine foundation DONE — source + disposable proof only.** Operator decisions: **D-G1 Option A
> approved for local development** (AGE in the primary PostgreSQL architecture via a pinned derivative of the same
> `postgres:16-alpine` image) and **D-G2 Option A approved** (one graph namespace per organization from trusted identity,
> service-mediated access, proven defense in depth); **AWS topology deferred**. Delivered: the AGE 1.6.0 image source, the
> engine-agnostic graph client port (`packages/shared-graph`), the AGE adapter and the per-org namespace primitive, proven
> on a disposable cluster (existing migrations through V044 intact; two-org isolation; RLS + an org-stamp CHECK on AGE
> storage, since AGE writes bypass RLS WITH CHECK; non-superuser runtime; bounds; typed failures). Recorded AGE caveats:
> SELECT-only roles can still Cypher-SET / DELETE within their tenant, and variable-length traversal ignores interrupts
> server-side. **The live graph engine is NOT cut over; S13-G remains BLOCKED; Step 14 not started.** Record:
> `docs/03_BACKEND_RULES.md` → "S12-G1".
>
> **S12-G2 (2026-10-12): AGE runtime security + health foundation DONE — source + disposable proof only.** Runtime graph
> identities (`orqentra_graph_writer`, `orqentra_graph_reader`) reach the graph only through hardened SECURITY DEFINER
> wrappers owned by NOLOGIN executors; the reader is technically unable to mutate the graph; no runtime role can run
> Cypher, DDL or provisioning; traversal is bounded single hops whose timeouts the server enforces (no lingering backend);
> exact role / grant verification, DPAPI credential tooling (no real credential created) and fail-closed readiness exist.
> S12-G1 remains DONE + ACCEPTED. **Live AGE NOT cut over; S13-G BLOCKED; Neo4j NOT started; AWS deferred; Step 14 not
> started.** Record: `docs/03_BACKEND_RULES.md` → "S12-G2".
>
> **S12-G3 (2026-10-13): per-organization graph routing authority DONE — source + disposable proof only.** D-G4 Option A
> is APPROVED and implemented in source: `tenant_plans.graph_engine` stays the plan default and only seeds an
> organization's initial route; V045 `organization_graph_routing` (one row per organization, RLS + FORCE RLS, a
> constrained five-state provisioning / migration model, Neo4j endpoint + Vault credential REFERENCE only) is the
> operational authority. The resolver's hardcoded `age` is gone; routing fails closed; graph-client engine selection has
> no fallback; a plan change never switches the engine. **V045 SOURCE-ONLY — real development stays V044; live graph
> routing NOT cut over; live AGE absent; D-G3 unresolved; Neo4j NOT started; S13-G BLOCKED; Step 14 not started.**
> Record: `docs/03_BACKEND_RULES.md` → "S12-G3".
>
> **S12-G4 (2026-10-13): Neo4j adapter + isolated disposable proof DONE — source + disposable proof only.** The
> Enterprise engine adapter exists in `packages/shared-graph` (not mounted): official Neo4j 5.26.31 Enterprise (LTS,
> digest-pinned; Evaluation Agreement for the local proof), TLS-only `neo4j+s`, one dedicated instance per Enterprise
> tenant guarded by a unique binding node checked before every operation, server-enforced reader / writer /
> provisioner roles, fixed parameterized templates, AGE-compatible bounded traversal with server-side timeouts, and
> engine selection only through the per-organization route. **V045 SOURCE-ONLY; live AGE and live Neo4j NOT cut
> over; D-G3 unresolved; S13-G BLOCKED; AWS deferred; Step 14 not started.** Record: `docs/03_BACKEND_RULES.md` →
> "S12-G4".
>
> **S12-G5A (2026-10-13): Enterprise Neo4j live-cutover preflight — BLOCKED (local capacity not proven).** D-G3
> Option B is approved: the development organizations stay Enterprise on dedicated local Neo4j (one instance per
> tenant; no sharing, no retiering). Both organizations must be graph-ready before the S12-G3 resolver is deployed, so
> two instances are required; the projected headroom on the 16 GB workstation is below the 3 GB reserve. The
> 14-step S12-G5B order, fence, backup and fix-forward rollback are frozen; persistent operator tooling (S12-G5P) and a
> persistent licence approval are still required. **V045 not live; no graph cutover; S13-G BLOCKED; Step 14 not
> started.** Record: `docs/03_BACKEND_RULES.md` → "S12-G5A".
>
> **S12-G5M (2026-10-13): local capacity measured — Option B requires local resource tuning.** The real development
> stack (11 containers + IAM / API / frontend) measured ~1.9 GB in containers and ~0.5 GB on the host, leaving ≥ 4.33 GB
> available; WSL retains ~2.1 GB it no longer uses. Two dedicated Neo4j instances fit only with WSL reclaim + a cap and
> tighter Kafka / ClickHouse / Neo4j local caps (projected ~3.6 GB reserve), which must be applied and re-measured in
> S12-G5T. **V045 not live; no persistent Neo4j; S13-G BLOCKED; Step 14 not started.** Record:
> `docs/03_BACKEND_RULES.md` → "S12-G5M".

---

### 19.4 ERP Connector Suite — First Integration Priority

ERP connectors are built first because ERP systems are the business truth layer. They hold orders, inventory positions, supplier relationships, financial state, delivery commitments, and customer obligations. Every other category of event — SCADA failures, Slack messages, Jira tickets — only becomes operationally meaningful when it can be connected to a business impact that ERP data defines. A machine going offline is an IT event. A machine going offline that halts three customer orders due for delivery today is a business event. ERP makes that connection possible.

#### Odoo Connector

**Collect:** Sales orders, purchase orders, inventory levels, stock movements, invoices, payments, customers, vendors, delivery orders, manufacturing orders, sync failures, delayed orders, low-stock conditions.

**Generated event types:**

| Event Type | Trigger |
|-----------|---------|
| `order_created` | New sales order placed |
| `inventory_threshold` | Stock level drops below configured minimum |
| `supplier_delay` | Purchase order delivery date exceeded |
| `payment_failed` | Customer payment processing error |
| `sync_failure` | Odoo lost connectivity to a downstream system |
| `delivery_delay` | Delivery order not shipped by committed date |
| `invoice_overdue` | Invoice payment date passed without receipt |
| `stock_mismatch` | Physical count diverges from system record |

**Auth:** Odoo XML-RPC or REST API, API key stored in Vault.
**Mode:** Polling every 5 minutes for transactional events; webhook for real-time order/payment events where Odoo supports it.

#### Microsoft Dynamics 365 Connector

> **MICROSOFT DYNAMICS 365 IS A PRODUCT FAMILY, AND ONE OF ITS MEMBERS IS ALREADY DELIVERED.**
> **Microsoft Dynamics 365 Business Central is implemented** in the current repository as a production
> connector with the canonical identity **`dynamics365_business_central`** (`connector_type: erp`),
> living in-process in `orqentra-api`. It is a **distinct connector identity**, not a sub-mode of a
> generic "Dynamics" connector: family members have different APIs and semantics, and each receives its
> own `source_system`.
>
> **Nothing else in the family is implied to be implemented by Business Central's existence.** Dynamics
> 365 **Finance**, **Supply Chain Management** and **Sales / Dataverse** are **NOT IMPLEMENTED**, and no
> decision has been taken about which comes next. The capability description below remains the **target**
> for the broader Graph / Dataverse surfaces.
>
> Repository-level connector identity detail is authoritative in `docs/01_REPO_STRUCTURE.md` and
> `docs/06_CONNECTOR_FRAMEWORK.md`. A `connectors/` directory name is not an adapter identity.

**Collect:** Sales data, finance events, inventory movements, customer data, supply chain events, approval delays, sync failures, Business Central operational events.

**Auth:** Azure AD OAuth 2.0, client credentials flow, stored in Vault.
**Mode:** Microsoft Graph API polling + Dataverse webhook subscriptions for real-time events.

#### SAP Connector

> **NOT IMPLEMENTED.** `connectors/sap/` holds a README placeholder only; there is no production adapter,
> descriptor, configuration provider or test. The description below is the target requirement, unchanged.

**Collect:** Sales orders, purchase orders, material movements, production orders, plant maintenance events, warehouse events, delivery blocks, supplier delays, financial postings.

**Auth:** SAP Basic Auth or OAuth 2.0 (SAP BTP), credentials in Vault.
**Mode:** SAP OData API polling; IDocs/BAPIs for event-driven integration where available.

#### Oracle ERP Cloud Connector

> **NOT IMPLEMENTED.** `connectors/oracle-erp/` holds a README placeholder only; there is no production
> adapter, descriptor, configuration provider or test. The description below is the target requirement,
> unchanged.

**Collect:** Procurement events, financial events, inventory data, order management events, supplier data, workflow approvals, payment issues, delivery and fulfillment risks.

**Auth:** Oracle IDCS OAuth 2.0, stored in Vault.
**Mode:** Oracle REST Data Services polling; Oracle Integration Cloud webhooks where licensed.

#### Future ERP and Business Connectors (Roadmap)

| Connector | Priority |
|-----------|---------|
| NetSuite | High — common in mid-market Gulf region |
| Sage | Medium — SMB manufacturing segment |
| Zoho | Medium — SMB segment |
| QuickBooks Enterprise | Low — SMB, limited operational event depth |
| Custom SQL connector | High — many Gulf enterprise clients run custom ERP on SQL Server / PostgreSQL |
| CSV / SFTP import connector | High — legacy systems without APIs; batch ingestion fallback |

---

### 19.5 Connector Framework Specification

Every connector — regardless of source system — must implement the standard Orqentra connector framework. No connector may bypass this framework or write directly to intelligence systems, databases, or the AI layer.

**Required framework fields for every registered connector:**

| Field | Description |
|-------|-------------|
| `connector_id` | UUID assigned at registration |
| `connector_type` | Enum: `erp`, `collaboration`, `it_infrastructure`, `industrial` |
| `source_system` | Human-readable system name (e.g., `odoo`, `siemens_s7`) |
| `auth_method` | `oauth2`, `api_key`, `basic`, `mtls`, `saml` |
| `credential_ref` | Vault path — credentials never stored in PostgreSQL |
| `transport_mode` | `polling`, `webhook`, `grpc_stream` |
| `polling_interval_sec` | Required if `transport_mode = polling` |
| `event_type_definitions` | Array of declared event types with default category/severity/tags |
| `ues_mapping` | Source field → UES field mapping for each event type |
| `retry_policy` | Max retries, backoff strategy, DLQ topic. Declared, stored and validated connector metadata; currently not consumed by a generic runtime retry engine (runtime consumption deferred) |
| `rate_limit_policy` | Max requests/min, burst ceiling. Declared, stored and validated connector metadata; currently not consumed by a generic runtime rate-limit engine (runtime consumption deferred) |
| `backfill_supported` | Boolean — can the connector retrieve historical events? |
| `incremental_sync_supported` | Boolean — can the connector sync only changed records? |
| `data_retention_policy` | Retention period for raw event cache before discard |
| `sync_log_retention_days` | How long connector sync logs are kept |
| `version` | Semantic version of connector implementation |
| `organization_id` | Tenant that owns this connector instance |
| `enabled` | Boolean — can be disabled without deleting credentials |

**Runtime health fields — FIELD-LEVEL OWNERSHIP:**

| Field | Owner | Meaning |
|-------|-------|---------|
| `health_status` = `healthy` / `degraded` / `failed` | **`orqentra-api` connector execution** | Whether the SOURCE answered, and how persistently it has not |
| `health_status` = `disabled` | **`orqentra-api` control plane** | A lifecycle decision. Execution health observations never overwrite it |
| `last_error` | `orqentra-api` connector execution | The CURRENT unresolved problem, not a log. Cleared by a successful source-reachability observation; history lives in `odoo_sync_runs` and the audit trail |
| `last_error_occurred_at` | `orqentra-api` connector execution | Companion timestamp for `last_error` |
| `consecutive_failures` | `orqentra-api` connector execution | Consecutive SOURCE-REACHABILITY failures. `degraded` at 3, `failed` at 10 |
| `last_successful_sync_at` | `orqentra-api` connector execution | Timestamp of the last CLEAN sync cycle |
| `events_ingested_today` | **ClickHouse, at read time** | Counted from stored events on every List request. The `connectors.events_ingested_today` column added by V017 is VESTIGIAL — nothing increments it and nothing reads it |
| — | **`orqentra-ingest`** | **No persisted `connectors` health column.** See below |

**Why the previous rule assigning runtime health to `orqentra-ingest` was invalid.** It was never
implemented and could not be. `orqentra-ingest` writes nothing to PostgreSQL — no ORM, and its
connector-status code is a log-only placeholder that names a `last_seen_at` column no migration ever
created. (Since Item 12 its only PostgreSQL access is one narrow read-only connector-binding pool
(`pg`), connecting as the direct-login `orqentra_ingest` role with `SELECT` on `connectors` only,
under RLS.) More fundamentally, it is the wrong vantage point: ingest sees events
arriving, so it never observes an authentication refusal, and a clean sync with no upstream changes
is indistinguishable from a total credential failure from where it stands. Health describes whether
a SOURCE answered, which only the code that dialled the source knows.

**Health status transition rules:**

| Observation | `health_status` | `consecutive_failures` | `last_error` | `last_successful_sync_at` |
|-------------|-----------------|------------------------|--------------|---------------------------|
| Source reachable / authenticated | `healthy` | reset to 0 | cleared | unchanged |
| Source unreachable / auth refused | 1–2 → `healthy`, 3–9 → `degraded`, 10+ → `failed`; an already-`failed` connector stays `failed` | +1, atomically in PostgreSQL | set | unchanged |
| Deterministic configuration fault (valid `credential_ref`, expected secret absent) | `failed` immediately | **unchanged** | set | unchanged |
| Clean sync cycle completed | unchanged | unchanged | unchanged | advanced |
| Blocked by state, overlap skip, cancellation, Vault outage, downstream ingest failure | unchanged | unchanged | unchanged | unchanged |

A deterministic configuration fault is `failed` at once WITHOUT feeding the connectivity streak:
`consecutive_failures` means "the source keeps refusing us", and a connector whose secret is absent
never contacted a source. Three retries cannot learn anything new about a missing credential, so
waiting for the threshold would hide a definitively unusable connector behind a healthy badge.

A CLEAN sync — reached the source, ran the model loop, no failed records — advances
`last_successful_sync_at` even when zero records changed, every record was a duplicate, and zero
events were dispatched. The timestamp must never depend on event volume: "nothing changed upstream"
is the ordinary healthy state of a working connector.

**Health is OBSERVABILITY ONLY.** It is never an input to authentication, authorization, connector
eligibility, configuration verification, source identity or scheduler admission, and no verification
outcome changes it. `updated_at` moves when health is written (the V007 trigger) and is DESCRIPTIVE:
it is not a concurrency token, and configuration concurrency is decided by `configuration_revision`,
which no health write touches.

**Invariant rules:**

1. Every connector emits normalization-compatible RAW connector events through `orqentra-ingest` — never raw proprietary payloads to downstream consumers, and never a hand-assembled final Universal Event. The connector owns the observation and the fields it genuinely has; `orqentra-ingest` stamps `event_id`, `source_idempotency_key`, `processing_time` and `arrival_lag_sec`, and the normalization pipeline (validate → resolve → classify → enrich) produces the final Universal Event. Source-specific fields stay INSIDE the connector payload, which no stage downstream reinterprets as a top-level UES field.
2. A connector reaches the platform only through the ingest boundary — an HTTP request to `orqentra-ingest`, which is what publishes to `orqentra.raw.events.*`. A connector never produces to Kafka itself, and never to normalized, AI or delivery topics.
3. Credentials are always retrieved from Vault at runtime — never cached in memory beyond the current request.
4. Event type definitions must be registered before events of that type are emitted. **CURRENT state:** this is enforced at REGISTRATION, per adapter — an adapter whose execution emits a fixed vocabulary declares it, and `ConnectorService` refuses a registration or an explicit update that omits any required type (Business Central is the first such adapter). **TARGET state (approved D1):** `orqentra-validate`, the single declaration decision point, enforces the registered event contract for every source. It refuses an undeclared type with `CONNECTOR_UNKNOWN_EVENT_TYPE` to the canonical pipeline DLQ, and classify does not re-check. *(Earlier wording named validate AND classify as enforcement points; superseded by D1.)* The validate lookup and classify's to-be-retired placeholder are still permissive today, so the platform must NOT be described as rejecting unknown event types end to end yet. Classify now reads the CORRECT event-type carrier — `payload._source_event_type`, the field every adapter emits and every pipeline stage preserves — through one source-neutral reader, and matches it ordinally; it no longer compares declarations against `source_raw`, which is a record reference, not an event type. Since `fbfdfd8` an adapter may also publish a closed declarable catalog (`DeclarableEventTypes`: all 32 Odoo identifiers; Business Central's two families, which equal its required minimum), and registration refuses a declared type outside it. The read-only declaration preflight (`tools/OrqentraEventTypeDeclarationPreflight`, `ec07849`) classifies stored declarations against those catalogs; its data gate — a separately authorized real-data fleet run exiting `0` with every row `VALID` — was **SATISFIED** on 2026-09-30 (docs/06 → "Event-type declaration preflight — read-only operator tool").

Current state beyond the gate:
- The enforcement design is approved.
- E1 delivered the non-activating `orqentra_validate` database authority, which is not provisioned in real development.
- E2 delivered validate's contract lookup, strict declaration parser, carrier reader and pure decision core.
- E3 mounted them in validate's committed source (mandatory database configuration and startup posture check; the permissive placeholder removed), and E4 retired classify's placeholder and synonym, so validate is the sole declaration authority in source. Neither is DEPLOYED: real-development enforcement is NOT ACTIVE.
- E5 delivered the validate credential and runtime tooling (`scripts/validate-db-credential.ps1`, the non-auto-merged overlay `infra/docker/docker-compose.validate-db.yml`, `scripts/validate-runtime.ps1`), proven only in disposable infrastructure. The real-development role, credential and grants are NOT PROVISIONED.
- The Runtime Event-Type H1 — Discovery / Declaration Coverage Guard is DONE + VERIFIED (final closeout 2026-10-03; source and disposable infrastructure only, NOT deployed — real development is still at V041; V042 is NOT APPLIED; `orqentra_event_type_fence` is NOT CREATED live; F3 (API fence propagation), F4 (ingest enforcement) and F5 (validate generation-bound enforcement) are NOT DEPLOYED; the F5 validate grants and the validate credential are NOT PROVISIONED; no live raw-Kafka barrier has been captured; no service was restarted by the closeout; E6, the real-development cutover, is NEXT and not started). Its original design statement and slice history follow: no connector run may begin source work unless the event types its frozen plan can produce are covered by its stored declaration; checked at execution admission, with locked and audited declaration replacement and a fleet coverage preflight against adapter-code drift. No schema change is required. H1a is done and not wired: the pure coverage authority and per-adapter producible-set calculations exist, and a new Odoo mapper branch fails CI unless its adapter's emittable set is updated. H1b is done: every emitting connector run is coverage-checked at admission, before any credential, source, run-row or dispatch work, and refused with 409 `CONNECTOR_EVENT_TYPE_COVERAGE_INCOMPLETE` (a configuration fault) when under-declared. Declaration replacement while a run is in flight is not yet guarded: H1c was blocked because no cross-process fence existed, and the approved redesign (H1c-F1, design only) adds a persisted event-type fencing generation that every run carries, that ingest verifies before publishing, and that validate binds to the declaration of that generation. The fence's trigger functions need a dedicated NOLOGIN owner rather than the privileged migration identity; that owner role's bootstrap (H1c-F2a) is done as operator tooling that V042 will assert before it runs, but the role has not been created in real development. V042 now exists in source and is frozen (H1c-F2): every connector carries a database-maintained fencing generation and a per-generation declaration history that no application code writes, but V042 is not applied to real development and nothing reads the fence yet. H1c-F3 is done in committed source but not deployed: every emitting API run now freezes that generation at admission and sends it to ingest with every event, and treats an ingest fence refusal as a run-stopping "superseded" outcome — but ingest does not enforce it yet, so it must not be activated on its own. H1c-F4 is done in committed source but not deployed: ingest now requires that fence, rejects any event whose fence is not the connector's current generation (a fixed 409, decided after authentication and tenant binding and before anything is published), and stamps accepted raw events with the verified generation. H1c-F5 is done in committed source but not deployed: validate now requires that fence on every raw event and checks each event's type against the declaration recorded for exactly that generation — so an event ingest accepted before a declaration narrowed is still judged by the declaration it was accepted under, and never by the current one. Its database role reads only that history and the connector's source system. Because events produced before F4 carry no fence, an F5 validate can only be activated after a recorded Kafka offset barrier proves the older validate has fully processed them; no such barrier has been captured. H1c is done in committed source but not deployed: a connector update that replaces the declaration is checked against what the connector's current plan can emit and refused (409) if it would leave anything uncovered; an accepted replacement is written, fenced by V042 and audited in one database transaction, and a writer whose view of the declaration is out of date gets a conflict instead of silently overwriting it. Discovery now reports, without changing anything, whether the declaration covers the plan the next sync would run. None of the fencing chain is deployed to real development, V042 is not applied there, and no raw-backlog barrier has been captured. H1d is implemented in committed source: a read-only operator scan that proves, across every connector, that the plan each connector's next run would execute is covered by its stored declaration — it was verified on disposable databases and then, on 2026-10-02, run once read-only against real development under separate authorization: every connector (one) was covered, and nothing changed. The first H1 closeout attempt was blocked by two test-determinism failures (no product defect); a tests-only remediation made them deterministic, and NEXT is a fresh H1 closeout rerun (separate authorization); E6 remains blocked, V042 is not applied to real development, and the fencing chain (F3/F4/F5) is not deployed. *(Update 2026-10-03: H1 is DONE + VERIFIED (above), and E6 is IN PROGRESS — the E6-P1 read-only real-development cutover preflight PASSED with no mutation: the live environment, fleet coverage, Kafka topology, database authority, deployment tooling, barrier tooling and rollback boundaries are ready, and a disposable rehearsal of the full order passed. V042 is still not applied, the fence owner and the F5 validate posture are still not provisioned, F3/F4/F5 are still not deployed and no barrier is captured; E6-P2, the cutover execution, requires separate explicit authorization.)* *(Update 2026-10-03, E6-P2A DONE: real development is now at V042 — the fence owner and the inert F5 validate role, grants and credential are provisioned, after a restore-proven backup and with application data unchanged; the API and the legacy ingest are stopped, the old validate keeps running, F3/F4/F5 are not deployed and no barrier is captured. E6-P2B — the live barrier, F4 ingest, F3 API and old-validate drain — requires separate explicit authorization; F5 activation and the connector smoke remain blocked until the barrier is captured and drained.)* *(Update 2026-10-03, E6-P2B DONE: the one live pre-F4 raw-Kafka barrier is captured and proven drained; the fenced ingest (F4) and the fence-propagating API (F3) are live, started in that order, with IAM; the old validate is still the active consumer and F5 is not yet active; no connector smoke has been run. E6-P2C — F5 activation, the controlled end-to-end smoke and cutover verification — requires separate explicit authorization.)* *(Update 2026-10-03, E6 DONE + VERIFIED: F5 validation is live, so the complete fencing chain — run admission, the API's frozen fence, ingest's current-generation check and stamp, and validate's check against the declaration recorded for exactly that generation — is active in real development. A first controlled sync found nothing new to send (every record was already ingested); after one harmless operator edit to a test product, a single retry produced two real fenced events that passed every stage and were stored, with no refusals, no dead-letter entries and a clean fleet coverage check. Scheduled connector execution still waits for the separate Connector Scheduler Identity frontier.)* *(Update 2026-10-03: the next frontier, Connector Scheduler Identity, is DESIGNED but not implemented. Scheduled syncs will use a dedicated, read-only scheduler database identity that can see only which connectors exist (organization, connector, source, enabled) across tenants — never their configuration, secrets or declarations — and that hands every run to the normal tenant-scoped admission and coverage checks. Automatic polling stays switched off and the cross-tenant fence stays closed until that identity is built and verified.)* *(Update 2026-10-03, SI-1 DONE: the scheduler's database authority now exists in source — a dedicated, non-privileged scheduler login role, a row-security rule that lets only that role see which connectors exist across tenants, and a grant limited to four non-secret columns — proven on throwaway databases. Nothing is created in real development yet, no credential exists, the cross-tenant fence stays closed and automatic polling stays off. Next: SI-2, the scheduler credential and launcher, under separate authorization.)* *(Update 2026-10-03, SI-2 DONE: the operator tool that gives the scheduler identity its password — generated randomly, kept only in the operator's encrypted Windows credential store, never printed or committed — and the local launcher change that hands that identity to the API only when automatic polling is switched on (refusing to start the API, with no substitute identity, if the credential does not verify) are built and proven on throwaway databases. Nothing is provisioned in real development, polling stays off, the cross-tenant fence stays closed, and the next step, the scheduler runtime (SI-3), waits for an explicit decision on whether disabled connectors must be refused (D-SI-1).)* *(Update 2026-10-03, D-SI-1 APPROVED: switching a connector off is now defined as an authoritative stop for new data-producing runs — a disabled connector cannot start a new sync or data-re-sending backfill, whether a person or the scheduler asks, and the refusal happens before any secret is read or the source system is contacted. Testing, discovery, configuration and switching it back on stay available. This is a recorded decision only; it will be built in SI-3, the scheduler runtime, which is next and needs its own authorization. Automatic polling stays off and the cross-tenant fence stays closed until then.)* *(Update 2026-10-04, SI-3 DONE: the scheduler runtime is built and proven on throwaway databases — a dedicated, read-only scheduler identity that only the background scheduler can use, a lock so that only one API instance schedules at a time, a fleet read that returns only which enabled Odoo connectors exist, and a hand-off of each one into the normal per-tenant admission checks, which now also refuse disabled connectors for manual and scheduled runs alike. The capability endpoint advertises polling only when the scheduler can really run. Automatic polling remains switched OFF by default, and nothing has been provisioned or enabled in real development; the next steps are a disposable end-to-end proof (SI-4) and, later, the real-development cutover (SI-5), each under separate authorization.)* *(Update 2026-10-04, SI-4 DONE: the complete scheduler chain was rehearsed end to end on a throwaway database built from scratch — the scheduler identity and its database permissions, its encrypted credential and the local launcher, the runtime with two API instances of which exactly one schedules, the hand-off of each connector into the normal per-tenant checks, the refusal of disabled connectors, and a real scheduled sync that produced and sent events. Everything held without changing any product code. Real development is unchanged: the scheduler identity is not created there and automatic polling stays off. The real-development cutover (SI-5) is next and needs its own authorization.)* *(Update 2026-10-04, SI-5A PASSED: a read-only check of real development confirmed it is ready for the scheduler cutover — the database is unchanged and clean, the event pipeline is healthy, the one Odoo connector is fully covered, and every cutover step, backup, rollout stage and fallback is prepared. The API and sign-in service being stopped and the secrets vault being sealed after a machine restart are accepted as the starting point; the next API start will be the new scheduler-capable version with polling off. Nothing was changed; the cutover itself (SI-5B) needs its own authorization.)* *(Update 2026-10-04, SI-5B DONE — CONNECTOR SCHEDULER IDENTITY DONE + VERIFIED: the scheduler cutover ran in real development. After a verified backup, the dedicated scheduler identity, its narrow database permission and its encrypted credential were created and proven; the API was first started in its new version with automatic polling off, then restarted with polling on. The first automatic sync of the Odoo connector ran under the scheduler's lock and the normal per-tenant checks and succeeded — it found nothing new to send, which is correct. The event pipeline, connector settings and data were unaffected. Automatic polling is now on in real development as an operator setting; the repository default stays off, and switching it off is a simple API restart.)* *(Update 2026-10-04, Add Connector workflow DESIGNED: the "Add Connector" button is disabled on purpose — it is a placeholder for a feature not yet built. The design for building it is complete: an administrator picks one of the two supported connector types, creates it, enters its settings and secret in the existing secure settings form, tests the connection and optionally runs discovery; a half-finished connector stays visible and can be completed later. One small backend addition comes first — a read-only list of the connector types the platform supports and what each needs — so the screen never has to guess. Nothing has been built or changed yet.)* *(Update 2026-10-04, AC-0 DONE: the first building block of Add Connector is in place — the platform can now tell an administrator's screen which connector types it supports (Odoo and Microsoft Dynamics 365 Business Central) and exactly what a new connector of each type needs, without revealing anything about existing connectors or secrets. Creating connectors works exactly as before. The Add Connector screen itself (AF-1) is next and needs its own authorization.)* *(Update 2026-10-04, AF-1 DONE: administrators now see a working Add Connector button. It opens a window listing the connector types the platform supports — taken from the platform itself, never a fixed list — and lets them pick one. It does not create anything yet: entering settings and secrets and creating the connector are the next step (AF-2), which needs its own authorization.)* *(Update 2026-10-04, AF-2 DONE: after picking a type, the administrator reviews how the connector will be registered — every value comes from the platform's own description of that type — and selects Create. The connector is then created once (never silently retried) and the usual configuration window opens for it, where settings and write-only secrets are entered. If that window is closed early or saving fails, the connector stays in the list and can be finished from its row; nothing is undone automatically. Testing the connection and discovering data are not part of this step yet — that is AF-3, which needs its own authorization.)* *(Update 2026-10-04, AF-3 DONE: after saving the configuration, the administrator can test the connection — only on request — and the platform itself decides whether it is verified. Once verified, they can optionally discover what the source offers; if that shows event types the connector does not yet declare, they are listed and added only when the administrator confirms, using the platform's own definitions and keeping everything already declared. Nothing synchronises data from this flow. Generic connector actions for every connector type are the next step (AF-4), which needs its own authorization.)* *(Update 2026-10-05, AF-4 DONE: every connector on the Connectors page now shows the operations it really supports. Connectors without a screen built specially for them — Microsoft Dynamics 365 Business Central today — ask the platform what that particular connector can do and offer Test Connection, Run Discovery and Sync Now only when the answer says so and the user's role allows it. Business Central offers no Backfill and no scheduled polling, because the platform does not report them for it; if the platform cannot be asked, no action is offered rather than a guessed one. Odoo's own controls are unchanged. Nothing on the server changed. The final accessibility, browser and regression closeout of the Add Connector work (AF-5) is next and needs its own authorization.)* *(Update 2026-10-05, AF-5-H1 DONE: before the final Add Connector check can run, the dashboard needed a way to be tested in a real web browser. That is now in place for developers only: an automated Chromium browser runs the dashboard on its own private copy, answers every request with made-up test data, and stops any test that tries to reach a real server. Nothing users see changed. The final accessibility, browser and regression closeout (AF-5) must now be run with it, needs its own authorization, and the Add Connector work stays in progress until then.)* *(Update 2026-10-05, AF-5 DONE — ADD CONNECTOR COMPLETE: the whole Add Connector journey was checked in a real Chrome browser with made-up data — choosing a type, reviewing, creating, entering settings and a secret, testing the connection, discovering what the source offers and adding missing event types — using the keyboard alone, on desktop and tablet screen sizes, and the secret never appeared anywhere except the one request that stores it. The check found three small screen problems, all fixed: keyboard focus could jump out of the verification window while a test ran, the connector list squeezed its buttons out of reach on tablet-width screens, and a 'Retry' link could be hidden under the next column. Business Central connectors offer Test Connection, Run Discovery and Sync Now; Odoo keeps its own controls. Nothing on the server changed. The roadmap names no next step yet; choosing one needs a new decision.)*
- The real-development cutover stays BLOCKED until a discovery-coverage guard, or an equivalent enforced declaration-update gate, exists (approved D4 amendment).
5. Every connector must implement a `test_connection` endpoint that validates credentials and returns reachability status without producing events.

#### 19.5.1 Connector Extensibility Rule

Orqentra's core platform must never be hardcoded for a specific source system such as Odoo, SAP, Oracle ERP Cloud, Microsoft Dynamics 365, Jira, Slack, Wazuh, SCADA, or any future tool. New data sources must be added through the connector framework — not by changing the core ingestion, AI, dashboard, notification, or storage layers.

**A new data source is added by:**

1. Creating or installing a connector package
2. Registering the connector for a tenant
3. Defining the connector type and category
4. Configuring authentication and credential storage in Vault
5. Declaring supported event types
6. Defining source-to-Universal Event Schema mappings
7. Defining entity mapping rules
8. Defining polling, webhook, gRPC, batch, or streaming behavior
9. Publishing raw events only to `orqentra.raw.events.*` Kafka topics
10. Letting the existing validation, normalization, enrichment, storage, AI, dashboard, and notification pipeline process the events without modification

**Adding a new source must never require changes to:**

- AI engines
- Dashboard logic
- ClickHouse event table schema
- Notification engine
- Forecast engine
- Root cause correlation engine
- Universal Event Schema core fields
- Tenant lifecycle logic
- Existing connector implementations

If a new source has unique fields, those fields must live inside the connector-specific `payload` object while all common fields are mapped into the standard Universal Event Schema fields. The `payload` object is the extension point — the UES envelope is fixed.

This rule ensures Orqentra can support any future system without redesigning the platform. Future integrations behave as plug-in connectors that follow the same connector contract and publish normalized-compatible raw events into the existing pipeline. The platform's intelligence, storage, and delivery layers are agnostic to the source system — they operate on Universal Events, not on source-specific data.

---

### 19.6 Landing Page / Marketing Website Build Timing

The marketing website is built at Step 16 in the build order — after the live dashboard concept is proven, ERP connectors are producing real events, and the core product message has been validated through early design partner deployments. Building it earlier risks messaging that does not match the actual product.

**Required inputs before build begins:** core product message validated, ERP connector story confirmed, dashboard concept demonstrated, use cases documented from at least one design partner, and pricing tiers decided.

**Website structure:**

| Section | Purpose |
|---------|---------|
| Hero | Brand statement + primary CTA. *Every system. Every signal. One intelligence.* |
| Problem | The cost of siloed visibility — production halts, undiagnosed failures, reactive operations |
| Solution | How Orqentra connects all systems and applies AI across the full picture |
| How Orqentra Works | Four-step visual: Connect → Normalize → Correlate → Advise |
| Integrations | Visual connector library — ERP, SCADA, IT, collaboration systems |
| ERP Intelligence | Deep section on ERP connector value: order risk, supplier delay, inventory thresholds |
| IT Infrastructure Intelligence | Network failure → operational impact correlation |
| SCADA / Industrial Intelligence | Machine failure → production + financial impact |
| AI Root Cause Analysis | The 4-second RCA demo — before/after |
| Forecast Engine | Predict before it breaks — evidence-backed probability |
| Executive AI Console | Ask any question. Get a cited answer. |
| Security and Compliance | Encryption, tenant isolation, GDPR, SOC 2, ISO 27001 |
| Pricing / Enterprise Demo | Tier comparison + "Book a Demo" primary conversion CTA |

**Brand message (consistent across all materials):** Every system. Every signal. One intelligence.

---

### 19.7 Enterprise Product Interfaces

Orqentra ships eight distinct product interfaces. Each targets a different user persona and has its own navigation structure, permission scope, and design language.

#### 1. Admin Portal
Pages: Organization settings · Connector management (register, test, enable/disable, view health) · User management (invite, assign roles, deactivate) · Plan and quota overview · Alert rule templates · Entity registry and merge proposals · Audit log viewer · API key management · Billing and usage

#### 2. Operations Dashboard
Pages: Live event feed (real-time, severity-filtered) · Active incidents (assigned, unassigned, escalated) · Correlation surface (emerging patterns) · Dependency map visualization · Anomaly heatmap by entity · Alert history · Event detail with causal chain · Resolve and assign workflows

#### 3. Executive Console
Pages: Organization health score · Top 5 active risks · Forecast horizon (active predictions with evidence) · AI query interface (natural language, SSE streaming response) · KPI dashboard (MTTD, MTTR, SLA compliance, cost impact) · Incident report library · Scheduled report subscriptions

#### 4. Analyst Workspace
Pages: Advanced event search and filter · Knowledge base search · RCA trigger (manual) · Anomaly baseline viewer · Entity relationship explorer · Unclassified event review queue · Export to CSV/JSON

#### 5. Mobile Intelligence App
Screens: Daily digest (overnight events + active forecasts) · Live alert feed · Event detail with causal chain · One-tap assign · AI query (voice or text) · Offline incident history · Push notification preferences

#### 6. Super Admin Console *(Orqentra internal only)*
Pages: All tenant list · Tenant health overview · System-wide Kafka lag · ClickHouse storage utilization per org · Provision new org manually · Trigger GDPR deletion · View connector errors across all tenants · Feature flag management

#### 7. Developer Portal
Pages: API reference (OpenAPI) · Authentication guide · SDK documentation (.NET) · Connector SDK guide · Webhook setup · Rate limit documentation · Changelog · Support / GitHub issues

#### 8. Public Marketing Website
Pages: Home · Product overview · Integrations · Use cases (Manufacturing, Logistics, Facility Management, IT Operations) · Security · Pricing · About · Blog · Book a Demo

---

### 19.8 Enterprise AI Build Order

AI engines are built in strict dependency order. Each engine requires the one before it to be operational before meaningful output is possible.

| Step | Engine | Depends On | Output |
|------|--------|-----------|--------|
| 1 | Anomaly Detection | ClickHouse baselines (30 days data), `orqentra-anomaly` | `anomaly_score`, `final_severity` on every event |
| 2 | Root Cause Correlation | Anomaly engine, entity graph (Step 3 in build order), Pinecone, Claude API | Structured RCA within 5 seconds of `final_severity = critical/high` |
| 3 | Dependency Mapping | Normalization pipeline, ClickHouse co-occurrence data | `DEPENDS_ON` graph edges with confidence scores |
| 4 | Knowledge Base | Resolved incidents in ClickHouse, Pinecone KB index | Searchable organizational memory, similar incident retrieval |
| 5 | Forecast Engine | 30 days data (early signals), 90 days data (production accuracy) | Probabilistic failure predictions with evidence chains |
| 6 | Executive AI Console | All five engines above, `event_with_context` ClickHouse view | Natural language answers grounded in real organizational event history |

**AI grounding rules — non-negotiable:**

The AI must be grounded only in: normalized event history (ClickHouse), entity and dependency graph (Neo4j/AGE), semantically similar past incidents (Pinecone), and knowledge base entries (Pinecone KB index). The AI must not invent facts, hallucinate entity names or event details, or produce recommendations that are not traceable to a specific event ID, KB entry, or graph relationship. Every factual claim in an AI output must carry a citation reference. This is enforced by prompt design and verified by AI auditability logging (input, output, evidence references, model version, prompt version, confidence).

---

### 19.9 Enterprise Readiness Requirements

These requirements must be met before any enterprise customer is onboarded. They are not optional features — they are baseline expectations for an enterprise SaaS platform.

| Requirement | Details |
|-------------|---------|
| SSO / SAML / OIDC | Federated identity via Okta, Azure AD, Google Workspace, and any SAML 2.0 / OIDC provider |
| SCIM provisioning | Automated user and group provisioning from IdP — no manual invite required for enterprise |
| MFA | Mandatory TOTP for admin and executive roles; enforced at org policy level |
| RBAC and department-level permissions | Role hierarchy (super_admin → admin → executive → manager → analyst → employee) with department-scoped event visibility |
| Immutable audit logs | Every data access, query, configuration change, and AI inference logged with actor, timestamp, resource, and outcome |
| Data residency | Tenant data routable to specific AWS region — Bahrain, Frankfurt, or Virginia — at org configuration |
| Tenant isolation | PostgreSQL RLS, ClickHouse per-org users with row policies, Kafka per-org byte-rate quotas, Redis per-org memory budgets, dedicated Neo4j and ClickHouse namespace for Enterprise tier |
| BYOK-ready encryption design | Platform designed to support customer-managed encryption keys via AWS KMS — key management flows designed from the start, not retrofitted |
| Compliance exports | Audit log export (CSV/JSON), GDPR deletion confirmation report, SOC 2 evidence package |
| GDPR deletion workflow | 72-hour SLA deletion across all data stores with confirmation report |
| Dedicated Enterprise infrastructure | Dedicated Kafka topics, dedicated Neo4j instance, dedicated ClickHouse namespace, dedicated Redis memory allocation |
| Advanced SLA monitoring | Per-tenant SLA dashboard, SLA breach alerting, uptime SLA reporting for 99.95% contractual commitment |

---

### 19.10 Enterprise Release 1.0

> Orqentra is built as a full enterprise product from day one — not a limited prototype. There is no MVP phase, no throwaway architecture, and no "start small and redesign later" approach.

**Enterprise Release 1.0** is the first production-ready release of the Orqentra platform.

**Release target definition:**

Orqentra Enterprise Release 1.0 is complete when a tenant can:

- Connect ERP, collaboration, IT infrastructure, and industrial systems via registered connectors
- Stream normalized events into the Universal Event Schema in real time
- View live operational intelligence on the Operations Dashboard
- Receive AI-enriched, context-aware alerts via email, Slack, SMS, Teams, and mobile push
- Trigger or receive automatic root cause analysis within 5 seconds of a critical incident
- View forecast risks with evidence chains and confidence levels
- Query the Executive AI Console in natural language and receive cited answers
- Generate automatic post-incident PDF reports
- Manage users, connectors, alert rules, and entity merges from the Admin Portal
- Operate under enterprise-grade tenant isolation, role-based access control, audit logging, and GDPR-compliant data deletion

**Release is NOT complete until:**

- All 27 build steps in Section 19.3 are executed and tested
- Load testing validates platform performance targets from Section 18
- At least one external security audit is complete
- At least two design partner tenants have run in production for 30+ days
- Enterprise governance requirements from Section 19.9 are all implemented and verified

---

## 20. UX/UI and Product Experience Direction

> Orqentra's UX/UI is not a copy of any existing product. It is Orqentra's own premium enterprise SaaS design language, inspired by the quality bar set by Microsoft Fluent 2, Microsoft Entra admin center, Azure Portal, Microsoft Defender, and Microsoft 365 admin center — while maintaining a distinct brand identity, color palette, and product personality.

---

### 20.1 Design Philosophy

Orqentra is a premium enterprise command center. The UI serves executives, administrators, operations managers, and analysts working inside large, complex organizations. Every design decision should reflect that context.

| Principle | What It Means |
|-----------|--------------|
| Premium enterprise SaaS | The interface communicates trust, competence, and reliability — not consumer-app playfulness |
| Microsoft Fluent 2 inspired | Soft corners, clean spacing, neutral backgrounds, subtle borders, clear hierarchy — not heavy shadows or loud gradients |
| Data-dense but not overwhelming | Complex operational data must be scannable. Priority, severity, and status must be visible at a glance without reading every word. |
| AI-first but explainable | AI outputs are never shown as magic. Every score, prediction, and recommendation shows its evidence. |
| Built for investigations | Users frequently move from alert → event → causal chain → entity → resolution. Navigation must support this flow without friction. |
| Command center, not consumer app | Large organizations need dense information surfaces, not minimal whitespace designs optimized for first-time users. |
| Accessible and keyboard-navigable | Enterprise users work across wide monitors, tablets, and sometimes assistive technologies. Contrast, focus states, and keyboard navigation are non-negotiable. |

---

### 20.2 Design Language

#### Color Palette

| Role | Name | Hex |
|------|------|-----|
| Primary accent | Enterprise Blue | `#3478F6` |
| Secondary accent | Cyan | `#00C2FF` |
| Dark background | Dark Navy | `#0B1020` |
| Page background | Background Light | `#F8FAFC` |
| Card / surface | Surface White | `#FFFFFF` |
| Borders | Border Gray | `#E5E7EB` |
| Primary text | Text Dark | `#111827` |
| Secondary text | Text Muted | `#6B7280` |

#### Severity Colors

| Severity | Color | Usage |
|----------|-------|-------|
| `critical` | Red | Active production impact, safety risk |
| `high` | Orange | Significant risk, immediate attention |
| `warning` | Amber | Deviation detected, monitoring required |
| `info` | Blue | Normal operational event |
| `resolved` | Green | Issue closed |
| `unclassified` | Gray | Pending admin review |

#### Visual Language Rules

- **Corners:** Soft rounded (4–8px) on cards, badges, inputs, buttons. Sharper (2px) on tables and dividers.
- **Shadows:** Subtle only — 1px border preferred over drop shadow for cards. Shadows reserved for modals and drawers.
- **Typography:** Clear hierarchy — page title, section header, label, body, caption. System font stack (Segoe UI on Windows, SF Pro on Mac, Inter as web fallback).
- **Spacing:** 4px base unit. Consistent 16px/24px/32px section spacing. Dense tables use 12px row padding.
- **Icons:** Line icons, 20px default, 16px in dense tables. No filled icons except for active/selected states.
- **Buttons:** Primary (filled blue), Secondary (outlined), Tertiary (text only), Destructive (red outlined). No gradient buttons.
- **Status badges:** Pill shape, colored background at 12% opacity, colored text. Example: red background tint with red text for Critical.
- **Tables:** Alternating row tint optional, column headers sticky on scroll, sortable columns, row hover state, checkbox selection for bulk actions.
- **Side panels / drawers:** Slide in from the right. 480–640px wide. Contain detail view without navigating away from the main page. Close on Escape.
- **Empty states:** Illustrated (simple line art), clear heading, one-sentence explanation, one primary action button. Never just a blank white area.
- **Skeleton loaders:** Match the shape of the content they replace. Not a generic spinner for content-heavy pages.

---

### 20.3 Marketing Website Design Direction

Inspired by Microsoft Entra ID, Microsoft Security, and Microsoft Azure product pages in quality and tone. The goal is for an enterprise buyer to land on the page and immediately recognize it as a serious, credible product.

#### Global Header

- Logo (left)
- Navigation: Platform · Solutions · Integrations · Security · Pricing · Resources
- Right: Contact Sales · **Book a Demo** (primary CTA button, blue)
- Sticky on scroll, light background with subtle bottom border

#### Page Structure

| Section | Content |
|---------|---------|
| **Hero** | Enterprise headline + subheadline. Primary CTA: *Book a Demo*. Secondary CTA: *Explore Platform*. Visual: connected systems flowing into one intelligence layer. Background: dark navy gradient. |
| **Problem** | The cost of siloed visibility — undiagnosed failures, reactive operations, hours of manual investigation. Use concrete numbers where possible. |
| **Solution** | Orqentra as the AI Operating System for organizational intelligence. Three pillars: Detect, Forecast, Advise. Clean cards. |
| **How It Works** | Six-step visual flow: Connect → Normalize → Detect anomalies → Correlate root cause → Forecast risks → Advise leadership. |
| **Integrations** | Visual connector library grid. Four categories: ERP, Collaboration, IT Infrastructure, Industrial. Logos where licensed or icon treatment where not. |
| **Use Cases** | Production shutdown diagnosis · ERP and warehouse sync failure · Supplier delay forecasting · IT outage business impact · SCADA-to-ERP correlation · Executive risk intelligence |
| **Product Modules** | Cards for: Live Dashboard · Root Cause Correlation · Forecast Engine · Executive AI Console · Organizational Memory · Mobile Intelligence App · Incident Reports |
| **Security & Compliance** | Tenant isolation · MFA · RBAC · Audit logs · Encryption in transit and at rest · Data residency · Enterprise governance. Use trust badges and compliance framework logos. |
| **Pricing** | Three-column plan comparison: Starter · Growth · Enterprise. Contact sales CTA for Enterprise. |
| **Final CTA** | *"See how Orqentra connects every system into one intelligence layer."* + Book a Demo button. Dark navy background. |

**Brand message (consistent on all pages and materials):** Every system. Every signal. One intelligence.

---

### 20.4 Internal SaaS Application Design Direction

The authenticated Orqentra application is inspired by Microsoft Entra admin center, Azure Portal, Microsoft Defender, and Microsoft 365 admin center — in layout density, navigation structure, and enterprise interaction patterns.

#### Shell Layout

```
┌─────────────────────────────────────────────────────────────────┐
│  TOP BAR: Logo · Org selector · Search · Notifications · User   │
├──────────┬──────────────────────────────────────────────────────┤
│          │  BREADCRUMB / PAGE HEADER + COMMAND BAR              │
│  LEFT    ├──────────────────────────────────────────────────────┤
│  SIDEBAR │                                                       │
│  NAV     │  MAIN CONTENT CANVAS                                 │
│          │  (tables, cards, timelines, graphs, forms)           │
│          │                                      ┌───────────────┤
│          │                                      │ DETAIL PANEL  │
│          │                                      │ (slide-in)    │
└──────────┴──────────────────────────────────────┴───────────────┘
```

- Left sidebar: collapsible, icon + label, grouped sections, active state indicator
- Top bar: sticky, organization selector prominent, global search, notification bell with badge count
- Command bar: page-level actions (Filter, Export, New, Assign) below breadcrumb
- Main canvas: table-first for operational data, card grid for KPI summaries
- Detail panel: slides in from right, 480–640px, overlays without full navigation

---

### 20.5 Main Internal Navigation

| # | Nav Item | Role Access | Notes |
|---|----------|-------------|-------|
| 1 | Overview | All roles | Organization health score, top risks, active incidents, connector health |
| 2 | Live Dashboard | Analyst, Manager, Admin | Real-time event feed with severity/dept/source filters |
| 3 | Events | Analyst, Manager, Admin | Full event search, filter, and detail |
| 4 | Incidents | Manager, Admin, Executive | Open/assigned/escalated incidents, SLA risk |
| 5 | Correlations | Analyst, Manager, Admin | Active RCA results, causal chain viewer |
| 6 | Forecasts | Manager, Admin, Executive | Active forecasts, evidence chains, recommendations |
| 7 | Executive Console | Executive, Admin | Natural language AI query interface |
| 8 | Reports | Manager, Admin, Executive | Incident, executive, SLA, compliance reports |
| 9 | Knowledge Base | Analyst, Manager, Admin | Searchable resolved incident memory |
| 10 | Entities | Analyst, Admin | Canonical entities, aliases, merge proposals, dependency graph |
| 11 | Connectors | Admin | Installed connectors, marketplace, setup wizard, sync logs |
| 12 | Alerts | Manager, Admin | Alert rules, escalation chains, delivery logs |
| 13 | Users & Roles | Admin | User management, role assignment, invitations |
| 14 | Organization Settings | Admin | Org profile, timezone, departments, quotas |
| 15 | Security & Compliance | Admin | MFA policy, SSO, SCIM, data residency, retention |
| 16 | Audit Logs | Admin, Executive | Immutable activity log with export |
| 17 | Usage & Billing | Admin | Event volume, plan limits, billing management |
| 18 | Developer Portal | Admin | API keys, SDK docs, connector SDK, webhook setup |
| 19 | Super Admin | Orqentra internal only | All-tenant management, system health, feature flags |

---

### 20.6 Key Product Screens

#### Overview Screen
The first screen after login. Designed for a 30-second situational awareness read.

- **Organization health score** — single number (0–100) with trend vs. yesterday, color-coded
- **Active critical/high events** — count with delta, click to Events page filtered
- **Top 3 active risks** — forecast cards with probability, timeframe, and one-line summary
- **Open incidents** — count, oldest unassigned, SLA-at-risk count
- **Forecast summary** — highest-probability forecast with evidence count
- **System coverage** — which connector categories are active (ERP / IT / Industrial / Collaboration)
- **Connector health** — count of healthy / degraded / failed connectors
- **AI recommendations** — 1–3 top recommended actions from the intelligence layer

#### Live Dashboard
The operational heartbeat. Real-time event feed, always visible for operations teams.

- **Event feed** — streaming table, newest at top, auto-updates via WebSocket
- **Filters** — severity (multi-select), department, source system, entity type, time range
- **Event timeline** — mini sparkline of event volume over last 60 minutes
- **Correlation surface** — highlighted panel when 2+ events are forming a pattern (confidence %, systems involved)
- **Forecast horizon** — sidebar strip showing active forecasts and countdowns
- **Click any event** → opens Event Detail Side Panel (see below)

#### Event Detail Side Panel
Slides in from the right without leaving the dashboard.

- **Event summary** — title, severity badge, source system, entity name, time
- **Affected entities** — canonical entity names with type icons
- **Business impact** — downstream entities, SLA risk flag, estimated cost if available
- **Anomaly score** — visual gauge with baseline context ("87 Hz vs. baseline 73.5 Hz")
- **Severity scores** — both `anomaly_score` and `severity_score` displayed with tooltip explanations
- **AI tags** — pill badges (maintenance_risk, escalation_needed, etc.)
- **Related events** — linked event IDs with one-line summaries
- **Timeline** — mini timeline of related events in the same correlation window
- **Actions** — Assign to user · Acknowledge · Resolve · Trigger RCA · Add to incident

#### Incidents Page
Focused view for tracking formal incidents from detection to resolution.

- **Table** — incident ID, title, severity, assigned owner, open duration, SLA risk indicator, root cause status, business impact
- **Status filters** — Open · In progress · Awaiting RCA · Resolved · Closed
- **SLA risk highlight** — rows with SLA breach imminent highlighted in amber
- **Click incident** → opens full incident detail page (not a panel — full page for incidents)
- **Incident detail** — summary, event timeline, RCA status, business impact, resolution notes, audit trail

#### Root Cause Analysis Page
The AI diagnosis view. Every RCA result is presented with full transparency.

- **Causal chain timeline** — horizontal timeline showing events in order with system labels and lag times
- **Root cause summary** — one-paragraph AI-generated explanation (Claude output)
- **Contributing factors** — ordered list with confidence weight
- **Evidence list** — every event ID cited, with link to event detail
- **Similar historical incidents** — KB matches with resolution time and outcome
- **Recommended actions** — numbered, prioritized, each linked to assignable ticket creation
- **Confidence level** — percentage with explanation of what reduces confidence (e.g. "graph maturity 0.4 — dependency data still accumulating")
- **AI audit entry** — model version, prompt version, input event count, timestamp — visible on expand
- **Export** — generate PDF incident report from this RCA

#### Forecasts Page
Forward-looking risk view. Designed for managers and executives.

- **Active forecast cards** — one card per active forecast, sorted by probability
- **Card content** — risk title, probability %, confidence level, timeframe, evidence count, last updated
- **Expand card** → evidence chain (ordered signals with source system), historical matches, recommended actions
- **Owner and status** — assign a forecast to an owner, mark as acknowledged/actioned
- **Filter** — by category (operational, infrastructure, workforce, financial, customer)
- **Forecast accuracy track record** — shows confirmed vs. missed forecasts for this org over 90 days

#### Executive Console
Natural language operational intelligence. Designed for executives who do not use the other screens.

- **Query input** — large, prominent text field with placeholder: *"Ask anything about your organization..."*
- **Suggested questions** — 4–6 pre-populated questions based on current org state (e.g. "What caused last week's production delay?", "Which systems pose the highest risk this month?")
- **Answer panel** — streaming SSE response with evidence citations inline. Every factual claim is hyperlinked to its source event or KB entry.
- **Related events** — event IDs referenced in the answer, shown as chips
- **Related reports** — any existing reports relevant to the answer
- **Export** — "Export answer to PDF" button
- **Feedback** — Useful / Not useful buttons on every answer

#### Connectors Page
The connector management hub. Two views: Marketplace and Installed.

- **Marketplace grid** — connector cards organized by category (ERP, Collaboration, IT Infrastructure, Industrial). Each card shows: logo/icon, system name, status (Available / Coming Soon), brief description, Install button.
- **Installed list** — table of active connectors with: name, type, health status badge, last successful sync, events today, error indicator, Actions (Edit / Test / Disable / Logs)
- **Click connector** → opens Connector Setup Wizard or Connector Detail Panel

#### Connector Setup Wizard
8-step guided configuration. Each step is a separate panel within a modal.

| Step | Content |
|------|---------|
| 1. Choose type | Category and system selection |
| 2. Enter credentials | Auth method form — fields vary by connector type. Vault storage explained. |
| 3. Test connection | Live test — shows success/failure with error detail |
| 4. Select data modules | Checkboxes for which event types to collect |
| 5. Map fields | Source field → UES field mapping with defaults pre-filled |
| 6. Define sync schedule | Polling interval or webhook — with event volume estimate |
| 7. Review permissions | Summary of what data will be collected and what Orqentra can access |
| 8. Activate | Final confirmation — connector goes live |

#### Entities Page
The canonical entity registry view. Critical for data quality confidence.

- **Entity list** — table of canonical entities with: name, type, alias count, source systems, health/risk score, last event timestamp
- **Merge proposals** — highlighted section at top if pending proposals exist. Each proposal shows the two entities, similarity score, evidence type (name similarity or co-occurrence), Approve/Reject buttons.
- **Entity detail** — click entity → side panel showing all aliases, source system IDs, linked events, dependency graph neighbors, risk history
- **Dependency graph viewer** — interactive graph showing `DEPENDS_ON` relationships for selected entity, with confidence weights on edges

> **Step 13 v1 scope (design 2026-10-05; `docs/07_UI_UX_SPEC.md` → "Entities page and merge review"):** entity list
> (name, type, alias count, source systems, status, created), the pending-proposal queue with name-similarity evidence and
> its band, and admin-only Approve / Reject with plain-language confirmation. The detail drawer shows aliases. The risk
> score, last event, linked events, risk history and the dependency graph viewer are deferred until a source exists for
> each (graph: the Step 12 graph engine). The evidence type is `name_similarity` only until co-occurrence evidence exists.
> A rejected proposal is not shown again for the same evidence. A pair re-proposed after a source-name change is labelled as
> such and links to its earlier review history.
>
> **S13-7 (2026-10-09; implemented in source, not deployed):** delivered as above, with status / type / name-search filters,
> a "Merge review" tab whose pending queue is the only actionable status (approved / rejected / superseded are read-only
> history) and an explicit SOURCE → TARGET ("target survives") comparison. Deferred: the link from a re-proposed pair to its
> earlier history (no pair-history route exists; the origin label is shown). See `docs/07_UI_UX_SPEC.md` → "S13-7 — as
> delivered".

#### Reports Page
Centralized report library and generation.

- **Report types** — Incident Report · Executive Weekly · Forecast Summary · SLA Compliance · Audit Export · GDPR Deletion Confirmation
- **Report list** — table of generated reports with: type, date, trigger (auto/manual), size, download link
- **Generate** — "New Report" button opens type selector and date range picker
- **Scheduled reports** — manage recurring report subscriptions (weekly executive summary, monthly compliance)
- **PDF preview** — inline preview before download

#### Security & Compliance Page
Enterprise governance control center.

- **MFA policy** — enforce MFA for all users / admins only / off. Current status shown.
- **SSO / SAML / OIDC** — configuration panel. Identity provider setup, metadata exchange, test SSO flow.
- **SCIM provisioning** — enable/disable, SCIM endpoint URL, bearer token management
- **Data residency** — current region assignment, request region change workflow
- **Retention policies** — hot/warm/cold/archive tier durations (read-only for non-Enterprise)
- **Audit export** — date range picker, format (CSV/JSON), download
- **BYOK-ready settings** — placeholder panel with "Coming in Enterprise tier" if not yet enabled
- **GDPR deletion** — initiate deletion workflow, view deletion history and confirmation reports

---

### 20.7 UX Rules for AI Features

AI is Orqentra's most powerful capability and its highest trust risk. The UX must make AI transparent by design, not as an afterthought.

**For every AI-generated output — RCA, forecast, anomaly score, recommendation, or console answer — the UI must always show:**

| Element | Purpose |
|---------|---------|
| Confidence level | Percentage with tooltip explaining what reduces confidence |
| Evidence chain | Ordered list of events, entities, or KB entries that contributed to the output |
| Source event links | Every cited event ID is clickable — opens the event detail |
| Related systems | Which source systems contributed data to this output |
| Historical matches | Similar past incidents or patterns used as context |
| "Why am I seeing this?" | Plain-language explanation of what triggered this output |
| Recommended actions | Prioritized, specific, assignable |
| Feedback buttons | Useful / Not useful — feeds improvement loop |
| AI audit entry | Model name, prompt version, input event count, timestamp — visible on expand, always logged |

**Never:**
- Show an AI score without explaining what it measures
- Show a recommendation without linking it to evidence
- Show a forecast without showing its historical pattern matches
- Use language that implies certainty ("This will fail") rather than probability ("74% probability of failure within 12 days based on these 4 signals")

---

### 20.8 Component System

Orqentra's component system is built once and used across all interfaces — admin portal, operations dashboard, executive console, analyst workspace, and developer portal.

| Component | Description |
|-----------|-------------|
| `AppShell` | Top bar + sidebar + content canvas + optional detail panel |
| `SidebarNav` | Collapsible left navigation with grouped sections, active state, role-filtered items |
| `CommandBar` | Page-level action bar — primary action, secondary actions, filter trigger, export |
| `PageHeader` | Breadcrumb + page title + optional subtitle and meta badges |
| `KPICard` | Single metric with label, value, trend indicator, and click action |
| `HealthScoreCard` | 0–100 score with color band, trend, and one-line status summary |
| `EventTable` | Dense, sortable, filterable table of events with severity badges, entity names, timestamps |
| `EventTimeline` | Horizontal or vertical timeline of events in a correlation window |
| `SeverityBadge` | Pill badge — critical/high/warning/info/resolved/unclassified with correct color |
| `StatusBadge` | Connector health, sync state, incident status — same pill pattern |
| `ConnectorCard` | Logo/icon, system name, health status, last sync, quick actions |
| `SetupWizard` | Multi-step modal with step indicator, back/next, form validation, live test step |
| `DetailDrawer` | Right-slide panel — header, scrollable body, sticky action footer |
| `FilterBar` | Horizontal row of filter dropdowns + search input + active filter chips |
| `SearchInput` | Global search with debounce, recent results, keyboard navigation |
| `EmptyState` | Illustration + heading + body + primary action button |
| `LoadingSkeleton` | Shape-matching skeleton that mirrors the layout of the content it replaces |
| `ErrorState` | Error icon + message + retry action + support link |
| `NotificationToast` | Top-right slide-in — success/warning/error/info variants, auto-dismiss |
| `ConfirmModal` | Destructive action confirmation — title, consequence description, Cancel + Confirm |
| `ReportPreview` | Inline PDF preview with download and share actions |
| `AIAnswerPanel` | Streaming SSE answer with evidence citations, related events, feedback buttons, audit expand |
| `EvidenceChain` | Ordered list of evidence items — each with source, event ID link, weight/confidence |
| `DependencyGraph` | Interactive graph viewer — pan, zoom, node selection, edge weight display, entity detail on click |
| `AnomalyGauge` | Visual gauge showing current value vs. baseline — with threshold line and score |

---

### 20.9 Responsive Design

Orqentra is a desktop-first enterprise application. Responsive behavior is defined by use case, not as a generic "mobile-first" policy.

| Breakpoint | Context | Behavior |
|-----------|---------|---------|
| ≥ 1440px | Wide desktop / NOC screens | Full sidebar expanded, multi-column layouts, detail panels alongside content |
| 1024–1440px | Standard enterprise laptop | Default layout — sidebar collapsible, single-column canvas, panels slide over |
| 768–1024px | Tablet / iPad | Sidebar collapses to icon-only, tables scroll horizontally, panels become full-width drawers |
| < 768px | Mobile web | Simplified navigation (hamburger), summary cards only, no event tables, redirect to native app for operational tasks |

**Native mobile app** (iOS and Android) handles the primary mobile use cases: alert notifications, incident approval, RCA summary, one-tap assignment, daily digest, and AI console queries. Mobile web is a fallback, not the primary mobile experience.

**Large-screen / NOC mode** (≥ 1920px): Sidebar always expanded, dashboard supports multiple panel columns, no drawer — detail opens inline. Designed for network operations centers and executive situation rooms.

---

### 20.10 Design Output Requirements

The following design deliverables are required before development of each interface begins. Design must precede engineering for every new interface.

| Deliverable | Scope |
|-------------|-------|
| Design tokens | Color, spacing, typography, border radius, shadow — exported as CSS variables and JSON |
| Component library | All components from Section 20.8 in Figma with variants, states, and annotations |
| Marketing website | All 10 sections in desktop (1440px) and mobile (375px) |
| Operations dashboard | All screens in desktop — live feed, event detail panel, incident page, RCA page |
| Admin portal | Connector management, user management, org settings, security & compliance |
| Executive console | Query interface, answer panel, evidence chain, export flow |
| Mobile app | All primary screens — digest, alert detail, RCA summary, AI query |
| Dark mode | Full dark variant of all internal app screens (`#0B1020` base, adjusted surface colors) |
| Light mode | Full light variant (`#F8FAFC` base, white surfaces) |
| Accessibility guidelines | Contrast ratios (WCAG AA minimum), focus ring styles, keyboard navigation map, screen reader annotations |
| Empty / loading / error states | All components and pages in their non-data states |
| Responsive layouts | Tablet (768px) and mobile web (375px) variants for all dashboard screens |

> **Brand note:** Orqentra should feel like a premium enterprise SaaS product at the level of quality set by Microsoft, Salesforce, and ServiceNow — while maintaining its own distinct brand identity, color palette, logo, and product personality. The goal is not to look like a Microsoft product. The goal is to meet the same quality bar that enterprise buyers expect when evaluating a platform they will run their organization on.

---

*Orqentra — Organizational Intelligence Platform*
*Every system. Every signal. One intelligence.*
