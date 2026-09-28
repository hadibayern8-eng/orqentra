<#
.SYNOPSIS
    Stub replacement for scripts/ingest-service-principal.ps1, for scripts/test-start-local-dev.ps1 only.

.DESCRIPTION
    -Action load-iam sets ONLY SERVICE_PRINCIPAL_CLIENT_ID / SERVICE_PRINCIPAL_SECRET_HASH.
    -Action load-api sets ONLY IamServiceToken__ClientId / IamServiceToken__ClientSecret.
    That is the real tool's documented split: IAM holds the verifier, the API holds the raw secret,
    and neither ever holds the other's half. Values are synthetic sentinels from the ORQ_STUB_SP_*
    environment variables; the real DPAPI store is never touched.

    $env:ORQ_STUB_SP_MISSING = '1' models an unconfigured principal: nothing is set, exactly as the
    real tool's refusal leaves the environment.
#>
param([ValidateSet('status', 'create', 'rotate', 'disable', 'load-iam', 'load-api')] [string]$Action = 'status')

if ($env:ORQ_STUB_SP_LOG) { [System.IO.File]::AppendAllText($env:ORQ_STUB_SP_LOG, "$Action`n") }
if ($env:ORQ_STUB_SP_MISSING -eq '1') {
    Write-Host 'stub service principal: not configured.'
    exit 1
}

switch ($Action) {
    'status' { Write-Host 'stub service principal: configured (values not displayed).' }
    'load-iam' {
        Set-Item -Path 'Env:SERVICE_PRINCIPAL_CLIENT_ID'   -Value $env:ORQ_STUB_SP_CLIENT_ID
        Set-Item -Path 'Env:SERVICE_PRINCIPAL_SECRET_HASH' -Value $env:ORQ_STUB_SP_VERIFIER
        Write-Host 'stub service principal: loaded the IAM half (verifier not displayed).'
    }
    'load-api' {
        Set-Item -Path 'Env:IamServiceToken__ClientId'     -Value $env:ORQ_STUB_SP_CLIENT_ID
        Set-Item -Path 'Env:IamServiceToken__ClientSecret' -Value $env:ORQ_STUB_SP_SECRET
        Write-Host 'stub service principal: loaded the API half (secret not displayed).'
    }
}
