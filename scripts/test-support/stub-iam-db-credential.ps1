<#
.SYNOPSIS
    Stub replacement for scripts/iam-db-credential.ps1's -Action load, for
    scripts/test-start-local-dev.ps1 only.

.DESCRIPTION
    Sets ORQENTRA_PG_IAM_PASSWORD to the synthetic sentinel in $env:ORQ_STUB_IAM_DB_PASSWORD.
    Never touches the real DPAPI store. See stub-api-db-credential.ps1 for the API counterpart -
    they are separate files, not one parameterised script, because start-local-dev.ps1 calls each
    tool with a fixed "-Action load" and nothing that identifies which role is calling.
#>
param([ValidateSet('status', 'load')] [string]$Action = 'status')

switch ($Action) {
    'status' { Write-Host 'stub IAM credential loader: configured (value not displayed).' }
    'load' {
        Set-Item -Path 'Env:ORQENTRA_PG_IAM_PASSWORD' -Value $env:ORQ_STUB_IAM_DB_PASSWORD
        Write-Host 'stub IAM credential loader: loaded ORQENTRA_PG_IAM_PASSWORD (value not displayed).'
    }
}
