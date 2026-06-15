# Orqentra — Organizational Intelligence Platform

> **Every system. Every signal. One intelligence.**

Orqentra is an enterprise AI-powered Organizational Intelligence Platform that acts as the nervous system of a company. It connects every system an organization runs — ERP, SCADA, IT infrastructure, email, collaboration tools, and industrial systems — normalizes all signals into a universal event format, and applies AI reasoning to detect problems, diagnose root causes, forecast risks, and advise leadership in real time.

Orqentra does not replace existing systems. It connects to them, learns from them, and builds an intelligence layer on top that no single system — or team of humans — could replicate.

---

## The Three Pillars

| Pillar | What It Does |
|--------|-------------|
| **Detect** | Root cause analysis across all systems — cross-system correlation in seconds |
| **Forecast** | Predict failures before they happen — days before incidents occur |
| **Advise** | AI-driven operational intelligence — natural language queries and auto-reports |

---

## Repository Structure

```
/apps               Client-facing applications (web dashboard, marketing site, mobile app)
/services           Backend microservices — one folder per service
/connectors         Data source connectors — one folder per system
/packages           Shared internal libraries (types, config, auth, events, logger)
/contracts          API and event schema contracts — the source of truth for all integrations
/docs               Engineering documentation, architecture specs, build order
/infra              Infrastructure-as-code (Docker, Kubernetes, Terraform)
```

---

## Technology Stack

| Layer | Technology |
|-------|-----------|
| TypeScript services | Node.js 20 LTS + NestJS 10 |
| .NET services | C# 12 / .NET 8 + ASP.NET Core |
| Native Agent | Go 1.22 |
| Messaging | Apache Kafka (KafkaJS 2.x) |
| Databases | PostgreSQL 16 · ClickHouse · Neo4j / AGE · Redis 7 · Pinecone |
| Infrastructure | Docker + Kubernetes (EKS) + Istio |
| Observability | OpenTelemetry + Prometheus + Grafana + Loki |

---

## Architecture Layers

```
INGESTION LAYER        orqentra-gateway · orqentra-iam · orqentra-ingest
NORMALIZATION PIPELINE orqentra-validate · orqentra-resolve · orqentra-classify · orqentra-enrich
PROCESSING LAYER       orqentra-store · orqentra-graph · orqentra-vector · orqentra-anomaly
INTELLIGENCE LAYER     orqentra-correlate · orqentra-forecast
DELIVERY LAYER         orqentra-api · orqentra-realtime · orqentra-notify · orqentra-reports · orqentra-provision
```

---

## Documentation

All architecture decisions, schemas, build order, and engineering rules are documented in [`/docs`](./docs/).

Start with:
- [`/docs/00_IMPLEMENTATION_RULES_FOR_CLAUDE.md`](./docs/00_IMPLEMENTATION_RULES_FOR_CLAUDE.md)
- [`/docs/01_REPO_STRUCTURE.md`](./docs/01_REPO_STRUCTURE.md)
- [`/docs/02_BUILD_ORDER.md`](./docs/02_BUILD_ORDER.md)

The master documentation is at [`/docs/Orqentra_Master_Documentation.md`](./docs/Orqentra_Master_Documentation.md).

---

## Core Rules

- **Never hardcode secrets, credentials, API keys, or tenant IDs.**
- **Kafka is the default communication layer between services.**
- **Every event must follow the Universal Event Schema** — see [`/contracts/universal-event-schema.json`](./contracts/universal-event-schema.json).
- **Connectors publish raw events only to Kafka.** They do not write to databases or call AI services.
- **Every tenant-facing operation must enforce `organization_id` isolation.**

---

*Orqentra — Organizational Intelligence Platform*
*Every system. Every signal. One intelligence.*
