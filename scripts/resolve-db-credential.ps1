<#
.SYNOPSIS
    Operator tool for the PASSWORD of the orqentra_resolve PostgreSQL runtime role (Build Order Step 13, S13-5):
    provision a password on the already-bootstrapped role, rotate it, verify it, report state, load it. Never prints
    the password.

.DESCRIPTION
    orqentra-resolve's persistent entity registry (S13-4, activation gated and checked in OFF) connects as a DIRECT
    LOGIN of the literal role orqentra_resolve and refuses to start unless PostgreSQL itself reports the S13-2 posture.

    AUTHORITY BOUNDARIES (this tool is the PASSWORD / STORE / VERIFICATION authority only):
        V044 (Flyway)                         the entity schema           - never applied here
        orqentra_resolve_bootstrap.sql        the role and its posture    - never run here; no CREATE ROLE here
        orqentra_resolve_grants.sql           the column-grant surface    - never run here; no GRANT here
        this tool                             password, DPAPI store, read-only verification
        scripts/resolve-runtime.ps1           child-only injection, start, status
    Presence of a stored credential NEVER activates anything: activation is only scripts/resolve-runtime.ps1 -Action
    activate. This tool never calls docker compose, never starts the resolver and never runs Flyway.

    VERIFICATION (fail closed, never repaired): the role exists with the exact bootstrap posture (LOGIN, NOSUPERUSER,
    NOBYPASSRLS, NOCREATEDB, NOCREATEROLE, NOREPLICATION, NOINHERIT, no membership, owns nothing); its effective
    privileges equal EXACTLY the column matrix in the COMMITTED orqentra_resolve_grants.sql (parsed from that file, which
    must be the HEAD blob - this tool carries no matrix of its own) with no table-level / destructive / other-relation /
    sequence privilege and no schema CREATE; the database carries the frozen V044 contract (a successful Flyway V044 row,
    the V044 columns, the alias identity key, the trigram + U1 / U2 / U3 indexes, the SECURITY INVOKER transition guard,
    pg_trgm, FORCE RLS on all three entity tables). A V043 database is refused. Then a DIRECT scram login over the
    container's network address (never the trusted loopback) proves session_user = current_user = orqentra_resolve,
    NOSUPERUSER, NOBYPASSRLS, zero rows without tenant context, the expected denials, and that a wrong password fails.

    -Action provision-password  (one-way, never overwrites): refuses if a stored or pending credential exists; refuses
        unless the role exists (bootstrap applied) WITHOUT a password and everything above verifies. A fresh 48-character
        CSPRNG password is stored DPAPI-encrypted FIRST, then set with ALTER ROLE ... PASSWORD piped on STDIN in a session
        whose statement / error logging is suppressed; a failed ALTER removes the stored credential. Then proven.
    -Action rotate-password: everything verifies first; the new password is staged in a PENDING DPAPI file, then ALTER,
        then the pending file atomically replaces the store. The new password is proven; the previous one must be refused.

    STORAGE: $HOME\.orqentra-pg-resolve.xml - DPAPI CurrentUser, outside the repository, resolve's alone. -StoreDir is a
    test seam (disposable proofs use a temporary directory).

    PRIVILEGED IDENTITY. Read-only catalog checks and the ALTER run as the database owner. Its password comes from
    PGPASSWORD in this process or, failing that, the gitignored infra/docker/.env, and reaches docker as an environment
    variable forwarded BY NAME (-e PGPASSWORD) - never an argument.

    THERE IS NO DEFAULT TARGET. -PostgresContainer and -Database are required for every database action.

.PARAMETER Action
    status              Stored-credential state (no database contact). With -IncludeDatabase also the role, posture,
                        grants, V044 readiness and whether the stored password authenticates - values never shown.
                        Status NEVER writes, rotates, starts or applies anything.
    load                Set ORQENTRA_PG_RESOLVE_PASSWORD in THIS process (for scripts/resolve-runtime.ps1).
    provision-password  The one-way first password, as above.
    rotate-password     Replace the password of the verified role; proves the new one, refuses the old.
    verify-role         Read-only verification plus the direct-login proof with the stored password.
#>
[CmdletBinding()]
param(
    [ValidateSet('status', 'load', 'provision-password', 'rotate-password', 'verify-role')]
    [string]$Action = 'status',

    [string]$StoreDir,
    [string]$PostgresContainer,
    [string]$Database,
    [string]$OwnerUser = 'orqentra_dev',
    [switch]$IncludeDatabase,

    # Only for a deliberate disposable target; normal operation targets exactly 'orqentra'.
    [switch]$AllowNonDevDatabase,

    # Test seam: the docker executable. Normal operation never sets it.
    [string]$DockerCommand = 'docker'
)

$RepoRoot    = Split-Path -Parent $PSScriptRoot
if (-not $StoreDir) { $StoreDir = $env:USERPROFILE }
$StorePath   = Join-Path $StoreDir '.orqentra-pg-resolve.xml'
$PendingPath = "$StorePath.pending"
$EnvVarName  = 'ORQENTRA_PG_RESOLVE_PASSWORD'
# The runtime identity is a LITERAL, never a parameter: no operator input can make this tool touch another role.
$Role        = 'orqentra_resolve'
$BootstrapRelPath = 'infra/docker/postgres/operator/orqentra_resolve_bootstrap.sql'
$GrantRelPath     = 'infra/docker/postgres/operator/orqentra_resolve_grants.sql'

. (Join-Path $PSScriptRoot 'lib\native-stdin.ps1')
. (Join-Path $PSScriptRoot 'lib\db-target-guard.ps1')
. (Join-Path $PSScriptRoot 'lib\local-postgres-credential.ps1')

function Stop-ResolveTool {
    param([string]$Message)
    Write-Host ''
    Write-Host "ERROR: $Message" -ForegroundColor Red
    Write-Host ''
    exit 1
}

function New-RolePassword {
    # The runtime-role alphabet shared with the other credential tools: safe inside a psql single-quoted literal and a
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
        Stop-ResolveTool "Could not decrypt the orqentra_resolve credential at $Path with this Windows account (corrupt, malformed, written for another role, or another profile). It was not changed."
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
    catch { Stop-ResolveTool 'The database owner credential is not available: set PGPASSWORD for this process only, or provide infra/docker/.env. This tool never stores or guesses it.' }
}

<#
    psql inside the container. SQL travels on STDIN, byte-exact; the password travels in the child's environment and is
    forwarded to the container by NAME. -OverNetwork targets the container's own address, where pg_hba requires
    scram-sha-256 (the image TRUSTS loopback, so a loopback login proves nothing about a password).
#>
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
    if ($r.ExitCode -ne 0) { Stop-ResolveTool ('Owner query failed: ' + (($r.StdErr -split "`r?`n") | Where-Object { $_ -match 'ERROR|FATAL|could not' } | Select-Object -First 1)) }
    return $r.StdOut.Trim()
}

function Assert-Target {
    if ([string]::IsNullOrWhiteSpace($PostgresContainer)) { Stop-ResolveTool '-PostgresContainer is required for a database action. There is no default target.' }
    if ([string]::IsNullOrWhiteSpace($Database)) { Stop-ResolveTool '-Database is required for a database action. There is no default target.' }
    try { Assert-NormalDatabaseTarget -Database $Database -LauncherName 'resolve-db-credential.ps1' -AllowNonDev:$AllowNonDevDatabase }
    catch { Stop-ResolveTool $_.Exception.Message }
}

function Assert-AuthorityScriptsCommitted {
    foreach ($rel in $BootstrapRelPath, $GrantRelPath) {
        $path = Join-Path $RepoRoot ($rel -replace '/', '\')
        if (-not (Test-Path -LiteralPath $path)) { Stop-ResolveTool "A committed S13-2 authority script is missing: $rel" }
        $headBlob = (& git -C $RepoRoot rev-parse "HEAD:$rel" 2>$null)
        $fileBlob = (& git -C $RepoRoot hash-object -- $path 2>$null)
        if (-not $headBlob -or $headBlob.Trim() -ne ([string]$fileBlob).Trim()) {
            Stop-ResolveTool "$rel differs from the committed version (or is not committed). It is frozen authority: refusing to verify against an unreviewed definition."
        }
    }
}

# The RESOLVER COLUMN MATRIX, parsed from the committed grant script: 'table.PRIV:sorted,columns' joined by ';'.
function Get-ExpectedMatrix {
    $text = [IO.File]::ReadAllText((Join-Path $RepoRoot ($GrantRelPath -replace '/', '\')))
    $begin = $text.IndexOf('-- BEGIN RESOLVER COLUMN MATRIX'); $end = $text.IndexOf('-- END RESOLVER COLUMN MATRIX')
    if ($begin -lt 0 -or $end -lt $begin) { Stop-ResolveTool 'The committed grant script carries no RESOLVER COLUMN MATRIX block.' }
    $groups = @{}
    foreach ($m in [regex]::Matches($text.Substring($begin, $end - $begin), "\('(\w+)', '(\w+)', '(\w+)'\)")) {
        $k = "$($m.Groups[1].Value).$($m.Groups[3].Value)"
        if (-not $groups.ContainsKey($k)) { $groups[$k] = New-Object System.Collections.Generic.List[string] }
        $groups[$k].Add($m.Groups[2].Value)
    }
    $entries = foreach ($k in $groups.Keys) { $cols = [string[]]$groups[$k].ToArray(); [Array]::Sort($cols, [StringComparer]::Ordinal); "${k}:$($cols -join ',')" }
    $sorted = [string[]]$entries; [Array]::Sort($sorted, [StringComparer]::Ordinal)
    return ($sorted -join ';')
}

<#
    One read-only owner query: the role posture, its effective privilege surface and the frozen V044 contract. One row,
    '|'-separated, no secret in it. Every list is evaluated by PostgreSQL; to_regclass keeps a database without V044
    answerable (a V043 database reports the V044 properties as absent instead of failing the query).
#>
$StateSql = @"
WITH r AS (SELECT * FROM pg_roles WHERE rolname = '$Role'),
     t(n) AS (VALUES ('entity_canonical'), ('entity_aliases'), ('entity_merge_proposals'), ('organization_graph_routing')),
     p(x) AS (VALUES ('SELECT'), ('INSERT'), ('UPDATE'))
SELECT array_to_string(ARRAY[
  ((SELECT count(*) FROM r))::text,
  ((SELECT rolcanlogin::text || rolsuper::text || rolbypassrls::text || rolcreatedb::text || rolcreaterole::text
          || rolreplication::text || rolinherit::text FROM r))::text,
  ((SELECT count(*) FROM pg_auth_members m, r WHERE m.member = r.oid OR m.roleid = r.oid))::text,
  ((SELECT (SELECT count(*) FROM pg_class c WHERE c.relowner = r.oid) + (SELECT count(*) FROM pg_namespace n WHERE n.nspowner = r.oid)
          + (SELECT count(*) FROM pg_proc f WHERE f.proowner = r.oid) + (SELECT count(*) FROM pg_type y WHERE y.typowner = r.oid)
          + (SELECT count(*) FROM pg_database d WHERE d.datdba = r.oid) FROM r))::text,
  ((SELECT (a.rolpassword IS NOT NULL)::text FROM pg_authid a, r WHERE a.oid = r.oid))::text,
  ((SELECT has_database_privilege(r.oid, current_database(), 'CONNECT')::text || has_schema_privilege(r.oid, 'public', 'USAGE')::text
          || has_schema_privilege(r.oid, 'public', 'CREATE')::text FROM r))::text,
  ((SELECT coalesce(string_agg(x, ';' ORDER BY x COLLATE "C"), '') FROM (
     SELECT t.n || '.' || p.x || ':' || string_agg(a.attname::text, ',' ORDER BY a.attname::text COLLATE "C") AS x
       FROM r, t CROSS JOIN p JOIN pg_attribute a ON a.attrelid = to_regclass('public.' || t.n) AND a.attnum > 0 AND NOT a.attisdropped
      WHERE has_column_privilege(r.oid, a.attrelid, a.attnum, p.x)
      GROUP BY t.n, p.x) s))::text,
  ((SELECT count(*) FROM r, pg_class c, LATERAL aclexplode(c.relacl) e WHERE e.grantee = r.oid))::text,
  ((SELECT count(*) FROM r, pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace
    WHERE n.nspname = 'public' AND c.relkind IN ('r', 'p', 'v', 'm', 'f')
      AND c.relname NOT IN ('entity_canonical', 'entity_aliases', 'entity_merge_proposals', 'organization_graph_routing')
      AND (has_any_column_privilege(r.oid, c.oid, 'SELECT') OR has_any_column_privilege(r.oid, c.oid, 'INSERT')
           OR has_any_column_privilege(r.oid, c.oid, 'UPDATE') OR has_table_privilege(r.oid, c.oid, 'DELETE')
           OR has_table_privilege(r.oid, c.oid, 'TRUNCATE'))))::text,
  ((SELECT count(*) FROM r, pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace
    WHERE n.nspname = 'public' AND c.relkind = 'S'
      AND (has_sequence_privilege(r.oid, c.oid, 'USAGE') OR has_sequence_privilege(r.oid, c.oid, 'SELECT') OR has_sequence_privilege(r.oid, c.oid, 'UPDATE'))))::text,
  ((SELECT CASE WHEN to_regclass('public.flyway_schema_history') IS NULL THEN 'none'
               ELSE (SELECT coalesce(max(version), '') FROM flyway_schema_history WHERE success) END))::text,
  ((SELECT CASE WHEN to_regclass('public.flyway_schema_history') IS NULL THEN 'false'
               ELSE (SELECT (count(*) = 1)::text FROM flyway_schema_history WHERE version = '044' AND success) END))::text,
  ((SELECT count(*) FROM (VALUES ('entity_canonical','name_key'),('entity_canonical','status'),('entity_canonical','merged_into_id'),
        ('entity_aliases','connector_id'),('entity_aliases','source_model'),('entity_aliases','founding_canonical_id'),
        ('entity_aliases','link_method'),('entity_aliases','subject_evidence_digest'),('entity_merge_proposals','subject_alias_id'),
        ('entity_merge_proposals','evidence_type'),('entity_merge_proposals','evidence_fingerprint'),('entity_merge_proposals','origin'),
        ('entity_merge_proposals','superseded_at'),('entity_merge_proposals','superseded_reason')) v(tn, cn)
    WHERE EXISTS (SELECT 1 FROM pg_attribute a WHERE a.attrelid = to_regclass('public.' || v.tn) AND a.attname = v.cn AND a.attnum > 0 AND NOT a.attisdropped)))::text,
  ((SELECT count(*) FROM pg_constraint WHERE conname = 'entity_aliases_source_identity_key' AND contype = 'u'))::text,
  ((SELECT count(*) FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace WHERE n.nspname = 'public' AND c.relkind = 'i'
      AND c.relname IN ('entity_canonical_name_key_trgm_idx', 'entity_merge_proposals_evidence_key',
                        'entity_merge_proposals_pending_pair_key', 'entity_merge_proposals_pending_alias_key')))::text,
  ((SELECT count(*) FROM pg_trigger tg JOIN pg_proc f ON f.oid = tg.tgfoid
    WHERE tg.tgrelid = to_regclass('public.entity_merge_proposals') AND NOT tg.tgisinternal
      AND tg.tgname = 'entity_merge_proposal_guard_transition' AND NOT f.prosecdef))::text,
  ((SELECT count(*) FROM pg_extension WHERE extname = 'pg_trgm'))::text,
  ((SELECT count(*) FROM t JOIN pg_class c ON c.oid = to_regclass('public.' || t.n) WHERE c.relrowsecurity AND c.relforcerowsecurity))::text], '|', '');
"@
$StateFields = 'role-exists|posture|memberships|owned|has-password|connect-usage-create|column-matrix|table-acl|other-relations|sequences|flyway-head|flyway-v044|v044-columns|identity-key|v044-indexes|invoker-guard|pg_trgm|rls-forced'

function Get-State {
    $v = (Invoke-OwnerQuery $StateSql) -split '\|'
    if ($v.Count -ne 18) { Stop-ResolveTool 'The catalog state query returned an unexpected shape.' }
    return [pscustomobject]@{
        RoleExists = ($v[0] -eq '1'); Posture = $v[1]; Memberships = $v[2]; Owned = $v[3]; HasPassword = ($v[4] -eq 'true')
        ConnectUsageCreate = $v[5]; Matrix = $v[6]; TableAcl = $v[7]; OtherRelations = $v[8]; Sequences = $v[9]
        FlywayHead = $v[10]; FlywayV044 = ($v[11] -eq 'true'); V044Columns = $v[12]; IdentityKey = $v[13]; V044Indexes = $v[14]
        InvokerGuard = $v[15]; PgTrgm = $v[16]; RlsForced = $v[17]
    }
}

<#
    Every refusal reason, as closed property names, each tagged with a closed machine-safe REFUSAL CLASS (no value, no
    secret): ROLE_ABSENT, ROLE_DRIFT (posture / membership / ownership), GRANT_DRIFT (the privilege surface),
    V044_CONTRACT (the frozen schema contract), PASSWORD_STATE. Empty = verified. Refusals are identified by the
    `[refusal: CLASS,...]` token (Format-Refusal), never by prose - verification prose also appears in success output.
#>
function Get-StateFailures {
    param($S)
    $f = New-Object System.Collections.Generic.List[object]
    function Add-Failure { param([string]$Class, [string]$Reason) $f.Add([pscustomobject]@{ Class = $Class; Reason = $Reason }) }
    if (-not $S.RoleExists) { Add-Failure ROLE_ABSENT 'role exists (run the committed S13-2 bootstrap first)'; return $f }
    # login, super, bypassrls, createdb, createrole, replication, inherit
    if ($S.Posture -ne 'truefalsefalsefalsefalsefalsefalse') { Add-Failure ROLE_DRIFT 'posture LOGIN NOSUPERUSER NOBYPASSRLS NOCREATEDB NOCREATEROLE NOREPLICATION NOINHERIT' }
    if ($S.Memberships -ne '0') { Add-Failure ROLE_DRIFT 'no role membership' }
    if ($S.Owned -ne '0') { Add-Failure ROLE_DRIFT 'owns nothing' }
    if ($S.ConnectUsageCreate -ne 'truetruefalse') { Add-Failure GRANT_DRIFT 'CONNECT, USAGE on public, no CREATE on public' }
    if ($S.Matrix -ne (Get-ExpectedMatrix)) { Add-Failure GRANT_DRIFT 'exactly the committed resolver column matrix' }
    if ($S.TableAcl -ne '0') { Add-Failure GRANT_DRIFT 'no table-level privilege' }
    if ($S.OtherRelations -ne '0') { Add-Failure GRANT_DRIFT 'no privilege on any other relation' }
    if ($S.Sequences -ne '0') { Add-Failure GRANT_DRIFT 'no sequence privilege' }
    if (-not $S.FlywayV044 -or $S.FlywayHead -lt '044') { Add-Failure V044_CONTRACT 'Flyway V044 applied successfully (a V043 database is not activation-ready)' }
    if ($S.V044Columns -ne '14') { Add-Failure V044_CONTRACT 'V044 entity columns' }
    if ($S.IdentityKey -ne '1') { Add-Failure V044_CONTRACT 'V044 alias identity key' }
    if ($S.V044Indexes -ne '4') { Add-Failure V044_CONTRACT 'V044 trigram + U1 / U2 / U3 indexes' }
    if ($S.InvokerGuard -ne '1') { Add-Failure V044_CONTRACT 'V044 SECURITY INVOKER transition guard' }
    if ($S.PgTrgm -ne '1') { Add-Failure V044_CONTRACT 'pg_trgm' }
    if ($S.RlsForced -ne '4') { Add-Failure V044_CONTRACT 'RLS enabled and forced on the three entity tables and organization_graph_routing (V045)' }
    return $f
}

# '<reasons> [refusal: CLASS,...]' - the classes distinct and sorted; emitted ONLY on a failed verification.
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
        Stop-ResolveTool "orqentra_resolve is not ready $When; failed: $(Format-Refusal $f). Nothing was altered - this tool never creates the role, grants, repairs posture or applies a migration."
    }
    Write-Host "  verified $When : exact bootstrap posture, exactly the committed column matrix, frozen V044 contract (Flyway V044, columns, identity key, U1/U2/U3 + trigram indexes, invoker guard, pg_trgm, FORCE RLS)"
}

function Test-Login {
    param([string]$Password)
    $r = Invoke-Psql -User $Role -Password $Password -TuplesOnly -OverNetwork -SqlBytes ([Text.Encoding]::UTF8.GetBytes('SELECT 1;'))
    return ($r.ExitCode -eq 0)
}

<#
    The DIRECT-LOGIN proof, as orqentra_resolve itself - no SET ROLE, no privileged session. Every probe is
    non-mutating: each refused statement fails at the privilege check before touching a row.
#>
function Assert-DirectLogin {
    param([string]$Password)
    $ok = Invoke-Psql -User $Role -Password $Password -TuplesOnly -OverNetwork -SqlBytes ([Text.Encoding]::UTF8.GetBytes(
        "SELECT session_user || '|' || current_user || '|' || (SELECT rolsuper::text || rolbypassrls::text FROM pg_roles WHERE rolname = current_user) || '|' || (SELECT count(id) FROM public.entity_canonical) || '|' || (SELECT count(id) FROM public.entity_aliases);"))
    if ($ok.ExitCode -ne 0 -or $ok.StdOut.Trim() -ne "$Role|$Role|falsefalse|0|0") {
        Stop-ResolveTool 'Direct login as orqentra_resolve did not prove out (expected session and current user orqentra_resolve, NOSUPERUSER, NOBYPASSRLS, and zero entity rows without tenant context).'
    }
    Write-Host '  direct login (scram, container network address): session_user = current_user = orqentra_resolve, NOSUPERUSER, NOBYPASSRLS; 0 entity rows visible without tenant context (RLS)'

    foreach ($probe in @(
        @{ Name = 'UPDATE a canonical';               Sql = 'UPDATE public.entity_canonical SET name = name WHERE false;' },
        @{ Name = 're-point an alias';                Sql = 'UPDATE public.entity_aliases SET canonical_id = canonical_id WHERE false;' },
        @{ Name = 'DELETE an alias';                  Sql = 'DELETE FROM public.entity_aliases WHERE false;' },
        @{ Name = 'read review metadata';             Sql = 'SELECT reviewed_by FROM public.entity_merge_proposals LIMIT 0;' },
        @{ Name = 'read organizations';               Sql = 'SELECT 1 FROM public.organizations LIMIT 1;' },
        @{ Name = 'read the migration history';       Sql = 'SELECT 1 FROM public.flyway_schema_history LIMIT 1;' },
        @{ Name = 'role escalation';                  Sql = "SET ROLE $OwnerUser;" })) {
        $denied = Invoke-Psql -User $Role -Password $Password -TuplesOnly -OverNetwork -SqlBytes ([Text.Encoding]::UTF8.GetBytes($probe.Sql))
        if ($denied.ExitCode -eq 0 -or $denied.StdErr -notmatch 'permission denied') {
            Stop-ResolveTool "orqentra_resolve was NOT denied: $($probe.Name)."
        }
        Write-Host "  denied as expected: $($probe.Name)"
    }

    if (Test-Login ('wrong-' + [guid]::NewGuid().ToString('N'))) { Stop-ResolveTool 'orqentra_resolve accepted a WRONG password.' }
    Write-Host '  wrong password: refused'
}

# Suppresses statement logging for THIS session only, so the password literal cannot reach the server log even if the
# statement fails. The owner is a superuser; these are session-local settings.
$QuietSession = "SET log_statement = 'none'; SET log_min_error_statement = 'panic'; SET log_min_duration_statement = -1;`n"

switch ($Action) {

    'status' {
        Write-Host ''
        Write-Host 'orqentra_resolve database credential' -ForegroundColor Cyan
        Write-Host "  role             : $Role (literal)"
        Write-Host "  store path       : $StorePath"
        $stored = Read-Credential $StorePath
        Write-Host "  stored           : $(if ($stored) { 'present (decryptable, value not displayed)' } else { 'absent' })"
        $pending = Test-Path -LiteralPath $PendingPath
        Write-Host "  pending rotation : $(if ($pending) { 'PRESENT - a rotation did not finish; re-run -Action rotate-password' } else { 'none' })"
        Write-Host '  activation       : never implied by a stored credential (only scripts/resolve-runtime.ps1 -Action activate)'
        if ($IncludeDatabase) {
            Assert-Target
            $s = Get-State
            $f = @(Get-StateFailures $s)
            Write-Host "  database role    : $(if ($s.RoleExists) { 'present' } else { 'absent' })"
            Write-Host "  role password    : $(if ($s.HasPassword) { 'set' } else { 'not set' })"
            Write-Host "  verification     : $(if ($f.Count -eq 0) { 'exact (posture, column matrix, V044 contract)' } else { 'FAILED: ' + (Format-Refusal $f) })"
            $state = if (-not $s.RoleExists) { 'absent (run the S13-2 bootstrap; this tool never creates the role)' }
                     elseif ($f.Count -gt 0) { 'NOT READY - see verification' }
                     elseif (-not $stored -and -not $s.HasPassword) { 'ready for -Action provision-password' }
                     elseif (-not $stored) { 'MISMATCH - the role has a password but none is stored (recover with rotate-password)' }
                     elseif (-not (Test-Login $stored)) { 'MISMATCH - the stored password does not authenticate (recover with rotate-password)' }
                     else { 'consistent (verified, stored password authenticates over scram)' }
            Write-Host "  state            : $state"
        }
        $stored = $null
        Write-Host ''
    }

    'load' {
        $pw = Read-Credential $StorePath
        if (-not $pw) { Stop-ResolveTool "No orqentra_resolve credential at $StorePath. It is created by -Action provision-password." }
        Set-Item -Path "Env:$EnvVarName" -Value $pw
        $pw = $null
        Write-Host 'orqentra_resolve database credential loaded into THIS process (value not displayed).'
    }

    'provision-password' {
        Assert-Target
        Assert-AuthorityScriptsCommitted
        if (Test-Path -LiteralPath $StorePath) {
            Stop-ResolveTool "An orqentra_resolve credential already exists at $StorePath. Provisioning always uses a FRESH password and never overwrites a stored credential; use -Action rotate-password."
        }
        if (Test-Path -LiteralPath $PendingPath) { Stop-ResolveTool "A pending rotation artifact exists at $PendingPath. Resolve it deliberately before provisioning." }
        Assert-Verified -When 'before provisioning' -RequireNoPassword
        Write-Host "Provisioning the $Role password in database '$Database' (container $PostgresContainer)." -ForegroundColor Cyan

        $pw = New-RolePassword
        # STORE FIRST: if the credential cannot be persisted, the database is never touched.
        try { Write-Credential -Path $StorePath -Password $pw }
        catch { $pw = $null; Stop-ResolveTool "Could not store the new credential at $StorePath. Nothing was changed in the database." }
        Write-Host '  credential stored DPAPI-encrypted (value not displayed)'

        $alter = Invoke-Psql -User $OwnerUser -Password (Get-OwnerPassword) -SqlBytes ([Text.Encoding]::UTF8.GetBytes(
            $QuietSession + "ALTER ROLE $Role PASSWORD '$pw';`n"))
        if ($alter.ExitCode -ne 0) {
            $pw = $null
            Remove-Item -LiteralPath $StorePath -Force -ErrorAction SilentlyContinue
            $left = Test-Path -LiteralPath $StorePath
            Stop-ResolveTool ('ALTER ROLE ... PASSWORD failed. Output withheld because the statement carried the password. ' +
                $(if ($left) { "The stored credential could NOT be removed - delete $StorePath deliberately." } else { 'The stored credential was removed; nothing is left behind.' }))
        }
        Write-Host '  password set on the bootstrapped role (attributes and grants untouched)'
        Assert-Verified -When 'after provisioning' -RequirePassword
        Assert-DirectLogin -Password $pw
        $pw = $null
        Write-Host 'orqentra_resolve password provisioned and proven. Nothing was activated.' -ForegroundColor Green
    }

    'rotate-password' {
        Assert-Target
        Assert-AuthorityScriptsCommitted
        Assert-Verified -When 'before rotation' -RequirePassword
        $old = Read-Credential $StorePath
        $pw = New-RolePassword
        if ($old -and $pw -ceq $old) { Stop-ResolveTool 'Rotation produced the previous password. Nothing was changed.' }

        # STAGE: the new secret is persisted (pending) BEFORE the database changes.
        try { Write-Credential -Path $PendingPath -Password $pw }
        catch { $pw = $null; Stop-ResolveTool "Could not stage the new credential at $PendingPath. Nothing was changed in the database." }

        $alter = Invoke-Psql -User $OwnerUser -Password (Get-OwnerPassword) -SqlBytes ([Text.Encoding]::UTF8.GetBytes(
            $QuietSession + "ALTER ROLE $Role PASSWORD '$pw';`n"))
        if ($alter.ExitCode -ne 0) {
            $pw = $null
            Remove-Item -LiteralPath $PendingPath -Force -ErrorAction SilentlyContinue
            Stop-ResolveTool 'ALTER ROLE ... PASSWORD failed. Output withheld because the statement carried the password. The stored credential and the database were not changed.'
        }
        try { Move-Item -LiteralPath $PendingPath -Destination $StorePath -Force -ErrorAction Stop }
        catch {
            $pw = $null
            Stop-ResolveTool "The database now holds the NEW password, but promoting it from $PendingPath failed. The pending file holds the live password; re-run -Action rotate-password to converge."
        }
        Write-Host '  password replaced on the role and stored DPAPI-encrypted (not displayed); attributes and grants untouched'

        Assert-Verified -When 'after rotation' -RequirePassword
        Assert-DirectLogin -Password $pw
        if ($old) {
            if (Test-Login $old) { Stop-ResolveTool 'The PREVIOUS orqentra_resolve password still authenticates after rotation.' }
            Write-Host '  previous password: refused'
        }
        $pw = $null; $old = $null
        Write-Host 'orqentra_resolve password rotated. A running persistent resolver keeps its old settings until scripts/resolve-runtime.ps1 -Action activate recreates it.' -ForegroundColor Green
    }

    'verify-role' {
        Assert-Target
        Assert-AuthorityScriptsCommitted
        Assert-Verified -When 'now' -RequirePassword
        $pw = Read-Credential $StorePath
        if (-not $pw) { Stop-ResolveTool "No stored orqentra_resolve credential at $StorePath to prove the login with." }
        Assert-DirectLogin -Password $pw
        $pw = $null
        Write-Host 'orqentra_resolve verified.' -ForegroundColor Green
    }
}
