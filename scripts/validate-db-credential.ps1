<#
.SYNOPSIS
    LOCAL DEVELOPMENT operator tool for the orqentra_validate PostgreSQL runtime role and its password
    (runtime event-type enforcement, E5). Provisions the role, rotates its password, verifies it, reports
    its state and loads the credential. Never prints the password.

.DESCRIPTION
    orqentra-validate (E3, generation-bound since H1c-F5) connects as a DIRECT LOGIN of the literal role
    orqentra_validate and refuses to start unless PostgreSQL itself reports the F5 posture:

        LOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE NOREPLICATION NOBYPASSRLS NOINHERIT, no memberships, owns
        nothing, CONNECT, USAGE (not CREATE) on public, SELECT on EXACTLY connectors(id, organization_id,
        source_system) and connector_event_type_declaration_generations(organization_id, connector_id,
        fence_generation, event_type_definitions) - V042 must exist - no table-level privilege, no write, no
        other relation or sequence, RLS enabled and forced on both tables. The old E1 grant of
        connectors.event_type_definitions (the current declaration) is POSTURE DRIFT since F5.

    This tool is the validate counterpart of scripts/ingest-db-credential.ps1 and follows the same rules.
    It is narrower: one PostgreSQL login, one DPAPI password - no service principal, no JWT material.

    PROVISIONING IS ONE-WAY AND REFUSES TO REPAIR. -Action provision-role:
        1. refuses unless the committed F5 grant script is tracked and UNMODIFIED (blob == HEAD)
        2. refuses if a stored credential (or a pending rotation artifact) already exists - never overwrites
        3. refuses if orqentra_validate already exists - it NEVER alters an existing role into compliance
        4. generates a fresh 48-character CSPRNG password and stores it DPAPI-encrypted FIRST, so the database
           can never hold a password nobody has (if that write fails, nothing in the database changes)
        5. creates the exact role with that password, piped on STDIN (never argv), with statement/error
           logging suppressed for that one session; if CREATE ROLE fails, the stored credential is REMOVED
        6. runs the committed F5 grant script, byte-for-byte, as the only privilege source - this tool contains
           no grant matrix of its own (the script itself refuses a database without V042)
        7. verifies the posture read-only, then proves a DIRECT LOGIN over the container's network address
           (scram-sha-256, never trusted loopback): session/current user, zero connectors and zero history rows
           without tenant context, denials (forbidden column, the current declaration, the current generation,
           SELECT * on either table, the history hash, writes to either table, other table, SET ROLE) and a
           wrong password

    ROTATION STAGES THE NEW SECRET BEFORE THE DATABASE CHANGES. -Action rotate-password:
        posture must be exact first; the new password is written to a PENDING DPAPI file, then ALTER ROLE ...
        PASSWORD, then the pending file atomically replaces the stored credential. A failed ALTER deletes the
        pending file (stored credential and database still agree). If promotion fails AFTER the ALTER, the
        pending file holds the live password: status reports it, and re-running rotate-password converges.
        The new password is proven; the PREVIOUS one must be refused.

    NOTHING HERE DROPS THE ROLE OR GRANTS ANYTHING OUTSIDE THE COMMITTED SCRIPT.

    STORAGE
      $HOME\.orqentra-pg-validate.xml - DPAPI CurrentUser, outside the repository. Validate's alone.

    PRIVILEGED IDENTITY. Role creation runs as the database owner. Its password comes from PGPASSWORD in this
    process or, failing that, from the gitignored infra/docker/.env, and reaches docker as an environment
    variable forwarded BY NAME (-e PGPASSWORD) - never as an argument.

.PARAMETER Action
    status          Stored-credential state (no database contact). With -IncludeDatabase also the role's
                    existence, posture and whether the stored password authenticates - values never shown.
    load            Set ORQENTRA_PG_VALIDATE_PASSWORD in THIS process.
    provision-role  The one-way sequence above. Refuses if the role or a stored credential exists.
    rotate-password Replace the password of an EXISTING, posture-exact role; proves the new one.
    verify-role     Read-only posture check plus the direct-login proof with the stored password.
#>
[CmdletBinding()]
param(
    [ValidateSet('status', 'load', 'provision-role', 'rotate-password', 'verify-role')]
    [string]$Action = 'status',

    [string]$StoreDir,
    [string]$PostgresContainer = 'orqentra-postgres',
    [string]$OwnerUser = 'orqentra_dev',
    [string]$Database = 'orqentra',
    [switch]$IncludeDatabase,

    # Only for a deliberate disposable target; normal operation targets exactly 'orqentra'.
    [switch]$AllowNonDevDatabase,

    # Test seam: the docker executable (or a .ps1 stand-in). Normal operation never sets it.
    [string]$DockerCommand = 'docker'
)

$RepoRoot    = Split-Path -Parent $PSScriptRoot
if (-not $StoreDir) { $StoreDir = $env:USERPROFILE }
$StorePath   = Join-Path $StoreDir '.orqentra-pg-validate.xml'
$PendingPath = "$StorePath.pending"
$EnvVarName  = 'ORQENTRA_PG_VALIDATE_PASSWORD'
# The runtime identity is a LITERAL, never a parameter: no operator input can make this tool create,
# rotate or verify any other role.
$Role        = 'orqentra_validate'
# The committed F5 grant script. A fixed path, not a parameter.
$GrantRelPath = 'infra/docker/postgres/operator/orqentra_validate_grants.sql'
$GrantPath    = Join-Path $RepoRoot ($GrantRelPath -replace '/', '\')

. (Join-Path $PSScriptRoot 'lib\native-stdin.ps1')
. (Join-Path $PSScriptRoot 'lib\db-target-guard.ps1')
. (Join-Path $PSScriptRoot 'lib\local-postgres-credential.ps1')

function Stop-ValidateTool {
    param([string]$Message)
    Write-Host ''
    Write-Host "ERROR: $Message" -ForegroundColor Red
    Write-Host ''
    exit 1
}

function New-RolePassword {
    # The runtime-role alphabet shared with the other tools: safe inside a psql single-quoted literal and a
    # libpq connection string. 64 symbols over 256 byte values: no modulo bias.
    $alphabet = 'abcdefghijkmnopqrstuvwxyzABCDEFGHJKLMNPQRSTUVWXYZ23456789-_.~'
    $bytes = [byte[]]::new(48)
    $rng = [Security.Cryptography.RandomNumberGenerator]::Create()
    try { $rng.GetBytes($bytes) } finally { $rng.Dispose() }
    return -join ($bytes | ForEach-Object { $alphabet[$_ % $alphabet.Length] })
}

# Returns the stored password, $null when absent, or STOPS (fail closed) when present but unreadable.
function Read-Credential {
    param([string]$Path)
    if (-not (Test-Path -LiteralPath $Path)) { return $null }
    try {
        $stored = Import-Clixml -LiteralPath $Path
        if ($stored.Role -ne $Role -or -not ($stored.Password -is [Security.SecureString])) { throw 'shape' }
        $bstr = [Runtime.InteropServices.Marshal]::SecureStringToBSTR($stored.Password)
        try { return [Runtime.InteropServices.Marshal]::PtrToStringBSTR($bstr) }
        finally { [Runtime.InteropServices.Marshal]::ZeroFreeBSTR($bstr) }
    }
    catch {
        Stop-ValidateTool "Could not decrypt the orqentra_validate credential at $Path with this Windows account (corrupt, malformed, written for another role, or another profile). It was not changed."
    }
}

# Writes atomically (temp file, then move). Throws on failure - callers decide what that means.
function Write-Credential {
    param([string]$Path, [string]$Password)
    if (-not (Test-Path -LiteralPath $StoreDir)) { New-Item -ItemType Directory -Path $StoreDir -Force | Out-Null }
    $tmp = "$Path.$([guid]::NewGuid().ToString('N')).tmp"
    try {
        [pscustomobject]@{
            Role = $Role; Created = (Get-Date).ToString('o')
            Password = (ConvertTo-SecureString -String $Password -AsPlainText -Force)
        } | Export-Clixml -LiteralPath $tmp -Force
        Move-Item -LiteralPath $tmp -Destination $Path -Force -ErrorAction Stop
    }
    finally { Remove-Item -LiteralPath $tmp -Force -ErrorAction SilentlyContinue }
}

function Get-OwnerPassword {
    if (-not [string]::IsNullOrWhiteSpace($env:PGPASSWORD)) { return $env:PGPASSWORD }
    try { return Get-LocalPostgresOwnerPassword }
    catch { Stop-ValidateTool "The database owner credential is not available: set PGPASSWORD for this process only, or provide infra/docker/.env. This tool never stores or guesses it." }
}

<#
    psql inside the container. SQL travels on STDIN, byte-exact; the password travels in the child's
    environment and is forwarded to the container by NAME.
#>
function Invoke-Psql {
    param([string]$User, [string]$Password, [byte[]]$SqlBytes, [switch]$TuplesOnly, [switch]$OverNetwork)
    # WHY -OverNetwork. Inside the postgres image, pg_hba.conf TRUSTS 127.0.0.1 and ::1 and requires
    # scram-sha-256 for every other address, so a loopback login proves nothing about a password. Every
    # runtime-role proof connects to the container's OWN network address - the path validate itself uses.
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
    if ($r.ExitCode -ne 0) { Stop-ValidateTool ("Owner query failed: " + (($r.StdErr -split "`r?`n") | Where-Object { $_ -match 'ERROR|FATAL|could not' } | Select-Object -First 1)) }
    return $r.StdOut.Trim()
}

function Assert-Target {
    try { Assert-NormalDatabaseTarget -Database $Database -LauncherName 'validate-db-credential.ps1' -AllowNonDev:$AllowNonDevDatabase }
    catch { Stop-ValidateTool $_.Exception.Message }
}

function Assert-GrantScriptCommitted {
    if (-not (Test-Path -LiteralPath $GrantPath)) { Stop-ValidateTool "The committed F5 grant script is missing: $GrantRelPath" }
    $headBlob = (& git -C $RepoRoot rev-parse "HEAD:$GrantRelPath" 2>$null)
    $fileBlob = (& git -C $RepoRoot hash-object -- $GrantPath 2>$null)
    if (-not $headBlob -or $headBlob.Trim() -ne ([string]$fileBlob).Trim()) {
        Stop-ValidateTool "The F5 grant script differs from the committed version (or is not committed). It is frozen input: refusing to apply a modified privilege list."
    }
}

<#
    The F5 posture, read from the catalog by the owner, for the literal role. The same properties the F5 grant
    script's own verification block asserts and orqentra-validate's startup check (CONTRACT_POSTURE_SQL)
    requires - this is not a weaker reading of it. One row, pipe-separated, no secret in it. The declaration
    history is resolved with to_regclass, so a database without V042 reports 'history absent' (f) instead of
    failing the query.
#>
$PostureSql = @"
SELECT r.rolcanlogin, r.rolsuper, r.rolcreatedb, r.rolcreaterole, r.rolreplication, r.rolbypassrls, r.rolinherit,
       (SELECT count(*) FROM pg_auth_members m WHERE m.member = r.oid),
       (SELECT count(*) FROM pg_class c WHERE c.relowner = r.oid)
         + (SELECT count(*) FROM pg_namespace n WHERE n.nspowner = r.oid)
         + (SELECT count(*) FROM pg_proc p WHERE p.proowner = r.oid)
         + (SELECT count(*) FROM pg_database d WHERE d.datdba = r.oid),
       has_database_privilege(r.oid, current_database(), 'CONNECT'),
       has_schema_privilege(r.oid, 'public', 'USAGE'),
       has_schema_privilege(r.oid, 'public', 'CREATE'),
       has_table_privilege(r.oid, 'public.connectors', 'SELECT,INSERT,UPDATE,DELETE,TRUNCATE,REFERENCES,TRIGGER'),
       (SELECT coalesce(string_agg(a.attname, ',' ORDER BY a.attname), '') FROM pg_attribute a
         WHERE a.attrelid = 'public.connectors'::regclass AND a.attnum > 0 AND NOT a.attisdropped
           AND has_column_privilege(r.oid, 'public.connectors', a.attname, 'SELECT')),
       (SELECT count(*) FROM pg_attribute a
         WHERE a.attrelid = 'public.connectors'::regclass AND a.attnum > 0 AND NOT a.attisdropped
           AND (has_column_privilege(r.oid, 'public.connectors', a.attname, 'INSERT')
                OR has_column_privilege(r.oid, 'public.connectors', a.attname, 'UPDATE')
                OR has_column_privilege(r.oid, 'public.connectors', a.attname, 'REFERENCES'))),
       h.oid IS NOT NULL,
       coalesce(has_table_privilege(r.oid, h.oid, 'SELECT,INSERT,UPDATE,DELETE,TRUNCATE,REFERENCES,TRIGGER'), false),
       (SELECT coalesce(string_agg(a.attname, ',' ORDER BY a.attname), '') FROM pg_attribute a
         WHERE a.attrelid = h.oid AND a.attnum > 0 AND NOT a.attisdropped
           AND has_column_privilege(r.oid, h.oid, a.attnum, 'SELECT')),
       (SELECT count(*) FROM pg_attribute a
         WHERE a.attrelid = h.oid AND a.attnum > 0 AND NOT a.attisdropped
           AND (has_column_privilege(r.oid, h.oid, a.attnum, 'INSERT')
                OR has_column_privilege(r.oid, h.oid, a.attnum, 'UPDATE')
                OR has_column_privilege(r.oid, h.oid, a.attnum, 'REFERENCES'))),
       (SELECT count(*) FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace
         WHERE n.nspname = 'public' AND c.relkind IN ('r', 'p', 'v', 'm', 'f')
           AND c.oid <> 'public.connectors'::regclass AND c.oid IS DISTINCT FROM h.oid
           AND (has_any_column_privilege(r.oid, c.oid, 'SELECT') OR has_any_column_privilege(r.oid, c.oid, 'INSERT')
                OR has_any_column_privilege(r.oid, c.oid, 'UPDATE') OR has_any_column_privilege(r.oid, c.oid, 'REFERENCES')
                OR has_table_privilege(r.oid, c.oid, 'DELETE') OR has_table_privilege(r.oid, c.oid, 'TRUNCATE')
                OR has_table_privilege(r.oid, c.oid, 'TRIGGER'))),
       (SELECT count(*) FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace
         WHERE n.nspname = 'public' AND c.relkind = 'S'
           AND (has_sequence_privilege(r.oid, c.oid, 'USAGE') OR has_sequence_privilege(r.oid, c.oid, 'SELECT')
                OR has_sequence_privilege(r.oid, c.oid, 'UPDATE'))),
       (SELECT relrowsecurity AND relforcerowsecurity FROM pg_class WHERE oid = 'public.connectors'::regclass),
       coalesce((SELECT relrowsecurity AND relforcerowsecurity FROM pg_class WHERE oid = h.oid), false)
FROM pg_roles r, (SELECT to_regclass('public.connector_event_type_declaration_generations') AS oid) h
WHERE r.rolname = '$Role';
"@
$ExpectedPosture = 't|f|f|f|f|f|f|0|0|t|t|f|f|id,organization_id,source_system|0|t|f|connector_id,event_type_definitions,fence_generation,organization_id|0|0|0|t|t'
$PostureFields = 'login|super|createdb|createrole|replication|bypassrls|inherit|memberships|owned|connect|usage|create|table-privilege|readable-columns|column-writes|history-present|history-table-privilege|history-readable-columns|history-column-writes|other-relations|sequences|rls-forced|history-rls-forced'

function Test-Posture { return ((Invoke-OwnerQuery $PostureSql) -eq $ExpectedPosture) }

function Assert-Posture {
    param([string]$When)
    $got = Invoke-OwnerQuery $PostureSql
    if ($got -ne $ExpectedPosture) {
        Stop-ValidateTool "orqentra_validate does not have the F5 posture $When (catalog: $got; expected $ExpectedPosture as $PostureFields). Nothing was altered."
    }
    Write-Host "  posture $When : exact F5 (LOGIN, no super/createdb/createrole/replication/bypassrls/inherit, no memberships, owns nothing, CONNECT, USAGE not CREATE, exactly 3 connectors columns + 4 declaration history columns (V042), no write / other relation / sequence, RLS forced on both)"
}

function Test-Login {
    param([string]$Password)
    $r = Invoke-Psql -User $Role -Password $Password -TuplesOnly -OverNetwork -SqlBytes ([Text.Encoding]::UTF8.GetBytes('SELECT 1;'))
    return ($r.ExitCode -eq 0)
}

<#
    The DIRECT-LOGIN proof, as orqentra_validate itself - no SET ROLE, no privileged session. Every probe is
    non-mutating: each refused statement fails at privilege check before touching a row.
#>
function Assert-DirectLogin {
    param([string]$Password)
    $ok = Invoke-Psql -User $Role -Password $Password -TuplesOnly -OverNetwork -SqlBytes ([Text.Encoding]::UTF8.GetBytes(
        "SELECT session_user || '|' || current_user || '|' || (SELECT count(id) FROM public.connectors) || '|' || (SELECT count(fence_generation) FROM public.connector_event_type_declaration_generations);"))
    if ($ok.ExitCode -ne 0 -or $ok.StdOut.Trim() -ne "$Role|$Role|0|0") {
        Stop-ValidateTool "Direct login as orqentra_validate did not prove out (expected session and current user orqentra_validate, and zero connectors and zero declaration history rows without tenant context)."
    }
    Write-Host '  direct login (scram, container network address): session_user = current_user = orqentra_validate; 0 connectors and 0 declaration history rows visible without tenant context (RLS)'

    foreach ($probe in @(
        @{ Name = 'forbidden column credential_ref'; Sql = 'SELECT credential_ref FROM public.connectors LIMIT 0;' },
        @{ Name = 'current declaration column';     Sql = 'SELECT event_type_definitions FROM public.connectors LIMIT 0;' },
        @{ Name = 'current fence generation';       Sql = 'SELECT event_type_fence_generation FROM public.connectors LIMIT 0;' },
        @{ Name = 'SELECT * on connectors';         Sql = 'SELECT * FROM public.connectors LIMIT 0;' },
        @{ Name = 'SELECT * on declaration history'; Sql = 'SELECT * FROM public.connector_event_type_declaration_generations LIMIT 0;' },
        @{ Name = 'declaration history hash';       Sql = 'SELECT declaration_sha256 FROM public.connector_event_type_declaration_generations LIMIT 0;' },
        @{ Name = 'write to connectors';            Sql = 'DELETE FROM public.connectors WHERE false;' },
        @{ Name = 'write to declaration history';   Sql = 'DELETE FROM public.connector_event_type_declaration_generations WHERE false;' },
        @{ Name = 'read organizations';             Sql = 'SELECT 1 FROM public.organizations LIMIT 1;' },
        @{ Name = 'role escalation';                Sql = 'SET ROLE orqentra_dev;' })) {
        $denied = Invoke-Psql -User $Role -Password $Password -TuplesOnly -OverNetwork -SqlBytes ([Text.Encoding]::UTF8.GetBytes($probe.Sql))
        if ($denied.ExitCode -eq 0 -or $denied.StdErr -notmatch 'permission denied') {
            Stop-ValidateTool "orqentra_validate was NOT denied: $($probe.Name)."
        }
        Write-Host "  denied as expected: $($probe.Name)"
    }

    if (Test-Login ('wrong-' + [guid]::NewGuid().ToString('N'))) { Stop-ValidateTool 'orqentra_validate accepted a WRONG password.' }
    Write-Host '  wrong password: refused'
}

# Suppresses statement logging for THIS session only, so the password literal cannot reach the server log
# even if the statement fails. The owner is a superuser; these are session-local settings.
$QuietSession = "SET log_statement = 'none'; SET log_min_error_statement = 'panic'; SET log_min_duration_statement = -1;`n"

switch ($Action) {

    'status' {
        Write-Host ''
        Write-Host 'orqentra_validate database credential' -ForegroundColor Cyan
        Write-Host "  role             : $Role (literal)"
        Write-Host "  store path       : $StorePath"
        $stored = Read-Credential $StorePath
        Write-Host "  stored           : $(if ($stored) { 'present (decryptable, value not displayed)' } else { 'absent' })"
        $pending = Test-Path -LiteralPath $PendingPath
        Write-Host "  pending rotation : $(if ($pending) { 'PRESENT - a rotation did not finish; re-run -Action rotate-password' } else { 'none' })"
        if ($IncludeDatabase) {
            Assert-Target
            $exists = (Invoke-OwnerQuery "SELECT count(*) FROM pg_roles WHERE rolname = '$Role';") -eq '1'
            Write-Host "  database role    : $(if ($exists) { 'present' } else { 'absent' })"
            $state = if (-not $exists -and -not $stored) { 'absent (nothing provisioned)' }
                     elseif (-not $exists) { 'MISMATCH - a stored credential exists but the role does not' }
                     elseif (-not $stored) { 'MISMATCH - the role exists but no credential is stored (recover with rotate-password)' }
                     elseif (-not (Test-Posture)) { 'POSTURE DRIFT - the role is not the F5 posture (an old E1 grant, a missing V042 history, or widening)' }
                     elseif (-not (Test-Login $stored)) { 'MISMATCH - the stored password does not authenticate (recover with rotate-password)' }
                     else { 'consistent (role exact, stored password authenticates over scram)' }
            Write-Host "  state            : $state"
        }
        $stored = $null
        Write-Host ''
    }

    'load' {
        $pw = Read-Credential $StorePath
        if (-not $pw) { Stop-ValidateTool "No orqentra_validate credential at $StorePath. It is created by -Action provision-role." }
        Set-Item -Path "Env:$EnvVarName" -Value $pw
        $pw = $null
        Write-Host 'orqentra_validate database credential loaded into THIS process (value not displayed).'
    }

    'provision-role' {
        Assert-Target
        Assert-GrantScriptCommitted
        if (Test-Path -LiteralPath $StorePath) {
            Stop-ValidateTool "An orqentra_validate credential already exists at $StorePath. Provisioning always uses a FRESH password and never overwrites a stored credential; remove that file deliberately (or use -Action rotate-password on an existing role)."
        }
        if (Test-Path -LiteralPath $PendingPath) {
            Stop-ValidateTool "A pending rotation artifact exists at $PendingPath. Resolve it deliberately before provisioning."
        }
        $exists = Invoke-OwnerQuery "SELECT count(*) FROM pg_roles WHERE rolname = '$Role';"
        if ($exists -ne '0') {
            Stop-ValidateTool "Role orqentra_validate already exists. Refusing: this tool never alters an existing role into compliance. Inspect it with -Action verify-role or -Action status -IncludeDatabase; removing it is a deliberate manual decision."
        }
        Write-Host "Provisioning $Role in database '$Database' (container $PostgresContainer)." -ForegroundColor Cyan

        $pw = New-RolePassword
        # STORE FIRST: if the credential cannot be persisted, the database is never touched.
        try { Write-Credential -Path $StorePath -Password $pw }
        catch { $pw = $null; Stop-ValidateTool "Could not store the new credential at $StorePath. Nothing was created in the database." }
        Write-Host '  credential stored DPAPI-encrypted (value not displayed)'

        $create = Invoke-Psql -User $OwnerUser -Password (Get-OwnerPassword) -SqlBytes ([Text.Encoding]::UTF8.GetBytes(
            $QuietSession + "CREATE ROLE $Role LOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE NOREPLICATION NOBYPASSRLS NOINHERIT PASSWORD '$pw';`n"))
        if ($create.ExitCode -ne 0) {
            $pw = $null
            Remove-Item -LiteralPath $StorePath -Force -ErrorAction SilentlyContinue
            $left = Test-Path -LiteralPath $StorePath
            # psql can echo the failing statement as context, so its output is NOT shown here.
            Stop-ValidateTool ("CREATE ROLE failed. Output withheld because the statement carried the password. " +
                $(if ($left) { "The stored credential could NOT be removed - delete $StorePath deliberately." } else { 'The stored credential was removed; nothing is left behind.' }))
        }
        Write-Host '  role created: LOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE NOREPLICATION NOBYPASSRLS NOINHERIT'

        $grant = Invoke-Psql -User $OwnerUser -Password (Get-OwnerPassword) -SqlBytes ([IO.File]::ReadAllBytes($GrantPath))
        if ($grant.ExitCode -ne 0) {
            Stop-ValidateTool ("The committed F5 grant script refused: " + (($grant.StdErr -split "`r?`n") | Where-Object { $_ -match 'ERROR' } | Select-Object -First 1))
        }
        Write-Host "  committed F5 grant script applied unmodified ($GrantRelPath)"

        Assert-Posture -When 'after grants'
        Assert-DirectLogin -Password $pw
        $pw = $null
        Write-Host 'orqentra_validate provisioned and proven.' -ForegroundColor Green
    }

    'rotate-password' {
        Assert-Target
        Assert-GrantScriptCommitted
        $exists = Invoke-OwnerQuery "SELECT count(*) FROM pg_roles WHERE rolname = '$Role';"
        if ($exists -ne '1') { Stop-ValidateTool 'Role orqentra_validate does not exist; there is nothing to rotate. Use -Action provision-role.' }
        Assert-Posture -When 'before rotation'

        $old = Read-Credential $StorePath
        $pw = New-RolePassword
        if ($old -and $pw -ceq $old) { Stop-ValidateTool 'Rotation produced the previous password. Nothing was changed.' }

        # STAGE: the new secret is persisted (pending) BEFORE the database changes.
        try { Write-Credential -Path $PendingPath -Password $pw }
        catch { $pw = $null; Stop-ValidateTool "Could not stage the new credential at $PendingPath. Nothing was changed in the database." }

        $alter = Invoke-Psql -User $OwnerUser -Password (Get-OwnerPassword) -SqlBytes ([Text.Encoding]::UTF8.GetBytes(
            $QuietSession + "ALTER ROLE $Role PASSWORD '$pw';`n"))
        if ($alter.ExitCode -ne 0) {
            $pw = $null
            Remove-Item -LiteralPath $PendingPath -Force -ErrorAction SilentlyContinue
            Stop-ValidateTool 'ALTER ROLE ... PASSWORD failed. Output withheld because the statement carried the password. The stored credential and the database were not changed.'
        }
        try { Move-Item -LiteralPath $PendingPath -Destination $StorePath -Force -ErrorAction Stop }
        catch {
            $pw = $null
            Stop-ValidateTool "The database now holds the NEW password, but promoting it from $PendingPath failed. The pending file holds the live password; re-run -Action rotate-password to converge."
        }
        Write-Host '  password replaced on the role and stored DPAPI-encrypted (not displayed); attributes and grants untouched'

        Assert-Posture -When 'after rotation'
        Assert-DirectLogin -Password $pw
        if ($old) {
            if (Test-Login $old) { Stop-ValidateTool 'The PREVIOUS orqentra_validate password still authenticates after rotation.' }
            Write-Host '  previous password: refused'
        }
        $pw = $null; $old = $null
        Write-Host 'orqentra_validate password rotated. A running validate keeps its old connection settings until it is recreated with scripts/validate-runtime.ps1.' -ForegroundColor Green
    }

    'verify-role' {
        Assert-Target
        $exists = Invoke-OwnerQuery "SELECT count(*) FROM pg_roles WHERE rolname = '$Role';"
        if ($exists -ne '1') { Stop-ValidateTool 'Role orqentra_validate does not exist.' }
        Assert-Posture -When 'now'
        $pw = Read-Credential $StorePath
        if (-not $pw) { Stop-ValidateTool "No stored orqentra_validate credential at $StorePath to prove the login with." }
        Assert-DirectLogin -Password $pw
        $pw = $null
        Write-Host 'orqentra_validate verified.' -ForegroundColor Green
    }
}
