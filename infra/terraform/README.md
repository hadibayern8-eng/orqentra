# infra/terraform

Terraform infrastructure-as-code for AWS resources.

## Managed Resources (planned)

| Resource | Description |
|----------|-------------|
| EKS Cluster | Kubernetes cluster per region |
| VPC + Subnets | Private/public subnet layout per region |
| RDS PostgreSQL 16 | Multi-AZ PostgreSQL instance |
| MSK (Managed Streaming for Kafka) | Kafka cluster |
| ElastiCache Redis 7 | Redis cluster with Multi-AZ |
| Route 53 | DNS for `orqentraiq.io` and subdomains |
| ACM | TLS certificates for all domains |
| S3 Buckets | ClickHouse warm/cold/archive tiers, PDF reports |
| IAM Roles and Policies | Service account roles for Kubernetes pods |
| CloudWatch | Log groups, alarms |
| AWS SES | Email delivery for notifications |

## Regions

- `me-south` — Bahrain (primary for Gulf region clients)
- `eu-west` — Frankfurt (European clients)
- `us-east` — Virginia (US clients)

## Contents (planned)

```
terraform/
  modules/
    eks/
    rds/
    msk/
    elasticache/
    vpc/
  environments/
    me-south/
    eu-west/
    us-east/
  variables.tf
  outputs.tf
```

## Status

Placeholder. Created at Build Step 2 per `/docs/02_BUILD_ORDER.md`.
