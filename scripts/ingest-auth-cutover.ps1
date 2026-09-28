<#
.SYNOPSIS
    The Item 12 S5 REAL-DEVELOPMENT cutover playbook, as gated, one-step-at-a-time commands.
    Nothing runs without -Execute, and every step re-checks every earlier step's live result first.

.DESCRIPTION
    FROZEN ORDER (scripts/lib/ingest-cutover-checks.ps1 enforces it):

      -Step 1  ROLE       provision orqentra_ingest (exact posture, fresh password), apply the
                          committed S2 grant script unchanged, verify posture/grants, prove the
                          direct login.                  -> scripts/ingest-db-credential.ps1
      -Step 2  PRINCIPAL  create the service-principal verifier (IAM half) and secret (API half).
                                                         -> scripts/ingest-service-principal.ps1
      -Step 3  API        restart IAM (verifier) and then the S5 API (secret) through the canonical
                          start-local-dev.ps1. The OLD ingest ignores the Authorization header, so
                          this is compatible on its own. The Vault IAM CONFIRM prompt appears here.
      -Step 4  INGEST     snapshot the pre-cutover ingest image, rebuild and recreate ONLY ingest with
                          the authenticated configuration, prove 401 for anonymous requests.
                                                         -> scripts/ingest-runtime.ps1
      -Step 5  PROOF      prove an authenticated connector -> ingest delivery (HTTP 202) happened
                          after activation. Trigger a connector sync from the dashboard, then run it.

    STOP CONDITIONS. Every step first evaluates the standing preconditions (HEAD lineage, origin/main
    still S4, clean tracked tree, V040 hash, no V041, real Flyway head 040, no unexpected
    orqentra_ingest* role, service principal not partial, IAM/API port ownership known, continuity
    docs outside Git) plus that step's own prerequisites. Any refusal stops the run BEFORE anything
    changes. A failure inside a step stops immediately with that step's rollback hint; nothing ever
    falls back to anonymous ingest.

    ROLLBACK (explicit operator actions, never automatic):
      ingest image : .\scripts\ingest-runtime.ps1 -Action rollback -ConfirmRollbackToPreS5Image
      principal    : .\scripts\ingest-service-principal.ps1 -Action rotate   (or -Action disable -ConfirmDisable)
                     issued service tokens remain valid until expiry (at most 900 s)
      ingest role  : .\scripts\ingest-db-credential.ps1 -Action rotate-password
                     DROP ROLE is a deliberate manual decision; no tool here performs it
      IAM          : .\scripts\run-iam-local.ps1 -NoServicePrincipal (explicit, refused if configured)

.PARAMETER Action
    preflight  Collect facts (read-only) and print every refusal for -Step.
    plan       Print the frozen order, each step's command and stop conditions.
    run        Run -Step; requires -Execute. Without -Execute it is a dry run of the gate.
#>
[CmdletBinding()]
param(
    [ValidateSet('preflight', 'plan', 'run')]
    [string]$Action = 'plan',

    [ValidateRange(1, 5)]
    [int]$Step = 1,

    [switch]$Execute,

    [int]$IamPort = 3101,
    [int]$ApiPort = 5000
)

$RepoRoot = Split-Path -Parent $PSScriptRoot
$LogDir   = Join-Path $RepoRoot 'logs\local-dev'
. (Join-Path $PSScriptRoot 'lib\native-stdin.ps1')
. (Join-Path $PSScriptRoot 'lib\local-postgres-credential.ps1')
. (Join-Path $PSScriptRoot 'lib\ingest-cutover-checks.ps1')

$StepNames = @{ 1 = 'role'; 2 = 'principal'; 3 = 'api'; 4 = 'ingest'; 5 = 'proof' }

function Stop-Cutover {
    param([string]$Message)
    Write-Host ''
    Write-Host "STOP: $Message" -ForegroundColor Red
    Write-Host ''
    exit 1
}

function Invoke-Gate {
    param([int]$ForStep)
    Write-Host "Collecting facts (read-only) for step $ForStep ($($StepNames[$ForStep])) ..." -ForegroundColor Cyan
    $facts = Get-CutoverFacts -RepoRoot $RepoRoot -LogDir $LogDir -IamPort $IamPort -ApiPort $ApiPort
    $refusals = Get-CutoverRefusals -Facts $facts -Step $ForStep
    Write-Host "  HEAD: $($facts.Head)   origin/main: $($facts.OriginMain)   Flyway head: $($facts.FlywayHead)"
    Write-Host "  orqentra_ingest* roles: $(if (@($facts.IngestRoles).Count) { $facts.IngestRoles -join ',' } else { '(none)' })   role verified: $($facts.RoleVerified)"
    Write-Host "  service principal: $($facts.ServicePrincipalState)   ingest authenticated: $($facts.IngestAuthenticated)"
    if ($refusals.Count -gt 0) {
        Write-Host ''
        Write-Host "Step $ForStep may NOT run:" -ForegroundColor Red
        foreach ($x in $refusals) { Write-Host "  - $x" -ForegroundColor Red }
        return $false
    }
    Write-Host "Step $ForStep gate: all preconditions hold." -ForegroundColor Green
    return $true
}

function Invoke-Tool {
    param([string]$Script, [string[]]$ToolArgs, [string]$OnFailure)
    & powershell -NoProfile -ExecutionPolicy Bypass -File (Join-Path $PSScriptRoot $Script) @ToolArgs
    if ($LASTEXITCODE -ne 0) { Stop-Cutover $OnFailure }
}

switch ($Action) {

    'plan' {
        Write-Host ''
        Write-Host 'Item 12 S5 real-development cutover - frozen order' -ForegroundColor Cyan
        Write-Host '  1 role      .\scripts\ingest-auth-cutover.ps1 -Action run -Step 1 -Execute'
        Write-Host '              stop if: role exists, principal exists, posture/grants/direct-login proof fails'
        Write-Host '  2 principal .\scripts\ingest-auth-cutover.ps1 -Action run -Step 2 -Execute'
        Write-Host '              stop if: step 1 not verified, principal exists or is partial'
        Write-Host '  3 api       .\scripts\ingest-auth-cutover.ps1 -Action run -Step 3 -Execute   (Vault IAM CONFIRM prompt)'
        Write-Host '              stop if: IAM not serving the service-token endpoint, IAM/API not restarted after step 2, API unhealthy'
        Write-Host '  4 ingest    .\scripts\ingest-auth-cutover.ps1 -Action run -Step 4 -Execute'
        Write-Host '              stop if: step 3 postconditions fail, snapshot/build/health fail, anonymous POST not 401'
        Write-Host '  5 proof     trigger a connector sync, then .\scripts\ingest-auth-cutover.ps1 -Action run -Step 5 -Execute'
        Write-Host '              stop if: anonymous POST not 401, no 202 on /v1/events since activation'
        Write-Host ''
        Write-Host 'Every step re-evaluates every standing precondition first. Nothing falls back to anonymous ingest.'
        Write-Host ''
    }

    'preflight' {
        if (-not (Invoke-Gate -ForStep $Step)) { exit 1 }
    }

    'run' {
        if (-not (Invoke-Gate -ForStep $Step)) { Stop-Cutover "step $Step refused; nothing was changed." }
        if (-not $Execute) {
            Write-Host "Dry run: step $Step ($($StepNames[$Step])) would run now. Re-run with -Execute to perform it." -ForegroundColor Yellow
            exit 0
        }

        switch ($Step) {
            1 {
                Invoke-Tool 'ingest-db-credential.ps1' @('-Action', 'provision-role') `
                    'role provisioning failed. Inspect with: .\scripts\ingest-db-credential.ps1 -Action verify-role'
            }
            2 {
                Invoke-Tool 'ingest-service-principal.ps1' @('-Action', 'create') `
                    'service-principal creation failed. Inspect with: .\scripts\ingest-service-principal.ps1 -Action status'
            }
            3 {
                . (Join-Path $PSScriptRoot 'lib\process-manager.ps1')
                # API first, then IAM: the API must never be left running against an IAM that is gone.
                foreach ($svc in @(@{ N = 'api'; P = $ApiPort }, @{ N = 'iam'; P = $IamPort })) {
                    $res = Stop-ManagedProcess -Name $svc.N -Port $svc.P -LogDir $LogDir
                    if (-not ($res.Stopped -or $res.AlreadyStopped)) {
                        Stop-Cutover "could not stop $($svc.N): $($res.Message)"
                    }
                }
                & powershell -NoProfile -ExecutionPolicy Bypass -File (Join-Path $PSScriptRoot 'start-local-dev.ps1') -SkipDockerStack -IamPort $IamPort -ApiPort $ApiPort
                if ($LASTEXITCODE -ne 0) { Stop-Cutover 'start-local-dev.ps1 failed; IAM/API are not on the S5 configuration. Old ingest is untouched.' }
                $post = Get-CutoverFacts -RepoRoot $RepoRoot -LogDir $LogDir -IamPort $IamPort -ApiPort $ApiPort -SkipRoleVerification
                if (-not $post.IamServiceTokenEndpointMounted) { Stop-Cutover 'IAM is up but not serving the service-token endpoint.' }
                if (-not ($post.ApiHealthy -and $post.ApiStartedAfterPrincipal)) { Stop-Cutover 'the API is not healthy on a start after the service principal was created.' }
                Write-Host 'Step 3 postconditions hold: IAM serves service tokens; the S5 API is healthy with the secret.' -ForegroundColor Green
            }
            4 {
                $snap = & powershell -NoProfile -ExecutionPolicy Bypass -File (Join-Path $PSScriptRoot 'ingest-runtime.ps1') -Action status 2>&1 | Out-String
                if ($snap -notmatch 'snapshot orqentra-ingest:pre-s5 : True') {
                    Invoke-Tool 'ingest-runtime.ps1' @('-Action', 'snapshot') 'could not snapshot the pre-cutover ingest image; nothing was changed.'
                }
                Invoke-Tool 'ingest-runtime.ps1' @('-Action', 'activate') `
                    'ingest activation failed (it fails closed). Rollback, if chosen: .\scripts\ingest-runtime.ps1 -Action rollback -ConfirmRollbackToPreS5Image'
            }
            5 {
                $activatedAt = (& docker inspect --format '{{.State.StartedAt}}' orqentra-ingest 2>$null)
                if (-not $activatedAt) { Stop-Cutover 'the ingest container is not present.' }
                try {
                    $null = Invoke-WebRequest -Uri 'http://127.0.0.1:3001/v1/events' -Method Post -Body '{}' -ContentType 'application/json' -UseBasicParsing -TimeoutSec 10 -ErrorAction Stop
                    Stop-Cutover 'an anonymous POST /v1/events was ACCEPTED.'
                }
                catch [System.Net.WebException] {
                    $resp = $_.Exception.Response
                    if (-not $resp -or [int]$resp.StatusCode -ne 401) { Stop-Cutover 'an anonymous POST /v1/events was not refused with 401.' }
                }
                # Request/response lines only: pino-http redacts Authorization and the serializers keep
                # method, url, id and status. Counted here, never printed.
                $logs = (& docker logs --since $activatedAt.Trim() orqentra-ingest 2>&1 | Out-String) -split "`r?`n"
                $accepted = @($logs | Where-Object { $_ -match '/v1/events' -and $_ -match '"statusCode":202' }).Count
                $refused  = @($logs | Where-Object { $_ -match '/v1/events' -and $_ -match '"statusCode":40[13]' }).Count
                Write-Host "  since activation: $accepted accepted (202), $refused refused (401/403) on /v1/events"
                if ($accepted -lt 1) { Stop-Cutover 'no authenticated delivery observed yet. Trigger a connector sync from the dashboard and re-run step 5.' }
                Write-Host 'Authenticated connector -> ingest delivery proven.' -ForegroundColor Green
            }
        }
    }
}
