# infra/kubernetes

Kubernetes manifests for the Orqentra platform on AWS EKS.

## Namespaces

| Namespace | Purpose |
|-----------|---------|
| `orqentra-prod` | All production services |
| `orqentra-staging` | Staging environment |
| `orqentra-monitoring` | Prometheus, Grafana, Loki, Jaeger |
| `orqentra-infra` | Kafka, Redis, Vault (if self-hosted) |

## Contents (planned)

```
kubernetes/
  namespaces/
  services/
    orqentra-api/
      deployment.yaml
      service.yaml
      hpa.yaml
      configmap.yaml
    orqentra-iam/
    ... (one directory per service)
  connectors/
  infra/
    kafka/
    redis/
    vault/
  monitoring/
    prometheus/
    grafana/
    loki/
  istio/
    peer-authentication.yaml
    authorization-policy.yaml
```

## Deployment Strategy

- `RollingUpdate` with `maxUnavailable: 0` — zero-downtime deployments
- HPA on Kafka consumer lag and CPU utilization per service
- Automatic rollback if error rate > 5% within 5 minutes of deployment

## Status

Placeholder. Created at Build Step 2 per `/docs/02_BUILD_ORDER.md`.
