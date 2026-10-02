<#
.SYNOPSIS
    Stub `docker` for scripts/test-validate-runtime.ps1 (E5). Starts, builds and tags nothing.

.DESCRIPTION
    Records, per call, one JSON line in $env:ORQ_STUB_VRT_LOG:
      Args   - the full argument list, so a test can prove no secret is on a command line
      EnvSha - for each watched variable, the SHA-256 of its value in THIS process's environment, or null.
               Hashes, never values: this proves what the docker CLI child inherited.

    Behaviour:
      compose ... config --format json   a resolved model whose orqentra-validate image is $env:ORQ_STUB_VRT_IMAGE
                                         (default orqentra-validate:local), listed AFTER dependency services
      compose ... ps -a -q <svc>         prints $env:ORQ_STUB_VRT_CONTAINER_ID when set (orqentra-ingest:
                                         $env:ORQ_STUB_VRT_INGEST_ID; exit 1 when $env:ORQ_STUB_VRT_PS_FAIL is set)
      inspect --format {{.State.Running}} the next value of $env:ORQ_STUB_VRT_INGEST_STATES (comma-separated,
                                         consumed one per call through the counter file $env:ORQ_STUB_VRT_INGEST_COUNTER)
      compose ... up ...                 exit 0, or 1 when $env:ORQ_STUB_VRT_UP_FAIL is set
      image inspect <img>                exit 0 when <img> is in $env:ORQ_STUB_VRT_IMAGES (comma-separated)
      inspect --format ... <id>          prints "<image>|running" then $env:ORQ_STUB_VRT_CONTAINER_ENV lines ('|'-separated)
      tag                                exit 0
#>

$watched = @(
    'ORQENTRA_PG_VALIDATE_PASSWORD', 'ORQENTRA_PG_INGEST_PASSWORD', 'ORQENTRA_PG_APP_PASSWORD', 'ORQENTRA_PG_IAM_PASSWORD',
    'IamServiceToken__ClientSecret', 'SERVICE_PRINCIPAL_SECRET_HASH', 'JWT_PRIVATE_KEY', 'PGPASSWORD', 'POSTGRES_PASSWORD',
    'FLYWAY_PASSWORD', 'POSTGRES_USER'
)
function ShaText([string]$t) { $s = [Security.Cryptography.SHA256]::Create(); try { ([BitConverter]::ToString($s.ComputeHash([Text.Encoding]::UTF8.GetBytes($t))) -replace '-', '').ToLower() } finally { $s.Dispose() } }

if ($env:ORQ_STUB_VRT_LOG) {
    $envSha = [ordered]@{}
    foreach ($n in $watched) {
        $v = [Environment]::GetEnvironmentVariable($n, 'Process')
        $envSha[$n] = if ($null -eq $v -or $v -eq '') { $null } else { ShaText $v }
    }
    [IO.File]::AppendAllText($env:ORQ_STUB_VRT_LOG, (([ordered]@{ Args = @($args); EnvSha = $envSha } | ConvertTo-Json -Compress -Depth 4) + "`n"))
}

$joined = $args -join ' '
if ($args[0] -eq 'compose') {
    if ($joined -match ' config --format json') {
        $svcImage = if ($env:ORQ_STUB_VRT_IMAGE) { $env:ORQ_STUB_VRT_IMAGE } else { 'orqentra-validate:local' }
        $svc = [ordered]@{ image = $svcImage }
        if ($env:ORQ_STUB_VRT_GROUP) { $svc['environment'] = @{ KAFKA_CONSUMER_GROUP = $env:ORQ_STUB_VRT_GROUP } }
        $model = [ordered]@{ name = 'stub'; services = [ordered]@{
            kafka = @{ image = 'confluentinc/cp-kafka:7.6.1' }; redis = @{ image = 'redis:7-alpine' }
            'orqentra-validate' = $svc } }
        Write-Output ($model | ConvertTo-Json -Depth 5); exit 0
    }
    if ($joined -match ' ps -a -q orqentra-ingest$') {
        if ($env:ORQ_STUB_VRT_PS_FAIL) { exit 1 }
        if ($env:ORQ_STUB_VRT_INGEST_ID) { Write-Output $env:ORQ_STUB_VRT_INGEST_ID }; exit 0
    }
    if ($joined -match ' ps -a -q ') { if ($env:ORQ_STUB_VRT_CONTAINER_ID) { Write-Output $env:ORQ_STUB_VRT_CONTAINER_ID }; exit 0 }
    if ($joined -match ' up ') { if ($env:ORQ_STUB_VRT_UP_FAIL) { exit 1 }; exit 0 }
    exit 0
}
if ($args[0] -eq 'image' -and $args[1] -eq 'inspect') {
    $img = $args[$args.Count - 1]
    $have = @(($env:ORQ_STUB_VRT_IMAGES -split ',') | Where-Object { $_ })
    if ($have -contains $img) { Write-Output 'sha256:stub'; exit 0 }
    [Console]::Error.WriteLine("Error: No such image: $img"); exit 1
}
if ($args[0] -eq 'inspect' -and $joined -match 'State\.Running') {
    $states = @(($env:ORQ_STUB_VRT_INGEST_STATES -split ',') | Where-Object { $_ })
    $n = 0
    if ($env:ORQ_STUB_VRT_INGEST_COUNTER -and (Test-Path $env:ORQ_STUB_VRT_INGEST_COUNTER)) { $n = [int](Get-Content $env:ORQ_STUB_VRT_INGEST_COUNTER -Raw) }
    if ($env:ORQ_STUB_VRT_INGEST_COUNTER) { Set-Content -Path $env:ORQ_STUB_VRT_INGEST_COUNTER -Value ($n + 1) -NoNewline }
    if ($states.Count -eq 0) { exit 1 }
    Write-Output $states[[Math]::Min($n, $states.Count - 1)]
    exit 0
}
if ($args[0] -eq 'inspect') {
    Write-Output "$(if ($env:ORQ_STUB_VRT_IMAGE) { $env:ORQ_STUB_VRT_IMAGE } else { 'orqentra-validate:local' })|running"
    if ($env:ORQ_STUB_VRT_CONTAINER_ENV) { foreach ($line in ($env:ORQ_STUB_VRT_CONTAINER_ENV -split '\|')) { Write-Output $line } }
    exit 0
}
exit 0
