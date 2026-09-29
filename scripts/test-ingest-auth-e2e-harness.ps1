<#
.SYNOPSIS
    Item 12, S5a - the disposable END-TO-END proof of authenticated ingest, across IAM, the API dispatcher
    and orqentra-ingest, against real PostgreSQL as the literal orqentra_ingest role.

.DESCRIPTION
    Reuses scripts/test-ingest-binding-rls-harness.ps1 (the S3b throwaway cluster: its own postgres:16
    container and Docker network, Flyway V001 -> V040, orqentra_ingest created out-of-band, the committed
    S2 grant script UNMODIFIED, the two-tenant fixture) and, inside its after-spec hook:

      A. creates real DEFECTIVE roles in the throwaway cluster (superuser, BYPASSRLS, INHERIT + member,
         a writer, an owner) so the startup posture check is proved to refuse them;
      B. runs services/orqentra-ingest/src/auth/ingest-auth.integration.spec.ts (the production startup
         path, the posture refusals, the mounted app over the real pool and RLS, a real 503);
      C. generates a throwaway RS256 key pair, builds orqentra-iam and starts the E2E IAM server (real
         ServiceTokenController + ServicePrincipalService + real Argon2id + AuthModule's own JwtModule
         factory; ONLY the Redis rate limiter is an in-memory stub);
      D. starts the E2E ingest server (the production prepareIngestRuntime + AppModule.forRoot; ONLY the
         Kafka producer is a recorder - nothing reaches development Kafka);
      E. runs the .NET IngestAuthenticationEndToEndTests (the real S4 client/provider and the real generic
         dispatcher with its Authorization header);
      F. stops the throwaway PostgreSQL and proves a valid, bound request now answers 503;
      G. scans both servers' output for the client secret and private-key material.

    Real development is never written: the only real-development interaction is the S3b harness's
    read-only, phase-aware role-state check (scripts/lib/ingest-dev-role-state.ps1: no orqentra_ingest*
    role, or exactly the verified literal role, with an identical full snapshot before and after). Keys, secrets and
    passwords are generated per run, passed by environment or stdin (never argv), never printed, and the
    working directory holding them is deleted at the end.
#>
[CmdletBinding()]
param()

$ErrorActionPreference = 'Continue'
Add-Type -AssemblyName System.Net.Http
$RepoRoot   = Split-Path -Parent $PSScriptRoot
$IngestDir  = Join-Path $RepoRoot 'services\orqentra-ingest'
$IamDir     = Join-Path $RepoRoot 'services\orqentra-iam'
$ApiDir     = Join-Path $RepoRoot 'services\orqentra-api'
$S3bHarness = Join-Path $PSScriptRoot 'test-ingest-binding-rls-harness.ps1'
$Container  = 'orqentra-ingest-binding-rls-disposable'

# ONE shared, mutable state object. The after-spec block runs INSIDE the S3b harness's script scope, where
# a script-scoped variable would name THAT script's variables; a hashtable found by dynamic scoping is not.
$S5 = @{ Failures = 0; Checks = 0; Processes = [System.Collections.Generic.List[System.Diagnostics.Process]]::new() }
function E2ECheck {
    param([string]$Name, [bool]$Ok)
    $S5.Checks++
    if ($Ok) { Write-Host "  PASS  $Name" -ForegroundColor Green }
    else     { Write-Host "  FAIL  $Name" -ForegroundColor Red; $S5.Failures++ }
}

$Work = Join-Path ([IO.Path]::GetTempPath()) ('orq-s5a-e2e-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $Work | Out-Null

function Wait-ForReady {
    param([string]$LogFile, [string]$Marker, [int]$Seconds = 120)
    for ($i = 0; $i -lt $Seconds * 2; $i++) {
        if (Test-Path $LogFile) {
            $line = Select-String -Path $LogFile -Pattern "$Marker port=(\d+)" | Select-Object -First 1
            if ($line) { return [int]$line.Matches[0].Groups[1].Value }
        }
        Start-Sleep -Milliseconds 500
    }
    return $null
}

function Invoke-Http {
    param([string]$Method, [string]$Url, [string]$Body, [hashtable]$Headers = @{})
    $client = [System.Net.Http.HttpClient]::new()
    try {
        $request = [System.Net.Http.HttpRequestMessage]::new([System.Net.Http.HttpMethod]::new($Method), $Url)
        if ($Body) { $request.Content = [System.Net.Http.StringContent]::new($Body, [Text.Encoding]::UTF8, 'application/json') }
        foreach ($k in $Headers.Keys) { [void]$request.Headers.TryAddWithoutValidation($k, $Headers[$k]) }
        $response = $client.SendAsync($request).GetAwaiter().GetResult()
        return [pscustomobject]@{ Status = [int]$response.StatusCode; Body = $response.Content.ReadAsStringAsync().GetAwaiter().GetResult() }
    } finally { $client.Dispose() }
}

$s3bExit = 1
try {
    & $S3bHarness -AfterSpec {
        param($sql, $sqlStdin, $ownerPw)

        Write-Host ''
        Write-Host '=== S5a-A. Defective roles for the posture refusals (throwaway cluster only) ===' -ForegroundColor Cyan
        $defects = [ordered]@{
            'orqentra_ingest_s5_bad_super'   = 'LOGIN SUPERUSER'
            'orqentra_ingest_s5_bad_bypass'  = 'LOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE NOREPLICATION BYPASSRLS NOINHERIT'
            'orqentra_ingest_s5_bad_inherit' = 'LOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE NOREPLICATION NOBYPASSRLS INHERIT'
            'orqentra_ingest_s5_bad_writer'  = 'LOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE NOREPLICATION NOBYPASSRLS NOINHERIT'
            'orqentra_ingest_s5_bad_owner'   = 'LOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE NOREPLICATION NOBYPASSRLS NOINHERIT'
        }
        $pairs = @()
        $ddl = "CREATE ROLE orqentra_ingest_s5_parent NOLOGIN;`n"
        foreach ($name in $defects.Keys) {
            $pw = 'defect-' + [guid]::NewGuid().ToString('N')
            $ddl += "CREATE ROLE $name $($defects[$name]) PASSWORD '$pw';`n"
            $pairs += "$name=$pw"
        }
        $ddl += @"
GRANT orqentra_ingest_s5_parent TO orqentra_ingest_s5_bad_inherit;
GRANT SELECT ON public.connectors TO orqentra_ingest_s5_bad_bypass, orqentra_ingest_s5_bad_inherit, orqentra_ingest_s5_bad_owner;
GRANT SELECT, INSERT ON public.connectors TO orqentra_ingest_s5_bad_writer;
CREATE TABLE public.s5_owned_probe (id int);
ALTER TABLE public.s5_owned_probe OWNER TO orqentra_ingest_s5_bad_owner;
"@
        $made = & $sqlStdin $ddl
        E2ECheck 'defective roles created in the throwaway cluster' ($made.ExitCode -eq 0)
        $env:INGEST_S5_DEFECT_ROLES   = ($pairs -join ';')
        $env:INGEST_S5_OWNER_PASSWORD = $ownerPw

        Write-Host ''
        Write-Host '=== S5a-B. Mounted ingest against real PostgreSQL (ingest-auth.integration.spec.ts) ===' -ForegroundColor Cyan
        Push-Location $IngestDir
        try { $out = & npx jest src/auth/ingest-auth.integration.spec.ts 2>&1 | Out-String; $code = $LASTEXITCODE }
        finally { Pop-Location }
        $summary = ($out -split "`r?`n") | Where-Object { $_ -match '^Tests:' } | Select-Object -First 1
        Write-Host "  $summary"
        E2ECheck 'S5a ingest integration spec passed' ($code -eq 0)
        E2ECheck 'S5a ingest integration spec actually RAN' (($summary -match '\d+ passed') -and ($summary -notmatch 'skipped'))
        if ($code -ne 0) { Write-Host $out }
        Remove-Item Env:INGEST_S5_DEFECT_ROLES, Env:INGEST_S5_OWNER_PASSWORD -ErrorAction SilentlyContinue

        Write-Host ''
        Write-Host '=== S5a-C. Throwaway signing keys + the E2E IAM server (real issuance code) ===' -ForegroundColor Cyan
        $privFile = Join-Path $Work 'iam-private.pem'
        $pubFile  = Join-Path $Work 'iam-public.pem'
        $env:S5A_PRIV_FILE = $privFile; $env:S5A_PUB_FILE = $pubFile
        & node -e "const c=require('crypto'),f=require('fs');const k=c.generateKeyPairSync('rsa',{modulusLength:2048});f.writeFileSync(process.env.S5A_PRIV_FILE,k.privateKey.export({type:'pkcs8',format:'pem'}));f.writeFileSync(process.env.S5A_PUB_FILE,k.publicKey.export({type:'spki',format:'pem'}));"
        Remove-Item Env:S5A_PRIV_FILE, Env:S5A_PUB_FILE -ErrorAction SilentlyContinue
        E2ECheck 'throwaway RS256 key pair generated' ((Test-Path $privFile) -and (Test-Path $pubFile))

        Push-Location $IamDir
        try { & npm run build 2>&1 | Out-Null; $built = ($LASTEXITCODE -eq 0) } finally { Pop-Location }
        E2ECheck 'orqentra-iam built (the E2E server loads its production modules from dist)' $built

        $issuer   = 'orqentra-iam-s5a-e2e'
        $clientId = 'orqentra-api-connector-dispatch-e2e'
        $secret   = 'e2e-' + [guid]::NewGuid().ToString('N') + [guid]::NewGuid().ToString('N')
        $escaped  = { param($p) (Get-Content -LiteralPath $p -Raw).Replace("`r`n", "`n").Replace("`n", '\n') }

        $env:E2E_JWT_PRIVATE_KEY  = & $escaped $privFile
        $env:E2E_JWT_PUBLIC_KEY   = & $escaped $pubFile
        $env:E2E_JWT_ISSUER       = $issuer
        $env:E2E_SP_CLIENT_ID     = $clientId
        $env:E2E_SP_CLIENT_SECRET = $secret
        $iamOut = Join-Path $Work 'iam.out.log'; $iamErr = Join-Path $Work 'iam.err.log'
        $iam = Start-Process node -ArgumentList 'test/e2e/service-token-e2e-server.cjs' -WorkingDirectory $IamDir `
            -RedirectStandardOutput $iamOut -RedirectStandardError $iamErr -PassThru -NoNewWindow
        $S5.Processes.Add($iam)
        Remove-Item Env:E2E_JWT_PRIVATE_KEY, Env:E2E_JWT_PUBLIC_KEY, Env:E2E_JWT_ISSUER, Env:E2E_SP_CLIENT_ID, Env:E2E_SP_CLIENT_SECRET -ErrorAction SilentlyContinue
        $iamPort = Wait-ForReady $iamOut 'E2E_IAM_READY'
        E2ECheck "E2E IAM server listening (port $iamPort)" ($null -ne $iamPort)

        Write-Host ''
        Write-Host '=== S5a-D. The E2E ingest server (production startup path, Kafka recorder) ===' -ForegroundColor Cyan
        $recordFile = Join-Path $Work 'kafka-records.jsonl'
        $env:JWT_PUBLIC_KEY          = & $escaped $pubFile
        $env:JWT_ISSUER              = $issuer
        $env:POSTGRES_HOST           = $env:INGEST_BINDING_RLS_HOST
        $env:POSTGRES_PORT           = $env:INGEST_BINDING_RLS_PORT
        $env:POSTGRES_DB             = $env:INGEST_BINDING_RLS_DATABASE
        $env:POSTGRES_USER           = $env:INGEST_BINDING_RLS_USER
        $env:POSTGRES_PASSWORD       = $env:INGEST_BINDING_RLS_PASSWORD
        $env:INGEST_E2E_RECORD_FILE  = $recordFile
        $env:LOG_LEVEL               = 'info'
        $ingestOut = Join-Path $Work 'ingest.out.log'; $ingestErr = Join-Path $Work 'ingest.err.log'
        $tsNode = Join-Path $IngestDir 'node_modules\ts-node\dist\bin.js'
        $ingest = Start-Process node -ArgumentList "`"$tsNode`" --transpile-only test/e2e/ingest-e2e-server.ts" -WorkingDirectory $IngestDir `
            -RedirectStandardOutput $ingestOut -RedirectStandardError $ingestErr -PassThru -NoNewWindow
        $S5.Processes.Add($ingest)
        foreach ($v in 'JWT_PUBLIC_KEY', 'JWT_ISSUER', 'POSTGRES_HOST', 'POSTGRES_PORT', 'POSTGRES_DB', 'POSTGRES_USER',
                       'POSTGRES_PASSWORD', 'INGEST_E2E_RECORD_FILE', 'LOG_LEVEL') {
            Remove-Item "Env:$v" -ErrorAction SilentlyContinue
        }
        $ingestPort = Wait-ForReady $ingestOut 'E2E_INGEST_READY'
        E2ECheck "E2E ingest server listening (port $ingestPort)" ($null -ne $ingestPort)
        if ($null -eq $ingestPort) { Get-Content $ingestErr -ErrorAction SilentlyContinue | Select-Object -First 5 | ForEach-Object { Write-Host "    $_" } }

        Write-Host ''
        Write-Host '=== S5a-E. .NET IngestAuthenticationEndToEndTests (real S4 + real dispatcher) ===' -ForegroundColor Cyan
        $env:ORQENTRA_S5_E2E_IAM_URL          = "http://127.0.0.1:$iamPort"
        $env:ORQENTRA_S5_E2E_INGEST_URL       = "http://127.0.0.1:$ingestPort"
        $env:ORQENTRA_S5_E2E_CLIENT_ID        = $clientId
        $env:ORQENTRA_S5_E2E_CLIENT_SECRET    = $secret
        $env:ORQENTRA_S5_E2E_ISSUER           = $issuer
        $env:ORQENTRA_S5_E2E_PRIVATE_KEY_FILE = $privFile
        $env:ORQENTRA_S5_E2E_RECORD_FILE      = $recordFile
        $env:ORQENTRA_S5_E2E_INGEST_LOG       = $ingestOut
        $env:ORQENTRA_S5_E2E_IAM_LOG          = $iamOut
        Push-Location $ApiDir
        try {
            $dotnet = & dotnet test tests/OrqentraApi.Tests/OrqentraApi.Tests.csproj -nologo `
                --filter 'FullyQualifiedName~IngestAuthenticationEndToEndTests' 2>&1 | Out-String
            $dotnetCode = $LASTEXITCODE
        } finally { Pop-Location }
        $dotnetSummary = ($dotnet -split "`r?`n") | Where-Object { $_ -match '(Passed|Failed)!' } | Select-Object -First 1
        Write-Host "  $($dotnetSummary.Trim())"
        E2ECheck '.NET end-to-end suite passed' ($dotnetCode -eq 0)
        E2ECheck '.NET end-to-end suite actually RAN (nothing skipped)' (($dotnetSummary -match 'Skipped:\s+0\b') -and ($dotnetSummary -notmatch 'Passed:\s+0\b'))
        if ($dotnetCode -ne 0) {
            $lines = $dotnet -split "`r?`n"
            for ($k = 0; $k -lt $lines.Count; $k++) {
                if ($lines[$k] -match '^\s+Failed [A-Z]') { $lines[$k..([Math]::Min($k + 8, $lines.Count - 1))] | ForEach-Object { Write-Host "    $_" } }
            }
        }
        foreach ($v in 'IAM_URL', 'INGEST_URL', 'CLIENT_ID', 'CLIENT_SECRET', 'ISSUER', 'PRIVATE_KEY_FILE', 'RECORD_FILE', 'INGEST_LOG', 'IAM_LOG') {
            Remove-Item "Env:ORQENTRA_S5_E2E_$v" -ErrorAction SilentlyContinue
        }

        Write-Host ''
        Write-Host '=== S5a-F. PostgreSQL unavailable -> 503 on a valid, bound request ===' -ForegroundColor Cyan
        $grant = Invoke-Http POST "http://127.0.0.1:$iamPort/v1/auth/service-token" `
            (@{ clientId = $clientId; clientSecret = $secret; organizationId = 'f0e10000-0000-4000-8000-0000000000a1' } | ConvertTo-Json -Compress)
        $token = ($grant.Body | ConvertFrom-Json).accessToken
        E2ECheck 'IAM issued a real service token for the outage probe' (($grant.Status -eq 200) -and $token)
        & docker stop $Container 2>&1 | Out-Null
        $eventBody = @{ organization_id = 'f0e10000-0000-4000-8000-0000000000a1'; connector_id = 'f0e1c000-0000-4000-8000-0000000000a1'
                        event_time = '2026-09-28T10:00:00.000Z'; source_category = 'erp'; source_system = 'odoo'
                        source_raw = 'sale.order'; payload = @{ id = 1 } } | ConvertTo-Json -Compress
        $down = Invoke-Http POST "http://127.0.0.1:$ingestPort/v1/events" $eventBody @{ Authorization = "Bearer $token" }
        E2ECheck "database outage answers 503 (found $($down.Status))" (($down.Status -eq 503) -and ($down.Body -eq '{"statusCode":503,"message":"Service Unavailable"}'))
        $health = Invoke-Http GET "http://127.0.0.1:$ingestPort/health" $null
        E2ECheck "/health stays anonymous and up during the outage (found $($health.Status))" ($health.Status -eq 200)
        $token = $null

        Write-Host ''
        Write-Host '=== S5a-G. Leak scan of both servers'' output ===' -ForegroundColor Cyan
        Start-Sleep -Milliseconds 500
        $all = (Get-Content $iamOut, $iamErr, $ingestOut, $ingestErr -Raw -ErrorAction SilentlyContinue) -join "`n"
        E2ECheck 'server output is non-empty (anti-vacuity)' ($all.Length -gt 0)
        E2ECheck 'no client secret in either service''s output' (-not $all.Contains($secret))
        E2ECheck 'no private-key material in either service''s output' (-not $all.Contains('PRIVATE KEY'))
        E2ECheck 'no database password in either service''s output' (-not $all.Contains($env:INGEST_BINDING_RLS_PASSWORD))
        $secret = $null
    }
    $s3bExit = $LASTEXITCODE
}
finally {
    foreach ($p in $S5.Processes) { if ($p -and -not $p.HasExited) { Stop-Process -Id $p.Id -Force -ErrorAction SilentlyContinue } }
    foreach ($p in $S5.Processes) { if ($p) { [void]$p.WaitForExit(10000) } }
    Start-Sleep -Milliseconds 500
    Remove-Item -LiteralPath $Work -Recurse -Force -ErrorAction SilentlyContinue
    Write-Host ''
    Write-Host '=== S5a cleanup ===' -ForegroundColor Cyan
    E2ECheck 'E2E working directory (keys, logs, records) removed' (-not (Test-Path $Work))
    E2ECheck 'S3b harness (cluster, fixture, S3b spec, cleanup, real-dev read-only checks) passed' ($s3bExit -eq 0)

    Write-Host ''
    if ($S5.Failures -eq 0) { Write-Host "ALL $($S5.Checks) S5a CHECKS PASSED" -ForegroundColor Green }
    else { Write-Host "$($S5.Failures) of $($S5.Checks) S5a CHECKS FAILED" -ForegroundColor Red }
}

exit ([int](($S5.Failures -gt 0) -or ($s3bExit -ne 0)))
