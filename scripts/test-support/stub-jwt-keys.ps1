<#
.SYNOPSIS
    Stub replacement for scripts/iam-jwt-keys.ps1, for scripts/test-start-local-dev.ps1 only.

.DESCRIPTION
    -Action load-iam sets JWT_PRIVATE_KEY / JWT_PUBLIC_KEY / JWT_ISSUER from synthetic sentinels.
    -Action load-api sets ONLY Jwt__PublicKey / Jwt__Issuer - never the private key, matching the
    real tool's documented invariant that the API never receives private signing material.

    Unlike the DB credential stubs, one file suffices here because start-local-dev.ps1's two call
    sites use different -Action values (load-iam vs load-api), so this stub can tell them apart
    the same way the real tool does.
#>
param([ValidateSet('status', 'init', 'load-iam', 'load-api')] [string]$Action = 'status')

switch ($Action) {
    'status' { Write-Host 'stub JWT key tool: configured (values not displayed).' }
    'load-iam' {
        Set-Item -Path 'Env:JWT_PRIVATE_KEY' -Value $env:ORQ_STUB_JWT_PRIVATE
        Set-Item -Path 'Env:JWT_PUBLIC_KEY'  -Value $env:ORQ_STUB_JWT_PUBLIC
        Set-Item -Path 'Env:JWT_ISSUER'      -Value $env:ORQ_STUB_JWT_ISSUER
        Write-Host 'stub JWT key tool: loaded IAM signing key (private key not displayed).'
    }
    'load-api' {
        Set-Item -Path 'Env:Jwt__PublicKey' -Value $env:ORQ_STUB_JWT_PUBLIC
        Set-Item -Path 'Env:Jwt__Issuer'    -Value $env:ORQ_STUB_JWT_ISSUER
        Write-Host 'stub JWT key tool: loaded API verification key (public half only).'
    }
}
