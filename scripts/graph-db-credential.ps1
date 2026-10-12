<#
.SYNOPSIS
    Operator tool for the PASSWORDS of the AGE graph runtime roles (Build Order Step 12, S12-G2): provision a password on
    an already-bootstrapped role, rotate it, verify it, report state, load it. Never prints a password.

.DESCRIPTION
    Two runtime identities, two SEPARATE credentials, two SEPARATE stores (they have different authority):
        -Identity writer   role orqentra_graph_writer   store $HOME\.orqentra-pg-graph-writer.xml   env ORQENTRA_PG_GRAPH_WRITER_PASSWORD
        -Identity reader   role orqentra_graph_reader   store $HOME\.orqentra-pg-graph-reader.xml   env ORQENTRA_PG_GRAPH_READER_PASSWORD
    The role name is a LITERAL derived from -Identity, never free input: no operator input makes this tool touch another
    role.

    AUTHORITY BOUNDARIES (this tool is the PASSWORD / STORE / VERIFICATION authority only):
        CREATE EXTENSION age                                       never run here
        infra/docker/postgres/operator/orqentra_graph_bootstrap.sql   the roles        - never run here; no CREATE ROLE here
        infra/docker/postgres/graph/orqentra_graph_runtime.sql        the wrappers     - never applied here
        infra/docker/postgres/operator/orqentra_graph_grants.sql      the grants       - never run here; no GRANT here
        this tool                                                  password, DPAPI store, read-only verification
    Nothing is activated or mounted by a stored credential (no graph runtime exists yet).

    VERIFICATION (fail closed, never repaired): AGE 1.6.0 and the orq_graph wrapper schema at the expected version are
    present; orq_graph.runtime_posture(<role>) returns EXACTLY the expected set of checks and every one is true (role
    posture LOGIN NOSUPERUSER NOBYPASSRLS NOCREATEDB NOCREATEROLE NOREPLICATION NOINHERIT, no membership, owns nothing,
    no ag_catalog / graph-schema / table privilege, exactly its wrapper allowlist, executor posture, wrappers SECURITY
    DEFINER with a pinned search_path, no PUBLIC EXECUTE). Then a DIRECT scram login over the container's network address
    proves session_user = current_user = the role and the denials (direct Cypher, graph creation, executor role,
    for the reader: the writer wrappers); a wrong password and the OTHER identity's stored password must be refused.

    -Action provision-password (one-way, never overwrites): a fresh 48-character CSPRNG password is stored DPAPI-encrypted
        FIRST, then set with ALTER ROLE ... PASSWORD piped on STDIN in a session whose statement logging is suppressed; a
        failed ALTER removes the stored credential. Refuses if the other identity's store holds the same password.
    -Action rotate-password: staged in a PENDING DPAPI file, ALTER, then atomically promoted; the old password must fail.
    -Action load: sets the env variable in THIS process only (Process scope) for a future launcher that injects it into
        its child; never the User or Machine scope.

    STORAGE: DPAPI CurrentUser (Export-Clixml SecureString), outside the repository; -StoreDir is a test seam (disposable
    proofs use a temporary directory). The database owner password comes from PGPASSWORD in this process or the gitignored
    infra/docker/.env and reaches docker forwarded BY NAME (-e PGPASSWORD) - never an argument.

    THERE IS NO DEFAULT TARGET. -PostgresContainer and -Database are required for every database action.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [ValidateSet('writer', 'reader')]
    [string]$Identity,

    [ValidateSet('status', 'load', 'provision-password', 'rotate-password', 'verify-role')]
    [string]$Action = 'status',

    [string]$StoreDir,
    [string]$PostgresContainer,
    [string]$Database,
    [string]$OwnerUser = 'orqentra_dev',
    [switch]$IncludeDatabase,
    [switch]$AllowNonDevDatabase,
    [string]$DockerCommand = 'docker'
)

$RepoRoot = Split-Path -Parent $PSScriptRoot
if (-not $StoreDir) { $StoreDir = $env:USERPROFILE }
$Role       = if ($Identity -eq 'writer') { 'orqentra_graph_writer' } else { 'orqentra_graph_reader' }
$OtherRole  = if ($Identity -eq 'writer') { 'orqentra_graph_reader' } else { 'orqentra_graph_writer' }
$StorePath  = Join-Path $StoreDir ".orqentra-pg-graph-$Identity.xml"
$OtherStore = Join-Path $StoreDir ".orqentra-pg-graph-$(if ($Identity -eq 'writer') { 'reader' } else { 'writer' }).xml"
$PendingPath = "$StorePath.pending"
$EnvVarName = "ORQENTRA_PG_GRAPH_$($Identity.ToUpperInvariant())_PASSWORD"
$ExpectedRuntimeVersion = 'orq_graph/s12g2.1'
$ExpectedChecks = @('role_exists', 'role_posture', 'no_memberships', 'owns_nothing', 'connect', 'wrapper_schema_usage_only',
    'no_age_catalog_usage', 'no_age_entrypoint_execute', 'no_graph_schema_access', 'no_relation_privileges',
    'no_public_schema_create', 'execute_allowlist_exact', 'executors_posture', 'executors_own_no_relation',
    'wrappers_definer_owned', 'wrappers_search_path_pinned', 'no_public_execute', 'executors_no_destructive_privilege',
    'executors_age_access', 'runtime_version')

. (Join-Path $PSScriptRoot 'lib\native-stdin.ps1')
. (Join-Path $PSScriptRoot 'lib\db-target-guard.ps1')
. (Join-Path $PSScriptRoot 'lib\local-postgres-credential.ps1')

function Stop-GraphTool {
    param([string]$Message)
    Write-Host ''
    Write-Host "ERROR: $Message" -ForegroundColor Red
    Write-Host ''
    exit 1
}

function New-RolePassword {
    # The runtime-role alphabet shared with the other credential tools (64 symbols over 256 byte values: no bias).
    $alphabet = 'abcdefghijkmnopqrstuvwxyzABCDEFGHJKLMNPQRSTUVWXYZ23456789-_.~'
    $bytes = [byte[]]::new(48)
    $rng = [Security.Cryptography.RandomNumberGenerator]::Create()
    try { $rng.GetBytes($bytes) } finally { $rng.Dispose() }
    return -join ($bytes | ForEach-Object { $alphabet[$_ % $alphabet.Length] })
}

# Returns the stored password, $null when absent, or STOPS when present but unreadable / written for another role.
function Read-Credential {
    param([string]$Path, [string]$ExpectRole)
    if (-not (Test-Path -LiteralPath $Path)) { return $null }
    try {
        $stored = Import-Clixml -LiteralPath $Path
        if ($stored.Role -ne $ExpectRole -or -not ($stored.Password -is [Security.SecureString])) { throw 'shape' }
        $bstr = [Runtime.InteropServices.Marshal]::SecureStringToBSTR($stored.Password)
        try { return [Runtime.InteropServices.Marshal]::PtrToStringBSTR($bstr) }
        finally { [Runtime.InteropServices.Marshal]::ZeroFreeBSTR($bstr) }
    }
    catch {
        Stop-GraphTool "Could not decrypt the $ExpectRole credential at $Path with this Windows account (corrupt, malformed, written for another role, or another profile). It was not changed."
    }
}

# Writes atomically (temp file, then move). DPAPI CurrentUser via SecureString; the file is ACL-restricted to this user.
function Write-Credential {
    param([string]$Path, [string]$Password)
    if (-not (Test-Path -LiteralPath $StoreDir)) { New-Item -ItemType Directory -Path $StoreDir -Force | Out-Null }
    $tmp = "$Path.$([guid]::NewGuid().ToString('N')).tmp"
    try {
        [pscustomobject]@{
            Role = $Role; Created = (Get-Date).ToString('o')
            Password = (ConvertTo-SecureString -String $Password -AsPlainText -Force)
        } | Export-Clixml -LiteralPath $tmp -Force
        $acl = New-Object System.Security.AccessControl.FileSecurity
        $acl.SetAccessRuleProtection($true, $false)
        $me = [Security.Principal.WindowsIdentity]::GetCurrent().User
        $acl.AddAccessRule((New-Object System.Security.AccessControl.FileSystemAccessRule($me, 'FullControl', 'Allow')))
        Set-Acl -LiteralPath $tmp -AclObject $acl
        Move-Item -LiteralPath $tmp -Destination $Path -Force -ErrorAction Stop
    }
    finally { Remove-Item -LiteralPath $tmp -Force -ErrorAction SilentlyContinue }
}

function Get-OwnerPassword {
    if (-not [string]::IsNullOrWhiteSpace($env:PGPASSWORD)) { return $env:PGPASSWORD }
    try { return Get-LocalPostgresOwnerPassword }
    catch { Stop-GraphTool 'The database owner credential is not available: set PGPASSWORD for this process only, or provide infra/docker/.env. This tool never stores or guesses it.' }
}

# psql inside the container; SQL on STDIN (byte-exact), the password in the child's environment forwarded by NAME.
# -OverNetwork targets the container's own address, where pg_hba requires scram (loopback is trusted by the image).
function Invoke-Psql {
    param([string]$User, [string]$Password, [byte[]]$SqlBytes, [switch]$TuplesOnly, [switch]$OverNetwork)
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
    if ($r.ExitCode -ne 0) { Stop-GraphTool ('Owner query failed: ' + (($r.StdErr -split "`r?`n") | Where-Object { $_ -match 'ERROR|FATAL|could not' } | Select-Object -First 1)) }
    return $r.StdOut.Trim()
}

function Assert-Target {
    if ([string]::IsNullOrWhiteSpace($PostgresContainer)) { Stop-GraphTool '-PostgresContainer is required for a database action. There is no default target.' }
    if ([string]::IsNullOrWhiteSpace($Database)) { Stop-GraphTool '-Database is required for a database action. There is no default target.' }
    try { Assert-NormalDatabaseTarget -Database $Database -LauncherName 'graph-db-credential.ps1' -AllowNonDev:$AllowNonDevDatabase }
    catch { Stop-GraphTool $_.Exception.Message }
}

# One read-only owner query: prerequisites, password presence and every posture check (name=ok), no secret in it.
function Get-State {
    $sql = @"
SELECT (SELECT count(*) FROM pg_catalog.pg_extension WHERE extname = 'age' AND extversion = '1.6.0')::text || '|' ||
       (to_regnamespace('orq_graph') IS NOT NULL)::text || '|' ||
       (SELECT count(*) FROM pg_catalog.pg_roles WHERE rolname = '$Role')::text || '|' ||
       coalesce((SELECT (a.rolpassword IS NOT NULL)::text FROM pg_catalog.pg_authid a WHERE a.rolname = '$Role'), 'false');
"@
    $v = (Invoke-OwnerQuery $sql) -split '\|'
    if ($v.Count -ne 4) { Stop-GraphTool 'The catalog state query returned an unexpected shape.' }
    $s = [pscustomobject]@{ Age = ($v[0] -eq '1'); Wrappers = ($v[1] -eq 'true'); RoleExists = ($v[2] -eq '1'); HasPassword = ($v[3] -eq 'true'); Version = ''; Checks = @{} }
    if ($s.Age -and $s.Wrappers) {
        $s.Version = Invoke-OwnerQuery 'SELECT orq_graph.runtime_version();'
        if ($s.RoleExists) {
            foreach ($line in ((Invoke-OwnerQuery "SELECT check_name || '=' || ok::text FROM orq_graph.runtime_posture('$Role');") -split "`r?`n")) {
                if ($line -match '^([a-z_]+)=(true|false)$') { $s.Checks[$Matches[1]] = ($Matches[2] -eq 'true') }
            }
        }
    }
    return $s
}

# Every refusal reason with a closed class: PREREQUISITE, ROLE_ABSENT, ROLE_DRIFT, GRANT_DRIFT, VERIFIER_DRIFT, PASSWORD_STATE.
function Get-StateFailures {
    param($S)
    $f = New-Object System.Collections.Generic.List[object]
    function Add-Failure { param([string]$Class, [string]$Reason) $f.Add([pscustomobject]@{ Class = $Class; Reason = $Reason }) }
    if (-not $S.Age) { Add-Failure PREREQUISITE 'AGE 1.6.0 installed'; return $f }
    if (-not $S.Wrappers) { Add-Failure PREREQUISITE 'orq_graph wrapper schema installed'; return $f }
    if ($S.Version -ne $ExpectedRuntimeVersion) { Add-Failure PREREQUISITE "orq_graph runtime version $ExpectedRuntimeVersion" }
    if (-not $S.RoleExists) { Add-Failure ROLE_ABSENT "role $Role exists (run the committed bootstrap first)"; return $f }
    $names = [string[]]@($S.Checks.Keys); [Array]::Sort($names, [StringComparer]::Ordinal)
    $expected = [string[]]$ExpectedChecks.Clone(); [Array]::Sort($expected, [StringComparer]::Ordinal)
    if (($names -join ',') -ne ($expected -join ',')) { Add-Failure VERIFIER_DRIFT 'runtime_posture returns exactly the expected checks' }
    foreach ($k in $expected) {
        if ($S.Checks.ContainsKey($k) -and -not $S.Checks[$k]) {
            $class = if ($k -in 'role_posture', 'no_memberships', 'owns_nothing') { 'ROLE_DRIFT' } else { 'GRANT_DRIFT' }
            Add-Failure $class $k
        }
    }
    return $f
}

function Format-Refusal {
    param($Failures)
    $classes = [string[]]@($Failures | ForEach-Object { $_.Class } | Select-Object -Unique); [Array]::Sort($classes, [StringComparer]::Ordinal)
    return "$((@($Failures | ForEach-Object { $_.Reason })) -join '; ') [refusal: $($classes -join ',')]"
}

function Assert-Verified {
    param([string]$When, [switch]$RequirePassword, [switch]$RequireNoPassword)
    $s = Get-State
    $f = @(Get-StateFailures $s)
    if ($RequirePassword -and $s.RoleExists -and -not $s.HasPassword) { $f += [pscustomobject]@{ Class = 'PASSWORD_STATE'; Reason = 'the role has a password' } }
    if ($RequireNoPassword -and $s.HasPassword) { $f += [pscustomobject]@{ Class = 'PASSWORD_STATE'; Reason = 'the role has NO password yet (use -Action rotate-password to replace one)' } }
    if ($f.Count -gt 0) {
        Stop-GraphTool "$Role is not ready $When; failed: $(Format-Refusal $f). Nothing was altered - this tool never creates roles, grants, repairs posture or installs schema."
    }
    Write-Host "  verified $When : AGE 1.6.0, $ExpectedRuntimeVersion, exact runtime posture ($($ExpectedChecks.Count) checks)"
}

function Test-Login {
    param([string]$User, [string]$Password)
    $r = Invoke-Psql -User $User -Password $Password -TuplesOnly -OverNetwork -SqlBytes ([Text.Encoding]::UTF8.GetBytes('SELECT 1;'))
    return ($r.ExitCode -eq 0)
}

# The DIRECT-LOGIN proof as the role itself. Every probe is refused at the privilege check before touching data.
function Assert-DirectLogin {
    param([string]$Password)
    $ok = Invoke-Psql -User $Role -Password $Password -TuplesOnly -OverNetwork -SqlBytes ([Text.Encoding]::UTF8.GetBytes(
        "SELECT session_user || '|' || current_user || '|' || (SELECT rolsuper::text || rolbypassrls::text FROM pg_roles WHERE rolname = current_user) || '|' || orq_graph.runtime_version();"))
    if ($ok.ExitCode -ne 0 -or $ok.StdOut.Trim() -ne "$Role|$Role|falsefalse|$ExpectedRuntimeVersion") {
        Stop-GraphTool "Direct login as $Role did not prove out (expected session and current user $Role, NOSUPERUSER, NOBYPASSRLS, wrapper version)."
    }
    Write-Host "  direct login (scram, container network address): session_user = current_user = $Role, NOSUPERUSER, NOBYPASSRLS"
    $probes = @(
        @{ Name = 'direct Cypher'; Sql = "SELECT * FROM ag_catalog.cypher('orq_g_00000000000000000000000000000001', `$`$ MATCH (n) RETURN n `$`$) AS (r ag_catalog.agtype);" },
        @{ Name = 'graph creation'; Sql = "SELECT ag_catalog.create_graph('orq_g_ffffffffffffffffffffffffffffffff');" },
        @{ Name = 'executor role'; Sql = 'SET ROLE orqentra_graph_read_exec;' },
        @{ Name = 'role escalation'; Sql = "SET ROLE $OwnerUser;" })
    if ($Identity -eq 'reader') { $probes += @{ Name = 'writer wrapper'; Sql = "SELECT orq_graph.upsert_vertex('X', 'k', NULL);" } }
    foreach ($probe in $probes) {
        $denied = Invoke-Psql -User $Role -Password $Password -TuplesOnly -OverNetwork -SqlBytes ([Text.Encoding]::UTF8.GetBytes($probe.Sql))
        if ($denied.ExitCode -eq 0 -or $denied.StdErr -notmatch 'permission denied') { Stop-GraphTool "$Role was NOT denied: $($probe.Name)." }
        Write-Host "  denied as expected: $($probe.Name)"
    }
    if (Test-Login $Role ('wrong-' + [guid]::NewGuid().ToString('N'))) { Stop-GraphTool "$Role accepted a WRONG password." }
    Write-Host '  wrong password: refused'
    if (Test-Login $OtherRole $Password) { Stop-GraphTool "The $Role password ALSO authenticates as ${OtherRole}: credentials must never be shared." }
    Write-Host "  this password does not authenticate as $OtherRole"
}

function Assert-NotSharedWithOther {
    param([string]$Password)
    if (-not (Test-Path -LiteralPath $OtherStore)) { return }
    $other = Read-Credential $OtherStore $OtherRole
    if ($other -and $other -ceq $Password) { $other = $null; Stop-GraphTool "The $OtherRole store holds the same password: refusing (separate identities, separate credentials)." }
    $other = $null
}

$QuietSession = "SET log_statement = 'none'; SET log_min_error_statement = 'panic'; SET log_min_duration_statement = -1;`n"

switch ($Action) {

    'status' {
        Write-Host ''
        Write-Host "$Role database credential" -ForegroundColor Cyan
        Write-Host "  role             : $Role (literal, from -Identity $Identity)"
        Write-Host "  store path       : $StorePath"
        $stored = Read-Credential $StorePath $Role
        Write-Host "  stored           : $(if ($stored) { 'present (decryptable, value not displayed)' } else { 'absent' })"
        Write-Host "  pending rotation : $(if (Test-Path -LiteralPath $PendingPath) { 'PRESENT - re-run -Action rotate-password' } else { 'none' })"
        if ($IncludeDatabase) {
            Assert-Target
            $s = Get-State
            $f = @(Get-StateFailures $s)
            Write-Host "  verification     : $(if ($f.Count -eq 0) { 'exact' } else { 'FAILED: ' + (Format-Refusal $f) })"
            Write-Host "  role password    : $(if ($s.HasPassword) { 'set' } else { 'not set' })"
            if ($stored -and $f.Count -eq 0) { Write-Host "  stored login     : $(if (Test-Login $Role $stored) { 'authenticates over scram' } else { 'MISMATCH - does not authenticate' })" }
        }
        $stored = $null
        Write-Host ''
    }

    'load' {
        $pw = Read-Credential $StorePath $Role
        if (-not $pw) { Stop-GraphTool "No $Role credential at $StorePath. It is created by -Action provision-password." }
        # Process scope only: a future launcher passes it to its child; never the User or Machine environment.
        [Environment]::SetEnvironmentVariable($EnvVarName, $pw, 'Process')
        $pw = $null
        Write-Host "$Role database credential loaded into THIS process as $EnvVarName (value not displayed)."
    }

    'provision-password' {
        Assert-Target
        if (Test-Path -LiteralPath $StorePath) { Stop-GraphTool "A $Role credential already exists at $StorePath. Provisioning never overwrites; use -Action rotate-password." }
        if (Test-Path -LiteralPath $PendingPath) { Stop-GraphTool "A pending rotation artifact exists at $PendingPath. Resolve it deliberately before provisioning." }
        Assert-Verified -When 'before provisioning' -RequireNoPassword
        $pw = New-RolePassword
        Assert-NotSharedWithOther $pw
        try { Write-Credential -Path $StorePath -Password $pw }
        catch { $pw = $null; Stop-GraphTool "Could not store the new credential at $StorePath. Nothing was changed in the database." }
        Write-Host '  credential stored DPAPI-encrypted (value not displayed)'
        $alter = Invoke-Psql -User $OwnerUser -Password (Get-OwnerPassword) -SqlBytes ([Text.Encoding]::UTF8.GetBytes($QuietSession + "ALTER ROLE $Role PASSWORD '$pw';`n"))
        if ($alter.ExitCode -ne 0) {
            $pw = $null
            Remove-Item -LiteralPath $StorePath -Force -ErrorAction SilentlyContinue
            Stop-GraphTool 'ALTER ROLE ... PASSWORD failed. Output withheld because the statement carried the password. The stored credential was removed.'
        }
        Write-Host '  password set on the bootstrapped role (attributes and grants untouched)'
        Assert-Verified -When 'after provisioning' -RequirePassword
        Assert-DirectLogin -Password $pw
        $pw = $null
        Write-Host "$Role password provisioned and proven. Nothing was activated." -ForegroundColor Green
    }

    'rotate-password' {
        Assert-Target
        Assert-Verified -When 'before rotation' -RequirePassword
        $old = Read-Credential $StorePath $Role
        $pw = New-RolePassword
        if ($old -and $pw -ceq $old) { Stop-GraphTool 'Rotation produced the previous password. Nothing was changed.' }
        Assert-NotSharedWithOther $pw
        try { Write-Credential -Path $PendingPath -Password $pw }
        catch { $pw = $null; Stop-GraphTool "Could not stage the new credential at $PendingPath. Nothing was changed in the database." }
        $alter = Invoke-Psql -User $OwnerUser -Password (Get-OwnerPassword) -SqlBytes ([Text.Encoding]::UTF8.GetBytes($QuietSession + "ALTER ROLE $Role PASSWORD '$pw';`n"))
        if ($alter.ExitCode -ne 0) {
            $pw = $null
            Remove-Item -LiteralPath $PendingPath -Force -ErrorAction SilentlyContinue
            Stop-GraphTool 'ALTER ROLE ... PASSWORD failed. Output withheld because the statement carried the password. Nothing was changed.'
        }
        try { Move-Item -LiteralPath $PendingPath -Destination $StorePath -Force -ErrorAction Stop }
        catch { $pw = $null; Stop-GraphTool "The database holds the NEW password but promoting $PendingPath failed; re-run -Action rotate-password to converge." }
        Write-Host '  password replaced and stored DPAPI-encrypted (not displayed)'
        Assert-Verified -When 'after rotation' -RequirePassword
        Assert-DirectLogin -Password $pw
        if ($old) {
            if (Test-Login $Role $old) { Stop-GraphTool "The PREVIOUS $Role password still authenticates after rotation." }
            Write-Host '  previous password: refused'
        }
        $pw = $null; $old = $null
        Write-Host "$Role password rotated." -ForegroundColor Green
    }

    'verify-role' {
        Assert-Target
        Assert-Verified -When 'now' -RequirePassword
        $pw = Read-Credential $StorePath $Role
        if (-not $pw) { Stop-GraphTool "No stored $Role credential at $StorePath to prove the login with." }
        Assert-NotSharedWithOther $pw
        Assert-DirectLogin -Password $pw
        $pw = $null
        Write-Host "$Role verified." -ForegroundColor Green
    }
}
