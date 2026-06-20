# 08 — Security Rules

Security requirements for all Orqentra services, APIs, and infrastructure.

Source: Section 14 of `/docs/Orqentra_Master_Documentation.md`.

---

## Non-Negotiable Rules

These rules apply everywhere with no exceptions:

| Rule | Detail |
|------|--------|
| No hardcoded secrets | Never hardcode credentials, API keys, tokens, tenant IDs, passwords, or connection strings in code or config files |
| Vault for connector credentials | Connector credentials stored only as Vault path references in PostgreSQL — never the credential value |
| No credential logging | Never log credentials, tokens, refresh tokens, Vault secrets, or sensitive payload data |
| RBAC on every endpoint | Every API endpoint enforces role + org + resource permissions via OPA |
| Tenant isolation everywhere | Every database query on tenant data includes `WHERE organization_id = $org_id`. Never return data across org boundaries. |
| Audit logging | Every significant user and system action is written to the immutable `audit_log` table |

---

## Authentication & Authorization

- **JWT RS256** access tokens — 15-minute expiry. Issued only by `orqentra-iam`.
- **HttpOnly Secure cookie** for refresh tokens — never accessible from JavaScript.
- **TOTP MFA** mandatory for all `admin` and `executive` role accounts — enforced at org policy level.
- **OPA** (Open Policy Agent) at the API gateway (Kong) is the **primary** edge enforcement for role + org + resource authorization. Gateway fails closed (DENY) if OPA is unavailable.
- **Defense in depth** — `orqentra-iam` and `orqentra-api` each independently validate the JWT signature and claims, the organization (tenant) context, and authorization as applicable. Backend authorization is never delegated wholly to Kong/OPA.
- **mTLS** for Native Agent connections to `orqentra-ingest`.
- **Istio mTLS** between all internal services — zero-trust network; no implicit trust.

---

## Token Storage Rules

| Token Type | Allowed Storage | Forbidden Storage |
|-----------|----------------|------------------|
| Access Token | JavaScript memory only | localStorage, sessionStorage, cookies |
| Refresh Token | HttpOnly Secure cookie | JavaScript memory, localStorage |
| Machine Token | Environment variable / Key Vault | Code, config files, version control |
| Agent Certificate | Agent binary (pinned) | Shared file systems |

---

## Network Security

- **TLS 1.3** on all external connections. TLS 1.2 minimum for legacy systems.
- **Istio service mesh** enforces mTLS between all internal pods — cleartext inter-service traffic is rejected.
- **Kong gateway** is the single entry point for all external traffic. Internal services are not exposed.
- **VPC** with private subnets for all databases and internal services. Only the gateway and load balancers in public subnets.

---

## Encryption

- **In transit:** TLS 1.3 everywhere
- **At rest:** AES-256 for all databases, S3, and backups
- **Key management:** Orqentra manages encryption keys on behalf of tenants by default. BYOK via AWS KMS is designed and ready — available for Enterprise tier.
- **Connector credentials:** Encrypted in HashiCorp Vault using Vault's transit secrets engine.

---

## Tenant Isolation

| Layer | Mechanism |
|-------|-----------|
| PostgreSQL | Row-Level Security (RLS) policies — every table with tenant data has an RLS policy |
| ClickHouse | Per-org user with `max_concurrent_queries` + `max_execution_time` + row policies |
| Kafka | Per-org byte-rate quotas (1 MB/s Starter, 10 MB/s Growth). Dedicated topics for Enterprise. |
| Redis | Per-org memory budget with key TTL discipline. All keys namespaced by `org_id`. |
| Pinecone | Per-org vector count limit. All queries filtered by `organization_id` metadata. |
| Neo4j | Dedicated instance for Enterprise tier. AGE namespace per org for Starter/Growth. |

---

## Database Roles (Target Production Model)

PostgreSQL access uses separate, least-privilege roles. These are the **approved target**; the current local database still uses the transitional superuser role `orqentra_dev`, which must not be presented as the production runtime model.

| Role | Type | Purpose |
|------|------|---------|
| `orqentra_iam` | runtime (login) | `orqentra-iam` runtime. Non-superuser, no BYPASSRLS. Narrowly allowed to execute IAM auth functions and write identity/session records. |
| `orqentra_api` | runtime (login) | `orqentra-api` runtime. Non-superuser, no BYPASSRLS. No cross-tenant auth-function execution. |
| `orqentra_auth` | NOLOGIN owner | Owns the hardened `SECURITY DEFINER` auth functions. |
| `orqentra_migrator` | deployment | Flyway/deployment role only. |

**No service may run with `SUPERUSER` or `BYPASSRLS` in production.** Runtime roles are subject to Row-Level Security; tenant isolation is enforced by RLS, never bypassed.

---

## Audit Logging

Every audit log entry must include:
- `actor_user_id` (null for system actions)
- `action` (machine-readable, e.g., `connector.created`, `user.role_changed`)
- `resource_type` and `resource_id`
- `changes` (before/after for mutations)
- `ip_address`
- `created_at` (immutable — no update or delete on audit_log table)

AI audit entries additionally include:
- Input event IDs
- Retrieved KB entries
- Graph context summary
- Model name and version
- Prompt template version
- Confidence score
- Full output

Retention: 7 years (subject to legal review per jurisdiction — see master documentation Section 14).

---

## GDPR Deletion (72-hour SLA)

Deletion order from request receipt:

1. PostgreSQL — `DELETE WHERE organization_id = $org`
2. ClickHouse — `DROP PARTITION` per-org per-month
3. Neo4j/AGE — `DETACH DELETE` all nodes for org
4. Redis — `SCAN + DEL` all `orqentra:*:{org_id}:*` keys
5. Pinecone — `deleteMany` by `organization_id` filter
6. S3 — `aws s3 rm` prefix recursive
7. Kafka — log compaction removes org records within retention window

The audit trail of the deletion operation itself is retained.

---

## Compliance Targets

| Framework | Applicability |
|-----------|--------------|
| GDPR | EU clients — data residency, right to deletion, consent |
| SOC 2 Type II | US enterprise clients |
| ISO 27001 | Global enterprise standard |
| PDPL | Saudi Arabia clients |
| DIFC / ADGM | UAE financial services clients |
| HIPAA | Healthcare clients |

---

## Employee Intelligence Safeguards

Any feature that analyzes employee-level data (Slack activity, email patterns, workload) requires:
- Explicit org-level consent configuration
- Per-employee transparency notification
- Data minimization — aggregate signals only, never raw message content stored
- GDPR-compliant deletion when employee data is deleted
