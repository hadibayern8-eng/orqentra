<#
.SYNOPSIS
    Stub replacement for run-iam-local.ps1 / run-api-local.ps1 / the frontend command, for
    scripts/test-start-local-dev.ps1.

.DESCRIPTION
    Accepts the same shape of arguments Start-ManagedProcess passes to the real launchers
    (-Port, -SkipBuild, -VaultAddress) and ignores all of them. Its only job is to prove, from
    OUTSIDE the orchestrator's own process, exactly which environment variables this REAL CHILD
    PROCESS actually received at launch - the property scripts/lib/process-manager.ps1's
    Start-Process call is supposed to guarantee and that a purely in-process assertion inside
    start-local-dev.ps1 could not prove.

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
    [string]$VaultAddress
)

$tracked = @(
    'ORQENTRA_PG_IAM_PASSWORD', 'ORQENTRA_VAULT_IAM_TOKEN', 'JWT_PRIVATE_KEY', 'JWT_PUBLIC_KEY', 'JWT_ISSUER',
    'ORQENTRA_PG_APP_PASSWORD', 'ORQENTRA_VAULT_APP_TOKEN', 'Jwt__PublicKey', 'Jwt__Issuer',
    'ORQENTRA_MIGRATION_VAULT_TOKEN',
    'VAULT_ADDR'
)

$vars = [ordered]@{}
foreach ($name in $tracked) {
    $item = Get-Item "Env:$name" -ErrorAction SilentlyContinue
    $vars[$name] = if ($item) { $item.Value } else { $null }
}

$outPath = if ($env:ORQ_STUB_DUMP_PATH) { $env:ORQ_STUB_DUMP_PATH } else { Join-Path ([IO.Path]::GetTempPath()) 'orq-stub-dump.json' }
$outDir = Split-Path -Parent $outPath
if ($outDir -and -not (Test-Path $outDir)) { New-Item -ItemType Directory -Path $outDir -Force | Out-Null }

[pscustomobject]@{
    Name = $env:ORQ_STUB_DUMP_NAME
    Port = $Port
    Vars = $vars
} | ConvertTo-Json -Depth 4 | Set-Content -Path $outPath -Encoding utf8

if ($Port -gt 0) {
    $listener = [System.Net.Sockets.TcpListener]::new([System.Net.IPAddress]::Loopback, $Port)
    $listener.Start()
    try { Start-Sleep -Seconds 8 }
    finally { $listener.Stop() }
}

exit 0
