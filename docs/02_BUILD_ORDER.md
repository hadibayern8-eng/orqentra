# 02 — Build Order

The authoritative 27-step build sequence for Orqentra Enterprise Release 1.0.

Each step must be completed and reviewed before the next step begins, unless steps are explicitly independent (see parallel notes). No step may be skipped.

Source: Section 19.3 of `/docs/Orqentra_Master_Documentation.md`.

> **THIS IS THE IMMUTABLE TARGET BLUEPRINT, NOT THE LIVE EXECUTION TRACKER.** The `Status` column below
> describes the enterprise release plan, not what has been delivered — it is deliberately not updated
> per commit, and a row reading `Pending` is **not** evidence that the work is outstanding. **Current
> execution status and sequencing live in `docs/ORQENTRA_MASTER_CLAUDE_CODE_ROADMAP.md`**, which is the
> single authority for what is done, in progress and next. Delivered repository reality is therefore
> expected to run ahead of the row labels here; when the two disagree, the roadmap and the repository
> win. Connector implementation truth specifically lives in `docs/06_CONNECTOR_FRAMEWORK.md`, and
> adapter identity in `docs/01_REPO_STRUCTURE.md`.
>
> **The live execution authority must be version-controlled.** `docs/ORQENTRA_MASTER_CLAUDE_CODE_ROADMAP.md`
> and its companion `docs/ORQENTRA_CONTINUITY_HANDOFF.md` are **tracked files**: a document that serves as
> the live execution authority must be committed with the repository it describes, and the continuity
> handoff must be updated in the same change whenever the roadmap's current position moves. An untracked
> or uncommitted copy is not authoritative. (Both were untracked until the documentation reconciliation at
> functional baseline `ec07849`.)

---

## Build Philosophy

Orqentra is built as a full enterprise SaaS platform from day one. There is no throwaway MVP architecture. Every service built in Month 1 is the service running in production in Year 3.

**Dependency rule:** You cannot build intelligence without a data platform. You cannot build a data platform without a normalization pipeline. You cannot build a normalization pipeline without connectors. You cannot build connectors without an API contract and identity layer. You cannot build any of that without cloud infrastructure and DevOps tooling.

---

## The 27 Steps

| Step | Work Item | Depends On | Status |
|------|-----------|-----------|--------|
| 1 | Finalize architecture blueprint — all schemas, Kafka topics, API contracts, UES v1 locked | — | Pending |
| 2 | Build DevOps and cloud foundation — EKS, VPC, CI/CD, Istio, observability | Step 1 | Pending |
| 3 | Build IAM, organizations, organization-membership model, roles, tenant plans, and quotas | Step 2 | Pending |
| 4 | Build the protected resource API skeleton — health endpoints, response envelopes, OpenAPI spec, and IAM-token validation (no token issuance) | Step 3 | Pending |
| 5 | Finalize Universal Event Schema v1 — all fields agreed, ClickHouse table created, Kafka topics defined | Steps 3, 4 | Pending |
| 6 | Build connector framework — registration, Vault credential storage, event contract declaration, sync logs, health status | Steps 4, 5 | Pending |
| 7 | Build ERP connectors — Odoo, Microsoft Dynamics 365, SAP, Oracle ERP Cloud | Step 6 | Pending |
| 8 | Build collaboration connectors — Jira, Slack, Microsoft Teams, Gmail, Exchange, Zoom | Step 6 | Pending |
| 9 | Build IT infrastructure connectors — Wazuh, Native Orqentra Agent, firewalls, routers, switches, servers, hypervisors | Step 6 | Pending |
| 10 | Build industrial connectors — SCADA, MES, PLC, OPC-UA, MQTT, Siemens S7, Industrial IoT | Step 6 | Pending |
| 11 | Build Kafka ingestion and normalization pipeline — orqentra-validate, orqentra-resolve, orqentra-classify, orqentra-enrich | Steps 6–10 (at least one connector producing events) | Pending |
| 12 | Build data platform — ClickHouse tiered storage, PostgreSQL schema, Redis quotas, Neo4j/AGE, Pinecone, S3 lifecycle | Step 11 | Pending |
| 13 | Build entity registry, alias matching, merge proposals, and dependency graph bootstrapping | Step 12 | Pending |
| 14 | Build admin portal — connector management, user management, org settings, quota display | Steps 3, 4 | Pending |
| 15 | Build live dashboard — real-time event feed, severity filtering, entity correlation surface | Steps 11, 12 | Pending |
| 16 | Build marketing website — hero, problem/solution, integrations, pricing, demo CTA | Step 15 (dashboard concept proven) | Pending |
| 17 | Build anomaly detection engine — baselines, event-time scoring, anomaly_score, final_severity | Step 12 | Pending |
| 18 | Build root cause correlation engine — ClickHouse event window, graph traversal, Pinecone search, Claude RCA | Steps 13, 17 | Pending |
| 19 | Build forecast engine — pattern detection, co-occurrence models, probability scoring, early signals (Day 30), production accuracy (Day 90) | Steps 13, 17 | Pending |
| 20 | Build knowledge base and organizational memory — KB entry creation from resolved incidents, Pinecone KB index, KB search API | Step 18 | Pending |
| 21 | Build notifications and escalation workflows — alert rules engine, PagerDuty/Slack/email/SMS/Teams/FCM delivery, escalation chains | Steps 17, 18 | Pending |
| 22 | Build incident reports and PDF exports — auto-generated post-mortems, S3 pre-signed URLs | Step 18 | Pending |
| 23 | Build mobile app — iOS and Android, push notifications, live feed, RCA viewer, one-tap assign | Steps 15, 21 | Pending |
| 24 | Build enterprise governance — SSO/SAML/OIDC, SCIM provisioning, MFA enforcement, audit log API, data residency routing, BYOK-ready encryption design | Step 3 | Pending |
| 25 | Build .NET SDK and developer portal — SDK package, OpenAPI-generated client, connector marketplace | Step 4 | Pending |
| 26 | Build usage metering and billing — event volume counters, plan limit enforcement, billing integration, upgrade/downgrade flows | Steps 3, 12 | Pending |
| 27 | Production hardening — load testing (k6/Gatling), chaos engineering, disaster recovery drills, penetration test, compliance evidence collection | All prior steps | Pending |

---

## Step 3 / Step 4 Ownership Note

Step 3 establishes `orqentra-iam` plus the organization, membership, role, plan, and quota foundations. `orqentra-iam` owns authentication, identity, organization-membership writes, the refresh-token/session lifecycle, and JWT issuance. The orchestration boundary between `orqentra-iam` and `orqentra-provision` for organization lifecycle and first-admin provisioning remains to be finalized before implementation. Step 4 (`orqentra-api`) builds the **protected resource API** — it validates IAM-issued tokens, sets tenant context, and serves resource endpoints, issuing no tokens and writing no session records. **All `/v1/auth/*` authentication endpoints are served by `orqentra-iam`, not by `orqentra-api`.**

---

## Parallel Opportunities

Steps that share no dependencies can progress in parallel:

- Steps 7, 8, 9, 10 can all begin in parallel after Step 6 is complete
- Steps 14 and 15 can begin in parallel with Steps 7–11 (Step 14 depends on Steps 3, 4 only)
- Steps 24 and 25 can begin early (Step 24 depends on Step 3 only; Step 25 on Step 4 only)
- Step 26 can begin as soon as Steps 3 and 12 are complete

---

## Enterprise Release 1.0 Completion Criteria

Release 1.0 is complete when:

- [ ] All 27 build steps executed and tested
- [ ] Load testing validates performance targets from Section 18 of the master documentation
- [ ] At least one external security audit complete
- [ ] At least two design partner tenants have run in production for 30+ days
- [ ] All enterprise governance requirements from Section 19.9 implemented and verified
