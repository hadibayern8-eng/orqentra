<#
.SYNOPSIS
    Stub replacement for scripts/api-db-credential.ps1's -Action load, for
    scripts/test-start-local-dev.ps1 only.

.DESCRIPTION
    Sets ORQENTRA_PG_APP_PASSWORD to the synthetic sentinel in $env:ORQ_STUB_API_DB_PASSWORD.
    Never touches the real DPAPI store. See stub-iam-db-credential.ps1 for why this is a separate
    file rather than a shared, role-parameterised one.
#>
param([ValidateSet('status', 'load')] [string]$Action = 'status')

switch ($Action) {
    'status' { Write-Host 'stub API credential loader: configured (value not displayed).' }
    'load' {
        Set-Item -Path 'Env:ORQENTRA_PG_APP_PASSWORD' -Value $env:ORQ_STUB_API_DB_PASSWORD
        Write-Host 'stub API credential loader: loaded ORQENTRA_PG_APP_PASSWORD (value not displayed).'
    }
}
