<#
.SYNOPSIS
    Shared helpers for the DURABLE local-development Vault (service
    orqentra-vault-persistent). Contains NO secrets and prints none.

.DESCRIPTION
    Dot-sourced by:
      - bootstrap-local.ps1     (operator init / unseal / policy workflow)
      - verify-persistence.ps1  (fake-data persistence acceptance test)

    The two connector-secret policies written here are intentionally identical to the
    ones in infra/docker/vault/bootstrap-dev.ps1 (the disposable dev-mode Vault):
    create/read/update/patch on this environment's connector-secret data path, read on
    its metadata path, and NOTHING else — no delete, no list, no sys/*, no root, no
    other mount. If you change one set, change the other.
#>

# Runs the vault CLI inside the persistent container. VAULT_ADDR is already set in the
# container's environment. An optional token is passed via env (never as a CLI arg, so
# it never lands in the container's visible process arguments). Returns raw stdout;
# callers inspect $LASTEXITCODE.
function Invoke-VaultLocal {
    param(
        [Parameter(Mandatory)][string]$ContainerName,
        [Parameter(Mandatory)][string[]]$VaultArgs,
        [string]$Token
    )
    if ([string]::IsNullOrWhiteSpace($Token)) {
        return docker exec $ContainerName vault @VaultArgs
    }
    return docker exec -e VAULT_TOKEN=$Token $ContainerName vault @VaultArgs
}

# Returns the parsed `vault status` object (Initialized / Sealed / ...), or $null if the
# server is not responding yet. `vault status` returns exit code 2 when sealed — that is
# expected and not an error here.
function Get-VaultLocalState {
    param([Parameter(Mandatory)][string]$ContainerName)
    $json = Invoke-VaultLocal -ContainerName $ContainerName -VaultArgs @("status", "-format=json")
    if ([string]::IsNullOrWhiteSpace($json)) { return $null }
    try { return ($json | ConvertFrom-Json) } catch { return $null }
}

# Waits until the Vault process inside the container answers a status query.
function Wait-VaultLocalListening {
    param(
        [Parameter(Mandatory)][string]$ContainerName,
        [int]$Retries = 60
    )
    for ($i = 0; $i -lt $Retries; $i++) {
        if ($null -ne (Get-VaultLocalState -ContainerName $ContainerName)) { return $true }
        Start-Sleep -Seconds 1
    }
    return $false
}

# Unseals using a single key. The key is passed as an argument (piping to `docker exec -i`
# stdin from Windows PowerShell mangles it via output encoding). This briefly exposes the
# key in the container's process list — acceptable ONLY because this is a local-development
# Vault. The printed unseal status table does not contain the key.
function Invoke-VaultLocalUnseal {
    param(
        [Parameter(Mandatory)][string]$ContainerName,
        [Parameter(Mandatory)][string]$UnsealKey
    )
    docker exec $ContainerName vault operator unseal $UnsealKey | Out-Null
}

# Verifies that "$MountPoint/" is specifically KV v2, enabling it as v2 if it is absent.
# Never assumes an existing mount is v2. Requires a privileged token.
function Enable-VaultLocalKvV2 {
    param(
        [Parameter(Mandatory)][string]$ContainerName,
        [Parameter(Mandatory)][string]$Token,
        [string]$MountPoint = "secret"
    )
    $mountsJson = Invoke-VaultLocal -ContainerName $ContainerName -Token $Token -VaultArgs @("secrets", "list", "-format=json")
    $mounts     = $mountsJson | ConvertFrom-Json
    $mountKey   = "$MountPoint/"
    $mountProp  = $mounts.PSObject.Properties | Where-Object { $_.Name -eq $mountKey }

    if ($mountProp) {
        $version = $mountProp.Value.options.version
        if ($version -ne "2") {
            throw "Mount '$mountKey' exists but reports KV version '$version', not '2'. Refusing to proceed."
        }
        return "confirmed"
    }

    Invoke-VaultLocal -ContainerName $ContainerName -Token $Token -VaultArgs @("secrets", "enable", "-path=$MountPoint", "-version=2", "kv") | Out-Null
    return "enabled"
}

# The connector-secret policy HCL. Runtime and migration identities use the same scoped
# capabilities but are written as two distinct named policies (and bound to two distinct
# tokens) so the migration never borrows the runtime identity.
function Get-VaultLocalConnectorPolicyHcl {
    param(
        [Parameter(Mandatory)][string]$Environment,
        [string]$MountPoint = "secret"
    )
    return @"
path "$MountPoint/data/orqentra/$Environment/organizations/+/connectors/+" {
  capabilities = ["create", "read", "update", "patch"]
}
path "$MountPoint/metadata/orqentra/$Environment/organizations/+/connectors/+" {
  capabilities = ["read"]
}
"@
}

# Writes the runtime API policy (orqentra-api-<env>) and the separate migration policy
# (orqentra-migration-<env>). Requires a privileged token. Returns the two policy names.
#
# The HCL is staged as a BOM-free file copied into the container rather than piped to
# `vault policy write -` on stdin: Windows PowerShell 5.1 prepends a byte-order mark when
# piping strings to a native process, which Vault's HCL parser rejects ("At 1:1: illegal char").
function Write-VaultLocalPolicies {
    param(
        [Parameter(Mandatory)][string]$ContainerName,
        [Parameter(Mandatory)][string]$Token,
        [Parameter(Mandatory)][string]$Environment,
        [string]$MountPoint = "secret"
    )
    $hcl            = Get-VaultLocalConnectorPolicyHcl -Environment $Environment -MountPoint $MountPoint
    $runtimeName    = "orqentra-api-$Environment"
    $migrationName  = "orqentra-migration-$Environment"
    $containerPath  = "/tmp/orqentra-connector-policy.hcl"

    $tmp = [System.IO.Path]::GetTempFileName()
    try {
        [System.IO.File]::WriteAllText($tmp, $hcl, (New-Object System.Text.UTF8Encoding($false)))
        docker cp $tmp "${ContainerName}:${containerPath}" | Out-Null
        docker exec -e VAULT_TOKEN=$Token $ContainerName vault policy write $runtimeName $containerPath | Out-Null
        docker exec -e VAULT_TOKEN=$Token $ContainerName vault policy write $migrationName $containerPath | Out-Null
        docker exec $ContainerName rm -f $containerPath | Out-Null
    }
    finally {
        Remove-Item $tmp -Force -ErrorAction SilentlyContinue
    }

    return @{ Runtime = $runtimeName; Migration = $migrationName }
}
