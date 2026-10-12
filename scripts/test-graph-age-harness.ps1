<#
.SYNOPSIS
    Build Order Step 12, S12-G1 - DISPOSABLE proof of the PostgreSQL 16 + Apache AGE foundation: the pinned derived image
    (infra/docker/postgres/age), the existing PostgreSQL foundation on it (init bootstrap + Flyway V001 -> V044), AGE
    loading, and the packages/shared-graph port, AGE adapter and per-organization namespace primitive - including the
    D-G2 two-organization isolation and the AGE label-table RLS defense-in-depth proof as NON-superuser proof roles.

.DESCRIPTION
    REAL DEVELOPMENT IS NEVER MUTATED. PostgreSQL roles are cluster-wide, so this harness starts its OWN cluster from the
    AGE image on its own Docker network, published on 127.0.0.1 only, with per-run random passwords, and destroys the
    container, network and data volume afterwards. The only contact with real development is two READ-ONLY catalog
    queries through `docker exec orqentra-postgres` (database locale / collation and the extension list) used as the
    comparison baseline; nothing is written there. No Kafka, Redis, Vault, connector or vendor is contacted.

    THE IMAGE IS NOT BUILT HERE (one heavy step at a time on a 16 GB host). Build it first:
        docker build -t orqentra-postgres-age:16.14-age1.6.0 infra/docker/postgres/age
    The harness refuses to start below -MinFreeMb of free host RAM.

    WHAT RUNS
      0. pre-flight: V044 frozen bytes, no V045, image present with the S12-G1 labels, port free, RAM gate;
      1. image hygiene: PostgreSQL 16.14 on Alpine (musl), age.so + plugins symlink present, no toolchain, no source
         checkout, no secret-bearing history;
      2. a fresh cluster WITH the compose init mount (infra/docker/postgres/init), the committed fence + scheduler
         bootstraps, Flyway V001 -> V044; locale / collation and extensions compared with real development (read only);
      3. CREATE EXTENSION age (disposable bootstrap authority - test setup, NOT a migration); flyway validate after it;
      4. two proof-only roles (LOGIN NOSUPERUSER NOBYPASSRLS NOINHERIT, own nothing), per-run passwords on STDIN;
      5. packages/shared-graph/test/age.integration.spec.ts (provisioning, isolation, RLS, bounds, failures, replay);
      6. the whole shared-graph suite (unit + static + integration);
      7. -MutationMatrix: each mutant must make ITS named assertion fail (read from Jest's JSON report, not inferred from
         the exit code); a suite that fails to compile is a FALSE catch and fails the matrix; every file restored
         byte-identically (SHA-256).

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
$Writer     = 's12g1_graph_writer_proof'
$Reader     = 's12g1_graph_reader_proof'
$DevPg      = 'orqentra-postgres'
$Operator   = Join-Path $RepoRoot 'infra\docker\postgres\operator'
$InitDir    = Join-Path $RepoRoot 'infra\docker\postgres\init'
$Migrations = Join-Path $RepoRoot 'migrations\postgresql'
$FenceBoot  = Join-Path $Operator 'orqentra_event_type_fence_grants.sql'
$SchedBoot  = Join-Path $Operator 'orqentra_scheduler_bootstrap.sql'
$V044       = Join-Path $Migrations 'V044__entity_registry_authority.sql'
$V044Sha    = 'e85b76e630b0e25f7d98ddca61faaf5c8c3f75085a2ba92e33cc9c0865ec167c'
$PkgDir     = Join-Path $RepoRoot 'packages\shared-graph'
$Spec       = 'test/age.integration.spec.ts'
$SrcDir     = Join-Path $PkgDir 'src'

if ($Container -eq $DevPg -or $HostPort -eq 5433 -or $Db -notmatch 'graph_age_test$' -or $Container -notmatch 'disposable$') {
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
$OwnerPw = NewPw; $WriterPw = NewPw; $ReaderPw = NewPw

function Native {
    # Runs a native command and returns its merged output as one string plus its REAL exit code.
    param([string]$Exe, [string[]]$Arguments)
    $out = (& $Exe @Arguments 2>&1 | ForEach-Object { "$_" } | Out-String).Replace("`r", '').Trim()
    return [pscustomobject]@{ Output = $out; ExitCode = $LASTEXITCODE }
}
function OwnerSql {
    param([string]$Statement)
    $env:PGPASSWORD = $OwnerPw
    $r = Native 'docker' @('exec', '-e', 'PGPASSWORD', $Container, 'psql', '-h', '127.0.0.1', '-U', $Owner, '-d', $Db, '-v', 'ON_ERROR_STOP=1', '-qAt', '-c', $Statement)
    $env:PGPASSWORD = $null
    return $r.Output
}
function OwnerStdin {
    param([string]$Sql)
    $env:PGPASSWORD = $OwnerPw
    $a = @('exec', '-e', 'PGPASSWORD', '-i', $Container, 'psql', '-h', '127.0.0.1', '-U', $Owner, '-d', $Db, '-v', 'ON_ERROR_STOP=1', '-f', '-')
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
function RunScript { param([string]$Path) OwnerStdin ([IO.File]::ReadAllText($Path)) }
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
    # Runs Jest in-band with a JSON report. Returns the REAL exit code (-999 if the process handle yielded none, 124 on
    # the wall-clock bound), the failed assertion titles, and the suites that failed to RUN (compile / load errors).
    param([string[]]$Paths, [int]$WallMs = 600000)
    $log = [IO.Path]::GetTempFileName(); $json = [IO.Path]::GetTempFileName()
    $cmdLine = '/c npx jest --runInBand --json --outputFile="' + $json + '" ' + ($Paths -join ' ') + ' > "' + $log + '" 2>&1'
    $p = Start-Process -FilePath 'cmd.exe' -ArgumentList $cmdLine -WorkingDirectory $PkgDir -NoNewWindow -PassThru
    # The handle MUST be taken now: without it Windows PowerShell reports ExitCode as $null after exit.
    $null = $p.Handle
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
    return [pscustomobject]@{ Output = $out; ExitCode = $code; Failed = $failed; Broken = $broken; Passed = $passed;
                              Skipped = $skipped; Parsed = $parsed; Summary = "$summary" }
}

# -- The S12-G1 mutation matrix: [name, expected failing assertion id, file (package-relative), @(find, replace)...] ----
$S = 'src'
$Mutations = @(
    @('namespace no longer includes org identity', 'NS-FORMAT', "$S/age/age-namespace.ts",
      @("AGE_NAMESPACE_PREFIX + trusted.split('-').join('')", "AGE_NAMESPACE_PREFIX + '0'.repeat(32)")),
    @('cross-org namespace collision (identity truncated)', 'NS-ORG-IDENTITY', "$S/age/age-namespace.ts",
      @("AGE_NAMESPACE_PREFIX + trusted.split('-').join('')", "AGE_NAMESPACE_PREFIX + trusted.split('-').slice(0, 4).join('').padEnd(32, '0')")),
    @('caller can provide a graph name', 'NO-CALLER-GRAPH', "$S/age/age-graph-client.ts",
      @("return this.run(org, 'read', timeoutMs, true, async (q, graph) => {", "return this.run(org, 'read', timeoutMs, true, async (q, ownGraph) => {`n      const graph = (query as unknown as { graph?: string }).graph ?? ownGraph;")),
    @('invalid org id accepted', 'NS-INVALID-ORG', "$S/organization-identity.ts",
      @("if (!ORGANIZATION_UUID.test(lowered) || lowered === NIL_UUID)", "if (lowered === NIL_UUID)")),
    @('unvalidated (cast) org id selects a namespace', 'NS-CAST-BYPASS', "$S/organization-identity.ts",
      @("  if (trusted !== value) throw new GraphClientError('invalid_organization');`n", "")),
    @('forged caller label accepted', 'CLOSED-LABELS', "$S/graph-vocabulary.ts",
      @("  if (!(vocabulary.vertexLabels as readonly unknown[]).includes(label)) throw new GraphClientError('invalid_request');", "  if (typeof (label as { name?: unknown })?.name !== 'string') throw new GraphClientError('invalid_request');")),
    @('org filter removed from traversal', 'ORG-STAMP', "$S/age/age-statements.ts",
      @("'WHERE m.organization_id = `$organization_id AND id(m) <> id(s) '", "'WHERE id(m) <> id(s) '")),
    @('hop bound removed', 'BOUND-HOPS', "$S/graph-bounds.ts",
      @("return integerInRange(value, 1, GRAPH_MAX_HOPS);", "return integerInRange(value, 1, Number.MAX_SAFE_INTEGER);")),
    @('result bound removed', 'BOUND-LIMIT', "$S/graph-bounds.ts",
      @("integerInRange(value, 1, GRAPH_MAX_RESULT_LIMIT)", "integerInRange(value, 1, Number.MAX_SAFE_INTEGER)")),
    @('LIMIT dropped from the traversal statement', 'HOP-LITERAL', "$S/age/age-statements.ts",
      @("ORDER BY m.key, label(m) LIMIT `${limit}", "ORDER BY m.key, label(m)")),
    @('server statement timeout removed', 'PROTOCOL', "$S/age/age-graph-client.ts",
      @("      await q(AGE_STATEMENTS.statementTimeout, [String(timeoutMs)]);`n", "")),
    @('client deadline removed', 'FAIL-DEADLINE', "$S/age/age-graph-client.ts",
      @("timer = setTimeout(() => reject(new GraphClientError('query_timeout')), timeoutMs + DEADLINE_GRACE_MS);", "timer = setTimeout(() => undefined, timeoutMs + DEADLINE_GRACE_MS);")),
    @('connection reused after a failure', 'FAIL-QUERY', "$S/age/age-graph-client.ts",
      @("      release(failed || lease.expired);", "      release(lease.expired);")),
    @('deadline leaves the runaway connection checked out', 'FAIL-DEADLINE', "$S/age/age-graph-client.ts",
      @("        lease.expired = true;`n        lease.kill();", "        lease.expired = true;")),
    @('arbitrary query text accepted (raw Cypher on the port)', 'PORT-SURFACE', "$S/graph-client.port.ts",
      @("  namespaceStatus(organizationId: TrustedOrganizationId): Promise<GraphNamespaceStatus>;", "  namespaceStatus(organizationId: TrustedOrganizationId): Promise<GraphNamespaceStatus>;`n  rawCypher(organizationId: TrustedOrganizationId, cypher: string): Promise<unknown>;"),
      @('FILE', "$S/age/age-graph-client.ts"),
      @("  async upsertVertex(", "  async rawCypher(organizationId: TrustedOrganizationId, cypher: string): Promise<unknown> {`n    return this.run(organizationId, 'read', GRAPH_DEFAULT_TIMEOUT_MS, true, (q, graph) => q(``SELECT * FROM ag_catalog.cypher('`${graph}', `$`$ `${cypher} `$`$) AS (r ag_catalog.agtype)``));`n  }`n`n  async upsertVertex(")),
    @('value interpolated instead of parameterized', 'PARAMETERIZED', "$S/age/age-graph-client.ts",
      @("const text = upsertVertexStatement(graph, label.name, props.map(([n]) => n));", "const text = upsertVertexStatement(graph, label.name, props.map(([n]) => n)).replace('key: `$key', ``key: '`${key}'``);")),
    @('infrastructure failure converted to empty success', 'FAIL-TIMEOUT', "$S/age/age-graph-client.ts",
      @("      throw classifyAgeFailure(error, phase);`n    } finally {`n      release(failed || lease.expired);", "      void classifyAgeFailure(error, phase);`n      return { startFound: false, vertices: [], truncated: false } as unknown as T;`n    } finally {`n      release(failed || lease.expired);")),
    @('absent namespace reported as empty success', 'FAIL-NAMESPACE-ABSENT', "$S/age/age-graph-client.ts",
      @("if (requireNamespace && !present) throw new GraphClientError('namespace_absent');", "if (requireNamespace && !present) return { startFound: false, vertices: [], truncated: false } as unknown as T;")),
    @('read transactions no longer READ ONLY', 'PROTOCOL', "$S/age/age-statements.ts",
      @("begin: { read: 'BEGIN READ ONLY', write: 'BEGIN' }", "begin: { read: 'BEGIN', write: 'BEGIN' }")),
    @('tenant context never set (echo faked)', 'ISOLATION-PORT', "$S/age/age-statements.ts",
      @("tenantContext: `"SELECT set_config('app.current_organization_id', `$1, true) AS organization_id`"", "tenantContext: 'SELECT `$1::text AS organization_id'")),
    @('RLS tenant policy made permissive', 'RLS-DIRECT-SQL', "$S/age/age-namespace-provisioner.ts",
      @("return ``(current_setting('app.current_organization_id', true) = `${orgLiteral(org)})``;", "return ``(true OR `${orgLiteral(org)} IS NULL)``;")),
    @('FORCE RLS not applied', 'ISOLATION-INSPECT', "$S/age/age-namespace-provisioner.ts",
      @("        if (!table.forceRowSecurity) await q(``ALTER TABLE `${target} FORCE ROW LEVEL SECURITY``);`n", "")),
    @('org-stamp CHECK constraint removed', 'RLS-CYPHER', "$S/age/age-namespace-provisioner.ts",
      @("        if (!tables.find((t) => t.name === parent)?.hasStamp) {", "        if (tables.length < 0 && !tables.find((t) => t.name === parent)?.hasStamp) {"))
)

$specExit = 1
$shaBefore = @{}
try {
    Write-Host ''
    Write-Host '=== 0. Pre-flight (real development is never mutated) ===' -ForegroundColor Cyan
    foreach ($f in $FenceBoot, $SchedBoot, $V044, (Join-Path $PkgDir $Spec), (Join-Path $InitDir '01_extensions.sql')) { Check "present: $(Split-Path -Leaf $f)" (Test-Path -LiteralPath $f) }
    Check 'V044 is its frozen bytes' ((Sha $V044) -eq $V044Sha)
    Check 'no V045 or later exists' (-not (Get-ChildItem -LiteralPath $Migrations -Filter 'V*.sql' | Where-Object { $_.Name -match '^V(\d+)__' -and [int]$Matches[1] -gt 44 }))
    $imgLabels = (Native 'docker' @('image', 'inspect', '-f', '{{json .Config.Labels}}', $Image)).Output
    $imgLabel = try { ($imgLabels | ConvertFrom-Json).'org.orqentra.age.version' } catch { "$imgLabels" }
    Check "image $Image is built and labelled AGE 1.6.0 (found '$imgLabel')" ($imgLabel -eq '1.6.0')
    $busy = Get-NetTCPConnection -LocalPort $HostPort -State Listen -ErrorAction SilentlyContinue
    Check "host port $HostPort is free" (-not $busy)
    $free = FreeMb
    Check "resource gate: free host RAM $free MB >= $MinFreeMb MB" ($free -ge $MinFreeMb)
    foreach ($f in @(Get-ChildItem -LiteralPath $SrcDir -File -Recurse) + @(Get-Item -LiteralPath $V044)) { $shaBefore[$f.FullName] = Sha $f.FullName }
    if ($script:Failures -gt 0) { throw 'Pre-flight failed: refusing to create the disposable cluster.' }

    Remove-Disposable

    Write-Host ''
    Write-Host '=== 1. Image hygiene (no container state involved) ===' -ForegroundColor Cyan
    # The probe script goes in on STDIN: Windows PowerShell 5.1 mangles a long `sh -c` argument on its way to docker.
    # (the first line is sacrificial: Windows PowerShell may prefix piped native input with a byte-order mark)
    $probeScript = @(
        ':', 'postgres --version', 'cat /etc/alpine-release', 'ls /lib/ld-musl-* >/dev/null 2>&1 && echo musl',
        'test -f /usr/local/lib/postgresql/age.so && echo age-so', 'readlink /usr/local/lib/postgresql/plugins/age.so',
        'ls /usr/local/share/postgresql/extension/ | grep -c ^age',
        'for t in gcc cc make clang flex bison git; do command -v $t >/dev/null 2>&1 && echo tool:$t; done',
        'test -e /usr/src/age && echo source-present', 'test -e /out && echo out-present', 'echo probe-complete') -join "`n"
    $probe = ((($probeScript + "`n") | & docker run --rm -i --entrypoint sh --label $Label $Image 2>&1 | ForEach-Object { "$_" }) -join "`n").Trim()
    Check 'image probe ran to completion (sentinel seen; the checks below are not vacuous)' ($probe -match '(?m)^probe-complete$')
    Check 'PostgreSQL 16.14' ($probe -match 'postgres \(PostgreSQL\) 16\.14')
    Check 'Alpine 3.23.4 / musl (the live lineage)' (($probe -match '(?m)^3\.23\.4$') -and ($probe -match '(?m)^musl$'))
    Check 'age.so installed; $libdir/plugins/age.so -> ../age.so' (($probe -match '(?m)^age-so$') -and ($probe -match '(?m)^\.\./age\.so$'))
    Check 'no compiler / build toolchain in the final image' ($probe -notmatch 'tool:(gcc|cc|make|clang|flex|bison|git)')
    Check 'no AGE source checkout or build output in the final image' ($probe -notmatch 'source-present|out-present')
    $history = (Native 'docker' @('history', '--no-trunc', '--format', '{{.CreatedBy}}', $Image)).Output
    Check 'no secret-bearing build history' ($history -notmatch 'PASSWORD|SECRET|TOKEN|VAULT_|PGPASSWORD')

    Write-Host ''
    Write-Host '=== 2. Fresh disposable cluster: init bootstrap + Flyway V001 -> V044 ===' -ForegroundColor Cyan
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
    # the entrypoint restarts the server once after init; wait until it answers on TCP again after that
    Start-Sleep -Milliseconds 1500
    for ($i = 0; $i -lt 30 -and ((OwnerSql 'SELECT 1') -ne '1'); $i++) { Start-Sleep -Milliseconds 1000 }
    Check 'disposable cluster accepts TCP connections' $ready
    $inspectId = (Native 'docker' @('inspect', '-f', '{{.Id}}', $Container)).Output
    $ports = (Native 'docker' @('inspect', '-f', '{{json .HostConfig.PortBindings}}', $Container)).Output | ConvertFrom-Json
    $binding = @($ports.'5432/tcp')
    Check 'the container spoken to is the one this run started' ($startedId -and $inspectId -eq $startedId)
    Check "the only published port is 127.0.0.1:$HostPort" (($binding.Count -eq 1) -and ($binding[0].HostIp -eq '127.0.0.1') -and ($binding[0].HostPort -eq "$HostPort"))
    Check 'fresh cluster: no AGE extension, no ag_catalog, no proof roles' (((OwnerSql "SELECT count(*) FROM pg_extension WHERE extname = 'age'") -eq '0') -and ((OwnerSql "SELECT count(*) FROM pg_namespace WHERE nspname = 'ag_catalog'") -eq '0') -and ((OwnerSql "SELECT count(*) FROM pg_roles WHERE rolname IN ('$Writer', '$Reader')") -eq '0'))
    if ($script:Failures -gt 0) { throw 'Refusing to continue: the cluster is not provably disposable.' }

    $locQ = "SELECT datcollate || '|' || datctype || '|' || pg_encoding_to_char(encoding) || '|' || datlocprovider::text || '|' || coalesce(datcollversion, '-') FROM pg_database WHERE datname = current_database()"
    $liveLoc = LiveReadOnly $locQ
    $diskLoc = OwnerSql $locQ
    # well-formed first: two identical ERROR texts must never read as "identical locales"
    Check "locale / collation identical to real development (live '$liveLoc', disposable '$diskLoc')" (($liveLoc -match '^[^|]+\|[^|]+\|UTF8\|[a-z]\|[^|]+$') -and ($liveLoc -eq $diskLoc))
    $ver = OwnerSql 'SHOW server_version'
    Check "server_version 16.14 (found $ver)" ($ver -eq '16.14')

    Check 'committed F2a fence-owner bootstrap' ((RunScript $FenceBoot).ExitCode -eq 0)
    Check 'committed scheduler bootstrap' ((RunScript $SchedBoot).ExitCode -eq 0)
    $env:FLYWAY_PASSWORD = $OwnerPw
    $fw = @('run', '--rm', '--label', $Label, '-e', 'FLYWAY_PASSWORD', '--network', $Network, '-v', "${Migrations}:/flyway/sql:ro", 'flyway/flyway:10',
            "-url=jdbc:postgresql://${Container}:5432/$Db", "-user=$Owner", '-connectRetries=10', '-target=044', 'migrate')
    $flyway = Native 'docker' $fw
    $env:FLYWAY_PASSWORD = $null
    Check "Flyway migrate exit code 0 (found $($flyway.ExitCode))" ($flyway.ExitCode -eq 0) ($flyway.Output)
    Check 'Flyway output has no ERROR line' ($flyway.Output -notmatch '(?m)^ERROR')
    $head = OwnerSql 'SELECT max(version) FROM flyway_schema_history WHERE success'
    Check "disposable head is V044 (found $head)" ($head -eq '044')
    Check 'no failed migration rows' ((OwnerSql 'SELECT count(*) FROM flyway_schema_history WHERE NOT success') -eq '0')
    $applied = OwnerSql "SELECT count(*) FROM flyway_schema_history WHERE version IS NOT NULL AND success"
    Check "every migration V001 .. V044 applied (found $applied versioned rows)" ([int]$applied -ge 44)
    $extQ = "SELECT string_agg(extname, ',' ORDER BY extname) FROM pg_extension"
    $liveExt = LiveReadOnly $extQ
    $diskExt = OwnerSql $extQ
    Check "extensions identical to real development before AGE ('$diskExt')" ($liveExt -and ($liveExt -eq $diskExt) -and ($diskExt -eq 'citext,pg_trgm,pgcrypto,plpgsql,uuid-ossp'))
    $exercise = "SELECT (uuid_generate_v4() IS NOT NULL)::text || (similarity('orqentra', 'orqentra') = 1)::text || ('ABC'::citext = 'abc'::citext)::text || (length(digest('x', 'sha256')) = 32)::text"
    Check 'existing extensions work (uuid-ossp, pg_trgm, citext, pgcrypto)' ((OwnerSql $exercise) -eq 'truetruetruetrue')

    Write-Host ''
    Write-Host '=== 3. Enable AGE in the DISPOSABLE database only (bootstrap authority; not a migration) ===' -ForegroundColor Cyan
    $age = OwnerStdin 'CREATE EXTENSION age;'
    Check 'CREATE EXTENSION age' ($age.ExitCode -eq 0) ($age.Output)
    Check 'AGE 1.6.0 loaded' ((OwnerSql "SELECT extversion FROM pg_extension WHERE extname = 'age'") -eq '1.6.0')
    Check 'existing extensions still work with AGE installed' ((OwnerSql $exercise) -eq 'truetruetruetrue')
    Check 'shared_preload_libraries untouched (AGE is loaded per session, not preloaded)' ((OwnerSql 'SHOW shared_preload_libraries') -eq '')
    $env:FLYWAY_PASSWORD = $OwnerPw
    $fwv = @('run', '--rm', '--label', $Label, '-e', 'FLYWAY_PASSWORD', '--network', $Network, '-v', "${Migrations}:/flyway/sql:ro", 'flyway/flyway:10',
             "-url=jdbc:postgresql://${Container}:5432/$Db", "-user=$Owner", '-connectRetries=10', 'validate')
    $validate = Native 'docker' $fwv
    $env:FLYWAY_PASSWORD = $null
    Check "flyway validate after AGE: exit 0 (found $($validate.ExitCode))" ($validate.ExitCode -eq 0) ($validate.Output)

    Write-Host ''
    Write-Host '=== 4. Proof-only roles (NOT the S12-G2 runtime identities) ===' -ForegroundColor Cyan
    foreach ($pair in @(@($Writer, $WriterPw), @($Reader, $ReaderPw))) {
        $r = OwnerStdin ("CREATE ROLE $($pair[0]) LOGIN NOSUPERUSER NOBYPASSRLS NOINHERIT NOCREATEDB NOCREATEROLE NOREPLICATION PASSWORD '$($pair[1])';`n" +
                         "GRANT CONNECT ON DATABASE $Db TO $($pair[0]);")
        Check "proof role $($pair[0]) created" ($r.ExitCode -eq 0)
        $posture = OwnerSql "SELECT rolcanlogin::text || rolsuper::text || rolbypassrls::text || rolinherit::text FROM pg_roles WHERE rolname = '$($pair[0])'"
        Check "$($pair[0]) posture LOGIN NOSUPERUSER NOBYPASSRLS NOINHERIT (found $posture)" ($posture -eq 'truefalsefalsefalse')
    }

    $env:ORQENTRA_GRAPH_AGE_TEST_HOST = '127.0.0.1'
    $env:ORQENTRA_GRAPH_AGE_TEST_PORT = "$HostPort"
    $env:ORQENTRA_GRAPH_AGE_TEST_DATABASE = $Db
    $env:ORQENTRA_GRAPH_AGE_TEST_ADMIN_USER = $Owner
    $env:ORQENTRA_GRAPH_AGE_TEST_ADMIN_PASSWORD = $OwnerPw
    $env:ORQENTRA_GRAPH_AGE_TEST_WRITER_USER = $Writer
    $env:ORQENTRA_GRAPH_AGE_TEST_WRITER_PASSWORD = $WriterPw
    $env:ORQENTRA_GRAPH_AGE_TEST_READER_USER = $Reader
    $env:ORQENTRA_GRAPH_AGE_TEST_READER_PASSWORD = $ReaderPw

    Write-Host ''
    Write-Host '=== 5. Integration spec (production adapter + provisioner against real AGE) ===' -ForegroundColor Cyan
    $spec = Jest @($Spec)
    $specExit = $spec.ExitCode
    Write-Host "  $($spec.Summary)"
    foreach ($line in (($spec.Output -split "`r?`n") | Where-Object { $_ -match '^S12-G1 synthetic orgs:' })) { Write-Host "  $line" }
    Check "integration spec exit code 0 (found $($spec.ExitCode))" ($spec.ExitCode -eq 0)
    Check "integration spec actually RAN: $($spec.Passed) passed, $($spec.Skipped) skipped, report parsed" ($spec.Parsed -and $spec.Passed -gt 0 -and $spec.Skipped -eq 0 -and $spec.Failed.Count -eq 0)
    if ($spec.ExitCode -ne 0) { Write-Host $spec.Output }
    $who = OwnerSql "SELECT count(*) FROM pg_stat_activity WHERE usename IN ('$Writer', '$Reader')"
    Check "no proof-role session left open after the spec (found $who)" ($who -eq '0')
    Check 'proof roles own nothing' ((OwnerSql "SELECT count(*) FROM pg_class c JOIN pg_roles r ON r.oid = c.relowner WHERE r.rolname IN ('$Writer', '$Reader')") -eq '0')

    Write-Host ''
    Write-Host '=== 6. Whole shared-graph suite (unit + static + integration) ===' -ForegroundColor Cyan
    $all = Jest @()
    Write-Host "  $($all.Summary)"
    Check "shared-graph suite exit code 0 (found $($all.ExitCode))" ($all.ExitCode -eq 0)
    Check "shared-graph suite: $($all.Passed) passed, 0 failed, 0 skipped, no broken suite" ($all.Parsed -and $all.Failed.Count -eq 0 -and $all.Skipped -eq 0 -and $all.Broken.Count -eq 0)
    if ($all.ExitCode -ne 0) { Write-Host $all.Output }

    if ($MutationMatrix) {
        Write-Host ''
        Write-Host '=== 7. Mutation matrix (each caught by ITS assertion; restored byte-identically) ===' -ForegroundColor Cyan
        $script:MutCount = 0; $script:MutCaught = 0; $script:MutFalse = 0
        foreach ($m in $Mutations) {
            $name = $m[0]; $expect = $m[1]
            if ($MutationFilter -and $name -notmatch $MutationFilter) { continue }
            $script:MutCount++
            $edits = @{}; $file = Join-Path $PkgDir ($m[2] -replace '/', '\')
            $ok = $true
            for ($k = 3; $k -lt $m.Count; $k++) {
                if ($m[$k][0] -eq 'FILE') { $file = Join-Path $PkgDir ($m[$k][1] -replace '/', '\'); continue }
                if (-not $edits.ContainsKey($file)) {
                    $edits[$file] = [pscustomobject]@{ Original = [IO.File]::ReadAllBytes($file); Sha = (Sha $file); Text = [IO.File]::ReadAllText($file) }
                }
                if (-not $edits[$file].Text.Contains($m[$k][0])) { $ok = $false; break }
                $edits[$file].Text = $edits[$file].Text.Replace($m[$k][0], $m[$k][1])
            }
            if (-not $ok) { Check "mutation applies: $name" $false 'find text not present'; continue }
            try {
                foreach ($f in $edits.Keys) { [IO.File]::WriteAllText($f, $edits[$f].Text, (New-Object Text.UTF8Encoding($false))) }
                $r = Jest @() -WallMs 300000
                $hit = @($r.Failed | Where-Object { $_ -match [regex]::Escape($expect + ':') })
                $direct = ($r.ExitCode -ne 0) -and ($r.ExitCode -ne -999) -and ($r.ExitCode -ne 124) -and $r.Parsed -and ($hit.Count -gt 0) -and ($r.Broken.Count -eq 0)
                if ($direct) { $script:MutCaught++ }
                if (($r.ExitCode -ne 0) -and -not $direct) { $script:MutFalse++ }
                Check "caught by $expect : $name (exit $($r.ExitCode), $($r.Failed.Count) failed, broken $($r.Broken.Count))" $direct (($r.Failed | Select-Object -First 4) -join ' | ')
            } finally {
                foreach ($f in $edits.Keys) { [IO.File]::WriteAllBytes($f, $edits[$f].Original) }
            }
            foreach ($f in $edits.Keys) { Check "  ... restored byte-identically: $(Split-Path -Leaf $f)" ((Sha $f) -eq $edits[$f].Sha) }
        }
        Write-Host "  MUTANTS: $($script:MutCount) applied, $($script:MutCaught) caught directly, $($script:MutFalse) false catches"
        Check 'every mutant caught directly, no false catch' (($script:MutCount -gt 0) -and ($script:MutCaught -eq $script:MutCount) -and ($script:MutFalse -eq 0))
        $control = Jest @()
        Check "control: the unmutated suite passes after the matrix (exit $($control.ExitCode))" (($control.ExitCode -eq 0) -and $control.Parsed -and ($control.Failed.Count -eq 0) -and ($control.Skipped -eq 0))
    }
}
finally {
    Write-Host ''
    Write-Host '=== Cleanup ===' -ForegroundColor Cyan
    Remove-Disposable
    Check 'disposable container removed' (-not (& docker ps -aq --filter "label=$Label" 2>$null))
    Check 'disposable network removed' (-not (& docker network ls -q --filter "label=$Label" 2>$null))
    foreach ($v in @($script:Volumes | Where-Object { $_ })) { Check "disposable data volume removed: $($v.Substring(0, [Math]::Min(12, $v.Length)))" (-not (& docker volume ls -q --filter "name=^$v$" 2>$null)) }
    Check 'the disposable data volume was identified for removal' (@($script:Volumes | Where-Object { $_ }).Count -ge 1)
    foreach ($k in $shaBefore.Keys) {
        if (Test-Path -LiteralPath $k) { Check "bytes unchanged by the run: $(Split-Path -Leaf $k)" ((Sha $k) -eq $shaBefore[$k]) }
    }
    foreach ($v in 'ORQENTRA_GRAPH_AGE_TEST_HOST', 'ORQENTRA_GRAPH_AGE_TEST_PORT', 'ORQENTRA_GRAPH_AGE_TEST_DATABASE',
                   'ORQENTRA_GRAPH_AGE_TEST_ADMIN_USER', 'ORQENTRA_GRAPH_AGE_TEST_ADMIN_PASSWORD', 'ORQENTRA_GRAPH_AGE_TEST_WRITER_USER',
                   'ORQENTRA_GRAPH_AGE_TEST_WRITER_PASSWORD', 'ORQENTRA_GRAPH_AGE_TEST_READER_USER', 'ORQENTRA_GRAPH_AGE_TEST_READER_PASSWORD',
                   'PGPASSWORD', 'FLYWAY_PASSWORD', 'POSTGRES_PASSWORD') {
        Remove-Item "Env:$v" -ErrorAction SilentlyContinue
    }
    $OwnerPw = $null; $WriterPw = $null; $ReaderPw = $null
    Write-Host ''
    if ($script:Failures -eq 0) { Write-Host "ALL $($script:Checks) CHECKS PASSED" -ForegroundColor Green }
    else { Write-Host "$($script:Failures) of $($script:Checks) CHECKS FAILED" -ForegroundColor Red }
}

exit ([int]($script:Failures -gt 0))
