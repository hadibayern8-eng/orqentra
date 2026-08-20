<#
.SYNOPSIS
    Shared database-target guard for the local launchers (run-iam-local.ps1, run-api-local.ps1).

.DESCRIPTION
    Stage D's real-development MFA cutover found nothing stopping a launcher from pointing at a
    disposable smoke/proof database by accident - the manual-smoke guard in the IAM test suite
    protects manual smoke NAMES, but the real development database is an ordinary name and the
    launchers had no opinion about their target at all.

    The rule this file enforces is deliberately an EXACT allowlist, not a smoke-name blocklist:
    normal local startup must target precisely 'orqentra'. A blocklist only ever knows the smoke
    names it was told about; an allowlist of the one name that is actually correct cannot be
    outrun by a new naming convention.

    Both launchers remain useful for deliberate disposable/test environments (that is how the
    MFA v1 smoke and rehearsal work in this repository was done), so the guard is not absolute:
    -AllowNonDevDatabase lets a caller explicitly opt out, one launch at a time. It is never
    supplied by scripts/start-local-dev.ps1, which only ever wants the real thing.
#>

<#
    Throws if $Database is not an acceptable local-development target.

    - Empty/whitespace and malformed identifiers are refused unconditionally: no override makes
      an empty database name a real decision, so this branch does not consult -AllowNonDev.
    - The exact name 'orqentra' always passes.
    - Anything else passes only when -AllowNonDev is supplied, and prints the target name (never
      any credential) so the operator can see what they authorised.
#>
function Assert-NormalDatabaseTarget {
    param(
        [Parameter(Mandatory)][AllowEmptyString()][string]$Database,
        [Parameter(Mandatory)][string]$LauncherName,
        [switch]$AllowNonDev
    )

    if ([string]::IsNullOrWhiteSpace($Database)) {
        throw "$LauncherName refuses to start: the target database name is empty. Check POSTGRES_DB in infra/docker/.env."
    }

    # PostgreSQL identifiers this repository creates are plain snake_case; anything outside that
    # shape is a configuration mistake, not a legitimate disposable database name, and is refused
    # even under -AllowNonDevDatabase.
    if ($Database -notmatch '^[A-Za-z0-9_]+$') {
        throw "$LauncherName refuses to start: '$Database' is not a well-formed database identifier."
    }

    if ($Database -eq 'orqentra') {
        return
    }

    if ($AllowNonDev) {
        Write-Host "  Target database: $Database  (-AllowNonDevDatabase supplied; caller assumes responsibility for this target)" -ForegroundColor Yellow
        return
    }

    throw @"
$LauncherName refuses to start against database '$Database'.

Normal local development targets exactly 'orqentra'. If this is a deliberate disposable,
smoke, or test environment, re-run with -AllowNonDevDatabase to override this check
explicitly:

    $LauncherName -AllowNonDevDatabase

scripts/start-local-dev.ps1 never supplies that switch - it always requires 'orqentra'.
"@
}
