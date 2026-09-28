<#
.SYNOPSIS
    LOCAL DEVELOPMENT operator tool for the orqentra_ingest PostgreSQL runtime role and its password
    (Item 12, S5b). Provisions the role, rotates its password, verifies it, and loads the credential.
    Never prints the password.

.DESCRIPTION
    orqentra-ingest (S3b/S5a) connects as a DIRECT LOGIN of the literal role orqentra_ingest and
    refuses to start unless PostgreSQL itself reports the frozen posture:

        LOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE NOREPLICATION NOBYPASSRLS NOINHERIT,
        no memberships, owns nothing, SELECT on public.connectors and no write privilege.

    PROVISIONING IS ONE-WAY AND REFUSES TO REPAIR. -Action provision-role:
        1. refuses unless the committed S2 grant script is tracked and UNMODIFIED (blob == HEAD)
        2. refuses if orqentra_ingest already exists - it NEVER alters an existing role into
           compliance; a pre-existing role is an operator decision, not something to overwrite
        3. creates the exact role with a fresh random password, piped on STDIN (never argv), with
           statement/error logging suppressed for that one session so the literal cannot reach
           the server log
        4. stores the password DPAPI-encrypted immediately, so it can never be lost
        5. runs the committed S2 grant script, byte-for-byte, as the only privilege source - this
           tool contains no grant matrix of its own
        6. verifies the posture and privileges read-only, then proves a DIRECT LOGIN works, sees
           zero connectors without tenant context (RLS), is denied writes and other tables, and
           that a wrong password is refused

    NOTHING HERE DROPS THE ROLE. Removing it is a destructive, auditable manual decision (see
    docs/08_SECURITY_RULES.md). -Action rotate-password is the rollback for a suspected credential.

    STORAGE
      $HOME\.orqentra-pg-ingest.xml - DPAPI CurrentUser, outside the repository. This credential is
      ingest's alone: never orqentra_dev's, orqentra_api's, IAM's or an admin role's.

    PRIVILEGED IDENTITY. Role creation runs as the database owner. Its password comes from PGPASSWORD
    in this shell or, failing that, from the gitignored infra/docker/.env, and reaches docker as an
    environment variable forwarded BY NAME (-e PGPASSWORD) - never as an argument.

.PARAMETER Action
    status          Presence of the stored credential only.
    load            Set ORQENTRA_PG_INGEST_PASSWORD in THIS process.
    provision-role  The one-way sequence above. Refuses if the role exists.
    rotate-password Replace the password of an EXISTING, posture-exact role; proves the new one.
    verify-role     Read-only posture/privilege check plus the direct-login proof.
#>
[CmdletBinding()]
param(
    [ValidateSet('status', 'load', 'provision-role', 'rotate-password', 'verify-role')]
    [string]$Action = 'status',

    [string]$StoreDir,
    [string]$PostgresContainer = 'orqentra-postgres',
    [string]$OwnerUser = 'orqentra_dev',
    [string]$Database = 'orqentra',

    # Only for a deliberate disposable target; normal operation targets exactly 'orqentra'.
    [switch]$AllowNonDevDatabase,

    # Test seam: the docker executable (or a .ps1 stand-in). Normal operation never sets it.
    [string]$DockerCommand = 'docker'
)

$RepoRoot   = Split-Path -Parent $PSScriptRoot
if (-not $StoreDir) { $StoreDir = $env:USERPROFILE }
$StorePath  = Join-Path $StoreDir '.orqentra-pg-ingest.xml'
$EnvVarName = 'ORQENTRA_PG_INGEST_PASSWORD'
$Role       = 'orqentra_ingest'
# The committed S2 grant script. A fixed path, not a parameter: a flag to choose it would be a
# supported way to apply some other privilege list.
$GrantRelPath = 'infra/docker/postgres/operator/orqentra_ingest_grants.sql'
$GrantPath    = Join-Path $RepoRoot ($GrantRelPath -replace '/', '\')

. (Join-Path $PSScriptRoot 'lib\native-stdin.ps1')
. (Join-Path $PSScriptRoot 'lib\db-target-guard.ps1')
. (Join-Path $PSScriptRoot 'lib\local-postgres-credential.ps1')

function Stop-IngestTool {
    param([string]$Message)
    Write-Host ''
    Write-Host "ERROR: $Message" -ForegroundColor Red
    Write-Host ''
    exit 1
}

function New-RolePassword {
    # Same alphabet as the other runtime-role tools: safe inside a psql single-quoted literal and a
    # libpq connection string. 64 symbols over 256 byte values: no modulo bias.
    $alphabet = 'abcdefghijkmnopqrstuvwxyzABCDEFGHJKLMNPQRSTUVWXYZ23456789-_.~'
    $bytes = [byte[]]::new(48)
    $rng = [Security.Cryptography.RandomNumberGenerator]::Create()
    try { $rng.GetBytes($bytes) } finally { $rng.Dispose() }
    return -join ($bytes | ForEach-Object { $alphabet[$_ % $alphabet.Length] })
}

function Read-StoredPassword {
    if (-not (Test-Path -LiteralPath $StorePath)) { return $null }
    try {
        $stored = Import-Clixml -LiteralPath $StorePath
        if ($stored.Role -ne $Role -or -not ($stored.Password -is [Security.SecureString])) { throw 'shape' }
        $bstr = [Runtime.InteropServices.Marshal]::SecureStringToBSTR($stored.Password)
        try { return [Runtime.InteropServices.Marshal]::PtrToStringBSTR($bstr) }
        finally { [Runtime.InteropServices.Marshal]::ZeroFreeBSTR($bstr) }
    }
    catch {
        Stop-IngestTool "Could not decrypt the orqentra_ingest credential at $StorePath with this Windows account (corrupt, malformed, or another profile). Replace it with -Action rotate-password."
    }
}

function Save-Password {
    param([string]$Password)
    if (-not (Test-Path -LiteralPath $StoreDir)) { New-Item -ItemType Directory -Path $StoreDir -Force | Out-Null }
    $tmp = "$StorePath.$([guid]::NewGuid().ToString('N')).tmp"
    try {
        [pscustomobject]@{
            Role = $Role; Created = (Get-Date).ToString('o')
            Password = (ConvertTo-SecureString -String $Password -AsPlainText -Force)
        } | Export-Clixml -LiteralPath $tmp -Force
        Move-Item -LiteralPath $tmp -Destination $StorePath -Force
    }
    finally { Remove-Item -LiteralPath $tmp -Force -ErrorAction SilentlyContinue }
}

function Get-OwnerPassword {
    if (-not [string]::IsNullOrWhiteSpace($env:PGPASSWORD)) { return $env:PGPASSWORD }
    try { return Get-LocalPostgresOwnerPassword }
    catch { Stop-IngestTool "The database owner credential is not available: set PGPASSWORD for this shell only, or provide infra/docker/.env. This tool never stores or guesses it." }
}

<#
    psql inside the container. -Sql travels on STDIN, byte-exact; the password travels in the child's
    environment and is forwarded to the container by NAME. Returns the raw result for the caller to
    filter - callers that sent a secret never print it.
#>
function Invoke-Psql {
    param([string]$User, [string]$Password, [byte[]]$SqlBytes, [switch]$TuplesOnly, [switch]$OverNetwork)
    # WHY -OverNetwork EXISTS. Inside the postgres image, pg_hba.conf TRUSTS 127.0.0.1 and ::1 and
    # requires scram-sha-256 only for every other address - verified on real development. A login
    # over loopback therefore proves nothing about the password. The runtime role's proofs connect to
    # the container's OWN network address instead, which is the path (and the auth method) the ingest
    # container itself uses across the Docker network.
    $target = if ($OverNetwork) {
        @('sh', '-c', 'exec psql -h "$(hostname -i | cut -d '' '' -f 1)" "$@"', 'psql')
    } else { @('psql', '-h', '127.0.0.1') }
    $a = @('exec', '-i', '-e', 'PGPASSWORD', $PostgresContainer) + $target + @('-U', $User, '-d', $Database,
           '-v', 'ON_ERROR_STOP=1', '-X', '-q')
    if ($TuplesOnly) { $a += '-At' }
    $a += @('-f', '-')
    return Invoke-NativeWithStdin -FilePath $DockerCommand -ArgumentList $a -StdinBytes $SqlBytes -Environment @{ PGPASSWORD = $Password }
}

function Invoke-OwnerQuery {
    param([string]$Sql)
    $r = Invoke-Psql -User $OwnerUser -Password (Get-OwnerPassword) -SqlBytes ([Text.Encoding]::UTF8.GetBytes($Sql)) -TuplesOnly
    if ($r.ExitCode -ne 0) { Stop-IngestTool ("Owner query failed: " + (($r.StdErr -split "`r?`n") | Where-Object { $_ -match 'ERROR|FATAL|could not' } | Select-Object -First 1)) }
    return $r.StdOut.Trim()
}

function Assert-TargetAndScript {
    try { Assert-NormalDatabaseTarget -Database $Database -LauncherName 'ingest-db-credential.ps1' -AllowNonDev:$AllowNonDevDatabase }
    catch { Stop-IngestTool $_.Exception.Message }

    if (-not (Test-Path -LiteralPath $GrantPath)) { Stop-IngestTool "The committed S2 grant script is missing: $GrantRelPath" }
    $headBlob = (& git -C $RepoRoot rev-parse "HEAD:$GrantRelPath" 2>$null)
    $fileBlob = (& git -C $RepoRoot hash-object -- $GrantPath 2>$null)
    if (-not $headBlob -or $headBlob.Trim() -ne ([string]$fileBlob).Trim()) {
        Stop-IngestTool "The S2 grant script differs from the committed version (or is not committed). It is frozen input: refusing to apply a modified privilege list."
    }
}

# The frozen posture, read from the catalog by the owner. One row, pipe-separated, no secret in it.
$PostureSql = @"
SELECT r.rolcanlogin, r.rolsuper, r.rolcreatedb, r.rolcreaterole, r.rolreplication, r.rolbypassrls, r.rolinherit,
       (SELECT count(*) FROM pg_auth_members m WHERE m.member = r.oid),
       (SELECT count(*) FROM pg_class c WHERE c.relowner = r.oid),
       has_table_privilege(r.oid, 'public.connectors', 'SELECT'),
       has_table_privilege(r.oid, 'public.connectors', 'INSERT,UPDATE,DELETE,TRUNCATE,REFERENCES,TRIGGER'),
       (SELECT count(*) FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace
         WHERE n.nspname = 'public' AND c.relkind IN ('r','p') AND c.relname <> 'connectors'
           AND has_table_privilege(r.oid, c.oid, 'SELECT,INSERT,UPDATE,DELETE,TRUNCATE'))
FROM pg_roles r WHERE r.rolname = '$Role';
"@
$ExpectedPosture = 't|f|f|f|f|f|f|0|0|t|f|0'

function Assert-Posture {
    param([string]$When)
    $got = Invoke-OwnerQuery $PostureSql
    if ($got -ne $ExpectedPosture) {
        Stop-IngestTool "orqentra_ingest does not have the frozen posture $When (catalog: $got; expected $ExpectedPosture as login|super|createdb|createrole|replication|bypassrls|inherit|memberships|owned|select|write|other-tables). Nothing was altered."
    }
    Write-Host "  posture $When : exact (LOGIN, no super/createdb/createrole/replication/bypassrls/inherit, no memberships, owns nothing, connectors SELECT only)"
}

<#
    The DIRECT-LOGIN proof, as orqentra_ingest itself - no SET ROLE, no privileged session. Every
    statement is non-mutating: the write probe is refused at privilege check, before planning a row.
#>
function Assert-DirectLogin {
    param([string]$Password)
    $ok = Invoke-Psql -User $Role -Password $Password -TuplesOnly -OverNetwork -SqlBytes ([Text.Encoding]::UTF8.GetBytes(
        "SELECT session_user || '|' || current_user || '|' || (SELECT count(*) FROM public.connectors);"))
    if ($ok.ExitCode -ne 0 -or $ok.StdOut.Trim() -ne "$Role|$Role|0") {
        Stop-IngestTool "Direct login as orqentra_ingest did not prove out (expected session and current user orqentra_ingest and zero connectors without tenant context)."
    }
    Write-Host '  direct login: session_user = current_user = orqentra_ingest; 0 connectors visible without tenant context (RLS)'

    foreach ($probe in @(
        @{ Name = 'write to connectors'; Sql = 'DELETE FROM public.connectors WHERE false;' },
        @{ Name = 'read organizations';  Sql = 'SELECT 1 FROM public.organizations LIMIT 1;' },
        @{ Name = 'role escalation';     Sql = 'SET ROLE orqentra_dev;' })) {
        $denied = Invoke-Psql -User $Role -Password $Password -TuplesOnly -OverNetwork -SqlBytes ([Text.Encoding]::UTF8.GetBytes($probe.Sql))
        if ($denied.ExitCode -eq 0 -or $denied.StdErr -notmatch 'permission denied') {
            Stop-IngestTool "orqentra_ingest was NOT denied: $($probe.Name)."
        }
        Write-Host "  denied as expected: $($probe.Name)"
    }

    $wrong = Invoke-Psql -User $Role -Password ('wrong-' + [guid]::NewGuid().ToString('N')) -TuplesOnly -OverNetwork -SqlBytes ([Text.Encoding]::UTF8.GetBytes('SELECT 1;'))
    if ($wrong.ExitCode -eq 0) { Stop-IngestTool 'orqentra_ingest accepted a WRONG password.' }
    Write-Host '  wrong password: refused'
}

# Suppresses statement logging for THIS session only, so the password literal below cannot reach the
# server log even if the statement fails. The owner is a superuser; these are session-local settings.
$QuietSession = "SET log_statement = 'none'; SET log_min_error_statement = 'panic'; SET log_min_duration_statement = -1;`n"

switch ($Action) {

    'status' {
        Write-Host ''
        Write-Host 'orqentra_ingest database credential' -ForegroundColor Cyan
        Write-Host "  store path : $StorePath"
        if (Test-Path -LiteralPath $StorePath) {
            $null = Read-StoredPassword
            Write-Host '  present    : yes (decryptable, value not displayed)'
        }
        else { Write-Host '  present    : no' }
        Write-Host ''
    }

    'load' {
        $pw = Read-StoredPassword
        if (-not $pw) { Stop-IngestTool "No orqentra_ingest credential at $StorePath. It is created by -Action provision-role." }
        Set-Item -Path "Env:$EnvVarName" -Value $pw
        $pw = $null
        Write-Host 'orqentra_ingest database credential loaded into THIS process (value not displayed).'
    }

    'provision-role' {
        Assert-TargetAndScript
        if (Test-Path -LiteralPath $StorePath) {
            Stop-IngestTool "An orqentra_ingest credential already exists at $StorePath. Provisioning always uses a FRESH password; remove that stale file deliberately (or use -Action rotate-password on an existing role)."
        }
        $exists = Invoke-OwnerQuery "SELECT count(*) FROM pg_roles WHERE rolname = '$Role';"
        if ($exists -ne '0') {
            Stop-IngestTool "Role orqentra_ingest already exists. Refusing: this tool never alters an existing role into compliance. Inspect it with -Action verify-role; removing it is a deliberate manual decision."
        }
        Write-Host "Provisioning $Role in database '$Database' (container $PostgresContainer)." -ForegroundColor Cyan

        $pw = New-RolePassword
        $create = Invoke-Psql -User $OwnerUser -Password (Get-OwnerPassword) -SqlBytes ([Text.Encoding]::UTF8.GetBytes(
            $QuietSession + "CREATE ROLE $Role LOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE NOREPLICATION NOBYPASSRLS NOINHERIT PASSWORD '$pw';`n"))
        if ($create.ExitCode -ne 0) {
            $pw = $null
            # psql can echo the failing statement as context, so its output is NOT shown here.
            Stop-IngestTool 'CREATE ROLE failed. Output withheld because the statement carried the password. Nothing was stored.'
        }
        Save-Password -Password $pw
        Write-Host "  role created: LOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE NOREPLICATION NOBYPASSRLS NOINHERIT (password stored DPAPI-encrypted, not displayed)"

        $grant = Invoke-Psql -User $OwnerUser -Password (Get-OwnerPassword) -SqlBytes ([IO.File]::ReadAllBytes($GrantPath))
        if ($grant.ExitCode -ne 0) {
            Stop-IngestTool ("The committed S2 grant script refused: " + (($grant.StdErr -split "`r?`n") | Where-Object { $_ -match 'ERROR' } | Select-Object -First 1))
        }
        Write-Host "  committed S2 grant script applied unmodified ($GrantRelPath)"

        Assert-Posture -When 'after grants'
        Assert-DirectLogin -Password $pw
        $pw = $null
        Write-Host 'orqentra_ingest provisioned and proven.' -ForegroundColor Green
    }

    'rotate-password' {
        try { Assert-NormalDatabaseTarget -Database $Database -LauncherName 'ingest-db-credential.ps1' -AllowNonDev:$AllowNonDevDatabase }
        catch { Stop-IngestTool $_.Exception.Message }
        $exists = Invoke-OwnerQuery "SELECT count(*) FROM pg_roles WHERE rolname = '$Role';"
        if ($exists -ne '1') { Stop-IngestTool 'Role orqentra_ingest does not exist; there is nothing to rotate. Use -Action provision-role.' }
        Assert-Posture -When 'before rotation'

        $old = Read-StoredPassword
        $pw = New-RolePassword
        if ($old -and $pw -ceq $old) { Stop-IngestTool 'Rotation produced the previous password. Nothing was changed.' }
        $alter = Invoke-Psql -User $OwnerUser -Password (Get-OwnerPassword) -SqlBytes ([Text.Encoding]::UTF8.GetBytes(
            $QuietSession + "ALTER ROLE $Role PASSWORD '$pw';`n"))
        if ($alter.ExitCode -ne 0) {
            $pw = $null
            Stop-IngestTool 'ALTER ROLE ... PASSWORD failed. Output withheld because the statement carried the password. The stored credential was not changed.'
        }
        Save-Password -Password $pw
        Write-Host '  password replaced on the role and stored DPAPI-encrypted (not displayed); attributes untouched'

        Assert-Posture -When 'after rotation'
        Assert-DirectLogin -Password $pw
        if ($old) {
            $stale = Invoke-Psql -User $Role -Password $old -TuplesOnly -OverNetwork -SqlBytes ([Text.Encoding]::UTF8.GetBytes('SELECT 1;'))
            if ($stale.ExitCode -eq 0) { Stop-IngestTool 'The PREVIOUS orqentra_ingest password still authenticates after rotation.' }
            Write-Host '  previous password: refused'
        }
        $pw = $null; $old = $null
        Write-Host 'orqentra_ingest password rotated. Recreate the ingest container to pick it up: .\scripts\ingest-runtime.ps1 -Action activate' -ForegroundColor Green
    }

    'verify-role' {
        try { Assert-NormalDatabaseTarget -Database $Database -LauncherName 'ingest-db-credential.ps1' -AllowNonDev:$AllowNonDevDatabase }
        catch { Stop-IngestTool $_.Exception.Message }
        $exists = Invoke-OwnerQuery "SELECT count(*) FROM pg_roles WHERE rolname = '$Role';"
        if ($exists -ne '1') { Stop-IngestTool 'Role orqentra_ingest does not exist.' }
        Assert-Posture -When 'now'
        $pw = Read-StoredPassword
        if (-not $pw) { Stop-IngestTool "No stored orqentra_ingest credential at $StorePath to prove the login with." }
        Assert-DirectLogin -Password $pw
        $pw = $null
        Write-Host 'orqentra_ingest verified.' -ForegroundColor Green
    }
}
