<#
.SYNOPSIS
    Manages the LOCAL DEVELOPMENT PostgreSQL password for the orqentra_iam runtime role.

.DESCRIPTION
    orqentra-iam connects as orqentra_iam: non-superuser, non-BYPASSRLS, fully subject to
    Row-Level Security. Its password is a credential, so it lives nowhere in the repository and
    nowhere on disk in plaintext.

    STORAGE
      * DPAPI CurrentUser encryption via ConvertFrom-SecureString. The artifact is bound to this
        Windows account on this machine; no other account can decrypt it, and copying the file
        elsewhere makes it useless.
      * Written to $HOME\.orqentra-pg-iam.xml, deliberately OUTSIDE the repository so it can
        never be staged, committed, or swept up by a source archive.

    SEPARATION
      This artifact is IAM's alone. It is deliberately NOT:
        * the orqentra_api database credential (ORQENTRA_PG_APP_PASSWORD)
        * the Vault operator init artifact
        * the legacy connector AES recovery artifact
        * the IAM JWT signing key store (.orqentra-iam-jwt.xml)
      Two services sharing one database password would mean compromising either one hands over
      both identities, which is precisely what splitting the roles was meant to prevent.

    THE PASSWORD IS NEVER PRINTED. Not by -Action status, not by -Action init, not on failure.
    -Action load places it in THIS process's environment only; it is never persisted to the User
    or Machine environment, where it would outlive the shell and be readable by anything.

.PARAMETER Action
    status  Report presence only. Never prints the password.
    init    Generate a strong random password, store it DPAPI-encrypted, and print the SQL the
            operator must run to set it on the role. Refuses to overwrite without -Force.
    load    Set ORQENTRA_PG_IAM_PASSWORD in THIS shell for scripts/run-iam-local.ps1.
    rotate  Alias for -Action init -Force, for when the credential must be replaced.

.EXAMPLE
    .\scripts\iam-db-credential.ps1 -Action status
    .\scripts\iam-db-credential.ps1 -Action init
    . .\scripts\iam-db-credential.ps1 -Action load

.NOTES
    -Action load must be DOT-SOURCED to affect the calling shell, though run-iam-local.ps1 invokes
    it in-process and therefore does not need the operator to remember.
#>
[CmdletBinding()]
param(
    [ValidateSet('status', 'init', 'load', 'rotate', 'apply-role')]
    [string]$Action = 'status',

    [switch]$Force,

    # Only used by -Action apply-role. The privileged identity that may create roles; supplied by
    # the operator, never stored here.
    [string]$PostgresContainer = 'orqentra-postgres',
    [string]$OwnerUser = 'orqentra_dev',
    [string]$Database = 'orqentra'
)

$StorePath = Join-Path $env:USERPROFILE '.orqentra-pg-iam.xml'
$EnvVarName = 'ORQENTRA_PG_IAM_PASSWORD'

function Stop-CredentialTool {
    param([string]$Message)
    Write-Host ''
    Write-Host "ERROR: $Message" -ForegroundColor Red
    Write-Host ''
    exit 1
}

<#
    Generates a strong password from a CSPRNG.

    Deliberately excludes characters that break either a libpq connection string or a psql
    single-quoted literal — a credential that cannot be typed into the tools that must consume it
    gets replaced by a weaker one in practice.
#>
function New-StrongPassword {
    $alphabet = 'abcdefghijkmnopqrstuvwxyzABCDEFGHJKLMNPQRSTUVWXYZ23456789-_.~'
    $bytes = [byte[]]::new(48)
    $rng = [System.Security.Cryptography.RandomNumberGenerator]::Create()
    try { $rng.GetBytes($bytes) } finally { $rng.Dispose() }

    $chars = foreach ($b in $bytes) { $alphabet[$b % $alphabet.Length] }
    return -join $chars
}

function Read-StoredPassword {
    if (-not (Test-Path $StorePath)) {
        Stop-CredentialTool "No orqentra_iam database credential found at $StorePath. Create one with: .\scripts\iam-db-credential.ps1 -Action init"
    }
    try {
        $stored = Import-Clixml -Path $StorePath
        $bstr = [Runtime.InteropServices.Marshal]::SecureStringToBSTR($stored.Password)
        try   { return [Runtime.InteropServices.Marshal]::PtrToStringAuto($bstr) }
        finally { [Runtime.InteropServices.Marshal]::ZeroFreeBSTR($bstr) }
    }
    catch {
        Stop-CredentialTool "Could not decrypt $StorePath with this Windows account. DPAPI material is user- and machine-scoped; regenerate with -Action init -Force if this profile changed."
    }
}

switch ($Action) {

    'status' {
        Write-Host ''
        Write-Host 'orqentra_iam database credential' -ForegroundColor Cyan
        Write-Host "  store path : $StorePath"
        if (Test-Path $StorePath) {
            $info = Get-Item $StorePath
            Write-Host "  present    : yes (created $($info.CreationTime.ToString('yyyy-MM-dd HH:mm')))"
            # Decrypt only to prove this account still can, then discard. The value is never shown.
            $null = Read-StoredPassword
            Write-Host '  decryptable: yes (value not displayed)'
        } else {
            Write-Host '  present    : no'
            Write-Host ''
            Write-Host 'Create it with: .\scripts\iam-db-credential.ps1 -Action init'
        }
        Write-Host ''
    }

    { $_ -in 'init', 'rotate' } {
        $overwrite = $Force -or ($Action -eq 'rotate')
        if ((Test-Path $StorePath) -and -not $overwrite) {
            Stop-CredentialTool "A credential already exists at $StorePath. Refusing to overwrite it: doing so would orphan the password currently set on the PostgreSQL role. Use -Action rotate (or -Force) if replacement is intended."
        }

        $password = New-StrongPassword
        $secure = ConvertTo-SecureString -String $password -AsPlainText -Force

        # Export-Clixml encrypts the SecureString with DPAPI CurrentUser on write.
        [pscustomobject]@{
            Role     = 'orqentra_iam'
            Password = $secure
            Created  = (Get-Date).ToString('o')
        } | Export-Clixml -Path $StorePath -Force

        Write-Host ''
        Write-Host "Stored a new orqentra_iam credential (DPAPI CurrentUser) at $StorePath" -ForegroundColor Green
        Write-Host '  the password was NOT displayed and is not recoverable from this output'
        Write-Host ''
        Write-Host 'Set it on the PostgreSQL role from an operator shell. This command reads the' -ForegroundColor Yellow
        Write-Host 'credential back out of the store and pipes it straight into psql, so the value' -ForegroundColor Yellow
        Write-Host 'never appears on a command line, in your shell history, or on screen:' -ForegroundColor Yellow
        Write-Host ''
        Write-Host '    .\scripts\iam-db-credential.ps1 -Action apply-role' -ForegroundColor Cyan
        Write-Host ''

        # Zero the plaintext copy promptly. PowerShell strings are immutable and garbage
        # collected, so this is best-effort rather than a guarantee; the meaningful control is
        # that the value was never written anywhere unencrypted.
        $password = $null
        [System.GC]::Collect()
    }

    'apply-role' {
        # Creates orqentra_iam if absent and sets its password from the DPAPI store.
        #
        # The statement is piped to psql on STDIN rather than passed with -c, so the password
        # never appears in a command line, in `ps`/Task Manager, or in shell history. The
        # privileged owner password comes from the operator's environment (PGPASSWORD), exactly
        # as every other operator step in this repository expects.
        $password = Read-StoredPassword

        if ([string]::IsNullOrWhiteSpace($env:PGPASSWORD)) {
            Stop-CredentialTool "PGPASSWORD is not set for the privileged owner '$OwnerUser'. Set it for this shell only, then re-run. This script never stores or guesses the owner credential."
        }

        # Role attributes are asserted every time, so re-running repairs drift rather than
        # assuming the role was created correctly once. Deliberately NOSUPERUSER/NOBYPASSRLS:
        # the entire purpose of this identity is to be subject to Row-Level Security.
        $sql = @"
DO `$`$
BEGIN
    IF NOT EXISTS (SELECT 1 FROM pg_roles WHERE rolname = 'orqentra_iam') THEN
        CREATE ROLE orqentra_iam LOGIN;
    END IF;
END
`$`$;
ALTER ROLE orqentra_iam LOGIN NOSUPERUSER NOBYPASSRLS NOCREATEDB NOCREATEROLE NOINHERIT;
ALTER ROLE orqentra_iam PASSWORD '$password';
"@
        $password = $null

        $dockerArgs = @('exec', '-e', "PGPASSWORD=$env:PGPASSWORD", '-i', $PostgresContainer,
                        'psql', '-U', $OwnerUser, '-d', $Database, '-v', 'ON_ERROR_STOP=1', '-f', '-')
        $result = $sql | & docker @dockerArgs 2>&1 | Out-String
        $sql = $null
        [System.GC]::Collect()

        # Echo only the non-secret command results. ALTER ROLE ... PASSWORD produces no output
        # containing the value, but the whole block is filtered rather than trusted.
        if ($result -match 'ERROR') {
            Write-Host ''
            Write-Host 'ERROR while applying the role:' -ForegroundColor Red
            ($result -split "`n" | Where-Object { $_ -match 'ERROR' }) | ForEach-Object { Write-Host "  $_" }
            exit 1
        }

        Write-Host 'orqentra_iam role created/updated with the stored credential (value not displayed).' -ForegroundColor Green
        Write-Host '  LOGIN NOSUPERUSER NOBYPASSRLS NOCREATEDB NOCREATEROLE'
        Write-Host ''
        Write-Host 'Next, apply the privilege matrix:'
        Write-Host '    docker exec -i orqentra-postgres psql -U orqentra_dev -d orqentra -v ON_ERROR_STOP=1 -f - < infra/docker/postgres/operator/orqentra_iam_grants.sql'
    }

    'load' {
        $password = Read-StoredPassword

        # Process scope ONLY. Never [Environment]::SetEnvironmentVariable(..., 'User'/'Machine'):
        # that would write the password to the registry in plaintext, where it outlives the shell
        # and is readable by every process running as this account.
        Set-Item -Path "Env:$EnvVarName" -Value $password

        Write-Host "orqentra_iam database credential loaded into THIS process (value not displayed)."
        Write-Host '  PostgreSQL runtime role: orqentra_iam'
        $password = $null
    }
}
