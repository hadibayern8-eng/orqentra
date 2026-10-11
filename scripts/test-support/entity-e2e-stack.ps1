<#
    Build Order Step 13, S13-8 - the STACK OPERATIONS of the disposable entity-registry E2E, dot-sourced by
    scripts/test-entity-registry-e2e-harness.ps1. Kept in their own file so the harness's mutation matrix can mutate one
    operation (activation, the API identity, cleanup, the credential store) and RE-LOAD it in-process; every function
    reads the harness's $script: state and changes nothing outside the disposable project and the temporary root.

    Every child runs through scripts/lib/bounded-process.ps1. Secrets travel only in a child's environment.
#>

# The real S13-5 credential tool, pointed at the disposable cluster and a TEMPORARY DPAPI store (never the profile).
function Cred {
    param([string[]]$ToolArgs, [string]$TargetDb = $script:Db)
    $a = @('-NoProfile', '-NonInteractive', '-ExecutionPolicy', 'Bypass', '-File', $script:CredTool) + $ToolArgs + @(
           '-StoreDir', $script:Store, '-PostgresContainer', $script:PgC, '-OwnerUser', $script:Owner, '-Database', $TargetDb, '-AllowNonDevDatabase')
    $r = Invoke-BoundedProcess -FilePath 'powershell.exe' -ArgumentList $a -Environment @{ PGPASSWORD = $script:OwnerPw } -TimeoutSeconds 300
    return [pscustomobject]@{ Out = $r.StdOut + $r.StdErr; Exit = $r.ExitCode; Ok = (Test-BoundedSuccess $r); Known = ($r.Known -and -not $r.TimedOut) }
}

# The real S13-5 runtime tool, pointed at the disposable compose project, the same temporary store and its own health port.
function Rt {
    param([string[]]$ToolArgs, [string]$TargetDb = $script:Db)
    $a = @('-NoProfile', '-NonInteractive', '-ExecutionPolicy', 'Bypass', '-File', $script:RtTool) + $ToolArgs + @(
           '-ComposeDir', $script:Proj, '-EnvFile', (Join-Path $script:Proj '.env'), '-StoreDir', $script:Store, '-PostgresContainer', $script:PgC,
           '-OwnerUser', $script:Owner, '-Database', $TargetDb, '-AllowNonDevDatabase', '-ResolveUrl', "http://127.0.0.1:$($script:ResolvePort)",
           '-HealthTimeoutSeconds', '240', '-PostgresHost', 'postgres')
    $r = Invoke-BoundedProcess -FilePath 'powershell.exe' -ArgumentList $a -TimeoutSeconds 2400
    return [pscustomobject]@{ Out = $r.StdOut + $r.StdErr; Exit = $r.ExitCode; Ok = (Test-BoundedSuccess $r); Known = ($r.Known -and -not $r.TimedOut) }
}

# THE explicit activation: the S13-5 runtime tool's `activate` (preflight incl. verify-role, rebuild, overlay, readiness).
function Invoke-ResolverActivation {
    return Rt @('-Action', 'activate')
}

# The connection string of the API APPLICATION: the literal restricted orqentra_api login, never the owner.
function Get-ApiConnectionString {
    return "Host=127.0.0.1;Port=$($script:PgPort);Database=$($script:Db);Username=orqentra_api;Password=$($script:ApiPw);Pooling=true;Maximum Pool Size=10"
}

# Starts the REAL orqentra-api build as a child process (Production environment: no Development defaults that name real
# development endpoints). Every dependency the entity routes do not use points at an address that reaches nothing.
function Start-Api {
    Stop-Api
    $out = Join-Path $script:Work 'api.out.log'; $err = Join-Path $script:Work 'api.err.log'
    $psi = New-Object System.Diagnostics.ProcessStartInfo
    $psi.FileName = 'cmd.exe'
    $psi.Arguments = "/d /c dotnet `"$(Join-Path $script:ApiOut 'OrqentraApi.dll')`" > `"$out`" 2> `"$err`""
    $psi.UseShellExecute = $false
    $psi.CreateNoWindow = $true
    $psi.WorkingDirectory = $script:ApiOut
    $envs = @{
        ASPNETCORE_ENVIRONMENT = 'Production'; ASPNETCORE_URLS = "http://127.0.0.1:$($script:ApiPort)"; DOTNET_NOLOGO = '1'
        ConnectionStrings__Postgres = (Get-ApiConnectionString)
        Jwt__PublicKey = [IO.File]::ReadAllText($script:JwtPublic); Jwt__Issuer = $script:JwtIssuer
        Connectors__IngestBaseUrl = 'http://ingest.s138.invalid:1'
        IamServiceToken__BaseUrl = 'http://127.0.0.1:1'; IamServiceToken__ClientId = 's138-fixture-principal'
        IamServiceToken__ClientSecret = 's138-fixture-secret-not-a-credential-0000000000000000'
        Vault__Address = 'http://127.0.0.1:1'; Vault__AuthMode = 'EnvironmentToken'; Vault__EnvironmentSegment = 's138'
        ClickHouse__Url = 'http://127.0.0.1:1'; CLICKHOUSE_URL = 'http://127.0.0.1:1'
        Odoo__PollingEnabled = 'false'; PlatformHealth__KafkaBootstrapServers = '127.0.0.1:1'
    }
    foreach ($k in $envs.Keys) { $psi.EnvironmentVariables[$k] = [string]$envs[$k] }
    $script:ApiProc = [System.Diagnostics.Process]::Start($psi)
    $null = $script:ApiProc.Handle
    $deadline = (Get-Date).AddSeconds(180)
    while ((Get-Date) -lt $deadline) {
        try { $code = (Invoke-WebRequest -Uri "http://127.0.0.1:$($script:ApiPort)/v1/entities" -UseBasicParsing -TimeoutSec 3 -ErrorAction Stop).StatusCode }
        catch { $code = if ($_.Exception.Response) { [int]$_.Exception.Response.StatusCode } else { 0 } }
        if ($code -eq 401) { return $true }
        if ($script:ApiProc.HasExited) { return $false }
        Start-Sleep -Milliseconds 700
    }
    return $false
}

function Stop-Api {
    if ($script:ApiProc -and -not $script:ApiProc.HasExited) {
        & taskkill.exe /PID $script:ApiProc.Id /T /F 2>&1 | Out-Null
        try { [void]$script:ApiProc.WaitForExit(15000) } catch { }
    }
    $script:ApiProc = $null
}

# Removes EVERYTHING carrying the label: the compose project, containers, networks, the harness image.
function Remove-Disposable {
    param([string]$Label = $script:Label, [string]$ProjectDir = $script:Proj, [string]$Image = $script:Image)
    if ($ProjectDir -and (Test-Path (Join-Path $ProjectDir 'docker-compose.yml'))) {
        $null = Invoke-BoundedProcess -FilePath 'docker' -WorkingDirectory $ProjectDir -TimeoutSeconds 300 -ArgumentList @(
            'compose', '--env-file', (Join-Path $ProjectDir '.env'), '-f', 'docker-compose.yml', 'down', '-v', '--remove-orphans', '--timeout', '10')
    }
    # -v: also the containers' anonymous volumes (PostgreSQL / Kafka data), which `rm -f` alone would leave behind.
    foreach ($id in @(& docker ps -aq --filter "label=$Label" 2>$null)) { if ($id) { & docker rm -f -v $id 2>&1 | Out-Null } }
    foreach ($n in @(& docker network ls -q --filter "label=$Label" 2>$null)) { if ($n) { & docker network rm $n 2>&1 | Out-Null } }
    if ($Image) { & docker image rm -f $Image 2>&1 | Out-Null }
}
