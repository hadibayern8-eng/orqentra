# =============================================================================
# Orqentra — DURABLE LOCAL-DEVELOPMENT Vault  (NOT dev mode, NOT for tests)
# =============================================================================
# Configures the persistent local-development Vault that holds REAL local
# development connector credentials. It uses Integrated Storage (Raft) on a
# persistent Docker named volume, so secrets survive container recreation.
#
# This is deliberately DIFFERENT from:
#   - the disposable dev-mode Vault (compose service `vault`, in-memory, auto-
#     unsealed) which exists ONLY for automated integration tests; and
#   - production Vault, which is NOT configured here. Production must use TLS, a
#     real auto-unseal/seal mechanism, and short-lived workload identity — none of
#     which apply to a single-node local box.
#
# LOCAL-DEV-ONLY CHOICES — must never be copied to production:
#   tls_disable   = 1     -> plain HTTP, published to loopback only. Prod needs TLS.
#   disable_mlock = true  -> convenience for a single container. Prod should keep
#                            mlock enabled (with the IPC_LOCK capability) so secret
#                            material is never paged to disk.
# =============================================================================

ui = true

# Raft data lives under /vault/file — a path the hashicorp/vault image pre-creates owned
# by the non-root `vault` user, so a fresh named volume mounted here is writable. (A volume
# at /vault/data would be root-owned and Vault could not open the bolt file.)
storage "raft" {
  path    = "/vault/file"
  node_id = "orqentra-local-dev-1"
}

# Loopback-facing listener only. docker-compose publishes the container port to
# 127.0.0.1 on the host, so this Vault is never reachable off the local machine.
listener "tcp" {
  address     = "0.0.0.0:8200"
  tls_disable = 1
}

api_addr     = "http://127.0.0.1:8200"
cluster_addr = "http://127.0.0.1:8201"

disable_mlock = true
