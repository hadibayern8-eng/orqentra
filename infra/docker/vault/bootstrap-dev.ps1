<#
.SYNOPSIS
    Operator-only bootstrap for the local dev-mode Vault container.

.DESCRIPTION
    Run this once after the `vault` service in docker-compose.yml is up. It uses the Vault
    DEV ROOT TOKEN (bootstrap-only - never used by the running API) to:
      1. Verify the "secret/" mount is specifically KV v2 (never assumed) and enable it as v2
         if it does not exist yet.
      2. Write a least-privilege policy scoped to this environment's connector-secret paths only
         - no system/root/admin capabilities, no other mounts, no list capability, and
         deliberately NO delete capability (Phase A keeps DeleteSecretAsync denied by policy).
      3. Issue a single least-privilege application token bound to that policy.

    The root token and the newly issued application token are NEVER printed, logged, or written
    to any file. This script must be dot-sourced so it can set ORQENTRA_VAULT_APP_TOKEN directly
    in your current PowerShell session:

        . .\infra\docker\vault\bootstrap-dev.ps1

    If you run it normally (not dot-sourced), the environment variable will not persist in your
    shell - re-run it dot-sourced.

.PARAMETER Environment
    Vault path environment segment. Must match Vault:EnvironmentSegment in appsettings.
    Defaults to "development".

.PARAMETER ContainerName
    Name of the running Vault container. Defaults to "orqentra-vault".

.PARAMETER MountPoint
    KV mount point. Defaults to "secret".
#>
param(
    [string]$Environment    = "development",
    [string]$ContainerName  = "orqentra-vault",
    [string]$MountPoint     = "secret"
)

if ([string]::IsNullOrWhiteSpace($env:VAULT_DEV_ROOT_TOKEN)) {
    Write-Error "VAULT_DEV_ROOT_TOKEN is not set in this shell. Source it from your .env first."
    return
}

function Invoke-VaultCli {
    param([string[]]$VaultArgs)
    docker exec -e VAULT_TOKEN=$env:VAULT_DEV_ROOT_TOKEN $ContainerName vault @VaultArgs
}

Write-Host "Checking whether '$MountPoint/' is mounted, and specifically as KV v2 ..."
$mountsJson = Invoke-VaultCli @("secrets", "list", "-format=json")
$mounts     = $mountsJson | ConvertFrom-Json
$mountKey   = "$MountPoint/"
$mountProp  = $mounts.PSObject.Properties | Where-Object { $_.Name -eq $mountKey }

if ($mountProp) {
    $version = $mountProp.Value.options.version
    if ($version -ne "2") {
        Write-Error ("Mount '$mountKey' exists but reports KV version '$version', not '2'. " +
            "Refusing to proceed - a 'secret/' mount must never be assumed to be v2.")
        return
    }
    Write-Host "Confirmed: '$mountKey' is KV v2."
}
else {
    Write-Host "Mount '$mountKey' does not exist yet - enabling it as KV v2."
    Invoke-VaultCli @("secrets", "enable", "-path=$MountPoint", "-version=2", "kv") | Out-Null
}

$policyName = "orqentra-api-$Environment"
Write-Host "Writing least-privilege policy '$policyName' (create/read/update/patch on connector-secret data only; no delete, no list, no sys/*, no root) ..."

# 'patch' is required so VaultSecretStore.StoreSecretAsync can merge a single field via a
# server-side KV v2 PATCH instead of a client-side read-merge-overwrite. delete/list/sys/root
# remain intentionally denied.
$policyHcl = @"
path "$MountPoint/data/orqentra/$Environment/organizations/+/connectors/+" {
  capabilities = ["create", "read", "update", "patch"]
}
path "$MountPoint/metadata/orqentra/$Environment/organizations/+/connectors/+" {
  capabilities = ["read"]
}
"@

$policyHcl | docker exec -i -e VAULT_TOKEN=$env:VAULT_DEV_ROOT_TOKEN $ContainerName vault policy write $policyName - | Out-Null

Write-Host "Issuing a least-privilege application token bound to '$policyName' ..."
$tokenJson = Invoke-VaultCli @("token", "create", "-policy=$policyName", "-format=json")
$tokenObj  = $tokenJson | ConvertFrom-Json
$appToken  = $tokenObj.auth.client_token

if ([string]::IsNullOrWhiteSpace($appToken)) {
    Write-Error "Failed to obtain an application token from Vault. Nothing was set."
    return
}

# Set it directly in the CALLING session only - this script must be dot-sourced for this
# assignment to be visible after it returns. The token value itself is never written to the
# console, a log, or any file.
$env:ORQENTRA_VAULT_APP_TOKEN = $appToken
$appToken = $null
$tokenJson = $null
$tokenObj = $null

# -- Phase B migration identity ------------------------------------------------
# A SEPARATE operator identity for the one-time connector_secrets -> Vault migration. It is scoped
# to exactly the same connector-secret paths and capabilities as the runtime role
# (create/read/update/patch - no delete/list/sys/root), but is a distinct named policy + token so
# the migration never borrows the runtime app token. Root is used ONLY here to create it.
$migrationPolicyName = "orqentra-migration-$Environment"
Write-Host "Writing least-privilege migration policy '$migrationPolicyName' ..."

$migrationPolicyHcl = @"
path "$MountPoint/data/orqentra/$Environment/organizations/+/connectors/+" {
  capabilities = ["create", "read", "update", "patch"]
}
path "$MountPoint/metadata/orqentra/$Environment/organizations/+/connectors/+" {
  capabilities = ["read"]
}
"@

$migrationPolicyHcl | docker exec -i -e VAULT_TOKEN=$env:VAULT_DEV_ROOT_TOKEN $ContainerName vault policy write $migrationPolicyName - | Out-Null

Write-Host "Issuing a least-privilege migration token bound to '$migrationPolicyName' ..."
$migTokenJson = Invoke-VaultCli @("token", "create", "-policy=$migrationPolicyName", "-format=json")
$migTokenObj  = $migTokenJson | ConvertFrom-Json
$migToken     = $migTokenObj.auth.client_token

if ([string]::IsNullOrWhiteSpace($migToken)) {
    Write-Error "Failed to obtain a migration token from Vault."
    return
}

$env:ORQENTRA_MIGRATION_VAULT_TOKEN = $migToken
$migToken = $null
$migTokenJson = $null
$migTokenObj = $null

Write-Host ""
Write-Host "ORQENTRA_VAULT_APP_TOKEN and ORQENTRA_MIGRATION_VAULT_TOKEN have been set in this"
Write-Host "PowerShell session (values not displayed)."
Write-Host "If this script was not dot-sourced (. .\infra\docker\vault\bootstrap-dev.ps1), the"
Write-Host "variables were NOT set in your shell - re-run it dot-sourced."
Write-Host "Both policies grant create/read/update/patch on this environment's connector-secret"
Write-Host "paths only - no delete, no list, no other mounts, no system/root capabilities."
Write-Host "The migration token is a SEPARATE operator identity; the runtime API never uses it."
