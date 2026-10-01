<#
.SYNOPSIS
    Runtime Event-Type H1c-F2a — real-PostgreSQL proof of the orqentra_event_type_fence owner bootstrap
    (infra/docker/postgres/operator/orqentra_event_type_fence_grants.sql).

.DESCRIPTION
    DISPOSABLE ONLY. Starts its own labelled postgres:16-alpine container on its own network (no published port),
    applies the repository's Flyway chain V001 -> V041, then drives the COMMITTED bootstrap script through every case:

      fresh role created with the exact posture; idempotent second run; LOGIN / SUPERUSER / BYPASSRLS / CREATEDB /
      CREATEROLE / REPLICATION drift REFUSED (never silently kept); INHERIT drift normalized to NOINHERIT; a membership
      in either direction refused (including a runtime role made a member of the fence role); a password refused;
      a broad table grant, a schema CREATE grant and unrelated object ownership refused; no other role's posture or
      grants changed; no V042 object exists.

    Real development is never contacted: every statement goes through `docker exec` into the container this run
    created and labelled, and the harness refuses to continue unless the cluster is provably fresh.
#>
[CmdletBinding()]
param()

$ErrorActionPreference = 'Continue'
$RepoRoot = Split-Path -Parent $PSScriptRoot

$Container = 'orqentra-event-type-fence-role-disposable'
$Network   = 'orqentra-event-type-fence-role-net'
$Label     = 'orqentra.harness=event-type-fence-role'
$Owner     = 'orqentra_dev'                       # V020 addresses the migration owner by this name
$Db        = 'orqentra_fence_role_test'
$Role      = 'orqentra_event_type_fence'          # the REAL name - safe only because this cluster is disposable
$DevPg     = 'orqentra-postgres'                  # named ONLY so the guard below can refuse it
$Script    = Join-Path $RepoRoot 'infra\docker\postgres\operator\orqentra_event_type_fence_grants.sql'
$InitDir   = Join-Path $RepoRoot 'infra\docker\postgres\init'

if ($Container -eq $DevPg -or $Db -notmatch '_test$' -or $Container -notmatch 'disposable$') {
    throw 'Refusing to run: the target is not unmistakably disposable.'
}

$script:Failures = 0
$script:Checks   = 0
function Check {
    param([string]$Name, [bool]$Ok, [string]$Detail)
    $script:Checks++
    if ($Ok) { Write-Host "  PASS  $Name" -ForegroundColor Green }
    else {
        Write-Host "  FAIL  $Name" -ForegroundColor Red
        if ($Detail) { Write-Host "        $Detail" -ForegroundColor DarkGray }
        $script:Failures++
    }
}

$OwnerPw = 'owner-' + [guid]::NewGuid().ToString('N')

function OwnerSql {
    param([string]$Statement)
    $env:PGPASSWORD = $OwnerPw
    $a = @('exec', '-e', 'PGPASSWORD', $Container, 'psql', '-h', '127.0.0.1', '-U', $Owner, '-d', $Db,
           '-v', 'ON_ERROR_STOP=1', '-qAt', '-c', $Statement)
    $out = (& docker @a 2>&1 | ForEach-Object { "$_" } | Out-String).Trim()
    $env:PGPASSWORD = $null
    return $out
}

function OwnerStdin {
    param([string]$Sql)
    $env:PGPASSWORD = $OwnerPw
    $a = @('exec', '-e', 'PGPASSWORD', '-i', $Container, 'psql', '-h', '127.0.0.1', '-U', $Owner, '-d', $Db,
           '-v', 'ON_ERROR_STOP=1', '-f', '-')
    $out = ($Sql | & docker @a 2>&1 | ForEach-Object { "$_" } | Out-String)
    $code = $LASTEXITCODE
    $env:PGPASSWORD = $null
    return [pscustomobject]@{ Output = $out; ExitCode = $code }
}

# The committed script, byte-for-byte, on stdin.
function Bootstrap { return OwnerStdin ([IO.File]::ReadAllText($Script)) }

function Remove-Disposable {
    $ids = & docker ps -aq --filter "label=$Label" 2>$null
    foreach ($id in @($ids)) { if ($id) { & docker rm -f $id 2>&1 | Out-Null } }
    & docker network rm $Network 2>&1 | Out-Null
}

# The exact posture, as one comparable line.
$PostureSql = @"
SELECT rolcanlogin || '|' || rolsuper || '|' || rolbypassrls || '|' || rolcreatedb || '|' || rolcreaterole
       || '|' || rolreplication || '|' || rolinherit
       || '|' || (SELECT count(*) FROM pg_auth_members m WHERE m.member = r.oid OR m.roleid = r.oid)
       || '|' || (SELECT (rolpassword IS NULL)::text FROM pg_authid a WHERE a.oid = r.oid)
  FROM pg_roles r WHERE rolname = '$Role'
"@
$ExactPosture = 'false|false|false|false|false|false|false|0|true'

# Everything the role owns or explicitly holds - must be empty before V042.
$SurfaceSql = @"
SELECT (SELECT count(*) FROM pg_class WHERE relowner = r.oid)
     + (SELECT count(*) FROM pg_namespace WHERE nspowner = r.oid)
     + (SELECT count(*) FROM pg_proc WHERE proowner = r.oid)
     + (SELECT count(*) FROM pg_type WHERE typowner = r.oid)
     || '|' ||
       (SELECT count(*) FROM pg_class c, LATERAL aclexplode(c.relacl) a WHERE a.grantee = r.oid)
     + (SELECT count(*) FROM pg_attribute t, LATERAL aclexplode(t.attacl) a WHERE a.grantee = r.oid)
     + (SELECT count(*) FROM pg_namespace n, LATERAL aclexplode(n.nspacl) a WHERE a.grantee = r.oid)
     + (SELECT count(*) FROM pg_database d, LATERAL aclexplode(d.datacl) a WHERE a.grantee = r.oid)
     || '|' || has_schema_privilege(r.oid, 'public', 'CREATE')
  FROM pg_roles r WHERE rolname = '$Role'
"@

# Other roles' posture and explicit grants, to prove the bootstrap touches nothing else.
$OthersSql = @"
SELECT string_agg(rolname || ':' || rolcanlogin || rolsuper || rolbypassrls || rolinherit, ',' ORDER BY rolname)
       || '#' ||
       coalesce((SELECT string_agg(c.relname || ':' || g.rolname || ':' || a.privilege_type, ',' ORDER BY 1)
                   FROM pg_class c, LATERAL aclexplode(c.relacl) a JOIN pg_roles g ON g.oid = a.grantee
                  WHERE g.rolname IN ('orqentra_api', 'orqentra_ingest', 'orqentra_validate')), '')
  FROM pg_roles WHERE rolname IN ('orqentra_api', 'orqentra_ingest', 'orqentra_validate', '$Owner')
"@

function Expect-Refusal {
    param([string]$Name, [string]$Arrange, [string]$Restore, [string]$MessagePattern)
    $null = OwnerSql $Arrange
    $before = OwnerSql $PostureSql
    $r = Bootstrap
    Check "$Name is REFUSED" (($r.ExitCode -ne 0) -and ($r.Output -match $MessagePattern)) ($r.Output -split "`n" | Where-Object { $_ -match 'ERROR' } | Select-Object -First 1)
    Check "$Name refusal changed nothing (one transaction)" ((OwnerSql $PostureSql) -eq $before)
    $null = OwnerSql $Restore
    Check "after restoring, the role is exact again ($Name)" ((OwnerSql $PostureSql) -eq $ExactPosture)
}

try {
    Write-Host ''
    Write-Host '=== 0. Pre-flight ===' -ForegroundColor Cyan
    Check 'committed bootstrap script is present' (Test-Path -LiteralPath $Script)
    Write-Host "  script SHA-256: $((Get-FileHash -LiteralPath $Script -Algorithm SHA256).Hash.ToLowerInvariant())"
    if ($script:Failures -gt 0) { throw 'Pre-flight failed.' }
    Remove-Disposable

    Write-Host ''
    Write-Host '=== 1. Disposable cluster (no published port) ===' -ForegroundColor Cyan
    & docker network create --label $Label $Network 2>&1 | Out-Null
    $env:POSTGRES_PASSWORD = $OwnerPw
    $startedId = (& docker run -d --name $Container --label $Label --network $Network `
        -e "POSTGRES_USER=$Owner" -e 'POSTGRES_PASSWORD' -e "POSTGRES_DB=$Db" `
        -v "${InitDir}:/docker-entrypoint-initdb.d:ro" postgres:16-alpine 2>&1 | ForEach-Object { "$_" } | Out-String).Trim()
    $env:POSTGRES_PASSWORD = $null
    $ready = $false
    for ($i = 0; $i -lt 90 -and -not $ready; $i++) { Start-Sleep -Milliseconds 1000; $ready = ((OwnerSql 'SELECT 1') -eq '1') }
    Check 'disposable cluster accepts connections' $ready
    $inspectId = (& docker inspect -f '{{.Id}}' $Container 2>&1 | ForEach-Object { "$_" } | Out-String).Trim()
    $ports = (& docker inspect -f '{{json .HostConfig.PortBindings}}' $Container 2>&1 | ForEach-Object { "$_" } | Out-String).Trim()
    Check 'the container spoken to is the one this run started' ($startedId -and $inspectId -eq $startedId)
    Check "the container publishes no host port (found $ports)" ($ports -in '{}', 'null')
    Check 'the cluster is fresh: no real-development `orqentra` database' ((OwnerSql "SELECT count(*) FROM pg_database WHERE datname = 'orqentra'") -eq '0')
    Check 'the fence role does not exist before the run' ((OwnerSql "SELECT count(*) FROM pg_roles WHERE rolname = '$Role'") -eq '0')
    if ($script:Failures -gt 0) { throw 'Refusing to continue: the cluster is not provably disposable.' }

    Write-Host ''
    Write-Host '=== 2. Flyway V001 -> V041 (pinned: this proves the bootstrap BEFORE V042, which refuses without it) ===' -ForegroundColor Cyan
    $env:FLYWAY_PASSWORD = $OwnerPw
    $flywayOut = & docker run --rm -e FLYWAY_PASSWORD --network $Network `
        -v "$RepoRoot\migrations\postgresql:/flyway/sql:ro" flyway/flyway:10 `
        "-url=jdbc:postgresql://${Container}:5432/$Db" "-user=$Owner" '-connectRetries=10' '-target=041' migrate 2>&1 | ForEach-Object { "$_" } | Out-String
    $env:FLYWAY_PASSWORD = $null
    Check 'Flyway chain applied without error' ($flywayOut -notmatch '(?m)^ERROR')
    Check 'disposable head is V041' ((OwnerSql 'SELECT max(version) FROM flyway_schema_history WHERE success') -eq '041')

    # Stand-ins for the runtime roles, with a representative grant each, to prove the bootstrap leaves them alone.
    $null = OwnerStdin @"
CREATE ROLE orqentra_api NOLOGIN; CREATE ROLE orqentra_ingest NOLOGIN; CREATE ROLE orqentra_validate NOLOGIN;
GRANT SELECT ON connectors TO orqentra_api; GRANT SELECT ON connectors TO orqentra_ingest;
GRANT SELECT (id, organization_id, source_system, event_type_definitions) ON connectors TO orqentra_validate;
"@
    $othersBefore = OwnerSql $OthersSql

    Write-Host ''
    Write-Host '=== 3. Fresh bootstrap ===' -ForegroundColor Cyan
    $fresh = Bootstrap
    Check 'bootstrap succeeds on a cluster without the role' ($fresh.ExitCode -eq 0) $fresh.Output
    Check "exact posture: NOLOGIN NOSUPERUSER NOBYPASSRLS NOCREATEDB NOCREATEROLE NOREPLICATION NOINHERIT, no membership, no password" ((OwnerSql $PostureSql) -eq $ExactPosture) (OwnerSql $PostureSql)
    Check 'owns nothing, holds no explicit privilege, cannot CREATE in public' ((OwnerSql $SurfaceSql) -eq '0|0|false') (OwnerSql $SurfaceSql)
    Check 'connection limit untouched and no expiry set' ((OwnerSql "SELECT rolconnlimit || '|' || coalesce(rolvaliduntil::text, 'none') FROM pg_roles WHERE rolname = '$Role'") -eq '-1|none')

    Write-Host ''
    Write-Host '=== 4. Idempotency ===' -ForegroundColor Cyan
    $oidBefore = OwnerSql "SELECT oid FROM pg_roles WHERE rolname = '$Role'"
    $again = Bootstrap
    Check 'a second run succeeds' ($again.ExitCode -eq 0) $again.Output
    Check 'and changes nothing material (same role oid, same posture, same surface)' (
        (OwnerSql "SELECT oid FROM pg_roles WHERE rolname = '$Role'") -eq $oidBefore -and (OwnerSql $PostureSql) -eq $ExactPosture -and (OwnerSql $SurfaceSql) -eq '0|0|false')

    Write-Host ''
    Write-Host '=== 5. Dangerous drift is refused, never silently kept ===' -ForegroundColor Cyan
    Expect-Refusal 'LOGIN drift'       "ALTER ROLE $Role LOGIN"       "ALTER ROLE $Role NOLOGIN"       'has LOGIN'
    Expect-Refusal 'SUPERUSER drift'   "ALTER ROLE $Role SUPERUSER"   "ALTER ROLE $Role NOSUPERUSER"   'is SUPERUSER'
    Expect-Refusal 'BYPASSRLS drift'   "ALTER ROLE $Role BYPASSRLS"   "ALTER ROLE $Role NOBYPASSRLS"   'has BYPASSRLS'
    Expect-Refusal 'CREATEDB drift'    "ALTER ROLE $Role CREATEDB"    "ALTER ROLE $Role NOCREATEDB"    'has CREATEDB'
    Expect-Refusal 'CREATEROLE drift'  "ALTER ROLE $Role CREATEROLE"  "ALTER ROLE $Role NOCREATEROLE"  'has CREATEROLE'
    Expect-Refusal 'REPLICATION drift' "ALTER ROLE $Role REPLICATION" "ALTER ROLE $Role NOREPLICATION" 'has REPLICATION'
    Expect-Refusal 'a password'        "ALTER ROLE $Role PASSWORD 'harness-only-not-a-secret'" "ALTER ROLE $Role PASSWORD NULL" 'has a password'

    $null = OwnerSql 'CREATE ROLE orqentra_fence_harness_parent NOLOGIN'
    # Matched against the bootstrap's OWN refusal text, not the posture contract's, so each layer is proved separately.
    Expect-Refusal 'membership of the fence role in another role' "GRANT orqentra_fence_harness_parent TO $Role" "REVOKE orqentra_fence_harness_parent FROM $Role" 'as member or as granted role'
    Expect-Refusal 'a runtime role made a member of the fence role' "GRANT $Role TO orqentra_api" "REVOKE $Role FROM orqentra_api" 'as member or as granted role'
    Expect-Refusal 'a broad table grant' "GRANT SELECT ON connectors TO $Role" "REVOKE SELECT ON connectors FROM $Role" 'explicit privilege'
    Expect-Refusal 'a column grant' "GRANT SELECT (id) ON connectors TO $Role" "REVOKE SELECT (id) ON connectors FROM $Role" 'explicit privilege'
    Expect-Refusal 'a schema CREATE grant' "GRANT CREATE ON SCHEMA public TO $Role" "REVOKE CREATE ON SCHEMA public FROM $Role" 'explicit privilege'
    Expect-Refusal 'unrelated object ownership' "CREATE TABLE public.fence_harness_owned (x int); ALTER TABLE public.fence_harness_owned OWNER TO $Role" 'DROP TABLE public.fence_harness_owned' 'owns an object'
    # A sequence has no pg_type row and no ACL: only the relation-ownership arm can see it.
    Expect-Refusal 'an unrelated sequence owned' "CREATE SEQUENCE public.fence_harness_seq; ALTER SEQUENCE public.fence_harness_seq OWNER TO $Role" 'DROP SEQUENCE public.fence_harness_seq' 'owns an object'
    Expect-Refusal 'an unrelated function owned' "CREATE FUNCTION public.fence_harness_fn() RETURNS int LANGUAGE sql AS 'SELECT 1'; ALTER FUNCTION public.fence_harness_fn() OWNER TO $Role" 'DROP FUNCTION public.fence_harness_fn()' 'owns an object'

    Write-Host ''
    Write-Host '=== 6. INHERIT is the one normalized drift ===' -ForegroundColor Cyan
    $null = OwnerSql "ALTER ROLE $Role INHERIT"
    $inh = Bootstrap
    Check 'INHERIT drift: bootstrap succeeds' ($inh.ExitCode -eq 0) $inh.Output
    Check 'and the final posture is NOINHERIT, otherwise exact' ((OwnerSql $PostureSql) -eq $ExactPosture)

    Write-Host ''
    Write-Host '=== 7. Nothing else touched; no V042 ===' -ForegroundColor Cyan
    Check "the runtime stand-ins' posture and grants are byte-identical" ((OwnerSql $OthersSql) -eq $othersBefore) (OwnerSql $OthersSql)
    Check 'the migration identity is unchanged (still the superuser owner of the schema)' ((OwnerSql "SELECT rolsuper FROM pg_roles WHERE rolname = '$Owner'") -eq 't')
    Check 'no V042 in the migration history' ((OwnerSql "SELECT count(*) FROM flyway_schema_history WHERE version = '042'") -eq '0')
    Check 'no fence column on connectors' ((OwnerSql "SELECT count(*) FROM information_schema.columns WHERE table_name = 'connectors' AND column_name = 'event_type_fence_generation'") -eq '0')
    Check 'no fence history table' ((OwnerSql "SELECT count(*) FROM pg_class WHERE relname = 'connector_event_type_declaration_generations'") -eq '0')
    Check 'no fence functions' ((OwnerSql "SELECT count(*) FROM pg_proc WHERE proname LIKE 'event\_type\_fence\_%'") -eq '0')

    Write-Host ''
    Write-Host '=== 8. The posture contract refuses an absent role ===' -ForegroundColor Cyan
    $contract = ([regex]::Match([IO.File]::ReadAllText($Script), '(?s)-- BEGIN EVENT-TYPE FENCE ROLE POSTURE CONTRACT.*?-- END EVENT-TYPE FENCE ROLE POSTURE CONTRACT')).Value
    Check 'the contract block is present' ($contract.Length -gt 0)
    $null = OwnerSql "DROP ROLE $Role"
    $absent = OwnerStdin $contract
    Check 'the contract alone refuses when the role is absent (what V042 will do)' (($absent.ExitCode -ne 0) -and ($absent.Output -match 'does not exist'))
    $null = OwnerSql "CREATE ROLE $Role NOLOGIN NOSUPERUSER NOBYPASSRLS NOCREATEDB NOCREATEROLE NOREPLICATION INHERIT"
    $inherit = OwnerStdin $contract
    Check 'the contract alone refuses an INHERIT role (V042 never normalizes)' (($inherit.ExitCode -ne 0) -and ($inherit.Output -match 'exact posture'))
}
finally {
    Write-Host ''
    Write-Host '=== Cleanup ===' -ForegroundColor Cyan
    Remove-Disposable
    Check 'disposable cluster removed' (-not (& docker ps -aq --filter "label=$Label" 2>$null))
    $OwnerPw = $null
    Write-Host ''
    if ($script:Failures -eq 0) { Write-Host "ALL $($script:Checks) CHECKS PASSED" -ForegroundColor Green }
    else { Write-Host "$($script:Failures) of $($script:Checks) CHECKS FAILED" -ForegroundColor Red }
}
exit ([int]($script:Failures -gt 0))
