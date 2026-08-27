<#
    ORQENTRA — PHASE D4 MANDATORY VAULT ACCEPTANCE HARNESS

    Provisions a DISPOSABLE Vault, runs ONLY the D4 mandatory Vault category against it, and proves
    every one of those tests EXECUTED — then destroys the container and its volume.

    WHY THIS SCRIPT EXISTS

    D4 ships an API that writes tenant credentials. The everyday `dotnet test` run is deliberately
    infrastructure-light, so the optional Vault suites SKIP when no server is configured — and a
    skipped credential test is indistinguishable, in a summary line, from a passing one. That is
    acceptable for optional coverage and not acceptable for the acceptance gate of a credential
    surface. This script closes that gap: it fails if Vault cannot be provisioned, and it fails if
    any D4 mandatory test is reported as not executed.

    WHAT IT REFUSES TO DO

      * It will not target the durable local-development Vault, which holds REAL development
        connector credentials. Refused by port, by explicit address, and again inside the test code
        by PersistentVaultGuard.
      * It does not use the real Odoo credential, the real runtime token, or a root token for the
        tests themselves. The tests run under a least-privilege policy scoped to one isolated
        organization prefix; the dev root token is used for BOOTSTRAP only and never exported to
        the test process.
      * It does not write any credential to disk, to the environment beyond this process, or to
        the console. Test credentials are generated per run inside the tests themselves.

    USAGE

        .\scripts\test-d4-vault.ps1
        .\scripts\test-d4-vault.ps1 -Port 8219 -Image hashicorp/vault:1.17
#>
[CmdletBinding()]
param(
    # Deliberately NOT 8200 (common dev default) and NOT 8210 (the durable local-development Vault).
    [int]$Port = 8219,

    [string]$Image = 'hashicorp/vault:1.17',

    [string]$ContainerName = 'orqentra-d4-vault-disposable',

    # Keep the container after the run for diagnosis. Off by default: a credential harness that
    # leaves a server running is a credential harness that eventually gets pointed at something real.
    [switch]$KeepContainer
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

# ── Constants ────────────────────────────────────────────────────────────────

# The durable local-development Vault. Never a target for this harness.
$PersistentVaultPort = 8210

# The one organization prefix the D4 acceptance token may touch. Must match OrgA in
# ConnectorConfigurationVaultAcceptanceTests EXACTLY, or every test fails with a permission
# denial rather than a real result. It must also be a valid UUID: the tests parse it.
$D4TestOrganizationId = 'd4b10000-0000-4000-8000-000000000001'

$TestCategory   = 'D4VaultMandatory'
$RepoRoot       = Split-Path -Parent $PSScriptRoot
$TestProject    = Join-Path $RepoRoot 'services\orqentra-api\tests\OrqentraApi.Tests\OrqentraApi.Tests.csproj'
$ResultsDir     = Join-Path $env:TEMP ("orqentra-d4-vault-" + [Guid]::NewGuid().ToString('N'))
$TrxFileName    = 'd4-vault.trx'

$script:ExitCode = 1

function Write-Step   ([string]$m) { Write-Host "==> $m" -ForegroundColor Cyan }

# Native stderr is NEVER redirected in this script. In Windows PowerShell 5.1 redirecting it wraps
# each line in an ErrorRecord, which $ErrorActionPreference = 'Stop' treats as terminating - so a
# harmless "no such container" would kill the run. Existence is checked instead of being discovered
# through an error.
function Test-ContainerExists ([string]$name) {
    $found = & docker ps -aq --filter "name=^$name$"
    return [bool]$found
}

function Remove-ContainerIfPresent ([string]$name) {
    if (Test-ContainerExists $name) {
        & docker rm -f -v $name | Out-Null
    }
}
function Write-Ok     ([string]$m) { Write-Host "    $m" -ForegroundColor Green }
function Write-Bad    ([string]$m) { Write-Host "    $m" -ForegroundColor Red }

function Stop-Harness ([string]$m) {
    Write-Bad $m
    throw $m
}

# ── 1. Refuse the durable development Vault ──────────────────────────────────

Write-Step "Checking the target is not the durable development Vault"

if ($Port -eq $PersistentVaultPort) {
    Stop-Harness ("REFUSING: port $Port is the durable local-development Vault, which holds real " +
                  "development connector credentials. This harness writes, mutates and probes " +
                  "rejection; point it at a disposable server.")
}

$VaultAddress = "http://127.0.0.1:$Port"

if ($env:ORQENTRA_VAULT_PERSISTENT_ADDR -and
    $env:ORQENTRA_VAULT_PERSISTENT_ADDR.TrimEnd('/') -eq $VaultAddress.TrimEnd('/')) {
    Stop-Harness ("REFUSING: $VaultAddress is ORQENTRA_VAULT_PERSISTENT_ADDR, the durable " +
                  "local-development Vault.")
}

Write-Ok "Target $VaultAddress is not the durable Vault."

# ── 2. Provision a disposable Vault ──────────────────────────────────────────

if (-not (Get-Command docker -ErrorAction SilentlyContinue)) {
    Stop-Harness "Docker is required to provision the disposable Vault, and was not found on PATH."
}

# The dev root token exists only inside this throwaway container and only for bootstrap. It is
# never exported to the test process and never written anywhere.
$BootstrapToken = [Guid]::NewGuid().ToString()

try {
    Write-Step "Provisioning a disposable Vault ($Image) on 127.0.0.1:$Port"

    # Remove a leftover from an interrupted previous run rather than colliding with it.
    Remove-ContainerIfPresent $ContainerName

    docker run -d `
        --name $ContainerName `
        -p "127.0.0.1:${Port}:8200" `
        -e "VAULT_DEV_ROOT_TOKEN_ID=$BootstrapToken" `
        -e 'VAULT_DEV_LISTEN_ADDRESS=0.0.0.0:8200' `
        --cap-add IPC_LOCK `
        $Image | Out-Null

    if ($LASTEXITCODE -ne 0) {
        Stop-Harness "Could not start the disposable Vault container."
    }

    # ── Wait for readiness. A dev-mode Vault is unsealed and initialized immediately, so this
    #    only covers process start and port binding.
    $ready = $false
    foreach ($attempt in 1..40) {
        try {
            $health = Invoke-RestMethod -Uri "$VaultAddress/v1/sys/health" -TimeoutSec 2 -ErrorAction Stop
            if ($health.initialized -and -not $health.sealed) { $ready = $true; break }
        } catch {
            Start-Sleep -Milliseconds 250
        }
    }

    if (-not $ready) {
        & docker logs --tail 30 $ContainerName | ForEach-Object { Write-Bad $_ }
        Stop-Harness "The disposable Vault did not become ready. The D4 acceptance gate cannot run."
    }

    Write-Ok "Disposable Vault is ready."

    # ── 3. Isolated policy and least-privilege token ─────────────────────────

    Write-Step "Creating the isolated D4 policy and acceptance token"

    $bootstrapHeaders = @{ 'X-Vault-Token' = $BootstrapToken }

    # Scoped to ONE organization prefix, and granted only what KV v2 patching needs. No delete and
    # no destroy: the runtime policy grants neither, and an acceptance harness that ran with more
    # privilege than production would prove the wrong thing.
    $policy = @"
path "secret/data/orqentra/development/organizations/$D4TestOrganizationId/connectors/*" {
  capabilities = ["create", "update", "read", "patch"]
}

path "secret/metadata/orqentra/development/organizations/$D4TestOrganizationId/connectors/*" {
  capabilities = ["read", "list"]
}
"@

    Invoke-RestMethod -Method Put `
        -Uri "$VaultAddress/v1/sys/policies/acl/orqentra-d4-acceptance" `
        -Headers $bootstrapHeaders `
        -Body (@{ policy = $policy } | ConvertTo-Json) `
        -ContentType 'application/json' | Out-Null

    $tokenResponse = Invoke-RestMethod -Method Post `
        -Uri "$VaultAddress/v1/auth/token/create" `
        -Headers $bootstrapHeaders `
        -Body (@{
            policies        = @('orqentra-d4-acceptance')
            ttl             = '30m'
            renewable       = $false
            no_default_policy = $true
            display_name    = 'orqentra-d4-acceptance'
        } | ConvertTo-Json) `
        -ContentType 'application/json'

    $acceptanceToken = $tokenResponse.auth.client_token
    if (-not $acceptanceToken) {
        Stop-Harness "Vault did not issue the D4 acceptance token."
    }

    Write-Ok "Issued a least-privilege token scoped to the D4 test organization prefix."

    # ── 4. Export to THIS process only ───────────────────────────────────────
    #
    # Process scope, never User or Machine: a credential in a persisted environment variable
    # outlives the run and is exactly what the standing security rules forbid.

    $env:ORQENTRA_D4_VAULT_ADDR  = $VaultAddress
    $env:ORQENTRA_D4_VAULT_TOKEN = $acceptanceToken

    # ── 5. Run ONLY the mandatory category ───────────────────────────────────

    Write-Step "Running the D4 mandatory Vault acceptance tests"

    New-Item -ItemType Directory -Path $ResultsDir -Force | Out-Null

    dotnet test $TestProject `
        --filter "Category=$TestCategory" `
        --logger "trx;LogFileName=$TrxFileName" `
        --results-directory $ResultsDir `
        --nologo `
        -v q

    $testExitCode = $LASTEXITCODE

    # ── 6. Prove every test EXECUTED ─────────────────────────────────────────

    Write-Step "Verifying no mandatory test was skipped"

    $trxPath = Join-Path $ResultsDir $TrxFileName
    if (-not (Test-Path $trxPath)) {
        Stop-Harness "No test results were produced; the acceptance gate cannot be evaluated."
    }

    [xml]$trx = Get-Content $trxPath
    $counters = $trx.TestRun.ResultSummary.Counters

    $total    = [int]$counters.total
    $executed = [int]$counters.executed
    $passed   = [int]$counters.passed
    $failed   = [int]$counters.failed
    $skipped  = $total - $executed

    Write-Host ''
    Write-Host 'D4 mandatory Vault tests:' -ForegroundColor Cyan
    Write-Host ("  executed {0}" -f $executed)
    Write-Host ("  passed   {0}" -f $passed)
    Write-Host ("  failed   {0}" -f $failed)
    Write-Host ("  skipped  {0}" -f $skipped)
    Write-Host ''

    if ($total -eq 0) {
        Stop-Harness ("No tests matched Category=$TestCategory. An acceptance gate that runs " +
                      "nothing is not an acceptance gate.")
    }

    if ($skipped -gt 0) {
        Stop-Harness ("$skipped mandatory D4 Vault test(s) were SKIPPED. This run does not " +
                      "constitute D4 acceptance.")
    }

    if ($failed -gt 0 -or $testExitCode -ne 0) {
        Write-Bad "D4 mandatory Vault acceptance FAILED."
        $script:ExitCode = if ($testExitCode -ne 0) { $testExitCode } else { 1 }
    } else {
        Write-Ok "D4 mandatory Vault acceptance PASSED ($passed/$total executed)."
        $script:ExitCode = 0
    }
}
catch {
    Write-Bad $_.Exception.Message
    $script:ExitCode = 1
}
finally {
    # ── 7. Destroy the container AND its volume, unconditionally ─────────────

    $env:ORQENTRA_D4_VAULT_TOKEN = $null
    $env:ORQENTRA_D4_VAULT_ADDR  = $null

    if ($KeepContainer) {
        Write-Host "    Leaving $ContainerName running (-KeepContainer)." -ForegroundColor Yellow
    } else {
        Write-Step "Destroying the disposable Vault"
        # -v removes anonymous volumes with the container, so nothing written during the run
        # survives it.
        Remove-ContainerIfPresent $ContainerName
        Write-Ok "Container and volume removed."
    }

    if (Test-Path $ResultsDir) {
        Remove-Item -Recurse -Force $ResultsDir -ErrorAction SilentlyContinue
    }
}

exit $script:ExitCode
