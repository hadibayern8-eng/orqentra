<#
    Item 12, S5b - the facts and the gate for scripts/ingest-auth-cutover.ps1.

    TWO HALVES, DELIBERATELY SEPARATE
      * Get-CutoverFacts COLLECTS: git, the migration tree, READ-ONLY catalog queries against real
        development, the service-principal store's state, managed-process state and HTTP probes.
        It never changes anything.
      * Get-CutoverRefusals DECIDES: a pure function from those facts and a step number to the list
        of reasons that step may not run. Being pure is what lets the frozen ORDER be tested without
        touching anything real (scripts/test-ingest-auth-cutover.ps1).

    THE FROZEN ORDER
      1 role       create + verify orqentra_ingest, apply the committed S2 grants unchanged
      2 principal  create the service-principal verifier (IAM half) and secret (API half)
      3 api        restart IAM (loads the verifier) then the S5 API (loads the secret). Old ingest
                   ignores the Authorization header, so this step is compatible on its own
      4 ingest     rebuild/recreate ingest from S5 code - ONLY once the API can already send tokens
      5 proof      authenticated live connector -> ingest proof
    Each step refuses unless the live postconditions of every earlier step still hold.
#>

$script:S5aCommit      = '74f20307e71152f672a18d13abada0d4ee4ed82c'
$script:S4Origin       = 'f941b3aac544675c35efcb08ed895ef382426b6a'
$script:V040Sha256     = 'b216879aabee92c21d07ed6fb1b8bc6530399374a8892725835151229951c440'
$script:ContinuityDocs = @('docs/ORQENTRA_CONTINUITY_HANDOFF.md', 'docs/ORQENTRA_MASTER_CLAUDE_CODE_ROADMAP.md')
# What a reviewed S5b descendant of the S5a commit may touch: tooling, the compose overlay, docs.
$script:ApprovedS5bPaths = @('^scripts/', '^infra/docker/docker-compose\.ingest-auth\.yml$', '^docs/0\d_[A-Z_]+\.md$')

<#
    Pure. Returns the reasons step $Step may not run; an empty list means it may.
#>
function Get-CutoverRefusals {
    param([Parameter(Mandatory)]$Facts, [Parameter(Mandatory)][ValidateRange(1, 5)][int]$Step)
    $r = [System.Collections.Generic.List[string]]::new()
    $f = $Facts

    # -- Standing preconditions: every step, every time ------------------------------------------
    if (-not $f.HeadIsS5aOrApprovedDescendant) { $r.Add("HEAD is neither the S5a commit $($script:S5aCommit) nor a descendant touching only approved S5b tooling") }
    if ($f.OriginMain -ne $script:S4Origin)     { $r.Add("origin/main is not $($script:S4Origin); nothing may be pushed before final S5 approval") }
    if (-not $f.TrackedTreeClean)               { $r.Add('the tracked working tree is not clean; only committed, reviewed tooling may run a cutover') }
    if ($f.V040Sha256 -ne $script:V040Sha256)   { $r.Add('V040 differs from its frozen hash') }
    if ($f.V041Present)                         { $r.Add('a V041 migration exists') }
    if ($f.FlywayHead -ne '040')                { $r.Add("real development Flyway head is '$($f.FlywayHead)', not 040") }
    if (-not $f.ContinuityDocsOutsideGit)       { $r.Add('a continuity/roadmap document is tracked or staged') }
    if ($f.ServicePrincipalState -eq 'partial') { $r.Add('the service principal is PARTIALLY configured') }
    if ($f.ServicePrincipalState -notin @('missing', 'configured', 'partial')) { $r.Add('the service principal state is unknown') }
    if (-not $f.ProcessStateKnown)              { $r.Add('a managed service port (IAM/API) is held by an unrecognised process') }
    $unexpectedRoles = @($f.IngestRoles | Where-Object { $_ -ne 'orqentra_ingest' })
    if ($unexpectedRoles.Count -gt 0)           { $r.Add("unexpected orqentra_ingest* role(s) exist: $($unexpectedRoles -join ', ')") }

    $roleExists = @($f.IngestRoles) -contains 'orqentra_ingest'

    switch ($Step) {
        1 {
            if ($roleExists)                                  { $r.Add('orqentra_ingest already exists; step 1 creates it and never alters an existing role') }
            if ($f.ServicePrincipalState -ne 'missing')       { $r.Add('the service principal already exists; it is created in step 2, after the role') }
            if ($f.IngestAuthenticated)                       { $r.Add('ingest already runs the authenticated configuration') }
        }
        2 {
            if (-not ($roleExists -and $f.RoleVerified))      { $r.Add('step 1 has not been completed and verified (orqentra_ingest posture/grants/direct login)') }
            if ($f.ServicePrincipalState -ne 'missing')       { $r.Add('the service principal already exists') }
            if ($f.IngestAuthenticated)                       { $r.Add('ingest already runs the authenticated configuration') }
        }
        3 {
            if (-not ($roleExists -and $f.RoleVerified))      { $r.Add('step 1 has not been completed and verified') }
            if ($f.ServicePrincipalState -ne 'configured')    { $r.Add('step 2 has not been completed (service principal not configured)') }
            if ($f.IngestAuthenticated)                       { $r.Add('ingest already runs the authenticated configuration') }
        }
        { $_ -ge 4 } {
            if (-not ($roleExists -and $f.RoleVerified))      { $r.Add('step 1 has not been completed and verified') }
            if ($f.ServicePrincipalState -ne 'configured')    { $r.Add('step 2 has not been completed (service principal not configured)') }
            # THE ORDERING RULE: ingest may only start enforcing once the API can already send tokens.
            if (-not $f.IamServiceTokenEndpointMounted)       { $r.Add('IAM is not serving the service-token endpoint (restart IAM with the verifier: step 3)') }
            if (-not $f.IamStartedAfterPrincipal)             { $r.Add('IAM was not (re)started after the service principal was created (step 3)') }
            if (-not $f.ApiHealthy)                           { $r.Add('the API is not running and healthy (step 3)') }
            if (-not $f.ApiStartedAfterPrincipal)             { $r.Add('the API was not (re)started after the service principal was created, so it cannot send tokens yet (step 3)') }
        }
        5 {
            if (-not $f.IngestAuthenticated)                  { $r.Add('ingest is not running the authenticated configuration (step 4)') }
        }
    }
    return , $r
}

# -- Fact collection (read-only) ------------------------------------------------------------------

function Invoke-CutoverGit {
    param([string]$RepoRoot, [string[]]$GitArgs)
    $out = & git -C $RepoRoot @GitArgs 2>$null
    return [pscustomobject]@{ ExitCode = $LASTEXITCODE; Out = (@($out) -join "`n").Trim() }
}

<#
    READ-ONLY catalog query against real development. BEGIN READ ONLY, owner identity supplied through
    the child's environment only. Returns trimmed stdout, or $null when the query could not run.
#>
function Invoke-DevReadOnlyQuery {
    param([string]$Sql, [string]$Container = 'orqentra-postgres', [string]$OwnerUser = 'orqentra_dev', [string]$Database = 'orqentra')
    $pw = if ($env:PGPASSWORD) { $env:PGPASSWORD } else { try { Get-LocalPostgresOwnerPassword } catch { $null } }
    if (-not $pw) { return $null }
    $r = Invoke-NativeWithStdin -FilePath 'docker' -Environment @{ PGPASSWORD = $pw } -ArgumentList @(
        'exec', '-i', '-e', 'PGPASSWORD', $Container, 'psql', '-h', '127.0.0.1', '-U', $OwnerUser, '-d', $Database,
        '-v', 'ON_ERROR_STOP=1', '-X', '-q', '-At', '-f', '-') `
        -StdinBytes ([Text.Encoding]::UTF8.GetBytes("BEGIN READ ONLY;`n$Sql`nCOMMIT;`n"))
    if ($r.ExitCode -ne 0) { return $null }
    return (@(($r.StdOut -split "`r?`n") | Where-Object { $_.Trim() -ne '' }) -join "`n").Trim()
}

<# 401 means the endpoint is mounted and refused a probe credential; 404 means it is not mounted. #>
function Test-IamServiceTokenEndpointMounted {
    param([string]$IamUrl)
    $body = '{"clientId":"cutover-probe","clientSecret":"' + ('p' * 40) + '","organizationId":"00000000-0000-4000-8000-000000000000"}'
    try {
        $null = Invoke-WebRequest -Uri "$IamUrl/v1/auth/service-token" -Method Post -Body $body -ContentType 'application/json' -UseBasicParsing -TimeoutSec 10 -ErrorAction Stop
        return $false
    }
    catch [System.Net.WebException] {
        $resp = $_.Exception.Response
        return ($resp -and [int]$resp.StatusCode -eq 401)
    }
    catch { return $false }
}

function Test-HttpOk {
    param([string]$Url)
    try { return ((Invoke-WebRequest -Uri $Url -UseBasicParsing -TimeoutSec 5 -ErrorAction Stop).StatusCode -eq 200) }
    catch { return $false }
}

function Get-CutoverFacts {
    param(
        [Parameter(Mandatory)][string]$RepoRoot,
        [string]$LogDir,
        [string]$StoreDir,
        [int]$IamPort = 3101,
        [int]$ApiPort = 5000,
        [switch]$SkipRoleVerification
    )
    if (-not $LogDir) { $LogDir = Join-Path $RepoRoot 'logs\local-dev' }
    $scripts = Join-Path $RepoRoot 'scripts'

    $head = (Invoke-CutoverGit $RepoRoot @('rev-parse', 'HEAD')).Out
    $headOk = $false
    if ($head -eq $script:S5aCommit) { $headOk = $true }
    elseif ((Invoke-CutoverGit $RepoRoot @('merge-base', '--is-ancestor', $script:S5aCommit, 'HEAD')).ExitCode -eq 0) {
        $changed = @(((Invoke-CutoverGit $RepoRoot @('diff', '--name-only', $script:S5aCommit, 'HEAD')).Out -split "`n") | Where-Object { $_ })
        $unapproved = @($changed | Where-Object { $p = $_; -not ($script:ApprovedS5bPaths | Where-Object { $p -match $_ }) })
        $headOk = ($unapproved.Count -eq 0)
    }

    $v040 = Get-ChildItem -LiteralPath (Join-Path $RepoRoot 'migrations\postgresql') -Filter 'V040__*.sql' -ErrorAction SilentlyContinue | Select-Object -First 1
    $tracked = (Invoke-CutoverGit $RepoRoot (@('ls-files', '--') + $script:ContinuityDocs)).Out
    $staged  = (Invoke-CutoverGit $RepoRoot @('diff', '--cached', '--name-only')).Out

    $rolesRaw = Invoke-DevReadOnlyQuery "SELECT coalesce(string_agg(rolname, ',' ORDER BY rolname), '') FROM pg_roles WHERE rolname LIKE 'orqentra\_ingest%';"

    # The service principal's state, read by the operator tool's own status action.
    $spArgs = @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', (Join-Path $scripts 'ingest-service-principal.ps1'), '-Action', 'status')
    if ($StoreDir) { $spArgs += @('-StoreDir', $StoreDir) }
    $spOut = (& powershell @spArgs 2>&1 | Out-String)
    $spState = if ($spOut -match 'state\s*:\s*(missing|partial|configured)') { $Matches[1] } else { 'unknown' }
    $spCreated = $null
    if ($spOut -match 'created\s*:\s*(\S+)') { try { $spCreated = [DateTimeOffset]::Parse($Matches[1]).UtcDateTime } catch { } }

    . (Join-Path $scripts 'lib\process-manager.ps1')
    $iam = Get-ManagedServiceStatus -Name 'iam' -Port $IamPort -LogDir $LogDir
    $api = Get-ManagedServiceStatus -Name 'api' -Port $ApiPort -LogDir $LogDir

    $roleVerified = $false
    if (-not $SkipRoleVerification -and ($rolesRaw -split ',') -contains 'orqentra_ingest') {
        $vArgs = @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', (Join-Path $scripts 'ingest-db-credential.ps1'), '-Action', 'verify-role')
        & powershell @vArgs *> $null
        $roleVerified = ($LASTEXITCODE -eq 0)
    }

    $ingestState = (& powershell -NoProfile -ExecutionPolicy Bypass -File (Join-Path $scripts 'ingest-runtime.ps1') -Action status 2>&1 | Out-String)

    return [pscustomobject]@{
        Head                           = $head
        HeadIsS5aOrApprovedDescendant  = $headOk
        OriginMain                     = (Invoke-CutoverGit $RepoRoot @('rev-parse', 'origin/main')).Out
        TrackedTreeClean               = [string]::IsNullOrEmpty((Invoke-CutoverGit $RepoRoot @('status', '--porcelain', '--untracked-files=no')).Out)
        V040Sha256                     = $(if ($v040) { (Get-FileHash -LiteralPath $v040.FullName -Algorithm SHA256).Hash.ToLower() } else { '' })
        V041Present                    = [bool](Get-ChildItem -LiteralPath (Join-Path $RepoRoot 'migrations\postgresql') -Filter 'V041*' -ErrorAction SilentlyContinue)
        FlywayHead                     = (Invoke-DevReadOnlyQuery 'SELECT max(version) FROM flyway_schema_history WHERE success;')
        ContinuityDocsOutsideGit       = ([string]::IsNullOrEmpty($tracked) -and -not ($script:ContinuityDocs | Where-Object { $staged -match [regex]::Escape($_) }))
        IngestRoles                    = @(if ($null -eq $rolesRaw) { 'UNREADABLE' } else { $rolesRaw -split ',' | Where-Object { $_ } })
        RoleVerified                   = $roleVerified
        ServicePrincipalState          = $spState
        ServicePrincipalCreatedUtc     = $spCreated
        ProcessStateKnown              = (-not $iam.PortOccupiedByUnknown -and -not $api.PortOccupiedByUnknown)
        IamServiceTokenEndpointMounted = ($iam.Running -and (Test-IamServiceTokenEndpointMounted -IamUrl "http://127.0.0.1:$IamPort"))
        IamStartedAfterPrincipal       = ($iam.Running -and $spCreated -and ([datetime]$iam.ServiceStartTimeUtc) -gt $spCreated)
        ApiHealthy                     = ($api.Running -and (Test-HttpOk "http://127.0.0.1:$ApiPort/health"))
        ApiStartedAfterPrincipal       = ($api.Running -and $spCreated -and ([datetime]$api.ServiceStartTimeUtc) -gt $spCreated)
        IngestAuthenticated            = ($ingestState -match 'authenticated conf\s*:\s*True')
    }
}
