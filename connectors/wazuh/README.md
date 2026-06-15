# connector: wazuh

**Type:** IT Infrastructure / Security  
**Category:** `it_infrastructure`  
**Transport:** Wazuh REST API polling + syslog  
**Auth:** Wazuh API credentials — stored in Vault  
**Language:** TypeScript / NestJS

## Purpose

Connects Orqentra to an existing Wazuh SIEM deployment. Consumes Wazuh security alerts, normalizes them into the Universal Event Schema, and enriches them with business context.

This connector is non-competitive with Wazuh. Orqentra makes Wazuh more valuable by connecting its security alerts to business impact — a Wazuh authentication anomaly that coincides with an ERP sync failure and SCADA connectivity loss is a very different event when seen together.

## Collected Event Types

| Wazuh Signal | Orqentra Category |
|-------------|------------------|
| Authentication failures | `security` / `auth_failure` |
| File integrity violations | `security` / `policy_breach` |
| Vulnerability detections | `security` / `anomaly` |
| Network anomaly alerts | `infrastructure` / `connectivity` |
| Intrusion detection alerts | `security` / `intrusion` |
| Compliance violations | `security` / `policy_breach` |

## Framework Rules

- Credentials retrieved from Vault at runtime
- Publishes only to `orqentra.raw.events.*`
- Implements `test_connection` endpoint
- Wazuh rule IDs and MITRE ATT&CK mappings carried in the `payload` field

## Status

Structure placeholder. Implementation begins at Build Step 9 per `/docs/02_BUILD_ORDER.md`.
