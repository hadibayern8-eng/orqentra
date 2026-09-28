<#
.SYNOPSIS
    Stub replacement for run-iam-local.ps1 / run-api-local.ps1 / the frontend command, for
    scripts/test-start-local-dev.ps1.

.DESCRIPTION
    Accepts the same shape of arguments Start-ManagedProcess passes to the real launchers
    (-Port, -SkipBuild, -VaultAddress, -IngestBaseUrl). Its job is to prove, from OUTSIDE the
    orchestrator's own process, exactly what this REAL CHILD PROCESS actually received at launch -
    the property scripts/lib/process-manager.ps1's Start-Process call is supposed to guarantee and
    that a purely in-process assertion inside start-local-dev.ps1 could not prove.

    It records two things: the tracked ENVIRONMENT variables (the secret-isolation property), and a
    small allowlist of non-secret BOUND PARAMETERS together with whether each was bound at all
    (the argument-forwarding property). It still ignores every argument behaviourally - it starts
    no service and dials nothing.

    Writes one JSON file per invocation to $env:ORQ_STUB_DUMP_PATH, recording, for each tracked
    variable name, its value if present or $null if absent - not merely a boolean - so a test can
    assert both "this IAM-only var equals the sentinel I set" and "this API-only var is entirely
    absent from the IAM child's environment", which is the actual isolation property in question.

    Binds -Port for a few seconds after writing the dump, then exits. Start-ManagedProcess (see
    scripts/lib/process-manager.ps1) now discovers the real service PID by asking who is actually
    LISTENING on the port, and will not report a launch as Started until it sees that - so a stub
    that never binds anything would make every scenario in test-start-local-dev.ps1 time out and
    fail, for a reason unrelated to what this suite actually tests (environment isolation, not
    port-binding, which test-process-manager.ps1 already covers directly). The bind only needs to
    outlast Start-ManagedProcess's polling window, not model a real service's lifetime.
#>
param(
    [int]$Port,
    [switch]$SkipBuild,
    [string]$VaultAddress,
    # Declared so the orchestrator's forwarding of it can be OBSERVED. The real run-api-local.ps1
    # declares the same parameter; a stub that did not would leave it in $args, where no test could
    # tell "forwarded correctly" from "silently dropped".
    [string]$IngestBaseUrl,
    # Item 12 S5b: the IAM address forwarded to the API launcher. Not a secret.
    [string]$IamBaseUrl
)

$tracked = @(
    'ORQENTRA_PG_IAM_PASSWORD', 'ORQENTRA_VAULT_IAM_TOKEN', 'JWT_PRIVATE_KEY', 'JWT_PUBLIC_KEY', 'JWT_ISSUER',
    'ORQENTRA_PG_APP_PASSWORD', 'ORQENTRA_VAULT_APP_TOKEN', 'Jwt__PublicKey', 'Jwt__Issuer',
    'ORQENTRA_MIGRATION_VAULT_TOKEN',
    'VAULT_ADDR',
    # Item 12 S5b: the two halves of the ingest service principal.
    'SERVICE_PRINCIPAL_CLIENT_ID', 'SERVICE_PRINCIPAL_SECRET_HASH',
    'IamServiceToken__ClientId', 'IamServiceToken__ClientSecret',
    # The ingest runtime credential. No launcher started by start-local-dev.ps1 may ever hold it.
    'ORQENTRA_PG_INGEST_PASSWORD', 'ORQENTRA_INGEST_PG_PASSWORD'
)

$vars = [ordered]@{}
foreach ($name in $tracked) {
    $item = Get-Item "Env:$name" -ErrorAction SilentlyContinue
    $vars[$name] = if ($item) { $item.Value } else { $null }
}

$outPath = if ($env:ORQ_STUB_DUMP_PATH) { $env:ORQ_STUB_DUMP_PATH } else { Join-Path ([IO.Path]::GetTempPath()) 'orq-stub-dump.json' }
$outDir = Split-Path -Parent $outPath
if ($outDir -and -not (Test-Path $outDir)) { New-Item -ItemType Directory -Path $outDir -Force | Out-Null }

# BOUND PARAMETERS, EXPLICITLY ALLOWLISTED AND NON-SECRET. This is deliberately NOT a blanket
# $PSBoundParameters dump: this stub already receives real credentials through its ENVIRONMENT, and a
# generic "record everything you were given" utility is one careless parameter away from writing one of
# them to a file. Only these four are recorded, none of them is a secret, and a future secret-bearing
# parameter has to be added here on purpose before any test can see it.
#
# `Bound` IS THE POINT, NOT JUST `Value`. An omitted [string] parameter and one explicitly passed as ''
# both arrive as an empty string, so only $PSBoundParameters can distinguish "the orchestrator did not
# forward this" from "the orchestrator forwarded nothing" - and that distinction is exactly what keeps
# run-api-local.ps1's own precedence chain (parameter -> inherited env -> local default) reachable.
$boundParams = [ordered]@{}
foreach ($name in @('Port', 'SkipBuild', 'VaultAddress', 'IngestBaseUrl', 'IamBaseUrl')) {
    $boundParams[$name] = [ordered]@{
        Bound = $PSBoundParameters.ContainsKey($name)
        Value = if ($PSBoundParameters.ContainsKey($name)) { [string]$PSBoundParameters[$name] } else { $null }
    }
}

# THIS PROCESS'S OWN COMMAND LINE, as Windows recorded it. A secret passed as an argument is readable by
# every local process through the process table, so the tests assert no sentinel appears here. It is
# recorded rather than any environment value: it must contain nothing secret by construction.
$commandLine = (Get-CimInstance Win32_Process -Filter "ProcessId = $PID" -ErrorAction SilentlyContinue).CommandLine

[pscustomobject]@{
    Name        = $env:ORQ_STUB_DUMP_NAME
    Port        = $Port
    Vars        = $vars
    BoundParams = $boundParams
    CommandLine = $commandLine
} | ConvertTo-Json -Depth 5 | Set-Content -Path $outPath -Encoding utf8

if ($Port -gt 0) {
    $listener = [System.Net.Sockets.TcpListener]::new([System.Net.IPAddress]::Loopback, $Port)
    $listener.Start()
    try { Start-Sleep -Seconds 8 }
    finally { $listener.Stop() }
}

exit 0
