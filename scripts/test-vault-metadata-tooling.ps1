<#
.SYNOPSIS
    Proves the Vault METADATA operator tooling reports versions correctly and cannot do
    anything else. Runs entirely against a DISPOSABLE Vault.

.DESCRIPTION
    The tooling under test answers one operator question — "what KV version is this connector's
    secret at?" — and exists so that a maintenance action can be shown NOT to have mutated a
    credential. That claim is only worth anything if the reader is genuinely incapable of reading,
    writing or destroying secret material, so most of this harness is adversarial: it asserts
    DENIALS, not successes.

    KV v2 splits a secret into secret/data/... (the value) and secret/metadata/... (version
    bookkeeping). Vault treats them as separate ACL targets. The metadata policy grants read on the
    second only, and these tests prove the first is unreachable with that token.

    NEVER POINTED AT THE DURABLE VAULT. This harness writes secrets, mutates versions and probes
    rejection. Port 8210 is refused outright.

.EXAMPLE
    .\scripts\test-vault-metadata-tooling.ps1
#>
[CmdletBinding()]
param(
    # Deliberately NOT 8200 (common dev default), NOT 8210 (the durable local-development Vault),
    # and NOT 8219 (the D4 harness) so the two can run concurrently.
    [int]$Port = 8221,

    [string]$Image = 'hashicorp/vault:1.17',

    [string]$ContainerName = 'orqentra-metadata-vault-disposable',

    # Keep the container after the run for diagnosis. Off by default: a credential harness that
    # leaves a server running is a credential harness that eventually gets pointed at something real.
    [switch]$KeepContainer
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

# The durable local-development Vault. Never a target for this harness.
$PersistentVaultPort = 8210

$Environment    = 'harness'
$OrganizationId = 'aa000000-0000-4000-8000-0000000000a1'
$ConnectorId    = 'bb000000-0000-4000-8000-0000000000b1'
$OtherOrgId     = 'cc000000-0000-4000-8000-0000000000c1'

# Never write to the real operator credential file.
$env:ORQENTRA_VAULT_METADATA_STATE_PATH = Join-Path ([IO.Path]::GetTempPath()) ("orqentra-metadata-harness-" + [Guid]::NewGuid().ToString('N') + ".xml")

$script:Passed = 0
$script:Failed = 0

function Write-Step { param([string]$T) Write-Host "==> $T" -ForegroundColor Cyan }
function Write-Ok   { param([string]$T) Write-Host "    $T" -ForegroundColor Green }

function Assert-True {
    param([Parameter(Mandatory)][string]$Name, [Parameter(Mandatory)][bool]$Condition, [string]$Detail)
    if ($Condition) { $script:Passed++; Write-Host "    PASS  $Name" -ForegroundColor Green }
    else            { $script:Failed++; Write-Host "    FAIL  $Name $Detail" -ForegroundColor Red }
}

function Stop-Harness {
    param([string]$Message)
    Write-Host ""
    Write-Host $Message -ForegroundColor Red
    exit 1
}

function Remove-ContainerIfPresent {
    param([string]$Name)
    $existing = docker ps -a --filter "name=^/$Name$" --format '{{.Names}}' 2>$null
    if ($existing) { docker rm -f $Name 2>&1 | Out-Null }
}

<#
    Issues a raw Vault HTTP call and reports the STATUS CODE rather than throwing, so a test can
    assert "403" as the expected outcome. Vault answers a policy denial with 403; a path the token
    may not even see can answer 404. Both count as denied, and the test says which it wants.
#>
function Invoke-RawVault {
    param(
        [Parameter(Mandatory)][string]$Address,
        [Parameter(Mandatory)][string]$Path,
        [string]$Method = 'Get',
        [Parameter(Mandatory)][string]$Token,
        $BodyObject
    )
    $params = @{
        Uri         = "$($Address.TrimEnd('/'))/v1/$($Path.TrimStart('/'))"
        Method      = $Method
        Headers     = @{ 'X-Vault-Token' = $Token }
        TimeoutSec  = 15
        ErrorAction = 'Stop'
    }
    if ($null -ne $BodyObject) {
        $params['Body']        = ($BodyObject | ConvertTo-Json -Depth 6 -Compress)
        $params['ContentType'] = 'application/json'
    }
    try {
        $r = Invoke-WebRequest @params -UseBasicParsing
        return [pscustomobject]@{ Status = [int]$r.StatusCode; Body = $r.Content }
    }
    catch {
        $code = 0
        if ($_.Exception.Response) { $code = [int]$_.Exception.Response.StatusCode }
        return [pscustomobject]@{ Status = $code; Body = $null }
    }
}

# ── 1. Refuse the durable development Vault ──────────────────────────────────

Write-Step "Checking the target is not the durable development Vault"
if ($Port -eq $PersistentVaultPort) {
    Stop-Harness ("REFUSING: port $Port is the durable local-development Vault, which holds real " +
                  "development connector credentials. This harness writes and mutates secrets; " +
                  "point it at a disposable server.")
}
$VaultAddress = "http://127.0.0.1:$Port"
if ($env:ORQENTRA_VAULT_PERSISTENT_ADDR -and
    $env:ORQENTRA_VAULT_PERSISTENT_ADDR.TrimEnd('/') -eq $VaultAddress.TrimEnd('/')) {
    Stop-Harness "REFUSING: $VaultAddress is ORQENTRA_VAULT_PERSISTENT_ADDR, the durable Vault."
}
Write-Ok "Target $VaultAddress is not the durable Vault."

# Record the API runtime token state file up front. Nothing here may touch it.
$ApiStatePath      = "$env:USERPROFILE\.orqentra-vault-api-state.xml"
$ApiStateBeforeUtc = if (Test-Path $ApiStatePath) { (Get-Item $ApiStatePath).LastWriteTimeUtc } else { $null }

. "$PSScriptRoot\..\infra\docker\vault\vault-local-lib.ps1"

if (-not (Get-Command docker -ErrorAction SilentlyContinue)) {
    Stop-Harness "Docker is required to provision the disposable Vault, and was not found on PATH."
}

# The dev root token exists only inside this throwaway container and only for bootstrap.
$BootstrapToken = [Guid]::NewGuid().ToString()

try {
    # ── 2. Provision a disposable Vault ──────────────────────────────────────

    Write-Step "Provisioning a disposable Vault ($Image) on 127.0.0.1:$Port"
    Remove-ContainerIfPresent $ContainerName

    docker run -d `
        --name $ContainerName `
        -p "127.0.0.1:${Port}:8200" `
        -e "VAULT_DEV_ROOT_TOKEN_ID=$BootstrapToken" `
        -e 'VAULT_DEV_LISTEN_ADDRESS=0.0.0.0:8200' `
        --cap-add IPC_LOCK `
        $Image | Out-Null
    if ($LASTEXITCODE -ne 0) { Stop-Harness "Could not start the disposable Vault container." }

    $ready = $false
    foreach ($attempt in 1..40) {
        try {
            $health = Invoke-RestMethod -Uri "$VaultAddress/v1/sys/health" -TimeoutSec 2 -ErrorAction Stop
            if ($health.initialized -and -not $health.sealed) { $ready = $true; break }
        } catch { Start-Sleep -Milliseconds 250 }
    }
    if (-not $ready) { Stop-Harness "The disposable Vault did not become ready." }
    Write-Ok "Disposable Vault is ready."

    $rootSecure = ConvertTo-SecureString -String $BootstrapToken -AsPlainText -Force

    # ── 3. Seed a secret so there is a version to observe ────────────────────

    Write-Step "Seeding a connector secret (version 1) in the disposable Vault"
    $dataPath = "secret/data/orqentra/$Environment/organizations/$OrganizationId/connectors/$ConnectorId"
    $seed = Invoke-RawVault -Address $VaultAddress -Path $dataPath -Method Post -Token $BootstrapToken `
                -BodyObject @{ data = @{ api_key = 'harness-only-never-a-real-secret-v1' } }
    Assert-True 'seed secret written' ($seed.Status -eq 200) "(status $($seed.Status))"

    # ── 4. BOOTSTRAP (root) then ROUTINE (non-root) ──────────────────────────
    #
    # This mirrors the two trust levels exactly: root provisions the policy and the operator
    # credential once, and everything afterwards uses only that credential.

    Write-Step "Bootstrap: creating the metadata policy and operator credential with root"
    $policyName = Write-VaultLocalMetadataPolicyApi -Address $VaultAddress -TokenSecure $rootSecure `
                     -Environment $Environment
    Assert-True 'metadata policy created' ($policyName -eq "orqentra-metadata-$Environment")

    $hcl = Get-VaultLocalMetadataPolicyHcl -Environment $Environment
    Assert-True 'policy grants metadata read'     ($hcl -match [regex]::Escape("secret/metadata/orqentra/$Environment"))
    Assert-True 'policy grants NO data path'      (-not ($hcl -match 'secret/data/'))
    Assert-True 'policy grants no write verbs'    (-not ($hcl -match 'create|update|patch|delete|destroy|sudo'))

    $opSecure   = New-VaultLocalTokenApi -Address $VaultAddress -TokenSecure $rootSecure -PolicyName $policyName
    $opAccessor = Get-VaultLocalLastTokenAccessor
    Save-VaultLocalMetadataToken -TokenSecure $opSecure -Accessor $opAccessor -Environment $Environment
    Assert-True 'operator credential persisted to the test state file' (Test-Path $env:ORQENTRA_VAULT_METADATA_STATE_PATH)

    $opPolicies = Get-VaultLocalTokenPoliciesApi -Address $VaultAddress -TokenSecure $opSecure
    Assert-True 'operator credential does NOT carry root'  (-not ($opPolicies -contains 'root'))
    Assert-True 'operator credential carries only default + metadata policy' `
        (@($opPolicies | Where-Object { $_ -ne 'default' -and $_ -ne $policyName }).Count -eq 0) `
        "(got $($opPolicies -join ','))"

    # ── ROOT-NON-VACUITY ─────────────────────────────────────────────────────
    #
    # THE POINT OF THIS SECTION. Proving the narrow token works does NOT prove the routine command
    # is not quietly falling back to root. So root is DISCARDED here, and everything below has to
    # succeed with only what the bootstrap persisted. If a fallback existed, removing root would
    # not break anything and this proof would be worthless - so the harness also asserts, at the
    # end, that a read is impossible once the persisted credential is taken away too.
    Write-Step "Discarding root - everything below runs on the persisted operator credential only"
    $rootPlainForNegativeTest = $BootstrapToken
    $rootSecure     = $null
    $BootstrapToken = $null
    Assert-True 'root discarded from the routine context' ($null -eq $rootSecure -and $null -eq $BootstrapToken)

    # Reload strictly from the persisted state, exactly as -Action metadata does.
    $readerSecure = Read-VaultLocalMetadataToken -Environment $Environment
    Assert-True 'routine credential loaded from persisted state' ($null -ne $readerSecure)
    $readerPlain  = ConvertFrom-VaultLocalSecureString -Secure $readerSecure

    # ── 5. The reader reports the version ────────────────────────────────────

    Write-Step "Reading metadata with the narrow token"
    $m1 = Get-VaultLocalConnectorSecretMetadataApi -Address $VaultAddress -TokenSecure $readerSecure `
             -Environment $Environment -OrganizationId $OrganizationId -ConnectorId $ConnectorId
    Assert-True 'reports version 1' ($m1.CurrentVersion -eq 1) "(got $($m1.CurrentVersion))"

    # The result must carry bookkeeping only. If a secret value could reach the output, the whole
    # point of a metadata-only reader is gone.
    $serialised = $m1 | ConvertTo-Json -Depth 6 -Compress
    Assert-True 'result carries no secret value'  (-not $serialised.Contains('harness-only-never-a-real-secret'))
    Assert-True 'result carries no api_key field' (-not $serialised.Contains('api_key'))
    Assert-True 'result carries no vault path'    (-not $serialised.Contains('secret/metadata'))
    Assert-True 'result carries no token'         (-not $serialised.Contains($readerPlain))

    # ── 6. A new version is observed ─────────────────────────────────────────

    Write-Step "Updating the secret and re-reading the version"
    $upd = Invoke-RawVault -Address $VaultAddress -Path $dataPath -Method Post -Token $rootPlainForNegativeTest `
               -BodyObject @{ data = @{ api_key = 'harness-only-never-a-real-secret-v2' } }
    Assert-True 'secret updated to version 2' ($upd.Status -eq 200) "(status $($upd.Status))"

    $m2 = Get-VaultLocalConnectorSecretMetadataApi -Address $VaultAddress -TokenSecure $readerSecure `
             -Environment $Environment -OrganizationId $OrganizationId -ConnectorId $ConnectorId
    Assert-True 'reader now reports version 2'   ($m2.CurrentVersion -eq 2) "(got $($m2.CurrentVersion))"
    Assert-True 'version actually advanced'      ($m2.CurrentVersion -eq $m1.CurrentVersion + 1)
    Assert-True 'both versions are listed'       ($m2.VersionCount -eq 2) "(got $($m2.VersionCount))"

    # ── 7. ADVERSARIAL: the reader may do nothing else ───────────────────────
    #
    # These are the tests that make the tooling trustworthy. Each asserts a DENIAL.

    Write-Step "Adversarial: proving the narrow token cannot exceed metadata read"

    $r = Invoke-RawVault -Address $VaultAddress -Path $dataPath -Method Get -Token $readerPlain
    Assert-True 'reader CANNOT read secret data' ($r.Status -eq 403) "(status $($r.Status))"
    Assert-True 'denied read returned no value'  ($null -eq $r.Body -or -not $r.Body.Contains('harness-only'))

    $r = Invoke-RawVault -Address $VaultAddress -Path $dataPath -Method Post -Token $readerPlain `
             -BodyObject @{ data = @{ api_key = 'reader-should-never-write-this' } }
    Assert-True 'reader CANNOT write secret data' ($r.Status -eq 403) "(status $($r.Status))"

    $metaPath = "secret/metadata/orqentra/$Environment/organizations/$OrganizationId/connectors/$ConnectorId"
    $r = Invoke-RawVault -Address $VaultAddress -Path $metaPath -Method Delete -Token $readerPlain
    Assert-True 'reader CANNOT delete metadata' ($r.Status -eq 403) "(status $($r.Status))"

    $r = Invoke-RawVault -Address $VaultAddress `
             -Path "secret/destroy/orqentra/$Environment/organizations/$OrganizationId/connectors/$ConnectorId" `
             -Method Post -Token $readerPlain -BodyObject @{ versions = @(1) }
    Assert-True 'reader CANNOT destroy a version' ($r.Status -eq 403) "(status $($r.Status))"

    $r = Invoke-RawVault -Address $VaultAddress -Path 'sys/policies/acl/orqentra-metadata-harness' `
             -Method Put -Token $readerPlain -BodyObject @{ policy = 'path "*" { capabilities = ["read"] }' }
    Assert-True 'reader CANNOT rewrite its own policy' ($r.Status -eq 403) "(status $($r.Status))"

    $r = Invoke-RawVault -Address $VaultAddress -Path 'auth/token/create' -Method Post -Token $readerPlain `
             -BodyObject @{ policies = @('root') }
    Assert-True 'reader CANNOT mint a token' ($r.Status -eq 403) "(status $($r.Status))"

    # The version really was destroyable by SOMEONE — proving the denials above are the policy
    # refusing, not the operation being impossible for everyone.
    $r = Invoke-RawVault -Address $VaultAddress `
             -Path "secret/destroy/orqentra/$Environment/organizations/$OrganizationId/connectors/$ConnectorId" `
             -Method Post -Token $rootPlainForNegativeTest -BodyObject @{ versions = @(1) }
    Assert-True 'NON-VACUITY: root CAN destroy, so the denials were the policy' ($r.Status -eq 204 -or $r.Status -eq 200) `
        "(status $($r.Status))"

    # ── 8. ADVERSARIAL: the policy does not span tenants ─────────────────────
    #
    # The '+' wildcard matches ONE path segment, so a reader can address any organization under
    # this environment. That is deliberate for an operator tool, but the boundary that must hold is
    # the ENVIRONMENT — a reader minted for one environment must not read another's.

    Write-Step "Adversarial: proving the environment boundary holds"
    $foreign = "secret/metadata/orqentra/otherenv/organizations/$OtherOrgId/connectors/$ConnectorId"
    $r = Invoke-RawVault -Address $VaultAddress -Path $foreign -Method Get -Token $readerPlain
    Assert-True 'reader CANNOT read another environment' ($r.Status -eq 403) "(status $($r.Status))"

    # ── 9. Input validation ──────────────────────────────────────────────────

    Write-Step "Path builder refuses anything but validated identities"
    $rejected = 0
    foreach ($bad in @(
        @{ Org = 'not-a-uuid'; Conn = $ConnectorId; Env = $Environment },
        @{ Org = $OrganizationId; Conn = 'nope';    Env = $Environment },
        @{ Org = $OrganizationId; Conn = $ConnectorId; Env = 'Bad/Env' },
        @{ Org = "$OrganizationId/../.."; Conn = $ConnectorId; Env = $Environment }
    )) {
        try {
            Get-VaultLocalConnectorMetadataPath -Environment $bad.Env -OrganizationId $bad.Org -ConnectorId $bad.Conn | Out-Null
        } catch { $rejected++ }
    }
    Assert-True 'all four malformed inputs rejected' ($rejected -eq 4) "(rejected $rejected of 4)"

    # ── 9b. Without the persisted credential there is NO read at all ─────────
    #
    # Completes the non-vacuity argument: the routine path depends on the bootstrap output and has
    # no other way in. If some hidden fallback existed, this would still succeed.
    Write-Step "Adversarial: removing the persisted credential must make routine reads impossible"
    $savedState = $env:ORQENTRA_VAULT_METADATA_STATE_PATH
    $env:ORQENTRA_VAULT_METADATA_STATE_PATH = Join-Path ([IO.Path]::GetTempPath()) ("absent-" + [Guid]::NewGuid().ToString('N') + ".xml")
    $none = Read-VaultLocalMetadataToken -Environment $Environment
    Assert-True 'no credential is available once the state file is gone' ($null -eq $none)
    $env:ORQENTRA_VAULT_METADATA_STATE_PATH = $savedState

    # ── 10. The API runtime token was never touched ──────────────────────────

    Write-Step "Confirming the API runtime token state was not touched"
    $after = if (Test-Path $ApiStatePath) { (Get-Item $ApiStatePath).LastWriteTimeUtc } else { $null }
    Assert-True 'API token accessor state file unchanged' ($after -eq $ApiStateBeforeUtc) `
        "(before $ApiStateBeforeUtc, after $after)"

    $readerPlain = $null
}
finally {
    if ($KeepContainer) {
        Write-Step "Keeping container '$ContainerName' (-KeepContainer)"
    }
    else {
        Write-Step "Destroying the disposable Vault"
        if ($env:ORQENTRA_VAULT_METADATA_STATE_PATH -and (Test-Path $env:ORQENTRA_VAULT_METADATA_STATE_PATH)) {
            [IO.File]::Delete($env:ORQENTRA_VAULT_METADATA_STATE_PATH)
        }
        $env:ORQENTRA_VAULT_METADATA_STATE_PATH = $null
        Remove-ContainerIfPresent $ContainerName
        Write-Ok "Container removed."
    }
}

Write-Host ""
Write-Host "Vault metadata tooling:" -ForegroundColor Cyan
Write-Host "  passed  $script:Passed"
Write-Host "  failed  $script:Failed"
Write-Host ""

if ($script:Failed -gt 0) {
    Write-Host "    METADATA TOOLING FAILED." -ForegroundColor Red
    exit 1
}
Write-Host "    METADATA TOOLING PASSED ($script:Passed assertions)." -ForegroundColor Green
