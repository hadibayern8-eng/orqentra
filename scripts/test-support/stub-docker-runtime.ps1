<#
.SYNOPSIS
    Stub `docker` for scripts/test-ingest-runtime.ps1 (Item 12, S5b). Starts, builds and tags nothing.

.DESCRIPTION
    Records, per call, one JSON line in $env:ORQ_STUB_RT_LOG:
      Args      - the full argument list, so a test can prove no secret is on a command line
      EnvSha    - for each watched variable, the SHA-256 of its value in THIS process's environment,
                  or null when absent. Hashes, never values: this proves what the docker CLI child
                  inherited without writing any secret to disk.

    Behaviour:
      image inspect <img>   exit 0 when <img> is listed in $env:ORQ_STUB_RT_IMAGES (comma-separated)
      inspect ... <name>    prints $env:ORQ_STUB_RT_CONTAINER_ENV ('|'-separated NAME=VALUE lines)
      tag / compose         exit 0
#>

$watched = @(
    'ORQENTRA_PG_INGEST_PASSWORD', 'ORQENTRA_INGEST_JWT_PUBLIC_KEY', 'ORQENTRA_INGEST_JWT_ISSUER',
    'IamServiceToken__ClientSecret', 'SERVICE_PRINCIPAL_SECRET_HASH', 'ORQENTRA_PG_APP_PASSWORD',
    'ORQENTRA_PG_IAM_PASSWORD', 'JWT_PRIVATE_KEY', 'PGPASSWORD', 'POSTGRES_PASSWORD'
)
function ShaText([string]$t) { $s = [Security.Cryptography.SHA256]::Create(); try { ([BitConverter]::ToString($s.ComputeHash([Text.Encoding]::UTF8.GetBytes($t))) -replace '-', '').ToLower() } finally { $s.Dispose() } }

if ($env:ORQ_STUB_RT_LOG) {
    $envSha = [ordered]@{}
    foreach ($n in $watched) {
        $v = [Environment]::GetEnvironmentVariable($n, 'Process')
        $envSha[$n] = if ($null -eq $v -or $v -eq '') { $null } else { ShaText $v }
    }
    [IO.File]::AppendAllText($env:ORQ_STUB_RT_LOG, (([ordered]@{ Args = @($args); EnvSha = $envSha } | ConvertTo-Json -Compress -Depth 4) + "`n"))
}

if ($args[0] -eq 'image' -and $args[1] -eq 'inspect') {
    $img = $args[$args.Count - 1]
    $have = @(($env:ORQ_STUB_RT_IMAGES -split ',') | Where-Object { $_ })
    if ($have -contains $img) { Write-Output 'sha256:stub'; exit 0 }
    [Console]::Error.WriteLine("Error: No such image: $img"); exit 1
}
if ($args[0] -eq 'inspect') {
    if ($null -eq $env:ORQ_STUB_RT_CONTAINER_ENV) { [Console]::Error.WriteLine('Error: No such object'); exit 1 }
    foreach ($line in ($env:ORQ_STUB_RT_CONTAINER_ENV -split '\|')) { Write-Output $line }
    exit 0
}
exit 0
