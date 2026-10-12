<#
.SYNOPSIS
    Build Order Step 12 - DISPOSABLE proof of the PostgreSQL 16 + Apache AGE graph foundation: the pinned derived image
    (S12-G1) and the hardened runtime boundary (S12-G2): bootstrap roles, the orq_graph wrapper schema, the exact grants,
    the split traversal / mutation / provisioning clients, the server-side query bound, the credential tooling and the
    health / readiness foundation.

.DESCRIPTION
    REAL DEVELOPMENT IS NEVER MUTATED. The harness starts its OWN cluster from the AGE image on its own Docker network,
    published on 127.0.0.1 only, with per-run random passwords, and destroys container, network and data volume
    afterwards. Contact with real development is limited to two READ-ONLY catalog queries (locale / collation and the
    extension list) used as the comparison baseline. No Kafka, Redis, Vault, connector or vendor is contacted.

    THE IMAGE IS NOT BUILT HERE (one heavy step at a time on a 16 GB host):
        docker build -t orqentra-postgres-age:16.14-age1.6.0 infra/docker/postgres/age
    The harness refuses to start below -MinFreeMb of free host RAM.

    WHAT RUNS
      0. pre-flight: V044 frozen bytes, no V045, image present with the S12-G1 labels, port free, RAM gate;
      1. image hygiene (S12-G1);
      2. a fresh cluster WITH the compose init mount, the committed fence + scheduler bootstraps, Flyway V001 -> V044 into
         the TEMPLATE database (no AGE in it); locale / collation and extensions compared with real development;
      3. packages/shared-graph/test/age.integration.spec.ts - every run builds a fresh database from the template and
         applies CREATE EXTENSION age + the three committed graph SQL files from the working tree;
         the spec's linger assertion must leave its evidence line (LINGER-EVIDENCE);
      4. the whole shared-graph suite (unit + static + integration);
      5. scripts/test-graph-db-credential.ps1 in a separate disposable database, TEMPORARY stores only;
      6. -MutationMatrix: each mutant must make ITS named assertion fail - a Jest assertion read from the JSON report, a
         CREDCHECK id, or the LINGER-EVIDENCE check - with a real non-zero process exit code; a suite that fails to
         compile is a FALSE catch and fails the matrix; every file restored byte-identically (SHA-256).

    Passwords are generated per run, never printed, never placed on a command line, and cleared at the end.
#>
[CmdletBinding()]
param([switch]$MutationMatrix, [string]$MutationFilter, [int]$MinFreeMb = 4500)

$ErrorActionPreference = 'Continue'
$RepoRoot = Split-Path -Parent $PSScriptRoot

# -- Names ----------------------------------------------------------------------------------------------------------
$Image      = 'orqentra-postgres-age:16.14-age1.6.0'
$Container  = 'orqentra-graph-age-disposable'
$Network    = 'orqentra-graph-age-net'
$Label      = 'orqentra.harness=graph-age'
$HostPort   = 55446
$Owner      = 'orqentra_dev'
$Db         = 'orqentra_graph_age_test'
$CredDb     = 'orq_graph_cred_graph_age_test'
$DevPg      = 'orqentra-postgres'
$Operator   = Join-Path $RepoRoot 'infra\docker\postgres\operator'
$InitDir    = Join-Path $RepoRoot 'infra\docker\postgres\init'
$Migrations = Join-Path $RepoRoot 'migrations\postgresql'
$FenceBoot  = Join-Path $Operator 'orqentra_event_type_fence_grants.sql'
$SchedBoot  = Join-Path $Operator 'orqentra_scheduler_bootstrap.sql'
$GraphBoot  = Join-Path $Operator 'orqentra_graph_bootstrap.sql'
$GraphGrant = Join-Path $Operator 'orqentra_graph_grants.sql'
$GraphRt    = Join-Path $RepoRoot 'infra\docker\postgres\graph\orqentra_graph_runtime.sql'
$CredTest   = Join-Path $PSScriptRoot 'test-graph-db-credential.ps1'
$V044       = Join-Path $Migrations 'V044__entity_registry_authority.sql'
$V044Sha    = 'e85b76e630b0e25f7d98ddca61faaf5c8c3f75085a2ba92e33cc9c0865ec167c'
$PkgDir     = Join-Path $RepoRoot 'packages\shared-graph'
$Spec       = 'test/age.integration.spec.ts'
$SrcDir     = Join-Path $PkgDir 'src'

if ($Container -eq $DevPg -or $HostPort -eq 5433 -or $Db -notmatch 'graph_age_test$' -or $CredDb -notmatch 'graph_age_test$' -or $Container -notmatch 'disposable$') {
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

function NewPw { 'p' + [guid]::NewGuid().ToString('N') + [guid]::NewGuid().ToString('N').Substring(0, 8) }
$OwnerPw = NewPw

function Native {
    # Runs a native command and returns its merged output (CR stripped) plus its REAL exit code.
    param([string]$Exe, [string[]]$Arguments)
    $out = (& $Exe @Arguments 2>&1 | ForEach-Object { "$_" } | Out-String).Replace("`r", '').Trim()
    return [pscustomobject]@{ Output = $out; ExitCode = $LASTEXITCODE }
}
function OwnerSql {
    param([string]$Statement, [string]$Database = $Db)
    $env:PGPASSWORD = $OwnerPw
    $r = Native 'docker' @('exec', '-e', 'PGPASSWORD', $Container, 'psql', '-h', '127.0.0.1', '-U', $Owner, '-d', $Database, '-v', 'ON_ERROR_STOP=1', '-qAt', '-c', $Statement)
    $env:PGPASSWORD = $null
    return $r.Output
}
function OwnerStdin {
    param([string]$Sql, [string]$Database = $Db)
    $env:PGPASSWORD = $OwnerPw
    $a = @('exec', '-e', 'PGPASSWORD', '-i', $Container, 'psql', '-h', '127.0.0.1', '-U', $Owner, '-d', $Database, '-v', 'ON_ERROR_STOP=1', '-f', '-')
    $out = @($Sql | & docker @a 2>&1 | ForEach-Object { "$_" }); $code = $LASTEXITCODE
    $env:PGPASSWORD = $null
    return [pscustomobject]@{ Output = ($out -join "`n"); ExitCode = $code }
}
function LiveReadOnly {
    # READ ONLY catalog query against real development (comparison baseline); never a write.
    param([string]$Statement)
    if ($Statement -notmatch '^SELECT ') { throw 'LiveReadOnly accepts SELECT only.' }
    (Native 'docker' @('exec', $DevPg, 'psql', '-U', 'orqentra_dev', '-d', 'orqentra', '-qAt', '-c', "BEGIN READ ONLY; $Statement; COMMIT;")).Output
}
function RunScript { param([string]$Path, [string]$Database = $Db) OwnerStdin ([IO.File]::ReadAllText($Path)) $Database }
function Sha { param([string]$Path) (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash.ToLowerInvariant() }
function FreeMb { [int]((Get-CimInstance Win32_OperatingSystem).FreePhysicalMemory / 1024) }
$script:Volumes = @()
function Remove-Disposable {
    $ids = & docker ps -aq --filter "label=$Label" 2>$null
    foreach ($id in @($ids)) {
        if (-not $id) { continue }
        $mounts = (& docker inspect -f '{{json .Mounts}}' $id 2>$null | Out-String).Trim()
        # assign first: Windows PowerShell 5.1 emits a parsed JSON array as ONE pipeline object
        try { $parsed = $mounts | ConvertFrom-Json; foreach ($mt in $parsed) { if ($mt.Type -eq 'volume' -and $mt.Name) { $script:Volumes += [string]$mt.Name } } } catch { }
        & docker rm -f -v $id 2>&1 | Out-Null
    }
    $nets = & docker network ls -q --filter "label=$Label" 2>$null
    foreach ($n in @($nets)) { if ($n) { & docker network rm $n 2>&1 | Out-Null } }
}

function Jest {
    # Runs Jest in-band with a JSON report. REAL exit code (-999 if the handle yielded none, 124 on the wall-clock
    # bound), failed assertion titles, suites that failed to RUN (compile / load errors), and the raw output.
    param([string[]]$Paths, [int]$WallMs = 900000)
    $log = [IO.Path]::GetTempFileName(); $json = [IO.Path]::GetTempFileName()
    $cmdLine = '/c npx jest --runInBand --json --outputFile="' + $json + '" ' + ($Paths -join ' ') + ' > "' + $log + '" 2>&1'
    $p = Start-Process -FilePath 'cmd.exe' -ArgumentList $cmdLine -WorkingDirectory $PkgDir -NoNewWindow -PassThru
    $null = $p.Handle   # without it Windows PowerShell reports ExitCode as $null after exit
    if ($p.WaitForExit($WallMs)) {
        $code = $p.ExitCode
        if ($code -isnot [int]) { $code = -999 }
    } else {
        & taskkill /PID $p.Id /T /F 2>&1 | Out-Null
        $code = 124
    }
    $out = Get-Content -LiteralPath $log -Raw -ErrorAction SilentlyContinue
    $failed = @(); $broken = @(); $passed = 0; $skipped = 0; $parsed = $false
    try {
        $report = Get-Content -LiteralPath $json -Raw -ErrorAction Stop | ConvertFrom-Json
        $parsed = $true
        foreach ($suite in @($report.testResults)) {
            $assertions = @($suite.assertionResults)
            if ($suite.status -eq 'failed' -and $assertions.Count -eq 0) { $broken += $suite.name }
            foreach ($a in $assertions) {
                if ($a.status -eq 'failed') { $failed += $a.fullName }
                elseif ($a.status -eq 'passed') { $passed++ }
                else { $skipped++ }
            }
        }
    } catch { $parsed = $false }
    Remove-Item -LiteralPath $log, $json -ErrorAction SilentlyContinue
    $summary = (($out -split "`r?`n") | Where-Object { $_ -match '^Tests:' } | Select-Object -Last 1)
    return [pscustomobject]@{ Output = "$out"; ExitCode = $code; Failed = $failed; Broken = $broken; Passed = $passed
                              Skipped = $skipped; Parsed = $parsed; Summary = "$summary" }
}

function Invoke-CredentialProof {
    # A separate disposable database from the template, with the graph surface installed by the committed files; the
    # credential tool runs against it with TEMPORARY stores; the database is dropped afterwards (the jest run of the next
    # mutant drops and recreates the cluster-wide graph roles, which needs no object of theirs left behind).
    $null = OwnerSql "DROP DATABASE IF EXISTS $CredDb" 'postgres'
    $null = OwnerSql "CREATE DATABASE $CredDb TEMPLATE $Db" 'postgres'
    $steps = @((OwnerStdin 'CREATE EXTENSION age;' $CredDb), (RunScript $GraphBoot $CredDb), (RunScript $GraphRt $CredDb), (RunScript $GraphGrant $CredDb),
               # the integration spec set test passwords on the cluster-wide roles; the tool provisions only password-less roles
               (OwnerStdin 'ALTER ROLE orqentra_graph_writer PASSWORD NULL; ALTER ROLE orqentra_graph_reader PASSWORD NULL;' $CredDb))
    $setupOk = -not ($steps | Where-Object { $_.ExitCode -ne 0 })
    $log = [IO.Path]::GetTempFileName()
    $env:PGPASSWORD = $OwnerPw
    $cmdLine = '-NoProfile -ExecutionPolicy Bypass -File "' + $CredTest + '" -Container ' + $Container + ' -Database ' + $CredDb
    $p = Start-Process -FilePath 'powershell.exe' -ArgumentList $cmdLine -NoNewWindow -PassThru -RedirectStandardOutput $log
    $null = $p.Handle
    if ($p.WaitForExit(600000)) { $code = $p.ExitCode; if ($code -isnot [int]) { $code = -999 } } else { & taskkill /PID $p.Id /T /F 2>&1 | Out-Null; $code = 124 }
    $env:PGPASSWORD = $null
    $out = Get-Content -LiteralPath $log -Raw -ErrorAction SilentlyContinue
    Remove-Item -LiteralPath $log -ErrorAction SilentlyContinue
    $null = OwnerSql "SELECT pg_terminate_backend(pid) FROM pg_stat_activity WHERE datname = '$CredDb'" 'postgres'
    $null = OwnerSql "DROP DATABASE IF EXISTS $CredDb" 'postgres'
    $failedIds = @([regex]::Matches("$out", '(?m)^CREDCHECK ([A-Z-]+) FAIL') | ForEach-Object { $_.Groups[1].Value })
    $passedIds = @([regex]::Matches("$out", '(?m)^CREDCHECK ([A-Z-]+) PASS') | ForEach-Object { $_.Groups[1].Value })
    return [pscustomobject]@{ SetupOk = $setupOk; ExitCode = $code; Failed = $failedIds; Passed = $passedIds; Output = "$out" }
}

# -- The S12-G2 mutation matrix: [name, expected id, runner (jest | cred | linger), file (repo-relative), edits...] ------
#    edit: @(find, replace) | @('FILE', path) | @('APPEND', text)
$P = 'packages/shared-graph/src'
$RT = 'infra/docker/postgres/graph/orqentra_graph_runtime.sql'
$GR = 'infra/docker/postgres/operator/orqentra_graph_grants.sql'
$BS = 'infra/docker/postgres/operator/orqentra_graph_bootstrap.sql'
$CT = 'scripts/graph-db-credential.ps1'
$Mutations = @(
    @('org validation removed', 'NS-INVALID-ORG', 'jest', "$P/organization-identity.ts",
      @("if (!ORGANIZATION_UUID.test(lowered) || lowered === NIL_UUID)", "if (lowered === NIL_UUID)")),
    @('hop limit removed', 'BOUND-HOPS', 'jest', "$P/graph-bounds.ts",
      @("return integerInRange(value, 1, GRAPH_MAX_HOPS);", "return integerInRange(value, 1, Number.MAX_SAFE_INTEGER);")),
    @('result cap removed', 'BOUND-LIMIT', 'jest', "$P/graph-bounds.ts",
      @("integerInRange(value, 1, GRAPH_MAX_RESULT_LIMIT)", "integerInRange(value, 1, Number.MAX_SAFE_INTEGER)")),
    @('client deadline removed', 'FAIL-DEADLINE', 'jest', "$P/age/age-session.ts",
      @("timer = setTimeout(() => reject(new GraphClientError('query_timeout')), timeoutMs + DEADLINE_GRACE_MS);", "timer = setTimeout(() => undefined, timeoutMs + DEADLINE_GRACE_MS);")),
    @('failure converted to []', 'FAIL-TIMEOUT', 'jest', "$P/age/age-session.ts",
      @("    throw classifyAgeFailure(error);`n  } finally {`n    release(failed || lease.expired);", "    void classifyAgeFailure(error);`n    return { startFound: false, vertices: [], truncated: false } as unknown as T;`n  } finally {`n    release(failed || lease.expired);")),
    @('server statement timeout removed', 'TIMEOUT-SERVER-BOUND', 'jest', "$P/age/age-session.ts",
      @("    await q(AGE_STATEMENTS.statementTimeout, [String(timeoutMs)]);`n", ""),
      @("      await q(AGE_STATEMENTS.statementTimeout, [String(remaining)]);", "      void remaining;")),
    @('caller graph name accepted (session GUC)', 'NAMESPACE-OVERRIDE', 'jest', $RT,
      @("    v_ns text := 'orq_g_' || replace(orq_graph._tenant_organization(), '-', '');", "    v_ns text := coalesce(nullif(current_setting('app.graph_namespace', true), ''), 'orq_g_' || replace(orq_graph._tenant_organization(), '-', ''));")),
    @('variable-length traversal reintroduced', 'NO-VARIABLE-LENGTH', 'jest', $RT,
      @("v_pattern := '(s)-[e:' || v_edge || ' {organization_id: `$organization_id}]->(m)';", "v_pattern := '(s)-[e:' || v_edge || '*1..5 {organization_id: `$organization_id}]->(m)';")),
    @('reader mutation succeeds (mutation in a reader template)', 'READER-NON-MUTATION', 'jest', $RT,
      @("'WITH DISTINCT m RETURN id(m), label(m), m.key", "'WITH DISTINCT m SET m.touched = true RETURN id(m), label(m), m.key")),
    @('wrapper becomes SECURITY INVOKER', 'GRANTS-SURFACE-VERIFIED', 'jest', $RT,
      @("CREATE OR REPLACE FUNCTION orq_graph.upsert_vertex(p_label text, p_key text, p_properties jsonb) RETURNS void`nLANGUAGE plpgsql VOLATILE SECURITY DEFINER", "CREATE OR REPLACE FUNCTION orq_graph.upsert_vertex(p_label text, p_key text, p_properties jsonb) RETURNS void`nLANGUAGE plpgsql VOLATILE SECURITY INVOKER")),
    @('unsafe search_path on a wrapper', 'GRANTS-SURFACE-VERIFIED', 'jest', $RT,
      @("CREATE OR REPLACE FUNCTION orq_graph.vertex_id(p_label text, p_key text) RETURNS bigint`nLANGUAGE plpgsql STABLE SECURITY DEFINER SET search_path = ag_catalog, pg_catalog, pg_temp", "CREATE OR REPLACE FUNCTION orq_graph.vertex_id(p_label text, p_key text) RETURNS bigint`nLANGUAGE plpgsql STABLE SECURITY DEFINER SET search_path = public, ag_catalog, pg_catalog")),
    @('role verification ignores grant drift', 'GRANT-DRIFT-DETECTED', 'jest', $RT,
      @("    ok := v_actual = v_expected;", "    ok := true;")),
    @('reader receives writer wrapper execute', 'READER-NON-MUTATION', 'jest', $GR,
      @('APPEND', "GRANT EXECUTE ON FUNCTION orq_graph.upsert_vertex(text, text, jsonb) TO orqentra_graph_reader;`n")),
    @('reader receives direct ag_catalog.cypher execute', 'POSTURE-EXACT', 'jest', $GR,
      @('APPEND', "GRANT USAGE ON SCHEMA ag_catalog TO orqentra_graph_reader;`nGRANT EXECUTE ON FUNCTION ag_catalog.cypher(name, cstring, ag_catalog.agtype) TO orqentra_graph_reader;`n")),
    @('PUBLIC EXECUTE restored', 'POSTURE-EXACT', 'jest', $GR,
      @('APPEND', "GRANT EXECUTE ON ALL FUNCTIONS IN SCHEMA orq_graph TO PUBLIC;`n")),
    @('writer receives provisioning authority', 'WRITER-NO-PROVISIONING', 'jest', $GR,
      @('APPEND', "GRANT USAGE ON SCHEMA ag_catalog TO orqentra_graph_writer;`nGRANT EXECUTE ON FUNCTION ag_catalog.create_graph(name) TO orqentra_graph_writer;`n")),
    @('SECURITY DEFINER owner becomes LOGIN', 'EXEC-ROLE-POSTURE', 'jest', $BS,
      @('APPEND', "ALTER ROLE orqentra_graph_read_exec LOGIN;`n")),
    @('owner becomes SUPERUSER', 'EXEC-ROLE-POSTURE', 'jest', $BS,
      @('APPEND', "ALTER ROLE orqentra_graph_read_exec SUPERUSER;`n")),
    @('owner becomes BYPASSRLS', 'RLS-EXEC-DIRECT-SQL', 'jest', $BS,
      @('APPEND', "ALTER ROLE orqentra_graph_read_exec BYPASSRLS;`n")),
    @('RLS tenant policy made permissive', 'RLS-EXEC-DIRECT-SQL', 'jest', "$P/age/age-namespace-provisioner.ts",
      @("return ``(current_setting('app.current_organization_id', true) = `${orgLiteral(org)})``;", "return ``(true OR `${orgLiteral(org)} IS NULL)``;")),
    @('FORCE RLS not applied', 'ISOLATION-INSPECT', 'jest', "$P/age/age-namespace-provisioner.ts",
      @("        if (!table.forceRowSecurity) await q(``ALTER TABLE `${target} FORCE ROW LEVEL SECURITY``);`n", "")),
    @('org-stamp CHECK constraint removed', 'RLS-EXEC-CYPHER', 'jest', "$P/age/age-namespace-provisioner.ts",
      @("        if (!tables.find((t) => t.name === parent)?.hasStamp) {", "        if (tables.length < 0 && !tables.find((t) => t.name === parent)?.hasStamp) {")),
    @('backend-linger assertion removed', 'LINGER-EVIDENCE', 'linger', 'packages/shared-graph/test/age.integration.spec.ts',
      @('REGION', '    // BEGIN LINGER ASSERTION', '    // END LINGER ASSERTION')),
    @('credential verification accepts the wrong role', 'CRED-WRONG-ROLE', 'cred', $CT,
      @("if (`$stored.Role -ne `$ExpectRole -or -not (`$stored.Password -is [Security.SecureString])) { throw 'shape' }", "if (-not (`$stored.Password -is [Security.SecureString])) { throw 'shape' }")),
    @('secret written plaintext', 'CRED-NO-PLAINTEXT', 'cred', $CT,
      @("Role = `$Role; Created = (Get-Date).ToString('o')", "Role = `$Role; Plain = `$Password; Created = (Get-Date).ToString('o')")),
    @('persistent environment variable used', 'CRED-NO-PERSISTENT-ENV', 'cred', $CT,
      @("[Environment]::SetEnvironmentVariable(`$EnvVarName, `$pw, 'Process')", "[Environment]::SetEnvironmentVariable(`$EnvVarName, `$pw, 'User')"))
)

$specExit = 1
$shaBefore = @{}
try {
    Write-Host ''
    Write-Host '=== 0. Pre-flight (real development is never mutated) ===' -ForegroundColor Cyan
    foreach ($f in $FenceBoot, $SchedBoot, $GraphBoot, $GraphGrant, $GraphRt, $CredTest, $V044, (Join-Path $PkgDir $Spec), (Join-Path $InitDir '01_extensions.sql')) { Check "present: $(Split-Path -Leaf $f)" (Test-Path -LiteralPath $f) }
    Check 'V044 is its frozen bytes' ((Sha $V044) -eq $V044Sha)
    Check 'no V045 or later exists' (-not (Get-ChildItem -LiteralPath $Migrations -Filter 'V*.sql' | Where-Object { $_.Name -match '^V(\d+)__' -and [int]$Matches[1] -gt 44 }))
    $imgLabels = (Native 'docker' @('image', 'inspect', '-f', '{{json .Config.Labels}}', $Image)).Output
    $imgLabel = try { ($imgLabels | ConvertFrom-Json).'org.orqentra.age.version' } catch { "$imgLabels" }
    Check "image $Image is built and labelled AGE 1.6.0 (found '$imgLabel')" ($imgLabel -eq '1.6.0')
    $busy = Get-NetTCPConnection -LocalPort $HostPort -State Listen -ErrorAction SilentlyContinue
    Check "host port $HostPort is free" (-not $busy)
    $free = FreeMb
    Check "resource gate: free host RAM $free MB >= $MinFreeMb MB" ($free -ge $MinFreeMb)
    foreach ($f in @(Get-ChildItem -LiteralPath $SrcDir -File -Recurse) + @(Get-Item -LiteralPath $V044, $GraphBoot, $GraphGrant, $GraphRt, (Join-Path $RepoRoot ($CT -replace '/', '\')), (Join-Path $PkgDir $Spec))) { $shaBefore[$f.FullName] = Sha $f.FullName }
    if ($script:Failures -gt 0) { throw 'Pre-flight failed: refusing to create the disposable cluster.' }

    Remove-Disposable

    Write-Host ''
    Write-Host '=== 1. Image hygiene (no container state involved) ===' -ForegroundColor Cyan
    # The probe script goes in on STDIN (Windows PowerShell 5.1 mangles a long `sh -c` argument); line 1 is sacrificial
    # because piped native input may start with a byte-order mark.
    $probeScript = @(
        ':', 'postgres --version', 'cat /etc/alpine-release', 'ls /lib/ld-musl-* >/dev/null 2>&1 && echo musl',
        'test -f /usr/local/lib/postgresql/age.so && echo age-so', 'readlink /usr/local/lib/postgresql/plugins/age.so',
        'for t in gcc cc make clang flex bison git; do command -v $t >/dev/null 2>&1 && echo tool:$t; done',
        'test -e /usr/src/age && echo source-present', 'test -e /out && echo out-present', 'echo probe-complete') -join "`n"
    $probe = ((($probeScript + "`n") | & docker run --rm -i --entrypoint sh --label $Label $Image 2>&1 | ForEach-Object { "$_" }) -join "`n").Trim()
    Check 'image probe ran to completion (sentinel seen; the checks below are not vacuous)' ($probe -match '(?m)^probe-complete$')
    Check 'PostgreSQL 16.14' ($probe -match 'postgres \(PostgreSQL\) 16\.14')
    Check 'Alpine 3.23.4 / musl (the live lineage)' (($probe -match '(?m)^3\.23\.4$') -and ($probe -match '(?m)^musl$'))
    Check 'age.so installed; $libdir/plugins/age.so -> ../age.so' (($probe -match '(?m)^age-so$') -and ($probe -match '(?m)^\.\./age\.so$'))
    Check 'no compiler / build toolchain in the final image' ($probe -notmatch 'tool:(gcc|cc|make|clang|flex|bison|git)')
    Check 'no AGE source checkout or build output in the final image' ($probe -notmatch 'source-present|out-present')

    Write-Host ''
    Write-Host '=== 2. Fresh disposable cluster: init bootstrap + Flyway V001 -> V044 (template, no AGE) ===' -ForegroundColor Cyan
    & docker network create --label $Label $Network 2>&1 | Out-Null
    $env:POSTGRES_PASSWORD = $OwnerPw
    $runArgs = @('run', '-d', '--name', $Container, '--label', $Label, '--network', $Network,
                 '-e', "POSTGRES_USER=$Owner", '-e', 'POSTGRES_PASSWORD', '-e', "POSTGRES_DB=$Db",
                 '-v', "${InitDir}:/docker-entrypoint-initdb.d:ro",
                 '-p', "127.0.0.1:${HostPort}:5432", $Image)
    $startedId = (Native 'docker' $runArgs).Output
    $env:POSTGRES_PASSWORD = $null
    $ready = $false
    for ($i = 0; $i -lt 90 -and -not $ready; $i++) { Start-Sleep -Milliseconds 1000; $ready = ((OwnerSql 'SELECT 1') -eq '1') }
    Start-Sleep -Milliseconds 1500
    for ($i = 0; $i -lt 30 -and ((OwnerSql 'SELECT 1') -ne '1'); $i++) { Start-Sleep -Milliseconds 1000 }
    Check 'disposable cluster accepts TCP connections' $ready
    $inspectId = (Native 'docker' @('inspect', '-f', '{{.Id}}', $Container)).Output
    $ports = (Native 'docker' @('inspect', '-f', '{{json .HostConfig.PortBindings}}', $Container)).Output | ConvertFrom-Json
    $binding = @($ports.'5432/tcp')
    Check 'the container spoken to is the one this run started' ($startedId -and $inspectId -eq $startedId)
    Check "the only published port is 127.0.0.1:$HostPort" (($binding.Count -eq 1) -and ($binding[0].HostIp -eq '127.0.0.1') -and ($binding[0].HostPort -eq "$HostPort"))
    Check 'fresh cluster: no AGE, no graph roles' (((OwnerSql "SELECT count(*) FROM pg_extension WHERE extname = 'age'") -eq '0') -and ((OwnerSql "SELECT count(*) FROM pg_roles WHERE rolname LIKE 'orqentra_graph%'") -eq '0'))
    if ($script:Failures -gt 0) { throw 'Refusing to continue: the cluster is not provably disposable.' }

    $locQ = "SELECT datcollate || '|' || datctype || '|' || pg_encoding_to_char(encoding) || '|' || datlocprovider::text || '|' || coalesce(datcollversion, '-') FROM pg_database WHERE datname = current_database()"
    $liveLoc = LiveReadOnly $locQ
    $diskLoc = OwnerSql $locQ
    Check "locale / collation identical to real development (live '$liveLoc', disposable '$diskLoc')" (($liveLoc -match '^[^|]+\|[^|]+\|UTF8\|[a-z]\|[^|]+$') -and ($liveLoc -eq $diskLoc))
    Check 'committed F2a fence-owner bootstrap' ((RunScript $FenceBoot).ExitCode -eq 0)
    Check 'committed scheduler bootstrap' ((RunScript $SchedBoot).ExitCode -eq 0)
    $env:FLYWAY_PASSWORD = $OwnerPw
    $fw = @('run', '--rm', '--label', $Label, '-e', 'FLYWAY_PASSWORD', '--network', $Network, '-v', "${Migrations}:/flyway/sql:ro", 'flyway/flyway:10',
            "-url=jdbc:postgresql://${Container}:5432/$Db", "-user=$Owner", '-connectRetries=10', '-target=044', 'migrate')
    $flyway = Native 'docker' $fw
    $env:FLYWAY_PASSWORD = $null
    Check "Flyway migrate exit code 0 (found $($flyway.ExitCode))" ($flyway.ExitCode -eq 0) ($flyway.Output)
    Check "template head is V044 (found $(OwnerSql 'SELECT max(version) FROM flyway_schema_history WHERE success'))" ((OwnerSql 'SELECT max(version) FROM flyway_schema_history WHERE success') -eq '044')
    Check 'no failed migration rows' ((OwnerSql 'SELECT count(*) FROM flyway_schema_history WHERE NOT success') -eq '0')
    $extQ = "SELECT string_agg(extname, ',' ORDER BY extname) FROM pg_extension"
    $liveExt = LiveReadOnly $extQ
    Check "template extensions identical to real development ('$(OwnerSql $extQ)')" ($liveExt -and ($liveExt -eq (OwnerSql $extQ)))

    $env:ORQENTRA_GRAPH_AGE_TEST_HOST = '127.0.0.1'
    $env:ORQENTRA_GRAPH_AGE_TEST_PORT = "$HostPort"
    $env:ORQENTRA_GRAPH_AGE_TEST_TEMPLATE_DATABASE = $Db
    $env:ORQENTRA_GRAPH_AGE_TEST_ADMIN_USER = $Owner
    $env:ORQENTRA_GRAPH_AGE_TEST_ADMIN_PASSWORD = $OwnerPw

    Write-Host ''
    Write-Host '=== 3. Integration spec (hardened runtime boundary against real AGE) ===' -ForegroundColor Cyan
    $spec = Jest @($Spec)
    $specExit = $spec.ExitCode
    Write-Host "  $($spec.Summary)"
    foreach ($line in (($spec.Output -split "`r?`n") | Where-Object { $_ -match '^S12-G2 (synthetic orgs|linger checked):' })) { Write-Host "  $line" }
    Check "integration spec exit code 0 (found $($spec.ExitCode))" ($spec.ExitCode -eq 0)
    Check "integration spec actually RAN: $($spec.Passed) passed, $($spec.Skipped) skipped, report parsed" ($spec.Parsed -and $spec.Passed -gt 20 -and $spec.Skipped -eq 0 -and $spec.Failed.Count -eq 0)
    Check 'LINGER-EVIDENCE: the server-side linger assertion ran (rounds=5, active_after_grace=0)' ($spec.Output -match '(?m)^S12-G2 linger checked: rounds=5 .*active_after_grace=0$')
    if ($spec.ExitCode -ne 0) { Write-Host $spec.Output }
    Check 'no graph-role session left open after the spec' ((OwnerSql "SELECT count(*) FROM pg_stat_activity WHERE usename LIKE 'orqentra_graph_%'" 'postgres') -eq '0')
    Check 'the spec dropped its database' ((OwnerSql "SELECT count(*) FROM pg_database WHERE datname LIKE 'orq_graph_t_%'" 'postgres') -eq '0')

    Write-Host ''
    Write-Host '=== 4. Whole shared-graph suite (unit + static + integration) ===' -ForegroundColor Cyan
    $all = Jest @()
    Write-Host "  $($all.Summary)"
    Check "shared-graph suite exit code 0 (found $($all.ExitCode))" ($all.ExitCode -eq 0)
    Check "shared-graph suite: $($all.Passed) passed, 0 failed, 0 skipped, no broken suite" ($all.Parsed -and $all.Failed.Count -eq 0 -and $all.Skipped -eq 0 -and $all.Broken.Count -eq 0)
    if ($all.ExitCode -ne 0) { Write-Host $all.Output }

    Write-Host ''
    Write-Host '=== 5. Credential tooling (temporary stores, separate disposable database) ===' -ForegroundColor Cyan
    $cred = Invoke-CredentialProof
    foreach ($id in $cred.Passed) { Write-Host "  credcheck PASS $id" }
    foreach ($line in (($cred.Output -split "`r?`n") | Where-Object { $_ -match '^CREDCHECK .* FAIL' })) { Write-Host "  $line" -ForegroundColor Red }
    Check 'credential database prepared with the committed graph surface' $cred.SetupOk
    Check "credential proof exit code 0 (found $($cred.ExitCode)); $($cred.Passed.Count) checks passed, $($cred.Failed.Count) failed" (($cred.ExitCode -eq 0) -and ($cred.Failed.Count -eq 0) -and ($cred.Passed.Count -eq 19))
    Check 'credential database dropped' ((OwnerSql "SELECT count(*) FROM pg_database WHERE datname = '$CredDb'" 'postgres') -eq '0')

    if ($MutationMatrix) {
        Write-Host ''
        Write-Host '=== 6. Mutation matrix (each caught by ITS assertion; restored byte-identically) ===' -ForegroundColor Cyan
        $script:MutCount = 0; $script:MutCaught = 0; $script:MutFalse = 0
        foreach ($m in $Mutations) {
            $name = $m[0]; $expect = $m[1]; $runner = $m[2]
            if ($MutationFilter -and $name -notmatch $MutationFilter) { continue }
            $script:MutCount++
            $edits = @{}; $file = Join-Path $RepoRoot ($m[3] -replace '/', '\')
            $ok = $true
            for ($k = 4; $k -lt $m.Count; $k++) {
                $e = $m[$k]
                if ($e[0] -eq 'FILE') { $file = Join-Path $RepoRoot ($e[1] -replace '/', '\'); continue }
                if (-not $edits.ContainsKey($file)) {
                    $edits[$file] = [pscustomobject]@{ Original = [IO.File]::ReadAllBytes($file); Sha = (Sha $file); Text = [IO.File]::ReadAllText($file) }
                }
                $t = $edits[$file].Text
                if ($e[0] -eq 'APPEND') { $edits[$file].Text = $t + "`n" + $e[1]; continue }
                if ($e[0] -eq 'REGION') {
                    $s = $t.IndexOf($e[1]); $x = $t.IndexOf($e[2])
                    if ($s -lt 0 -or $x -lt $s) { $ok = $false; break }
                    $edits[$file].Text = $t.Substring(0, $s) + $t.Substring($x + $e[2].Length); continue
                }
                if (-not $t.Contains($e[0])) { $ok = $false; break }
                $edits[$file].Text = $t.Replace($e[0], $e[1])
            }
            if (-not $ok) { Check "mutation applies: $name" $false 'find text not present'; continue }
            try {
                foreach ($f in $edits.Keys) { [IO.File]::WriteAllText($f, $edits[$f].Text, (New-Object Text.UTF8Encoding($false))) }
                if ($runner -eq 'cred') {
                    $r = Invoke-CredentialProof
                    $direct = $r.SetupOk -and ($r.ExitCode -ne 0) -and ($r.ExitCode -ne -999) -and ($r.ExitCode -ne 124) -and ($r.Failed -contains $expect)
                    $detail = "exit $($r.ExitCode); failed: $($r.Failed -join ',')"
                    $anyFailure = $r.ExitCode -ne 0
                } else {
                    $r = Jest @() -WallMs 900000
                    if ($runner -eq 'linger') {
                        $evidence = $r.Output -match '(?m)^S12-G2 linger checked: rounds=5 .*active_after_grace=0$'
                        $direct = $r.Parsed -and ($r.Broken.Count -eq 0) -and (-not $evidence)
                        $anyFailure = -not $evidence
                        $detail = "exit $($r.ExitCode); linger evidence present: $evidence"
                    } else {
                        $hit = @($r.Failed | Where-Object { $_ -match [regex]::Escape($expect + ':') })
                        $direct = ($r.ExitCode -ne 0) -and ($r.ExitCode -ne -999) -and ($r.ExitCode -ne 124) -and $r.Parsed -and ($hit.Count -gt 0) -and ($r.Broken.Count -eq 0)
                        $anyFailure = $r.ExitCode -ne 0
                        $detail = "exit $($r.ExitCode), $($r.Failed.Count) failed, broken $($r.Broken.Count)"
                    }
                }
                if ($direct) { $script:MutCaught++ } elseif ($anyFailure) { $script:MutFalse++ }
                Check "caught by $expect : $name ($detail)" $direct
            } finally {
                foreach ($f in $edits.Keys) { [IO.File]::WriteAllBytes($f, $edits[$f].Original) }
            }
            foreach ($f in $edits.Keys) { Check "  ... restored byte-identically: $(Split-Path -Leaf $f)" ((Sha $f) -eq $edits[$f].Sha) }
        }
        Write-Host "  MUTANTS: $($script:MutCount) applied, $($script:MutCaught) caught directly, $($script:MutFalse) false catches"
        Check 'every mutant caught directly, no false catch' (($script:MutCount -gt 0) -and ($script:MutCaught -eq $script:MutCount) -and ($script:MutFalse -eq 0))
        $control = Jest @()
        Check "control: the unmutated suite passes after the matrix (exit $($control.ExitCode))" (($control.ExitCode -eq 0) -and $control.Parsed -and ($control.Failed.Count -eq 0) -and ($control.Skipped -eq 0))
        $controlCred = Invoke-CredentialProof
        Check "control: the unmutated credential proof passes after the matrix (exit $($controlCred.ExitCode))" (($controlCred.ExitCode -eq 0) -and ($controlCred.Failed.Count -eq 0))
    }
}
finally {
    Write-Host ''
    Write-Host '=== Cleanup ===' -ForegroundColor Cyan
    Remove-Disposable
    Check 'disposable container removed (graph roles, databases and test data go with it)' (-not (& docker ps -aq --filter "label=$Label" 2>$null))
    Check 'disposable network removed' (-not (& docker network ls -q --filter "label=$Label" 2>$null))
    foreach ($v in @($script:Volumes | Where-Object { $_ })) { Check "disposable data volume removed: $($v.Substring(0, [Math]::Min(12, $v.Length)))" (-not (& docker volume ls -q --filter "name=^$v$" 2>$null)) }
    Check 'the disposable data volume was identified for removal' (@($script:Volumes | Where-Object { $_ }).Count -ge 1)
    $leftStores = @(Get-ChildItem -LiteralPath ([IO.Path]::GetTempPath()) -Directory -Filter 'orq-s12g2-cred-*' -ErrorAction SilentlyContinue)
    Check 'no temporary credential store left behind' ($leftStores.Count -eq 0)
    Check 'no graph credential store in the operator profile' (-not (Get-ChildItem -LiteralPath $env:USERPROFILE -Force -Filter '.orqentra-pg-graph-*' -ErrorAction SilentlyContinue))
    foreach ($n in 'ORQENTRA_PG_GRAPH_WRITER_PASSWORD', 'ORQENTRA_PG_GRAPH_READER_PASSWORD') {
        Check "no persistent $n (User / Machine)" ((-not [Environment]::GetEnvironmentVariable($n, 'User')) -and (-not [Environment]::GetEnvironmentVariable($n, 'Machine')))
    }
    foreach ($k in $shaBefore.Keys) {
        if (Test-Path -LiteralPath $k) { Check "bytes unchanged by the run: $(Split-Path -Leaf $k)" ((Sha $k) -eq $shaBefore[$k]) }
    }
    foreach ($v in 'ORQENTRA_GRAPH_AGE_TEST_HOST', 'ORQENTRA_GRAPH_AGE_TEST_PORT', 'ORQENTRA_GRAPH_AGE_TEST_TEMPLATE_DATABASE',
                   'ORQENTRA_GRAPH_AGE_TEST_ADMIN_USER', 'ORQENTRA_GRAPH_AGE_TEST_ADMIN_PASSWORD', 'PGPASSWORD', 'FLYWAY_PASSWORD', 'POSTGRES_PASSWORD') {
        Remove-Item "Env:$v" -ErrorAction SilentlyContinue
    }
    $OwnerPw = $null
    Write-Host ''
    if ($script:Failures -eq 0) { Write-Host "ALL $($script:Checks) CHECKS PASSED" -ForegroundColor Green }
    else { Write-Host "$($script:Failures) of $($script:Checks) CHECKS FAILED" -ForegroundColor Red }
}

exit ([int]($script:Failures -gt 0))
