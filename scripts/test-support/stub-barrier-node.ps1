<#
.SYNOPSIS
    Stub `node -r ts-node/register/transpile-only <barrier cli.ts> ...` for scripts/test-validate-runtime.ps1 (H1c-F5).
    Contacts no Kafka.

.DESCRIPTION
    Records, per call, one JSON line in $env:ORQ_STUB_BARRIER_LOG:
      Args   - the full argument list (the CLI path, the command, --brokers/--group/--out|--artifact)
      EnvSha - for each watched secret, the SHA-256 of its value in THIS process's environment, or null

    Behaviour:
      capture   prints $env:ORQ_STUB_BARRIER_CAPTURE_OUT (default BARRIER_CAPTURED partitions=15), writes a placeholder
                file at the --out path unless $env:ORQ_STUB_BARRIER_NO_WRITE is set, exits $env:ORQ_STUB_BARRIER_CAPTURE_EXIT (0)
      verify    prints $env:ORQ_STUB_BARRIER_VERIFY_OUT (default BARRIER_DRAINED partitions=15 vacuous=12),
                exits $env:ORQ_STUB_BARRIER_VERIFY_EXIT (0)
#>

$watched = @('ORQENTRA_PG_VALIDATE_PASSWORD', 'PGPASSWORD', 'POSTGRES_PASSWORD', 'ORQENTRA_PG_INGEST_PASSWORD', 'FLYWAY_PASSWORD')
function ShaText([string]$t) { $s = [Security.Cryptography.SHA256]::Create(); try { ([BitConverter]::ToString($s.ComputeHash([Text.Encoding]::UTF8.GetBytes($t))) -replace '-', '').ToLower() } finally { $s.Dispose() } }

if ($env:ORQ_STUB_BARRIER_LOG) {
    $envSha = [ordered]@{}
    foreach ($n in $watched) {
        $v = [Environment]::GetEnvironmentVariable($n, 'Process')
        $envSha[$n] = if ([string]::IsNullOrEmpty($v)) { $null } else { ShaText $v }
    }
    [IO.File]::AppendAllText($env:ORQ_STUB_BARRIER_LOG, (([ordered]@{ Args = @($args); Cwd = (Get-Location).Path; EnvSha = $envSha } | ConvertTo-Json -Compress -Depth 4) + "`n"))
}

$command = if ($args -contains 'capture') { 'capture' } elseif ($args -contains 'verify') { 'verify' } else { '' }
if ($command -eq 'capture') {
    $out = $null
    for ($i = 0; $i -lt $args.Count - 1; $i++) { if ($args[$i] -eq '--out') { $out = $args[$i + 1] } }
    if ($out -and -not $env:ORQ_STUB_BARRIER_NO_WRITE) { [IO.File]::WriteAllText($out, "{`"stub`":true}`n") }
    Write-Output $(if ($env:ORQ_STUB_BARRIER_CAPTURE_OUT) { $env:ORQ_STUB_BARRIER_CAPTURE_OUT } else { 'BARRIER_CAPTURED partitions=15' })
    exit $(if ($env:ORQ_STUB_BARRIER_CAPTURE_EXIT) { [int]$env:ORQ_STUB_BARRIER_CAPTURE_EXIT } else { 0 })
}
if ($command -eq 'verify') {
    Write-Output $(if ($env:ORQ_STUB_BARRIER_VERIFY_OUT) { $env:ORQ_STUB_BARRIER_VERIFY_OUT } else { 'BARRIER_DRAINED partitions=15 vacuous=12' })
    exit $(if ($env:ORQ_STUB_BARRIER_VERIFY_EXIT) { [int]$env:ORQ_STUB_BARRIER_VERIFY_EXIT } else { 0 })
}
Write-Output 'BARRIER_ERROR usage'
exit 1
