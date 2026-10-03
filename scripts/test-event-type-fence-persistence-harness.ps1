<#
.SYNOPSIS
    Runtime Event-Type H1c-F2 - real-PostgreSQL proof of V042 (event-type fence persistence).

.DESCRIPTION
    DISPOSABLE ONLY. Starts its own labelled postgres:16-alpine container on its own network (no published port) and
    proves, against the COMMITTED migration chain and the COMMITTED F2a bootstrap script:

      upgrade from a representative V041 database; V042 refused when the fence owner is absent, LOGIN, BYPASSRLS,
      SUPERUSER, INHERIT or holds a membership, and when the migration identity is not a superuser; the
      bootstrap-then-migrate path; a second migrate is a no-op and flyway validate passes; a fresh V001 -> V042
      chain; the exact ownership and privilege posture (no temporary CREATE left behind, functions owned by and
      executing as the fence owner); the F2a bootstrap accepts the post-V042 posture; the epoch backfill; every
      classification case and trigger semantic; trigger-failure rollback; superseded immutability; the
      one-current-row invariant; the BIGINT boundary; hash parity; SQL / H1a parser parity over the shared vector
      table; RLS and adversarial security.

    The connector rows seeded here include deliberately malformed declarations (ContractFixtures convention: they
    exist to prove unusable declarations are classified fail-closed), so this file is exempt from the fixture gate.

    Real development is never contacted: every statement goes through `docker exec` into the container this run
    created and labelled, and the harness refuses to continue unless the cluster is provably fresh.
#>
[CmdletBinding()]
param([switch]$Keep)   # -Keep leaves the disposable container running for diagnosis

$ErrorActionPreference = 'Continue'
$OutputEncoding = New-Object Text.UTF8Encoding $false
$RepoRoot = Split-Path -Parent $PSScriptRoot

$Container  = 'orqentra-event-type-fence-persistence-disposable'
$Network    = 'orqentra-event-type-fence-persistence-net'
$Label      = 'orqentra.harness=event-type-fence-persistence'
$Owner      = 'orqentra_dev'                       # V020 addresses the migration owner by this name
$UpgradeDb  = 'orqentra_fence_upgrade_test'
$FreshDb    = 'orqentra_fence_fresh_test'
$Role       = 'orqentra_event_type_fence'           # the REAL name - safe only because this cluster is disposable
$History    = 'connector_event_type_declaration_generations'
$DevPg      = 'orqentra-postgres'                   # named ONLY so the guard below can refuse it
$Bootstrap  = Join-Path $RepoRoot 'infra\docker\postgres\operator\orqentra_event_type_fence_grants.sql'
$V042       = Join-Path $RepoRoot 'migrations\postgresql\V042__event_type_fence_persistence.sql'
$InitDir    = Join-Path $RepoRoot 'infra\docker\postgres\init'
$Vectors    = Join-Path $RepoRoot 'services\orqentra-api\tests\OrqentraApi.Tests\Migration\EventTypeFenceParityVectors.json'

if ($Container -eq $DevPg -or $UpgradeDb -notmatch '_test$' -or $FreshDb -notmatch '_test$' -or $Container -notmatch 'disposable$') {
    throw 'Refusing to run: the target is not unmistakably disposable.'
}

$OrgA = '0f000000-0000-4000-8000-00000000000a'
$OrgB = '0f000000-0000-4000-8000-00000000000b'
$ConA = '0f000000-0000-4000-8000-0000000000a1'   # Odoo, usable
$ConC = '0f000000-0000-4000-8000-0000000000a2'   # Business Central, usable
$ConL = '0f000000-0000-4000-8000-0000000000a3'   # legacy column default '{}', unusable
$ConU = '0f000000-0000-4000-8000-0000000000a4'   # non-ASCII identifiers (hash parity)
$ConB = '0f000000-0000-4000-8000-0000000000b1'   # Odoo, org B
$ConE = '0f000000-0000-4000-8000-0000000000b2'   # '[]', unusable, org B
$ConN = '0f000000-0000-4000-8000-0000000000a5'   # inserted after V042 by the runtime stand-in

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

# Runs SQL on stdin as the owner; returns output and exit code. ON_ERROR_STOP: the first error ends the script, and
# the session (with any open transaction) ends with it.
function Run {
    param([string]$Sql, [string]$Db = $UpgradeDb)
    $env:PGPASSWORD = $OwnerPw
    $a = @('exec', '-e', 'PGPASSWORD', '-i', $Container, 'psql', '-h', '127.0.0.1', '-U', $Owner, '-d', $Db,
           '-v', 'ON_ERROR_STOP=1', '-qAt', '-f', '-')
    $out = ($Sql | & docker @a 2>&1 | ForEach-Object { "$_" } | Out-String).Trim()
    $code = $LASTEXITCODE
    $env:PGPASSWORD = $null
    return [pscustomobject]@{ Output = $out; ExitCode = $code }
}
function Q { param([string]$Sql, [string]$Db = $UpgradeDb) return (Run $Sql $Db).Output }
function FirstError { param($R) return (($R.Output -split "`n" | Where-Object { $_ -match 'ERROR' } | Select-Object -First 1)) }

function Flyway {
    param([string]$Db, [string[]]$Extra)
    $env:FLYWAY_PASSWORD = $OwnerPw
    $fwArgs = @('run', '--rm', '-e', 'FLYWAY_PASSWORD', '--network', $Network,
                '-v', "$RepoRoot\migrations\postgresql:/flyway/sql:ro", 'flyway/flyway:10',
                "-url=jdbc:postgresql://${Container}:5432/$Db", "-user=$Owner", '-connectRetries=10') + $Extra
    $out = & docker @fwArgs 2>&1 | ForEach-Object { "$_" } | Out-String
    $env:FLYWAY_PASSWORD = $null
    return $out
}
function Head { param([string]$Db = $UpgradeDb) return (Q 'SELECT max(version) FROM flyway_schema_history WHERE success' $Db) }
function FlywayError { param([string]$Out) return (($Out -split "`n" | Where-Object { $_ -match 'ERROR|Message' } | Select-Object -First 2) -join ' / ') }

function Remove-Disposable {
    $ids = & docker ps -aq --filter "label=$Label" 2>$null
    foreach ($id in @($ids)) { if ($id) { & docker rm -f $id 2>&1 | Out-Null } }
    & docker network rm $Network 2>&1 | Out-Null
}

# Lowercase hex SHA-256 of bytes - the algorithm of RepairPlanner.Sha256Of (SHA-256 over the UTF-8 bytes).
function Sha256Hex { param([byte[]]$Bytes)
    $sha = [Security.Cryptography.SHA256]::Create()
    try { return (($sha.ComputeHash($Bytes) | ForEach-Object { $_.ToString('x2') }) -join '') } finally { $sha.Dispose() }
}
function HexToBytes { param([string]$Hex)
    $b = New-Object byte[] ($Hex.Length / 2)
    for ($i = 0; $i -lt $b.Length; $i++) { $b[$i] = [Convert]::ToByte($Hex.Substring(2 * $i, 2), 16) }
    return ,$b
}
function Utf8Hex { param([string]$Text) return (([Text.Encoding]::UTF8.GetBytes($Text) | ForEach-Object { $_.ToString('x2') }) -join '') }
function SqlLit { param([string]$Text) return "'" + $Text.Replace("'", "''") + "'" }

# Session prefixes. The runtime stand-ins are NOLOGIN roles entered with SET ROLE from the owner session: privilege
# checks and RLS apply to current_user, which is exactly what is being proved.
function AsApi { param([string]$Org) if ($Org) { return "SET ROLE orqentra_api; SET app.current_organization_id = '$Org';" } return 'SET ROLE orqentra_api;' }
function AsReader { param([string]$Org) if ($Org) { return "SET ROLE orqentra_fence_harness_reader; SET app.current_organization_id = '$Org';" } return 'SET ROLE orqentra_fence_harness_reader;' }

$Gen     = { param([string]$Id) Q "SELECT event_type_fence_generation FROM connectors WHERE id = '$Id'" }
$Lineage = { param([string]$Id) Q "SELECT string_agg(fence_generation || ':' || (superseded_at IS NULL) || ':' || md5(event_type_definitions::text) || ':' || declaration_sha256 || ':' || opened_at || ':' || coalesce(superseded_at::text, '-'), ',' ORDER BY fence_generation) FROM $History WHERE connector_id = '$Id'" }
$Current = { param([string]$Id) Q "SELECT fence_generation || '|' || md5(event_type_definitions::text) FROM $History WHERE connector_id = '$Id' AND superseded_at IS NULL" }
$Decl    = { param([string]$Id) Q "SELECT md5(event_type_definitions::text) FROM connectors WHERE id = '$Id'" }

$PostureSql = @"
SELECT rolcanlogin || '|' || rolsuper || '|' || rolbypassrls || '|' || rolcreatedb || '|' || rolcreaterole
       || '|' || rolreplication || '|' || rolinherit
       || '|' || (SELECT count(*) FROM pg_auth_members m WHERE m.member = r.oid OR m.roleid = r.oid)
       || '|' || (SELECT (rolpassword IS NULL)::text FROM pg_authid a WHERE a.oid = r.oid)
  FROM pg_roles r WHERE rolname = '$Role'
"@
$ExactPosture = 'false|false|false|false|false|false|false|0|true'

$OthersSql = @"
SELECT coalesce((SELECT string_agg(c.relname || ':' || g.rolname || ':' || a.privilege_type, ',' ORDER BY 1)
                   FROM pg_class c, LATERAL aclexplode(c.relacl) a JOIN pg_roles g ON g.oid = a.grantee
                  WHERE g.rolname IN ('orqentra_api', 'orqentra_ingest', 'orqentra_validate')), '')
       || '#' ||
       coalesce((SELECT string_agg(c.relname || '.' || t.attname || ':' || g.rolname || ':' || a.privilege_type, ',' ORDER BY 1)
                   FROM pg_attribute t JOIN pg_class c ON c.oid = t.attrelid, LATERAL aclexplode(t.attacl) a
                   JOIN pg_roles g ON g.oid = a.grantee
                  WHERE g.rolname IN ('orqentra_api', 'orqentra_ingest', 'orqentra_validate')), '')
"@

$NoFenceObjectsSql = @"
SELECT (SELECT count(*) FROM information_schema.columns WHERE table_name = 'connectors' AND column_name = 'event_type_fence_generation')
     + (SELECT count(*) FROM pg_class WHERE relname = '$History')
     + (SELECT count(*) FROM pg_proc WHERE proname LIKE 'event\_type\_fence\_%')
     + (SELECT count(*) FROM pg_trigger WHERE tgname LIKE 'event\_type\_fence\_%')
"@

$InsertSql = "INSERT INTO connectors (id, organization_id, connector_type, source_system, credential_ref, transport_mode, event_type_definitions) VALUES"

try {
    Write-Host ''
    Write-Host '=== 0. Pre-flight ===' -ForegroundColor Cyan
    foreach ($f in $Bootstrap, $V042, $Vectors) { Check "present: $(Split-Path -Leaf $f)" (Test-Path -LiteralPath $f) }
    Write-Host "  V042 SHA-256:      $((Get-FileHash -LiteralPath $V042 -Algorithm SHA256).Hash.ToLowerInvariant())"
    Write-Host "  bootstrap SHA-256: $((Get-FileHash -LiteralPath $Bootstrap -Algorithm SHA256).Hash.ToLowerInvariant())"
    if ($script:Failures -gt 0) { throw 'Pre-flight failed.' }
    Remove-Disposable

    Write-Host ''
    Write-Host '=== 1. Disposable cluster (no published port) ===' -ForegroundColor Cyan
    & docker network create --label $Label $Network 2>&1 | Out-Null
    $env:POSTGRES_PASSWORD = $OwnerPw
    $startedId = (& docker run -d --name $Container --label $Label --network $Network `
        -e "POSTGRES_USER=$Owner" -e 'POSTGRES_PASSWORD' -e "POSTGRES_DB=$UpgradeDb" `
        -v "${InitDir}:/docker-entrypoint-initdb.d:ro" postgres:16-alpine 2>&1 | ForEach-Object { "$_" } | Out-String).Trim()
    $env:POSTGRES_PASSWORD = $null
    $ready = $false
    for ($i = 0; $i -lt 90 -and -not $ready; $i++) { Start-Sleep -Milliseconds 1000; $ready = ((Q 'SELECT 1') -eq '1') }
    Check 'disposable cluster accepts connections' $ready
    $inspectId = (& docker inspect -f '{{.Id}}' $Container 2>&1 | ForEach-Object { "$_" } | Out-String).Trim()
    $ports = (& docker inspect -f '{{json .HostConfig.PortBindings}}' $Container 2>&1 | ForEach-Object { "$_" } | Out-String).Trim()
    Check 'the container spoken to is the one this run started' ($startedId -and $inspectId -eq $startedId)
    Check "the container publishes no host port (found $ports)" ($ports -in '{}', 'null')
    Check 'the cluster is fresh: no real-development `orqentra` database' ((Q "SELECT count(*) FROM pg_database WHERE datname = 'orqentra'") -eq '0')
    Check 'the fence role does not exist before the run' ((Q "SELECT count(*) FROM pg_roles WHERE rolname = '$Role'") -eq '0')
    if ($script:Failures -gt 0) { throw 'Refusing to continue: the cluster is not provably disposable.' }

    Write-Host ''
    Write-Host '=== 2. A representative V041 database ===' -ForegroundColor Cyan
    $fw = Flyway $UpgradeDb @('-target=041', 'migrate')
    Check 'Flyway V001 -> V041 applied without error' ($fw -notmatch '(?m)^ERROR')
    Check 'head is V041' ((Head) -eq '041')

    # The non-ASCII declaration is built with chr() so no file, console or pipe encoding can alter it in transit:
    # U+00E9, U+00FC, U+53D7 U+6CE8, U+1F680.
    $seed = Run @"
CREATE ROLE orqentra_api NOLOGIN; CREATE ROLE orqentra_ingest NOLOGIN; CREATE ROLE orqentra_validate NOLOGIN;
GRANT SELECT, INSERT, UPDATE ON connectors TO orqentra_api; GRANT SELECT ON connectors TO orqentra_ingest;
GRANT SELECT (id, organization_id, source_system, event_type_definitions) ON connectors TO orqentra_validate;
INSERT INTO organizations (id, name, slug, region, plan_id)
SELECT '$OrgA', 'Fence Org A', 'fence-org-a', 'eu-west', id FROM tenant_plans ORDER BY id LIMIT 1;
INSERT INTO organizations (id, name, slug, region, plan_id)
SELECT '$OrgB', 'Fence Org B', 'fence-org-b', 'eu-west', id FROM tenant_plans ORDER BY id LIMIT 1;
$InsertSql
  ('$ConA', '$OrgA', 'erp', 'odoo', 'vault://fence-harness/a1', 'polling',
    '[{"event_type":"sale_order_created","default_category":"commercial"},{"event_type":"sale_order_confirmed","default_category":"commercial"}]'::jsonb),
  ('$ConC', '$OrgA', 'erp', 'dynamics365_business_central', 'vault://fence-harness/a2', 'polling',
    '[{"event_type":"sales_order_upserted","default_category":"commercial"},{"event_type":"inventory_ledger_entry_upserted","default_category":"inventory"}]'::jsonb),
  ('$ConU', '$OrgA', 'erp', 'odoo', 'vault://fence-harness/a4', 'polling',
    pg_catalog.jsonb_build_array(pg_catalog.jsonb_build_object('event_type', 'caf' || chr(233) || '_' || chr(252)),
                                 pg_catalog.jsonb_build_object('event_type', chr(21463) || chr(27880)),
                                 pg_catalog.jsonb_build_object('event_type', chr(128640)))),
  ('$ConB', '$OrgB', 'erp', 'odoo', 'vault://fence-harness/b1', 'polling',
    '[{"event_type":"sale_order_created","default_category":"commercial"}]'::jsonb),
  ('$ConE', '$OrgB', 'erp', 'odoo', 'vault://fence-harness/b2', 'polling', '[]'::jsonb);
INSERT INTO connectors (id, organization_id, connector_type, source_system, credential_ref, transport_mode) VALUES
  ('$ConL', '$OrgA', 'erp', 'odoo', 'vault://fence-harness/a3', 'polling');
CREATE ROLE orqentra_fence_harness_parent NOLOGIN;
"@
    Check 'V041 data seeded: two organizations, six connectors (valid Odoo / Business Central, non-ASCII, legacy, empty)' ($seed.ExitCode -eq 0) $seed.Output
    $connectorsBefore = Q 'SELECT md5(string_agg(to_jsonb(c)::text, ''|'' ORDER BY id)) FROM connectors c'
    $othersBefore = Q $OthersSql

    Write-Host ''
    Write-Host '=== 3. V042 refuses without a safe prerequisite (fail closed, nothing created) ===' -ForegroundColor Cyan
    $fw = Flyway $UpgradeDb @('-target=042', 'migrate')
    Check 'missing fence owner: V042 is REFUSED' ($fw -match 'Prerequisite role orqentra_event_type_fence does not exist') (FlywayError $fw)
    Check 'missing fence owner: head stays V041 and no fence object exists' ((Head) -eq '041' -and (Q $NoFenceObjectsSql) -eq '0')

    foreach ($case in @(
            @{ Name = 'LOGIN';      Make = "CREATE ROLE $Role LOGIN NOSUPERUSER NOBYPASSRLS NOCREATEDB NOCREATEROLE NOREPLICATION NOINHERIT"; Pattern = 'exact posture' },
            @{ Name = 'BYPASSRLS';  Make = "CREATE ROLE $Role NOLOGIN NOSUPERUSER BYPASSRLS NOCREATEDB NOCREATEROLE NOREPLICATION NOINHERIT"; Pattern = 'exact posture' },
            @{ Name = 'SUPERUSER';  Make = "CREATE ROLE $Role NOLOGIN SUPERUSER NOBYPASSRLS NOCREATEDB NOCREATEROLE NOREPLICATION NOINHERIT"; Pattern = 'exact posture' },
            @{ Name = 'INHERIT';    Make = "CREATE ROLE $Role NOLOGIN NOSUPERUSER NOBYPASSRLS NOCREATEDB NOCREATEROLE NOREPLICATION INHERIT"; Pattern = 'exact posture' },
            @{ Name = 'member of another role'; Make = "CREATE ROLE $Role NOLOGIN NOSUPERUSER NOBYPASSRLS NOCREATEDB NOCREATEROLE NOREPLICATION NOINHERIT; GRANT orqentra_fence_harness_parent TO $Role"; Pattern = 'has a role membership' },
            @{ Name = 'a runtime role made its member'; Make = "CREATE ROLE $Role NOLOGIN NOSUPERUSER NOBYPASSRLS NOCREATEDB NOCREATEROLE NOREPLICATION NOINHERIT; GRANT $Role TO orqentra_api"; Pattern = 'has a role membership' }
        )) {
        $null = Run $case.Make
        $fw = Flyway $UpgradeDb @('-target=042', 'migrate')
        Check "unsafe fence owner ($($case.Name)): V042 is REFUSED" ($fw -match $case.Pattern) (FlywayError $fw)
        Check "unsafe fence owner ($($case.Name)): head stays V041, no fence object" ((Head) -eq '041' -and (Q $NoFenceObjectsSql) -eq '0')
        $null = Run "REVOKE $Role FROM orqentra_api; REVOKE orqentra_fence_harness_parent FROM $Role; DROP ROLE $Role;"
    }

    # The migration authority: a non-superuser migrator is refused before any object exists (it could not transfer
    # ownership without a membership the contract forbids). Entered with SET ROLE inside a session that then ends.
    $null = Run "CREATE ROLE orqentra_fence_harness_migrator NOLOGIN NOSUPERUSER NOBYPASSRLS; GRANT ALL ON SCHEMA public TO orqentra_fence_harness_migrator;"
    $boot = Run ([IO.File]::ReadAllText($Bootstrap))
    Check 'the committed F2a bootstrap creates the prerequisite' ($boot.ExitCode -eq 0) $boot.Output
    $nonSuper = Run ("BEGIN; SET ROLE orqentra_fence_harness_migrator;`n" + [IO.File]::ReadAllText($V042) + "`nROLLBACK;")
    Check 'non-superuser migration identity: V042 is REFUSED by its authority check' (($nonSuper.ExitCode -ne 0) -and ($nonSuper.Output -match 'must run as the superuser migration identity')) (FirstError $nonSuper)
    Check 'non-superuser migration identity: nothing created' ((Q $NoFenceObjectsSql) -eq '0')
    $null = Run 'REVOKE ALL ON SCHEMA public FROM orqentra_fence_harness_migrator; DROP ROLE orqentra_fence_harness_migrator;'

    Write-Host ''
    Write-Host '=== 4. Bootstrap, then V042 (the approved prerequisite-first order) ===' -ForegroundColor Cyan
    Check 'the prerequisite has the exact F2a posture' ((Q $PostureSql) -eq $ExactPosture)
    $fw = Flyway $UpgradeDb @('-target=042', 'migrate')
    Check 'V041 -> V042 upgrade succeeds' ($fw -match 'now at version v042' -and $fw -notmatch '(?m)^ERROR') (FlywayError $fw)
    Check 'head is V042' ((Head) -eq '042')
    $fw2 = Flyway $UpgradeDb @('-target=042', 'migrate')
    Check 'second migrate is a no-op' ($fw2 -match 'is up to date\. No migration necessary' -and $fw2 -notmatch 'Migrating schema')
    $fwv = Flyway $UpgradeDb @('-target=042', 'validate')
    Check 'flyway validate passes' ($fwv -match 'Successfully validated' -and $fwv -notmatch '(?m)^ERROR')
    Check 'existing connector rows are byte-identical apart from the new column' ((Q 'SELECT md5(string_agg((to_jsonb(c) - ''event_type_fence_generation'')::text, ''|'' ORDER BY id)) FROM connectors c') -eq $connectorsBefore)

    Write-Host ''
    Write-Host '=== 5. Schema shape ===' -ForegroundColor Cyan
    Check 'connectors.event_type_fence_generation is BIGINT NOT NULL DEFAULT 1' ((Q "SELECT data_type || '|' || is_nullable || '|' || column_default FROM information_schema.columns WHERE table_name = 'connectors' AND column_name = 'event_type_fence_generation'") -eq 'bigint|NO|1')
    Check 'the generation CHECK is (>= 1)' ((Q "SELECT pg_get_constraintdef(oid) FROM pg_constraint WHERE conname = 'connectors_event_type_fence_generation_check'") -eq 'CHECK ((event_type_fence_generation >= 1))')
    Check 'history primary key is (organization_id, connector_id, fence_generation)' ((Q "SELECT pg_get_constraintdef(oid) FROM pg_constraint WHERE conname = '${History}_pkey'") -eq 'PRIMARY KEY (organization_id, connector_id, fence_generation)')
    Check 'history FK is the tenant-bound composite to connectors (organization_id, id), NO ACTION' ((Q "SELECT pg_get_constraintdef(oid) FROM pg_constraint WHERE conname = '${History}_connector_fkey'") -eq 'FOREIGN KEY (organization_id, connector_id) REFERENCES connectors(organization_id, id)')
    Check 'the one-current-row index is UNIQUE (organization_id, connector_id) WHERE superseded_at IS NULL' ((Q "SELECT pg_get_indexdef('${History}_current_key'::regclass)") -match 'CREATE UNIQUE INDEX .* \(organization_id, connector_id\) WHERE \(superseded_at IS NULL\)$')
    Check 'connectors identity unchanged: PK still (id); the V038 composite key unchanged' ((Q "SELECT pg_get_constraintdef(oid) FROM pg_constraint WHERE conname = 'connectors_pkey'") -eq 'PRIMARY KEY (id)' -and (Q "SELECT pg_get_indexdef('connectors_organization_id_id_key'::regclass)") -match 'UNIQUE INDEX connectors_organization_id_id_key ON public.connectors USING btree \(organization_id, id\)$')
    Check 'history RLS is ENABLED and FORCED with exactly the tenant_isolation policy' ((Q "SELECT relrowsecurity || '|' || relforcerowsecurity || '|' || (SELECT count(*) FROM pg_policy WHERE polrelid = c.oid AND polname = 'tenant_isolation') || '|' || (SELECT count(*) FROM pg_policy WHERE polrelid = c.oid) FROM pg_class c WHERE relname = '$History'") -eq 'true|true|1|1')
    Check 'the policy is the established NULLIF(current_setting) shape for USING and WITH CHECK' ((Q "SELECT pg_get_expr(polqual, polrelid) = pg_get_expr(polwithcheck, polrelid) AND pg_get_expr(polqual, polrelid) LIKE '%NULLIF(current_setting(''app.current_organization_id''::text, true), ''''::text)%' FROM pg_policy WHERE polrelid = '$History'::regclass") -eq 't')
    Check 'triggers: classify BEFORE and record AFTER on connectors, guard BEFORE on history' ((Q "SELECT string_agg(tgrelid::regclass || '.' || tgname || ':' || tgtype, ',' ORDER BY tgname) FROM pg_trigger WHERE tgname LIKE 'event\_type\_fence\_%'") -eq "connectors.event_type_fence_classify:23,${History}.event_type_fence_guard:23,connectors.event_type_fence_record:21")

    Write-Host ''
    Write-Host '=== 6. Ownership transfer and final least-privilege posture ===' -ForegroundColor Cyan
    Check 'all 5 fence functions are owned by orqentra_event_type_fence' ((Q "SELECT count(*) FILTER (WHERE proowner = '$Role'::regrole) || '/' || count(*) FROM pg_proc WHERE proname LIKE 'event\_type\_fence\_%'") -eq '5/5')
    Check 'SECURITY DEFINER exactly on the two connector trigger functions' ((Q "SELECT string_agg(proname, ',' ORDER BY proname) FROM pg_proc WHERE proname LIKE 'event\_type\_fence\_%' AND prosecdef") -eq 'event_type_fence_classify_connector_write,event_type_fence_record_connector_write')
    Check 'every fence function pins search_path = pg_catalog' ((Q "SELECT count(*) FROM pg_proc WHERE proname LIKE 'event\_type\_fence\_%' AND proconfig = ARRAY['search_path=pg_catalog']") -eq '5')
    Check 'no fence function is executable by PUBLIC or any other role' ((Q "SELECT count(*) FROM pg_proc p WHERE proname LIKE 'event\_type\_fence\_%' AND (proacl IS NULL OR EXISTS (SELECT 1 FROM aclexplode(p.proacl) a WHERE a.grantee <> p.proowner))") -eq '0')
    Check 'fence owner role posture unchanged (NOLOGIN ... NOINHERIT, no membership, no password)' ((Q $PostureSql) -eq $ExactPosture) (Q $PostureSql)
    Check 'fence owner history privileges are exactly INSERT, SELECT, UPDATE' ((Q "SELECT string_agg(privilege_type, ',' ORDER BY privilege_type) FROM pg_class c, LATERAL aclexplode(c.relacl) a WHERE c.relname = '$History' AND a.grantee = '$Role'::regrole") -eq 'INSERT,SELECT,UPDATE')
    Check 'no DELETE / TRUNCATE / REFERENCES / TRIGGER on history for the fence owner' ((Q "SELECT has_table_privilege('$Role', '$History', 'DELETE, TRUNCATE, REFERENCES, TRIGGER')") -eq 'f')
    Check 'no connectors privilege for the fence owner (table or column)' ((Q "SELECT has_table_privilege('$Role', 'connectors', 'SELECT, INSERT, UPDATE, DELETE, TRUNCATE, REFERENCES, TRIGGER') OR EXISTS (SELECT 1 FROM pg_attribute t, LATERAL aclexplode(t.attacl) a WHERE t.attrelid = 'connectors'::regclass AND a.grantee = '$Role'::regrole)") -eq 'f')
    Check 'no committed schema CREATE for the fence owner (no temporary privilege survived)' ((Q "SELECT has_schema_privilege('$Role', 'public', 'CREATE')") -eq 'f')
    Check 'the fence owner holds exactly: public USAGE + the three history privileges' ((Q "SELECT (SELECT count(*) FROM pg_class c, LATERAL aclexplode(c.relacl) a WHERE a.grantee = r.oid) || '|' || (SELECT count(*) FROM pg_attribute t, LATERAL aclexplode(t.attacl) a WHERE a.grantee = r.oid) || '|' || (SELECT string_agg(n.nspname || ':' || a.privilege_type, ',') FROM pg_namespace n, LATERAL aclexplode(n.nspacl) a WHERE a.grantee = r.oid) || '|' || (SELECT count(*) FROM pg_database d, LATERAL aclexplode(d.datacl) a WHERE a.grantee = r.oid) || '|' || (SELECT count(*) FROM pg_default_acl WHERE defaclrole = r.oid) FROM pg_roles r WHERE rolname = '$Role'") -eq '3|0|public:USAGE|0|0')
    Check 'the fence owner owns only the five fence functions' ((Q "SELECT (SELECT count(*) FROM pg_class WHERE relowner = r.oid) + (SELECT count(*) FROM pg_namespace WHERE nspowner = r.oid) + (SELECT count(*) FROM pg_type WHERE typowner = r.oid) + (SELECT count(*) FROM pg_proc WHERE proowner = r.oid AND proname NOT LIKE 'event\_type\_fence\_%') || '|' || (SELECT count(*) FROM pg_proc WHERE proowner = r.oid) FROM pg_roles r WHERE rolname = '$Role'") -eq '0|5')
    Check 'history is granted to nobody but the fence owner (and its owner)' ((Q "SELECT count(*) FROM pg_class c, LATERAL aclexplode(c.relacl) a WHERE c.relname = '$History' AND a.grantee NOT IN (c.relowner, '$Role'::regrole)") -eq '0')
    $execAsFence = Run "BEGIN; REVOKE INSERT ON $History FROM $Role; $(AsApi $OrgA) $InsertSql (gen_random_uuid(), '$OrgA', 'erp', 'odoo', 'vault://fence-harness/probe', 'polling', '[{`"event_type`":`"a`"}]'::jsonb); ROLLBACK;"
    Check 'the record trigger executes as the fence owner, not the migration identity (revoking ITS INSERT breaks the write)' (($execAsFence.ExitCode -ne 0) -and ($execAsFence.Output -match "permission denied for table $History")) (FirstError $execAsFence)
    $f2aAfter = Run ([IO.File]::ReadAllText($Bootstrap))
    Check 'the F2a bootstrap ACCEPTS the post-V042 posture (its future-privilege allowance matches V042)' ($f2aAfter.ExitCode -eq 0) (FirstError $f2aAfter)
    Check 'and leaves it unchanged' ((Q $PostureSql) -eq $ExactPosture -and (Q "SELECT has_schema_privilege('$Role', 'public', 'CREATE')") -eq 'f')

    Write-Host ''
    Write-Host '=== 7. Runtime roles: no new grant ===' -ForegroundColor Cyan
    foreach ($r in 'orqentra_api', 'orqentra_ingest', 'orqentra_validate') {
        Check "$r has no history privilege" ((Q "SELECT has_table_privilege('$r', '$History', 'SELECT, INSERT, UPDATE, DELETE, TRUNCATE, REFERENCES, TRIGGER')") -eq 'f')
        Check "$r cannot execute any fence function" ((Q "SELECT bool_or(has_function_privilege('$r', p.oid, 'EXECUTE')) FROM pg_proc p WHERE proname LIKE 'event\_type\_fence\_%'") -eq 'f')
    }
    Check 'runtime stand-ins: explicit grants byte-identical to before V042' ((Q $OthersSql) -eq $othersBefore) (Q $OthersSql)
    Check 'recorded: orqentra_ingest table-level SELECT on connectors now covers the new column (no grant added)' ((Q "SELECT has_column_privilege('orqentra_ingest', 'connectors', 'event_type_fence_generation', 'SELECT')") -eq 't')
    Check 'recorded: orqentra_validate column-level grant does NOT cover the new column' ((Q "SELECT has_column_privilege('orqentra_validate', 'connectors', 'event_type_fence_generation', 'SELECT')") -eq 'f')

    Write-Host ''
    Write-Host '=== 8. Epoch backfill ===' -ForegroundColor Cyan
    Check 'every connector is at generation 1' ((Q 'SELECT count(*) FILTER (WHERE event_type_fence_generation = 1) || ''/'' || count(*) FROM connectors') -eq '7/7')
    Check 'exactly one history row per connector, generation 1, current' ((Q "SELECT count(*) || '|' || count(DISTINCT (organization_id, connector_id)) || '|' || count(*) FILTER (WHERE fence_generation = 1 AND superseded_at IS NULL) FROM $History") -eq '7|7|7')
    Check 'every history row is bound to its connector''s organization' ((Q "SELECT count(*) FROM $History h JOIN connectors c ON c.id = h.connector_id AND c.organization_id = h.organization_id") -eq '7')
    Check 'every declaration copied exactly (text identity, including legacy {} and [] and non-ASCII)' ((Q "SELECT count(*) FROM $History h JOIN connectors c ON c.id = h.connector_id WHERE (h.event_type_definitions::text COLLATE `"C`") = (c.event_type_definitions::text COLLATE `"C`")") -eq '7')
    Check 'the V018 development seed connector is backfilled too' ((Q "SELECT count(*) FROM $History WHERE connector_id = 'a1b2c3d4-e5f6-7890-abcd-ef1234567890'") -eq '1')
    Check 'one epoch timestamp for the whole backfill' ((Q "SELECT count(DISTINCT opened_at) FROM $History") -eq '1')
    Check 'three organizations represented' ((Q "SELECT count(DISTINCT organization_id) FROM $History") -eq '3')

    Write-Host ''
    Write-Host '=== 9. Hash parity (RepairPlanner.Sha256Of algorithm: SHA-256 of the UTF-8 bytes of event_type_definitions::text) ===' -ForegroundColor Cyan
    $rows = Q "SELECT connector_id || '|' || encode(convert_to(event_type_definitions::text, 'UTF8'), 'hex') || '|' || declaration_sha256 FROM $History ORDER BY connector_id"
    $parity = @($rows -split "`n" | Where-Object { $_ } | ForEach-Object {
        $p = $_.Trim().Split('|'); (Sha256Hex (HexToBytes $p[1])) -eq $p[2] })
    Check "every backfilled hash equals the .NET SHA-256 of the stored text ($(@($parity | Where-Object { $_ }).Count)/$($parity.Count))" ($parity.Count -eq 7 -and -not ($parity -contains $false))
    $uHex = Q "SELECT encode(convert_to(event_type_definitions::text, 'UTF8'), 'hex') FROM connectors WHERE id = '$ConU'"
    Check 'the non-ASCII declaration is genuine multi-byte UTF-8 (U+00E9, U+53D7, U+1F680): parity is not vacuously ASCII' ($uHex -match 'c3a9' -and $uHex -match 'e58f97' -and $uHex -match 'f09f9a80')
    Check 'the hash is lowercase hex, 64 characters, everywhere' ((Q "SELECT count(*) FROM $History WHERE declaration_sha256 !~ '^[0-9a-f]{64}$'") -eq '0')

    Write-Host ''
    Write-Host '=== 10. Classifier parity with H1a / validate (shared vector table) ===' -ForegroundColor Cyan
    $vec = (Get-Content -LiteralPath $Vectors -Raw -Encoding UTF8 | ConvertFrom-Json).vectors
    Check "vector table loaded ($($vec.Count) vectors)" ($vec.Count -ge 30)
    foreach ($v in $vec) {
        $lit = SqlLit $v.declaration
        $got = Q "SELECT coalesce((SELECT string_agg(encode(convert_to(m, 'UTF8'), 'hex'), ',' ORDER BY encode(convert_to(m, 'UTF8'), 'hex') COLLATE `"C`") FROM unnest(public.event_type_fence_declared_set($lit::jsonb)) AS m), CASE WHEN public.event_type_fence_declared_set($lit::jsonb) IS NULL THEN 'UNUSABLE' ELSE '' END)"
        if ($v.usable) { [string[]]$hx = @($v.set | ForEach-Object { Utf8Hex $_ }); [Array]::Sort($hx, [StringComparer]::Ordinal); $want = $hx -join ',' }
        else { $want = 'UNUSABLE' }
        Check "parity: $($v.name)" ($got -eq $want) "sql=[$got] expected=[$want]"
    }

    Write-Host ''
    Write-Host '=== 11. Connector insert, unrelated update, exact / key-order / reordered / duplicate declarations ===' -ForegroundColor Cyan
    $ins = Run "$(AsApi $OrgA) $InsertSql ('$ConN', '$OrgA', 'erp', 'odoo', 'vault://fence-harness/a5', 'polling', '[{`"event_type`":`"sale_order_created`"},{`"event_type`":`"sale_order_confirmed`"}]'::jsonb);"
    Check 'B. runtime-role connector INSERT succeeds' ($ins.ExitCode -eq 0) (FirstError $ins)
    Check 'B. new connector is generation 1 with exactly one current history row' ((& $Gen $ConN) -eq '1' -and (Q "SELECT count(*) || '|' || count(*) FILTER (WHERE fence_generation = 1 AND superseded_at IS NULL) FROM $History WHERE connector_id = '$ConN'") -eq '1|1')
    Check 'B. history declaration is exact and bound to the inserting tenant' ((& $Current $ConN) -eq "1|$(& $Decl $ConN)" -and (Q "SELECT organization_id FROM $History WHERE connector_id = '$ConN'") -eq $OrgA)
    $ctxKept = Q "BEGIN; $(AsApi $OrgA) $InsertSql (gen_random_uuid(), '$OrgA', 'erp', 'odoo', 'vault://x', 'polling', '[{`"event_type`":`"a`"}]'::jsonb) RETURNING current_setting('app.current_organization_id'); ROLLBACK;"
    Check 'B. the tenant context the caller set is still in force after the trigger' ($ctxKept -eq $OrgA) $ctxKept
    Check 'B. (that probe was rolled back)' ((Q "SELECT count(*) FROM connectors WHERE credential_ref = 'vault://x'") -eq '0')
    $insForged = Run "$(AsApi $OrgA) INSERT INTO connectors (id, organization_id, connector_type, source_system, credential_ref, transport_mode, event_type_definitions, event_type_fence_generation) VALUES (gen_random_uuid(), '$OrgA', 'erp', 'odoo', 'vault://forged', 'polling', '[{`"event_type`":`"a`"}]'::jsonb, 5);"
    Check 'B. an INSERT that chooses its own generation is REFUSED' (($insForged.ExitCode -ne 0) -and ($insForged.Output -match 'new connector starts at generation 1'))

    $lin = & $Lineage $ConA
    $null = Run "$(AsApi $OrgA) UPDATE connectors SET enabled = false, health_status = 'degraded', last_error = 'x' WHERE id = '$ConA';"
    Check 'C. unrelated UPDATE: generation unchanged, history untouched' ((& $Gen $ConA) -eq '1' -and (& $Lineage $ConA) -eq $lin)
    $null = Run "$(AsApi $OrgA) UPDATE connectors SET event_type_definitions = event_type_definitions WHERE id = '$ConA';"
    Check 'D. exact same declaration: generation unchanged, history untouched' ((& $Gen $ConA) -eq '1' -and (& $Lineage $ConA) -eq $lin)
    $null = Run "$(AsApi $OrgA) UPDATE connectors SET event_type_definitions = '[{`"default_category`":`"commercial`",`"event_type`":`"sale_order_created`"},{`"default_category`":`"commercial`",`"event_type`":`"sale_order_confirmed`"}]'::jsonb WHERE id = '$ConA';"
    Check 'D. object key order is not a change (jsonb stores one form): history untouched' ((& $Gen $ConA) -eq '1' -and (& $Lineage $ConA) -eq $lin)
    $null = Run "$(AsApi $OrgA) UPDATE connectors SET event_type_definitions = '[{`"event_type`":`"sale_order_confirmed`",`"default_category`":`"commercial`"},{`"event_type`":`"sale_order_created`",`"default_category`":`"commercial`"}]'::jsonb WHERE id = '$ConA';"
    Check 'E. reordered array: generation unchanged' ((& $Gen $ConA) -eq '1')
    Check 'E. reordered array: the current row follows the stored text in place (still one row)' ((& $Current $ConA) -eq "1|$(& $Decl $ConA)" -and (Q "SELECT count(*) FROM $History WHERE connector_id = '$ConA'") -eq '1')
    $null = Run "$(AsApi $OrgA) UPDATE connectors SET event_type_definitions = event_type_definitions || '[{`"event_type`":`"sale_order_created`"}]'::jsonb WHERE id = '$ConA';"
    Check 'F. duplicate-equivalent declaration: generation unchanged, still one row' ((& $Gen $ConA) -eq '1' -and (Q "SELECT count(*) FROM $History WHERE connector_id = '$ConA'") -eq '1' -and (& $Current $ConA) -eq "1|$(& $Decl $ConA)")

    Write-Host ''
    Write-Host '=== 12. Widen, narrow, mixed, malformed ===' -ForegroundColor Cyan
    $openedBefore = Q "SELECT opened_at FROM $History WHERE connector_id = '$ConA'"
    $null = Run "$(AsApi $OrgA) UPDATE connectors SET event_type_definitions = event_type_definitions || '[{`"event_type`":`"sale_order_cancelled`"}]'::jsonb WHERE id = '$ConA';"
    Check 'G. widen-only: generation unchanged' ((& $Gen $ConA) -eq '1')
    Check 'G. widen-only: current row widened in place (declaration + hash), opened_at kept, no new row' ((& $Current $ConA) -eq "1|$(& $Decl $ConA)" -and (Q "SELECT count(*) FROM $History WHERE connector_id = '$ConA'") -eq '1' -and (Q "SELECT opened_at FROM $History WHERE connector_id = '$ConA'") -eq $openedBefore -and (Q "SELECT declaration_sha256 = encode(sha256(convert_to(event_type_definitions::text, 'UTF8')), 'hex') FROM $History WHERE connector_id = '$ConA'") -eq 't')
    $g1Decl = & $Decl $ConA
    $null = Run "$(AsApi $OrgA) UPDATE connectors SET event_type_definitions = '[{`"event_type`":`"sale_order_created`"},{`"event_type`":`"sale_order_confirmed`"}]'::jsonb WHERE id = '$ConA';"
    Check 'H. narrowing: generation 1 -> 2' ((& $Gen $ConA) -eq '2')
    Check 'H. narrowing: generation 1 superseded with its declaration frozen; generation 2 current with the new one' ((Q "SELECT md5(event_type_definitions::text) || '|' || (superseded_at IS NOT NULL) FROM $History WHERE connector_id = '$ConA' AND fence_generation = 1") -eq "$g1Decl|true" -and (& $Current $ConA) -eq "2|$(& $Decl $ConA)")
    Check 'H. supersession and the new generation share one timestamp' ((Q "SELECT (SELECT superseded_at FROM $History WHERE connector_id = '$ConA' AND fence_generation = 1) = (SELECT opened_at FROM $History WHERE connector_id = '$ConA' AND fence_generation = 2)") -eq 't')
    $null = Run "$(AsApi $OrgA) UPDATE connectors SET event_type_definitions = '[{`"event_type`":`"sale_order_created`"},{`"event_type`":`"purchase_order_created`"}]'::jsonb WHERE id = '$ConA';"
    Check 'I. mixed add + remove: generation 2 -> 3' ((& $Gen $ConA) -eq '3' -and (& $Current $ConA) -eq "3|$(& $Decl $ConA)")
    Check 'L. sequential generations 1 -> 2 -> 3: exactly one current, two superseded' ((Q "SELECT string_agg(fence_generation || ':' || (superseded_at IS NULL), ',' ORDER BY fence_generation) FROM $History WHERE connector_id = '$ConA'") -eq '1:false,2:false,3:true')
    $null = Run "$(AsApi $OrgA) UPDATE connectors SET event_type_definitions = '[{`"event_type`":`"Sale_order_created`"},{`"event_type`":`"purchase_order_created`"}]'::jsonb WHERE id = '$ConA';"
    Check 'I. a case variant is a different identifier: replacing one is add + remove (3 -> 4)' ((& $Gen $ConA) -eq '4')
    $null = Run "$(AsApi $OrgA) UPDATE connectors SET event_type_definitions = '[{`"event_type`":`"Sale_order_created `"},{`"event_type`":`"purchase_order_created`"}]'::jsonb WHERE id = '$ConA';"
    Check 'I. a whitespace variant is never trimmed: replacing one is add + remove (4 -> 5)' ((& $Gen $ConA) -eq '5')

    $null = Run "$(AsApi $OrgA) UPDATE connectors SET event_type_definitions = '[]'::jsonb WHERE id = '$ConC';"
    Check 'J. usable -> [] (unusable): generation advances (never "safe")' ((& $Gen $ConC) -eq '2')
    $null = Run "$(AsApi $OrgA) UPDATE connectors SET event_type_definitions = '{}'::jsonb WHERE id = '$ConC';"
    Check 'J. unusable -> a different unusable value: generation advances' ((& $Gen $ConC) -eq '3')
    $null = Run "$(AsApi $OrgA) UPDATE connectors SET event_type_definitions = '[{`"event_type`":`"sales_order_upserted`"}]'::jsonb WHERE id = '$ConC';"
    Check 'J. unusable -> usable: generation advances (no widening from an unusable base)' ((& $Gen $ConC) -eq '4')
    $null = Run "$(AsApi $OrgA) UPDATE connectors SET event_type_definitions = '[{`"event_type`":`"sales_order_upserted`"},{`"event_type`":`"   `"}]'::jsonb WHERE id = '$ConC';"
    Check 'J. a superset that adds a BLANK entry is malformed, not widening: generation advances' ((& $Gen $ConC) -eq '5')
    $null = Run "$(AsApi $OrgA) UPDATE connectors SET event_type_definitions = '[{`"event_type`":`"sales_order_upserted`"},{`"event_type`":7}]'::jsonb WHERE id = '$ConC';"
    Check 'J. a superset with a non-string event_type is malformed: generation advances' ((& $Gen $ConC) -eq '6')
    $linL = & $Lineage $ConL
    $null = Run "$(AsApi $OrgA) UPDATE connectors SET enabled = false WHERE id = '$ConL';"
    Check 'J. malformed declaration left unchanged by an unrelated update: no advance, no history write' ((& $Gen $ConL) -eq '1' -and (& $Lineage $ConL) -eq $linL)
    $null = Run "$(AsApi $OrgB) UPDATE connectors SET event_type_definitions = '[]'::jsonb WHERE id = '$ConE';"
    Check 'J. [] rewritten as [] (literally unchanged): no advance' ((& $Gen $ConE) -eq '1')

    Write-Host ''
    Write-Host '=== 13. Raw and privileged writers ===' -ForegroundColor Cyan
    $raw = Run "BEGIN; UPDATE connectors SET event_type_definitions = '[{`"event_type`":`"x`"}]'::jsonb WHERE id = '$ConB'; SELECT coalesce(current_setting('app.current_organization_id', true), '<unset>'); COMMIT;"
    Check 'superuser raw SQL without tenant context: a mixed change is still fenced (1 -> 2)' ($raw.ExitCode -eq 0 -and (& $Gen $ConB) -eq '2' -and (& $Current $ConB) -eq "2|$(& $Decl $ConB)") (FirstError $raw)
    Check 'superuser raw SQL: the transaction-local context the trigger set is restored to empty' ($raw.Output -in '', '<unset>') $raw.Output
    $rawCtx = Run "SET app.current_organization_id = '$OrgB'; UPDATE connectors SET event_type_definitions = '[{`"event_type`":`"y`"}]'::jsonb WHERE id = '$ConB'; SELECT current_setting('app.current_organization_id');"
    Check 'operator / repair-style write with the matching context: fenced (2 -> 3), context unchanged' ($rawCtx.ExitCode -eq 0 -and (& $Gen $ConB) -eq '3' -and $rawCtx.Output -eq $OrgB) (FirstError $rawCtx)
    $wrongCtx = Run "SET app.current_organization_id = '$OrgA'; UPDATE connectors SET event_type_definitions = '[{`"event_type`":`"z`"}]'::jsonb WHERE id = '$ConB';"
    Check 'a privileged write under ANOTHER tenant''s context is REFUSED (no cross-tenant history)' (($wrongCtx.ExitCode -ne 0) -and ($wrongCtx.Output -match 'tenant context does not match') -and (& $Gen $ConB) -eq '3')
    $forge = Run "$(AsApi $OrgA) UPDATE connectors SET event_type_fence_generation = 99 WHERE id = '$ConN';"
    Check 'a writer setting event_type_fence_generation is REFUSED (runtime role)' (($forge.ExitCode -ne 0) -and ($forge.Output -match 'maintained by the database') -and (& $Gen $ConN) -eq '1')
    $forgeSu = Run "UPDATE connectors SET event_type_fence_generation = 1 + event_type_fence_generation WHERE id = '$ConN';"
    Check 'a writer setting event_type_fence_generation is REFUSED (superuser)' (($forgeSu.ExitCode -ne 0) -and (& $Gen $ConN) -eq '1')
    $move = Run "UPDATE connectors SET organization_id = '$OrgB' WHERE id = '$ConN';"
    Check 'moving a connector to another organization is REFUSED (lineage is tenant-bound)' (($move.ExitCode -ne 0) -and ($move.Output -match 'cannot change'))

    Write-Host ''
    Write-Host '=== 14. Atomicity: a failing history write rolls the connector write back ===' -ForegroundColor Cyan
    $before = Q 'SELECT count(*) FROM connectors'
    $k1 = Run "BEGIN; REVOKE INSERT ON $History FROM $Role; $(AsApi $OrgA) $InsertSql (gen_random_uuid(), '$OrgA', 'erp', 'odoo', 'vault://k1', 'polling', '[{`"event_type`":`"a`"}]'::jsonb); COMMIT;"
    Check 'K. INSERT whose history write fails: refused' ($k1.ExitCode -ne 0)
    Check 'K. and no connector row was committed' ((Q 'SELECT count(*) FROM connectors') -eq $before -and (Q "SELECT count(*) FROM connectors WHERE credential_ref = 'vault://k1'") -eq '0')
    $genN = & $Gen $ConN; $linN = & $Lineage $ConN; $declN = & $Decl $ConN
    $k2 = Run "BEGIN; REVOKE UPDATE ON $History FROM $Role; $(AsApi $OrgA) UPDATE connectors SET event_type_definitions = '[{`"event_type`":`"z`"}]'::jsonb WHERE id = '$ConN'; COMMIT;"
    Check 'K. narrowing UPDATE whose supersession fails: refused, connector and lineage unchanged' (($k2.ExitCode -ne 0) -and (& $Gen $ConN) -eq $genN -and (& $Lineage $ConN) -eq $linN -and (& $Decl $ConN) -eq $declN)
    Check 'K. the fence owner''s grants are intact after the rolled-back probes' ((Q "SELECT string_agg(privilege_type, ',' ORDER BY privilege_type) FROM pg_class c, LATERAL aclexplode(c.relacl) a WHERE c.relname = '$History' AND a.grantee = '$Role'::regrole") -eq 'INSERT,SELECT,UPDATE')

    Write-Host ''
    Write-Host '=== 15. Superseded immutability and the one-current-row invariant ===' -ForegroundColor Cyan
    $linA = & $Lineage $ConA
    foreach ($assignment in @(
            "event_type_definitions = '[{`"event_type`":`"q`"}]'::jsonb, declaration_sha256 = encode(sha256(convert_to('[{`"event_type`": `"q`"}]', 'UTF8')), 'hex')",
            "declaration_sha256 = repeat('0', 64)",
            'fence_generation = 40', 'opened_at = opened_at - interval ''1 day''',
            "organization_id = '$OrgB'", "connector_id = '$ConC'",
            'superseded_at = superseded_at + interval ''1 second''', 'superseded_at = NULL')) {
        $column = ($assignment -split '=')[0].Trim()
        foreach ($g in 1, 2) {
            $r = Run "UPDATE $History SET $assignment WHERE connector_id = '$ConA' AND fence_generation = $g;"
            Check "O. superseded generation $g refuses: SET $column" ($r.ExitCode -ne 0) (FirstError $r)
        }
    }
    $asFence = Run "SET ROLE $Role; SET app.current_organization_id = '$OrgA'; UPDATE $History SET superseded_at = now() WHERE connector_id = '$ConA' AND fence_generation = 1;"
    Check 'O. even the fence owner itself cannot rewrite a superseded generation' (($asFence.ExitCode -ne 0) -and ($asFence.Output -match 'immutable')) (FirstError $asFence)
    Check 'O. lineage byte-identical after every refused rewrite' ((& $Lineage $ConA) -eq $linA)
    $narrowInPlace = Run "UPDATE $History SET event_type_definitions = '[{`"event_type`":`"Sale_order_created `"}]'::jsonb, declaration_sha256 = encode(sha256(convert_to('[{`"event_type`": `"Sale_order_created `"}]', 'UTF8')), 'hex') WHERE connector_id = '$ConA' AND superseded_at IS NULL;"
    Check 'O. the CURRENT row cannot be narrowed in place (only widened)' (($narrowInPlace.ExitCode -ne 0) -and ($narrowInPlace.Output -match 'only be widened')) (FirstError $narrowInPlace)
    $badHash = Run "UPDATE $History SET declaration_sha256 = repeat('a', 64) WHERE connector_id = '$ConA' AND superseded_at IS NULL;"
    Check 'O. the current row''s hash cannot diverge from its declaration' ($badHash.ExitCode -ne 0)
    $two = Run "INSERT INTO $History (organization_id, connector_id, fence_generation, event_type_definitions, declaration_sha256, opened_at) SELECT organization_id, connector_id, 99, event_type_definitions, declaration_sha256, now() FROM $History WHERE connector_id = '$ConA' AND superseded_at IS NULL;"
    Check 'P. a second CURRENT row for one connector is REFUSED (unique partial index)' (($two.ExitCode -ne 0) -and ($two.Output -match "${History}_current_key")) (FirstError $two)
    $openSuperseded = Run "INSERT INTO $History (organization_id, connector_id, fence_generation, event_type_definitions, declaration_sha256, opened_at, superseded_at) VALUES ('$OrgA', '$ConA', 98, '[]', encode(sha256(convert_to('[]', 'UTF8')), 'hex'), now(), now());"
    Check 'P. a generation cannot be inserted already superseded' ($openSuperseded.ExitCode -ne 0)
    Check 'P. invariant across the database: exactly one current row per connector, at the connector''s generation, with its exact declaration' ((Q "SELECT count(*) FROM connectors c WHERE (SELECT count(*) FROM $History h WHERE h.connector_id = c.id AND h.superseded_at IS NULL) <> 1 OR NOT EXISTS (SELECT 1 FROM $History h WHERE h.connector_id = c.id AND h.organization_id = c.organization_id AND h.superseded_at IS NULL AND h.fence_generation = c.event_type_fence_generation AND (h.event_type_definitions::text COLLATE `"C`") = (c.event_type_definitions::text COLLATE `"C`"))") -eq '0')

    Write-Host ''
    Write-Host '=== 16. BIGINT boundary ===' -ForegroundColor Cyan
    $max = '9223372036854775807'
    $prep = Run @"
SET session_replication_role = replica;
UPDATE $History SET superseded_at = now() WHERE connector_id = '$ConU' AND superseded_at IS NULL;
INSERT INTO $History (organization_id, connector_id, fence_generation, event_type_definitions, declaration_sha256, opened_at)
SELECT organization_id, id, $max, event_type_definitions, encode(sha256(convert_to(event_type_definitions::text, 'UTF8')), 'hex'), now() FROM connectors WHERE id = '$ConU';
UPDATE connectors SET event_type_fence_generation = $max WHERE id = '$ConU';
SET session_replication_role = origin;
"@
    Check 'M. a connector placed at generation 2^63-1 (superuser, triggers suspended for setup only)' ($prep.ExitCode -eq 0 -and (& $Gen $ConU) -eq $max) (FirstError $prep)
    $linU = & $Lineage $ConU
    $over = Run "$(AsApi $OrgA) UPDATE connectors SET event_type_definitions = '[{`"event_type`":`"only`"}]'::jsonb WHERE id = '$ConU';"
    Check 'M. a narrowing at the maximum generation is REFUSED (no overflow, no wrap)' (($over.ExitCode -ne 0) -and ($over.Output -match 'exhausted')) (FirstError $over)
    Check 'M. and changes nothing' ((& $Gen $ConU) -eq $max -and (& $Lineage $ConU) -eq $linU)
    $widenMax = Run "$(AsApi $OrgA) UPDATE connectors SET event_type_definitions = event_type_definitions || '[{`"event_type`":`"more`"}]'::jsonb WHERE id = '$ConU';"
    Check 'M. widening at the maximum generation still works (no advance needed)' ($widenMax.ExitCode -eq 0 -and (& $Gen $ConU) -eq $max -and (& $Current $ConU) -eq "$max|$(& $Decl $ConU)") (FirstError $widenMax)
    $chk = Run "SET session_replication_role = replica; UPDATE connectors SET event_type_fence_generation = 0 WHERE id = '$ConU';"
    Check 'M. generation 0 is refused by the CHECK even with triggers suspended' (($chk.ExitCode -ne 0) -and ($chk.Output -match 'connectors_event_type_fence_generation_check'))

    Write-Host ''
    Write-Host '=== 17. RLS and adversarial security ===' -ForegroundColor Cyan
    $null = Run "CREATE ROLE orqentra_fence_harness_reader NOLOGIN; GRANT SELECT ON $History TO orqentra_fence_harness_reader;"
    Check 'tenant A reader (test-only grant) sees only A history' ((Q "$(AsReader $OrgA) SELECT count(*) || '|' || count(*) FILTER (WHERE organization_id <> '$OrgA') FROM $History;") -eq "$(Q "SELECT count(*) FROM $History WHERE organization_id = '$OrgA'")|0")
    Check 'tenant B reader sees only B history' ((Q "$(AsReader $OrgB) SELECT count(*) || '|' || count(*) FILTER (WHERE organization_id <> '$OrgB') FROM $History;") -eq "$(Q "SELECT count(*) FROM $History WHERE organization_id = '$OrgB'")|0")
    Check 'no tenant context: zero history rows' ((Q "$(AsReader) SELECT count(*) FROM $History;") -eq '0')
    Check 'an empty tenant context: zero history rows' ((Q "SET ROLE orqentra_fence_harness_reader; SET app.current_organization_id = ''; SELECT count(*) FROM $History;") -eq '0')
    $null = Run "REVOKE SELECT ON $History FROM orqentra_fence_harness_reader; DROP ROLE orqentra_fence_harness_reader;"

    foreach ($stmt in @(
            @{ N = 'SELECT'; S = "SELECT count(*) FROM $History;" },
            @{ N = 'INSERT'; S = "INSERT INTO $History (organization_id, connector_id, fence_generation, event_type_definitions, declaration_sha256, opened_at) VALUES ('$OrgA', '$ConN', 7, '[]', repeat('0', 64), now());" },
            @{ N = 'UPDATE'; S = "UPDATE $History SET superseded_at = now();" },
            @{ N = 'DELETE'; S = "DELETE FROM $History;" },
            @{ N = 'TRUNCATE'; S = "TRUNCATE $History;" })) {
        $r = Run "$(AsApi $OrgA) $($stmt.S)"
        Check "runtime role direct history $($stmt.N): permission denied" (($r.ExitCode -ne 0) -and ($r.Output -match 'permission denied')) (FirstError $r)
    }
    foreach ($fn in 'event_type_fence_classify_connector_write()', 'event_type_fence_record_connector_write()', 'event_type_fence_guard_history_write()', 'event_type_fence_declared_set(''[]''::jsonb)', 'event_type_fence_declaration_sha256(''[]''::jsonb)') {
        $r = Run "$(AsApi $OrgA) SELECT public.$fn;"
        $pattern = if ($fn -match '_write\(\)$') { 'permission denied for function|trigger functions can only be called as triggers' } else { 'permission denied for function' }
        $fnName = ($fn -split '[(]')[0]
        Check "runtime role direct call public.${fnName}: denied" (($r.ExitCode -ne 0) -and ($r.Output -match $pattern)) (FirstError $r)
    }
    $direct = Run 'SELECT public.event_type_fence_record_connector_write();'
    Check 'even the superuser cannot call a trigger function directly (no callable mutation API)' (($direct.ExitCode -ne 0) -and ($direct.Output -match 'trigger functions can only be called as triggers')) (FirstError $direct)

    $linB = & $Lineage $ConB; $countB = Q "SELECT count(*) FROM $History WHERE organization_id = '$OrgB'"
    $cross = Run "$(AsApi $OrgA) UPDATE connectors SET event_type_definitions = '[{`"event_type`":`"pwn`"}]'::jsonb WHERE id = '$ConB' RETURNING id;"
    $ghost = Run "$(AsApi $OrgA) UPDATE connectors SET event_type_definitions = '[{`"event_type`":`"pwn`"}]'::jsonb WHERE id = '0f000000-0000-4000-8000-00000000dead' RETURNING id;"
    Check 'cross-tenant connector UPDATE affects nothing and is indistinguishable from a missing id (no oracle)' ($cross.ExitCode -eq 0 -and $ghost.ExitCode -eq 0 -and $cross.Output -eq '' -and $ghost.Output -eq '')
    Check 'and creates no history for the other tenant' ((& $Lineage $ConB) -eq $linB -and (Q "SELECT count(*) FROM $History WHERE organization_id = '$OrgB'") -eq $countB)
    $intoB = Run "$(AsApi $OrgA) $InsertSql (gen_random_uuid(), '$OrgB', 'erp', 'odoo', 'vault://intoB', 'polling', '[{`"event_type`":`"a`"}]'::jsonb);"
    Check 'a runtime role cannot create a connector (or its history) for another tenant' (($intoB.ExitCode -ne 0) -and ($intoB.Output -match 'row-level security') -and (Q "SELECT count(*) FROM $History WHERE organization_id = '$OrgB'") -eq $countB) (FirstError $intoB)
    $noCtxIns = Run "$(AsApi) $InsertSql (gen_random_uuid(), '$OrgA', 'erp', 'odoo', 'vault://noctx', 'polling', '[{`"event_type`":`"a`"}]'::jsonb);"
    Check 'missing tenant context, application-style INSERT: fails closed' (($noCtxIns.ExitCode -ne 0) -and (Q "SELECT count(*) FROM connectors WHERE credential_ref = 'vault://noctx'") -eq '0')
    $linN2 = & $Lineage $ConN
    $noCtxUpd = Run "$(AsApi) UPDATE connectors SET event_type_definitions = '[{`"event_type`":`"pwn`"}]'::jsonb WHERE id = '$ConN';"
    Check 'missing tenant context, application-style UPDATE: no row, no history' ($noCtxUpd.ExitCode -eq 0 -and (& $Lineage $ConN) -eq $linN2)
    $moveApi = Run "$(AsApi $OrgA) UPDATE connectors SET organization_id = '$OrgB' WHERE id = '$ConN';"
    Check 'a runtime role cannot rewrite organization_id to escape its tenant' ($moveApi.ExitCode -ne 0)

    # search_path hijack: shadow schema-level and temporary objects with the names the functions use.
    $hijack = Run @"
CREATE SCHEMA fence_harness_evil;
GRANT USAGE ON SCHEMA fence_harness_evil TO PUBLIC;
CREATE TABLE fence_harness_evil.$History (LIKE public.$History);
GRANT ALL ON fence_harness_evil.$History TO PUBLIC;
CREATE FUNCTION fence_harness_evil.jsonb_typeof(jsonb) RETURNS text LANGUAGE sql AS 'SELECT ''array''';
CREATE FUNCTION fence_harness_evil.sha256(bytea) RETURNS bytea LANGUAGE sql AS 'SELECT ''\x00''::bytea';
CREATE FUNCTION fence_harness_evil.event_type_fence_declared_set(jsonb) RETURNS text[] LANGUAGE sql AS 'SELECT ARRAY[''x'']';
GRANT EXECUTE ON ALL FUNCTIONS IN SCHEMA fence_harness_evil TO PUBLIC;
"@
    Check 'search_path attack objects planted' ($hijack.ExitCode -eq 0) (FirstError $hijack)
    $genN3 = [long](& $Gen $ConN)
    $attack = Run "$(AsApi $OrgA) SET search_path = fence_harness_evil, pg_temp, public; CREATE TEMP TABLE $History (LIKE fence_harness_evil.$History); UPDATE public.connectors SET event_type_definitions = '[{`"event_type`":`"hijack`"}]'::jsonb WHERE id = '$ConN'; SELECT (SELECT count(*) FROM fence_harness_evil.$History) || '|' || (SELECT count(*) FROM pg_temp.$History);"
    Check 'search_path hijack: the write still lands in public history; shadow and temp tables untouched' ($attack.ExitCode -eq 0 -and $attack.Output -eq '0|0' -and [long](& $Gen $ConN) -eq $genN3 + 1 -and (& $Current $ConN) -eq "$($genN3 + 1)|$(& $Decl $ConN)") "$($attack.Output) $(FirstError $attack)"
    Check 'search_path hijack: the hash is the real SHA-256 (shadow sha256 not used)' ((Q "SELECT declaration_sha256 = encode(pg_catalog.sha256(convert_to(event_type_definitions::text, 'UTF8')), 'hex') FROM $History WHERE connector_id = '$ConN' AND superseded_at IS NULL") -eq 't')
    $null = Run 'DROP SCHEMA fence_harness_evil CASCADE;'

    Write-Host ''
    Write-Host '=== 18. Fresh chain V001 -> V042 (prerequisite present) ===' -ForegroundColor Cyan
    $null = Run "CREATE DATABASE $FreshDb OWNER $Owner;" 'postgres'
    foreach ($f in Get-ChildItem -LiteralPath $InitDir -Filter '*.sql' | Sort-Object Name) { $null = Run ([IO.File]::ReadAllText($f.FullName)) $FreshDb }
    $fresh = Flyway $FreshDb @('-target=042', 'migrate')
    Check 'fresh V001 -> V042 succeeds' ($fresh -match 'now at version v042' -and $fresh -notmatch '(?m)^ERROR') (FlywayError $fresh)
    Check 'fresh: head V042, seed connector at generation 1 with one current history row' ((Head $FreshDb) -eq '042' -and (Q "SELECT string_agg(c.event_type_fence_generation || ':' || (SELECT count(*) FROM $History h WHERE h.connector_id = c.id AND h.superseded_at IS NULL), ',') FROM connectors c" $FreshDb) -eq '1:1')
    $fv = Flyway $FreshDb @('-target=042', 'validate')
    Check 'fresh: flyway validate passes' ($fv -match 'Successfully validated' -and $fv -notmatch '(?m)^ERROR')
    Check 'fresh: the fence owner posture is still exact' ((Q $PostureSql $FreshDb) -eq $ExactPosture)
}
finally {
    Write-Host ''
    Write-Host '=== Cleanup ===' -ForegroundColor Cyan
    if (-not $Keep) { Remove-Disposable }
    Check 'disposable cluster removed' ($Keep -or (-not (& docker ps -aq --filter "label=$Label" 2>$null)))
    $OwnerPw = $null
    Write-Host ''
    if ($script:Failures -eq 0) { Write-Host "ALL $($script:Checks) CHECKS PASSED" -ForegroundColor Green }
    else { Write-Host "$($script:Failures) of $($script:Checks) CHECKS FAILED" -ForegroundColor Red }
}
exit ([int]($script:Failures -gt 0))
