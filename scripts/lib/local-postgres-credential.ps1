<#
    Resolves the LOCAL DEVELOPMENT PostgreSQL owner credential for the disposable test harnesses.

    WHY THIS EXISTS
      Four harnesses used to carry this value as a literal in committed source, each labelled
      "local disposable container credential". That label was wrong. It is the password of the
      long-lived `orqentra-postgres` container's superuser role, the same value the running stack
      uses, and it was byte-identical across all four files and `infra/docker/.env`. A committed
      credential is a committed credential regardless of how local the thing it opens is.

    WHY IT IS NOT GENERATED PER RUN
      These harnesses do not create the container. They attach to one that already exists and
      authenticate as a role whose password they do not control, in order to dump and clone the
      real development database. A random per-run value cannot authenticate against it, so the
      credential must be READ from somewhere rather than invented. `infra/docker/.env` is the
      existing out-of-band store: it is gitignored, it is what docker compose itself consumes, and
      it is what `scripts/start-local-dev.ps1` already reads.

    HANDLING RULES FOR CALLERS
      - Never echo the returned value, and never interpolate it into a command line.
        `docker exec -e "PGPASSWORD=$pw"` puts the plaintext into the child process's argv, where
        any local process can read it via the process table. Use `-e PGPASSWORD` (NAME ONLY) and
        let Docker forward the value from this process's environment.
      - Flyway is the same trap: `-password=<value>` is argv. Use the FLYWAY_PASSWORD environment
        variable instead.
      - Clear the environment variable when finished (see Clear-LocalPostgresPassword).
#>

function Get-LocalPostgresOwnerPassword {
    [CmdletBinding()]
    param(
        # Defaults to infra/docker/.env relative to the repository root, derived from this file's
        # location so a harness can be invoked from any working directory.
        [string]$EnvFile
    )

    if (-not $EnvFile) {
        $repoRoot = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
        $EnvFile  = Join-Path $repoRoot 'infra\docker\.env'
    }

    if (-not (Test-Path $EnvFile)) {
        throw ("The local PostgreSQL credential file was not found at '$EnvFile'. " +
               "These harnesses read POSTGRES_PASSWORD from the gitignored docker env file; " +
               "they no longer carry a committed default, and will not invent one.")
    }

    $line = Select-String -Path $EnvFile -Pattern '^\s*POSTGRES_PASSWORD\s*=\s*(.+)$' |
            Select-Object -First 1
    if (-not $line) {
        throw "POSTGRES_PASSWORD is not set in '$EnvFile'."
    }

    $value = $line.Matches[0].Groups[1].Value.Trim().Trim('"').Trim("'")
    if ([string]::IsNullOrWhiteSpace($value)) {
        throw "POSTGRES_PASSWORD in '$EnvFile' is empty."
    }

    # Deliberately returned as plain text, not a SecureString: every consumer here is an external
    # process (docker, flyway) that needs the value in an environment variable, so a SecureString
    # would be unwrapped immediately and would only add the illusion of protection.
    return $value
}

<#
    Places the credential in THIS process's environment so `docker exec -e PGPASSWORD` and Flyway
    can inherit it without it ever appearing on a command line.
#>
function Set-LocalPostgresPassword {
    [CmdletBinding()]
    param([Parameter(Mandatory)][string]$Password)
    $env:PGPASSWORD     = $Password
    $env:FLYWAY_PASSWORD = $Password
}

function Clear-LocalPostgresPassword {
    [CmdletBinding()]
    param()
    $env:PGPASSWORD      = ''
    $env:FLYWAY_PASSWORD = ''
}
