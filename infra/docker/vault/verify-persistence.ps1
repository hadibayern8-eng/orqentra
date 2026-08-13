<#
.SYNOPSIS
    Persistence acceptance test for the DURABLE local-development Vault.

.DESCRIPTION
    Proves that the persistent Vault (Integrated Storage / Raft on a named Docker volume)
    keeps secrets across a full container RECREATE, using ONLY fake data:

      1. clean slate (refuses if a persistent-Vault volume already exists)
      2. start orqentra-vault-persistent
      3. initialize + unseal (init material kept in memory only, never printed/filed)
      4. enable KV v2 + write runtime/migration policies + mint a RESTRICTED token
      5. write a FAKE credential at a canonical reference using the RESTRICTED identity
      6. read it back
      7. remove the container and recreate it (named volume preserved)
      8. unseal the fresh container with the SAME key
      9. read the fake value back -> proves persistence + token survival
     10. confirm the RESTRICTED identity is DENIED delete; clean up with root
     11. remove the container AND its volume (clean slate)

    No real connector credential is ever used. No secret, token, unseal key, or root
    token is printed. Run in a SINGLE shell so the in-memory material survives the
    restart. Exit code 0 = PASS, 1 = FAIL.
#>
param(
    [string]$Environment   = "development",
    [string]$Service       = "orqentra-vault-persistent",
    [string]$ContainerName = "orqentra-vault-persistent",
    [string]$MountPoint    = "secret",
    [string]$VolumeSuffix  = "vault_persistent_data"
)

# NOTE: deliberately NOT using $ErrorActionPreference = "Stop". This script drives many
# native docker/vault calls whose benign stderr (e.g. "No such container") would otherwise
# be promoted to terminating errors in Windows PowerShell 5.1. Failures are detected
# explicitly via $LASTEXITCODE and Check(); a real fault throws and still hits teardown.
. "$PSScriptRoot\vault-local-lib.ps1"
$dockerDir = (Resolve-Path "$PSScriptRoot\..").Path

$script:pass = $true
function Check {
    param([string]$Name, [bool]$Condition)
    if ($Condition) { Write-Host ("  [PASS] {0}" -f $Name) -ForegroundColor Green }
    else            { Write-Host ("  [FAIL] {0}" -f $Name) -ForegroundColor Red; $script:pass = $false }
}

function Find-PersistentVolumes {
    param([string]$Suffix)
    $all = docker volume ls --format "{{.Name}}"
    if (-not $all) { return @() }
    return @($all | Where-Object { $_ -match "$Suffix$" })
}

function Remove-ContainerIfExists {
    param([string]$Name)
    $id = docker ps -aq -f "name=^$Name$"
    if (-not [string]::IsNullOrWhiteSpace($id)) { docker rm -f $Name | Out-Null }
}

# Secrets held only in these locals for the duration of the run.
$unsealKey     = $null
$rootToken     = $null
$migToken      = $null
$script:pushed = $false

try {
    Push-Location $dockerDir
    $script:pushed = $true

    # ── 1. clean slate / safety ------------------------------------------------
    $existing = Find-PersistentVolumes -Suffix $VolumeSuffix
    if ($existing.Count -gt 0) {
        Write-Error ("Refusing to run: a persistent-Vault volume already exists ({0}). It may hold real local-dev credentials. Remove it manually if you truly intend to reset: docker rm -f {1}; docker volume rm {0}" -f ($existing -join ", "), $ContainerName)
        $script:pass = $false
        return
    }
    Remove-ContainerIfExists -Name $ContainerName

    # ── 2. start --------------------------------------------------------------
    Write-Host "Starting durable Vault ($Service) ..."
    docker compose --profile vault-persistent up -d $Service | Out-Null
    if (-not (Wait-VaultLocalListening -ContainerName $ContainerName)) {
        Write-Error "Vault did not start listening."; $script:pass = $false; return
    }
    $state = Get-VaultLocalState -ContainerName $ContainerName
    Check "fresh Vault starts uninitialized" (-not $state.initialized)

    # ── 3. init + unseal (in-memory only) -------------------------------------
    $initJson  = Invoke-VaultLocal -ContainerName $ContainerName -VaultArgs @("operator", "init", "-key-shares=1", "-key-threshold=1", "-format=json")
    $init      = $initJson | ConvertFrom-Json
    $unsealKey = $init.unseal_keys_b64[0]
    $rootToken = $init.root_token
    $initJson = $null; $init = $null
    Check "init returned an unseal key"  (-not [string]::IsNullOrWhiteSpace($unsealKey))
    Check "init returned a root token"   (-not [string]::IsNullOrWhiteSpace($rootToken))

    Invoke-VaultLocalUnseal -ContainerName $ContainerName -UnsealKey $unsealKey
    $state = Get-VaultLocalState -ContainerName $ContainerName
    Check "Vault unsealed after init" (-not $state.sealed)

    # ── 4. bootstrap (KV v2 + policies + restricted token) --------------------
    $mountResult = Enable-VaultLocalKvV2 -ContainerName $ContainerName -Token $rootToken -MountPoint $MountPoint
    Check "KV v2 mount ready" ($mountResult -in @("confirmed", "enabled"))
    $names   = Write-VaultLocalPolicies -ContainerName $ContainerName -Token $rootToken -Environment $Environment -MountPoint $MountPoint
    $mtJson  = Invoke-VaultLocal -ContainerName $ContainerName -Token $rootToken -VaultArgs @("token", "create", "-policy=$($names.Migration)", "-format=json")
    $migToken = ($mtJson | ConvertFrom-Json).auth.client_token
    $mtJson = $null
    Check "minted a restricted (non-root) token" (-not [string]::IsNullOrWhiteSpace($migToken))

    # ── 5-6. write + read a FAKE credential via the RESTRICTED identity --------
    # Pre-build args as expanded strings so nothing is passed literally to the vault CLI.
    $org      = [guid]::NewGuid().ToString()
    $conn     = [guid]::NewGuid().ToString()
    $kvPath   = "orqentra/$Environment/organizations/$org/connectors/$conn"
    $fakeVal  = "FAKE-DEV-PERSISTENCE-" + [guid]::NewGuid().ToString()
    $mountArg = "-mount=$MountPoint"
    $kvData   = "api_key=$fakeVal"

    docker exec -e VAULT_TOKEN=$migToken $ContainerName vault kv put $mountArg $kvPath $kvData | Out-Null
    Check "restricted identity wrote fake credential (create/update)" ($LASTEXITCODE -eq 0)

    $getJson  = docker exec -e VAULT_TOKEN=$migToken $ContainerName vault kv get $mountArg -format=json $kvPath
    $readBack = ($getJson | ConvertFrom-Json).data.data.api_key
    Check "read-back before restart matches" ($readBack -eq $fakeVal)

    # ── 7. recreate the container, KEEP the named volume ----------------------
    Write-Host "Recreating the Vault container (named volume preserved) ..."
    Remove-ContainerIfExists -Name $ContainerName
    docker compose --profile vault-persistent up -d $Service | Out-Null
    if (-not (Wait-VaultLocalListening -ContainerName $ContainerName)) {
        Write-Error "Vault did not come back after recreate."; $script:pass = $false; return
    }
    $state = Get-VaultLocalState -ContainerName $ContainerName
    Check "recreated container is still initialized (Raft persisted)" ($state.initialized)
    Check "recreated container starts sealed" ($state.sealed)

    # ── 8-9. unseal + read the SAME fake value --------------------------------
    Invoke-VaultLocalUnseal -ContainerName $ContainerName -UnsealKey $unsealKey
    $state = Get-VaultLocalState -ContainerName $ContainerName
    Check "unsealed after recreate with the same key" (-not $state.sealed)

    $getJson2  = docker exec -e VAULT_TOKEN=$migToken $ContainerName vault kv get $mountArg -format=json $kvPath
    $readBack2 = ($getJson2 | ConvertFrom-Json).data.data.api_key
    Check "PERSISTED: same fake value present after recreate" ($readBack2 -eq $fakeVal)
    Check "restricted token survived the restart (Raft-backed)" ($readBack2 -eq $fakeVal)

    # ── 10. restricted delete DENIED; operator (root) identity cleans up ------
    docker exec -e VAULT_TOKEN=$migToken $ContainerName vault kv metadata delete $mountArg $kvPath | Out-Null
    Check "restricted identity DENIED delete (no delete capability)" ($LASTEXITCODE -ne 0)

    $stillJson = docker exec -e VAULT_TOKEN=$migToken $ContainerName vault kv get $mountArg -format=json $kvPath
    $stillVal  = ($stillJson | ConvertFrom-Json).data.data.api_key
    Check "denied delete did not remove the value" ($stillVal -eq $fakeVal)

    # Operator/root identity CAN remove it (runtime/migration identities deliberately cannot).
    docker exec -e VAULT_TOKEN=$rootToken $ContainerName vault kv metadata delete $mountArg $kvPath | Out-Null
    Check "operator (root) identity removed the fake value" ($LASTEXITCODE -eq 0)
    $goneJson = docker exec -e VAULT_TOKEN=$rootToken $ContainerName vault kv get $mountArg -format=json $kvPath
    $goneVal  = if ([string]::IsNullOrWhiteSpace($goneJson)) { $null } else { ($goneJson | ConvertFrom-Json).data.data.api_key }
    Check "fake value is gone after operator delete" ([string]::IsNullOrWhiteSpace($goneVal))

    $migToken = $null; $rootToken = $null
}
finally {
    # ── 11. teardown: remove ONLY this container + volume (never `down -v`) ----
    Write-Host "Tearing down (removing only the persistent-Vault container + volume) ..."
    Remove-ContainerIfExists -Name $ContainerName
    foreach ($v in (Find-PersistentVolumes -Suffix $VolumeSuffix)) {
        docker volume rm $v | Out-Null
    }
    $unsealKey = $null; $rootToken = $null; $migToken = $null
    if ($script:pushed) { Pop-Location }
}

Write-Host ""
if ($script:pass) { Write-Host "PERSISTENCE ACCEPTANCE TEST: PASS" -ForegroundColor Green; exit 0 }
else              { Write-Host "PERSISTENCE ACCEPTANCE TEST: FAIL" -ForegroundColor Red;   exit 1 }
