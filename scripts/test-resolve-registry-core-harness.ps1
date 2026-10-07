<#
.SYNOPSIS
    Build Order Step 13, S13-3 - DISPOSABLE real-PostgreSQL proof of the UNMOUNTED persistent entity-registry core
    (services/orqentra-resolve/src/entity-registry), run as a DIRECT LOGIN of the literal orqentra_resolve role holding
    exactly the committed S13-2 grant matrix, against the FROZEN V044.

.DESCRIPTION
    WHY A SEPARATE CLUSTER. PostgreSQL roles are cluster-wide; creating orqentra_resolve in the long-lived
    orqentra-postgres cluster would create it for real development, and S13-3 provisions nothing there. This harness
    starts its own postgres:16-alpine container on its own Docker network, with per-run random passwords, and destroys it
    afterwards.

    REAL DEVELOPMENT IS NEVER CONTACTED. No real-development credential is read and no real-development container is
    addressed. Every owner statement runs through `docker exec` into the container this run created and labelled; the
    harness refuses to continue unless that cluster is fresh. The one published port is bound to 127.0.0.1 only, and
    only so the Jest spec on this host can log in. No init mount: V044 itself must create pg_trgm.

    WHAT RUNS, AND WHAT IS REAL:
      * pre-flight: V043 and V044 are their frozen bytes, no V045 exists;
      * the committed F2a fence-owner and scheduler bootstraps, then Flyway V001 -> V044 (head 044);
      * the committed orqentra_resolve_bootstrap.sql and orqentra_resolve_grants.sql, byte-for-byte UNMODIFIED; then a
        per-run password for the role, piped on STDIN inside this container only (S13-5 owns the real credential);
      * services/orqentra-resolve/src/entity-registry/pg-entity-registry.integration.spec.ts as orqentra_resolve over
        TCP (SCRAM) - production code, no SET ROLE, no BYPASSRLS. The spec also receives the DISPOSABLE owner password,
        used only to seed and inspect fixtures;
      * the whole orqentra-resolve Jest suite (regression), with the integration suite live.

    -MutationMatrix additionally applies each S13-3 non-vacuity mutation to the source tree, runs the entity-registry
    suites (unit + real PostgreSQL) against the same cluster, requires a failure, and restores every file
    byte-identically (SHA-256 verified).

    Passwords are generated per run, never printed, never placed on a command line, and cleared at the end.
#>
[CmdletBinding()]
param([switch]$MutationMatrix)

$ErrorActionPreference = 'Continue'
$RepoRoot = Split-Path -Parent $PSScriptRoot

# -- Names ----------------------------------------------------------------------------------------------------------
$Container  = 'orqentra-resolve-registry-core-disposable'
$Network    = 'orqentra-resolve-registry-core-net'
$Label      = 'orqentra.harness=resolve-registry-core'
$HostPort   = 55444
$Owner      = 'orqentra_dev'
$Db         = 'orqentra_resolve_registry_test'
$Role       = 'orqentra_resolve'
$DevPg      = 'orqentra-postgres'
$Operator   = Join-Path $RepoRoot 'infra\docker\postgres\operator'
$Migrations = Join-Path $RepoRoot 'migrations\postgresql'
$Bootstrap  = Join-Path $Operator 'orqentra_resolve_bootstrap.sql'
$Grants     = Join-Path $Operator 'orqentra_resolve_grants.sql'
$FenceBoot  = Join-Path $Operator 'orqentra_event_type_fence_grants.sql'
$SchedBoot  = Join-Path $Operator 'orqentra_scheduler_bootstrap.sql'
$V043       = Join-Path $Migrations 'V043__scheduler_enumeration_policy.sql'
$V044       = Join-Path $Migrations 'V044__entity_registry_authority.sql'
$V043Sha    = 'bbd644872fc3b685ddcda3344a7384ce98464ab0bd48f6ab083eede5b2fa266d'
$V044Sha    = 'e85b76e630b0e25f7d98ddca61faaf5c8c3f75085a2ba92e33cc9c0865ec167c'
$ResolveDir = Join-Path $RepoRoot 'services\orqentra-resolve'
$Spec       = 'src/entity-registry/pg-entity-registry.integration.spec.ts'
$CoreDir    = Join-Path $ResolveDir 'src\entity-registry'

if ($Container -eq $DevPg -or $HostPort -eq 5433 -or $Db -notmatch '_test$' -or $Container -notmatch 'disposable$') {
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
$OwnerPw = NewPw; $RolePw = NewPw

function OwnerSql {
    param([string]$Statement)
    $env:PGPASSWORD = $OwnerPw
    $a = @('exec', '-e', 'PGPASSWORD', $Container, 'psql', '-h', '127.0.0.1', '-U', $Owner, '-d', $Db, '-v', 'ON_ERROR_STOP=1', '-qAt', '-c', $Statement)
    $out = (& docker @a 2>&1 | ForEach-Object { "$_" } | Out-String).Trim()
    $env:PGPASSWORD = $null
    return $out
}
function OwnerStdin {
    param([string]$Sql)
    $env:PGPASSWORD = $OwnerPw
    $a = @('exec', '-e', 'PGPASSWORD', '-i', $Container, 'psql', '-h', '127.0.0.1', '-U', $Owner, '-d', $Db, '-v', 'ON_ERROR_STOP=1', '-f', '-')
    $out = @($Sql | & docker @a 2>&1 | ForEach-Object { "$_" }); $code = $LASTEXITCODE
    $env:PGPASSWORD = $null
    return [pscustomobject]@{ Output = ($out -join "`n"); ExitCode = $code }
}
function RunScript { param([string]$Path) OwnerStdin ([IO.File]::ReadAllText($Path)) }
function Sha { param([string]$Path) (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash.ToLowerInvariant() }
function Remove-Disposable {
    $ids = & docker ps -aq --filter "label=$Label" 2>$null
    foreach ($id in @($ids)) { if ($id) { & docker rm -f $id 2>&1 | Out-Null } }
    $nets = & docker network ls -q --filter "label=$Label" 2>$null
    foreach ($n in @($nets)) { if ($n) { & docker network rm $n 2>&1 | Out-Null } }
}
function Jest {
    # -Mutant bounds the run by wall clock: a mutant that never settles (e.g. an endless retry loop that starves the
    # event loop, so Jest's own timeouts cannot fire) must FAIL, not hang the harness. The whole process tree is killed.
    param([string[]]$Paths, [switch]$Mutant)
    if (-not $Mutant) {
        Push-Location $ResolveDir
        try {
            $out = & npx jest @Paths 2>&1 | ForEach-Object { "$_" } | Out-String
            $code = $LASTEXITCODE
        } finally { Pop-Location }
    } else {
        $log = [IO.Path]::GetTempFileName()
        $cmdLine = '/c npx jest ' + ($Paths -join ' ') + ' > "' + $log + '" 2>&1'
        $p = Start-Process -FilePath 'cmd.exe' -ArgumentList $cmdLine -WorkingDirectory $ResolveDir -NoNewWindow -PassThru
        # The handle MUST be taken now: without it Windows PowerShell reports ExitCode as $null after exit, and a
        # $null exit code would read as "failed" (a vacuous mutation catch) or "passed" depending on the check.
        $null = $p.Handle
        if ($p.WaitForExit(300000)) {
            $code = $p.ExitCode
            if ($code -isnot [int]) { $code = -999 }
        } else {
            & taskkill /PID $p.Id /T /F 2>&1 | Out-Null
            $code = 124
        }
        $out = (Get-Content -LiteralPath $log -Raw -ErrorAction SilentlyContinue) + $(if ($code -eq 124) { "`nTests: TIMED OUT (killed)" } else { '' })
        Remove-Item -LiteralPath $log -ErrorAction SilentlyContinue
    }
    $summary = ($out -split "`r?`n") | Where-Object { $_ -match '^Tests:' } | Select-Object -Last 1
    return [pscustomobject]@{ Output = $out; ExitCode = $code; Summary = "$summary" }
}

# -- The S13-3 mutation matrix: [name, file (repo-relative), @(find, replace) pairs]. Each must make the suite FAIL. --
$R = 'services/orqentra-resolve/src'
$Mutations = @(
    @('source_system replaces connector_id in exact identity', "$R/entity-registry/pg-entity-registry.ts", @("a.organization_id = `$1 AND a.connector_id = `$2 AND a.source_model", "a.organization_id = `$1 AND a.source_system = `$2::text AND a.source_model")),
    @('organization omitted from exact identity', "$R/entity-registry/pg-entity-registry.ts", @("'WHERE a.organization_id = `$1 AND a.connector_id = `$2", "'WHERE `$1::uuid IS NOT NULL AND a.connector_id = `$2")),
    @('source_model omitted from exact identity', "$R/entity-registry/pg-entity-registry.ts", @("AND a.source_model = `$3 AND a.source_id = `$4'", "AND `$3::text IS NOT NULL AND a.source_id = `$4'")),
    @('unsupported entity type accepted', "$R/entity-registry/entity-vocabulary.ts", @("  'product',`n] as const);", "  'product',`n  'customer',`n] as const);")),
    @('subject name falls back to source_raw', "$R/entity-registry/subject-carrier.ts", @("if (!hasType || !hasName) return INVALID;", "if (!hasType) return INVALID;"), @("const subjectName = boundedText(payload, ENTITY_NAME_CARRIER, ENTITY_NAME_MAX_CODE_POINTS);", "const subjectName = boundedText(payload, ENTITY_NAME_CARRIER, ENTITY_NAME_MAX_CODE_POINTS) ?? (event['source_raw'] as string);")),
    @('normalization strips punctuation', "$R/entity-registry/name-key.ts", @("    .toLowerCase()`n", "    .toLowerCase()`n    .replace(/[.,]/g, '')`n")),
    @('exactly 0.92 becomes auto-link', "$R/entity-registry/matching-policy.ts", @("(c) => c.score > AUTO_LINK_THRESHOLD", "(c) => c.score >= AUTO_LINK_THRESHOLD")),
    @('exactly 0.75 becomes new', "$R/entity-registry/matching-policy.ts", @("if (top.score >= PROPOSAL_THRESHOLD)", "if (top.score > PROPOSAL_THRESHOLD)")),
    @('cross-type fuzzy matching allowed', "$R/entity-registry/pg-entity-registry.ts", @("WHERE c.organization_id = `$1 AND c.type = `$2 AND", "WHERE c.organization_id = `$1 AND `$2::text IS NOT NULL AND")),
    @('candidate LIMIT 50 removed (unbounded)', "$R/entity-registry/pg-entity-registry.ts", @("'LIMIT 50',", "'LIMIT ALL',")),
    @('pg_trgm order used as the final score', "$R/entity-registry/pg-entity-registry.ts", @("const ranked = rankCandidates(nameKey, candidates);", "const ranked = candidates.map((c, i) => ({ ...c, score: 1 - i * 0.001 }));")),
    @('deterministic id tie-break removed', "$R/entity-registry/matching-policy.ts", @(": x.id < y.id ? -1 : x.id > y.id ? 1 : 0", ": 0")),
    @('active-only candidate filter removed', "$R/entity-registry/pg-entity-registry.ts", @("AND c.status = 'active' AND c.name_key", "AND c.name_key")),
    @('same-connector auto-link rule removed', "$R/entity-registry/matching-policy.ts", @("if (unique !== null && !uniqueCandidateHasSameConnectorAlias)", "if (unique !== null)")),
    @('merged canonical not followed to its survivor', "$R/entity-registry/pg-entity-registry.ts", @("return { id: row.survivor_id as string, name: row.survivor_name, type: row.survivor_type };", "return { id: row.canonical_id, name: row.canonical_name, type: row.canonical_type };")),
    @('tenant context made session-level', "$R/entity-registry/pg-entity-registry.ts", @("set_config('app.current_organization_id', `$1, true)", "set_config('app.current_organization_id', `$1, false)")),
    @('DB exception on exact lookup treated as a miss', "$R/entity-registry/pg-entity-registry.ts", @("      subject.sourceId,`n    ]);`n    if (rows.length === 0) return null;", "      subject.sourceId,`n    ]).catch(() => ({ rows: [] as Row[], rowCount: 0 }));`n    if (rows.length === 0) return null;")),
    @('duplicate canonical allowed under concurrency (23505 swallowed)', "$R/entity-registry/pg-entity-registry.ts", @("throw new AliasIdentityConflict();", "return;")),
    @('alias uniqueness conflict retried indefinitely', "$R/entity-registry/pg-entity-registry.ts", @("if (error instanceof AliasIdentityConflict) throw new EntityRegistryFailure('alias_conflict_unresolved', error);", "if (error instanceof AliasIdentityConflict) return this.resolve(subject);")),
    @('U1 suppression bypassed (a fresh fingerprint per insert)', "$R/entity-registry/pg-entity-registry.ts", @("      score,`n      fingerprint,`n      origin,", "      score,`n      'v1:' + randomUUID().replace(/-/g, '') + randomUUID().replace(/-/g, ''),`n      origin,")),
    @('U2 bypassed (pair-based pending lookup supersedes another alias''s row)', "$R/entity-registry/pg-entity-registry.ts", @("WHERE p.organization_id = `$1 AND p.subject_alias_id = `$2 AND", "WHERE p.organization_id = `$1 AND p.source_entity_id IN (SELECT a.canonical_id FROM public.entity_aliases a WHERE a.id = `$2) AND")),
    @('U3 ignored (the alias''s own pending row is never found)', "$R/entity-registry/pg-entity-registry.ts", @("p.subject_alias_id = `$2 AND p.status = 'pending' FOR UPDATE", "p.subject_alias_id = `$2 AND p.status = 'none' FOR UPDATE")),
    @('rejected same evidence reopened (fingerprint carries a timestamp)', "$R/entity-registry/evidence-digest.ts", @("      PROPOSAL_EVIDENCE_DOMAIN,`n      String(policyVersion),`n", "      PROPOSAL_EVIDENCE_DOMAIN,`n      String(policyVersion),`n      String(Date.now()),`n")),
    @('changed evidence permanently suppressed (names dropped from the fingerprint)', "$R/entity-registry/evidence-digest.ts", @("      high.canonicalId,`n      low.nameKey,`n      high.nameKey,`n", "      high.canonicalId,`n")),
    @('stale pending proposal remains actionable (no supersede)', "$R/entity-registry/pg-entity-registry.ts", @("if (pending !== null && !identical) {", "if (pending !== null && !identical && pending === null) {")),
    @('evidence-change auto-link re-points the alias', "$R/entity-registry/pg-entity-registry.ts", @("    const written = await run(client, ENTITY_REGISTRY_SQL.updateDigest", "    if (decision.band === 'auto_link') await run(client, 'UPDATE public.entity_aliases SET canonical_id = `$1 WHERE organization_id = `$2 AND id = `$3', [decision.candidate.id, org, aliasId]);`n    const written = await run(client, ENTITY_REGISTRY_SQL.updateDigest")),
    @('digest updated before the proposal decision', "$R/entity-registry/pg-entity-registry.ts", @("    const pending = await this.lockPending(client, org, aliasId);", "    const early = await run(client, ENTITY_REGISTRY_SQL.updateDigest, [digest, org, aliasId, storedDigest]);`n    invalidState(early.rowCount === 1);`n    const pending = await this.lockPending(client, org, aliasId);"), @("    const written = await run(client, ENTITY_REGISTRY_SQL.updateDigest, [digest, org, aliasId, storedDigest]);`n    invalidState(written.rowCount === 1);`n", "")),
    @('raw subject name logged', "$R/entity-registry/pg-entity-registry.ts", @("    const nameKey = entityNameKey(subject.subjectName);`n`n    try {", "    const nameKey = entityNameKey(subject.subjectName);`n    console.log(subject.subjectName);`n`n    try {")),
    @('Redis treated as authority (stale digest still a hit)', "$R/entity-registry/entity-cache.ts", @("if (digest === entry.subjectEvidenceDigest) return exactCacheResolution(entry, subject);", "return exactCacheResolution(entry, subject);")),
    @('Redis read failure treated as an error', "$R/entity-registry/entity-cache.ts", @("      this.observe('entity_cache_unavailable');", "      throw new Error('cache unavailable');")),
    @('new core mounted into AppModule', "$R/app.module.ts", @("import { HealthModule } from './health/health.module';", "import { HealthModule } from './health/health.module';`nimport './entity-registry/pg-entity-registry';")),
    @('new core provided by EntityModule', "$R/entity/entity.module.ts", @("import { EntityRegistryService } from './entity-registry.service';", "import { EntityRegistryService } from './entity-registry.service';`nimport { PgEntityRegistry } from '../entity-registry/pg-entity-registry';"), @("providers: [EntityRegistryService],", "providers: [EntityRegistryService, PgEntityRegistry],")),
    @('ResolutionService calls the new core', "$R/resolution/resolution.service.ts", @("import { RoutingConfigService } from '../routing/routing-config.service';", "import { RoutingConfigService } from '../routing/routing-config.service';`nimport { CachedEntityRegistry } from '../entity-registry/entity-cache';`nvoid CachedEntityRegistry;")),
    @('current EntityRegistryService replaced', "$R/entity/entity.module.ts", @("import { EntityRegistryService } from './entity-registry.service';", "import { EntityRegistryService } from './entity-registry.service';`nimport { CachedEntityRegistry } from '../entity-registry/entity-cache';"), @("providers: [EntityRegistryService],", "providers: [{ provide: EntityRegistryService, useClass: CachedEntityRegistry }],")),
    @('Kafka consumer reaches the new core', "$R/kafka/kafka.consumer.ts", @("import { ResolutionService } from '../resolution/resolution.service';", "import { ResolutionService } from '../resolution/resolution.service';`nimport '../entity-registry/subject-carrier';")),
    @('V044 modified', 'migrations/postgresql/V044__entity_registry_authority.sql', @("SET LOCAL lock_timeout = '5s';", "SET LOCAL lock_timeout = '6s';"))
)

$specExit = 1
$coreShaBefore = @{}
try {
    Write-Host ''
    Write-Host '=== 0. Pre-flight (real development is never contacted) ===' -ForegroundColor Cyan
    foreach ($f in $Bootstrap, $Grants, $FenceBoot, $SchedBoot, $V044) { Check "present: $(Split-Path -Leaf $f)" (Test-Path -LiteralPath $f) }
    Check 'V043 is its frozen bytes' ((Sha $V043) -eq $V043Sha)
    Check 'V044 is its frozen bytes' ((Sha $V044) -eq $V044Sha)
    Check 'no V045 or later exists' (-not (Get-ChildItem -LiteralPath $Migrations -Filter 'V*.sql' | Where-Object { $_.Name -match '^V(\d+)__' -and [int]$Matches[1] -gt 44 }))
    Check 'S13-3 integration spec is present' (Test-Path -LiteralPath (Join-Path $ResolveDir $Spec))
    $busy = Get-NetTCPConnection -LocalPort $HostPort -State Listen -ErrorAction SilentlyContinue
    Check "host port $HostPort is free" (-not $busy)
    $tracked = @(Get-ChildItem -LiteralPath $CoreDir -File) + @(Get-Item -LiteralPath $Bootstrap, $Grants, $V044)
    foreach ($f in $tracked) { $coreShaBefore[$f.FullName] = Sha $f.FullName }
    if ($script:Failures -gt 0) { throw 'Pre-flight failed: refusing to create the disposable cluster.' }

    Remove-Disposable

    Write-Host ''
    Write-Host '=== 1. Disposable cluster (loopback-only port, no init mount) ===' -ForegroundColor Cyan
    & docker network create --label $Label $Network 2>&1 | Out-Null
    $env:POSTGRES_PASSWORD = $OwnerPw
    $runArgs = @('run', '-d', '--name', $Container, '--label', $Label, '--network', $Network,
                 '-e', "POSTGRES_USER=$Owner", '-e', 'POSTGRES_PASSWORD', '-e', "POSTGRES_DB=$Db",
                 '-p', "127.0.0.1:${HostPort}:5432", 'postgres:16-alpine')
    $startedId = (& docker @runArgs 2>&1 | ForEach-Object { "$_" } | Out-String).Trim()
    $env:POSTGRES_PASSWORD = $null
    $ready = $false
    for ($i = 0; $i -lt 90 -and -not $ready; $i++) { Start-Sleep -Milliseconds 1000; $ready = ((OwnerSql 'SELECT 1') -eq '1') }
    Check 'disposable cluster accepts TCP connections' $ready
    $inspectId = (& docker inspect -f '{{.Id}}' $Container 2>&1 | ForEach-Object { "$_" } | Out-String).Trim()
    $labels = (& docker inspect -f '{{json .Config.Labels}}' $Container 2>&1 | ForEach-Object { "$_" } | Out-String).Trim() | ConvertFrom-Json
    $ports  = (& docker inspect -f '{{json .HostConfig.PortBindings}}' $Container 2>&1 | ForEach-Object { "$_" } | Out-String).Trim() | ConvertFrom-Json
    $binding = @($ports.'5432/tcp')
    Check 'the container spoken to is the one this run started' ($startedId -and $inspectId -eq $startedId)
    Check 'the container carries this harness label' ($labels.'orqentra.harness' -eq 'resolve-registry-core')
    Check "the only published port is 127.0.0.1:$HostPort" (($binding.Count -eq 1) -and ($binding[0].HostIp -eq '127.0.0.1') -and ($binding[0].HostPort -eq "$HostPort"))
    Check 'the cluster is fresh: no orqentra database, no resolver role, no pg_trgm' (((OwnerSql "SELECT count(*) FROM pg_database WHERE datname = 'orqentra'") -eq '0') -and ((OwnerSql "SELECT count(*) FROM pg_roles WHERE rolname = '$Role'") -eq '0') -and ((OwnerSql "SELECT count(*) FROM pg_extension WHERE extname = 'pg_trgm'") -eq '0'))
    if ($script:Failures -gt 0) { throw 'Refusing to continue: the cluster is not provably disposable.' }

    Write-Host ''
    Write-Host '=== 2. Bootstraps, Flyway V001 -> V044, the committed resolver bootstrap + grants ===' -ForegroundColor Cyan
    Check 'committed F2a fence-owner bootstrap' ((RunScript $FenceBoot).ExitCode -eq 0)
    Check 'committed scheduler bootstrap' ((RunScript $SchedBoot).ExitCode -eq 0)
    $env:FLYWAY_PASSWORD = $OwnerPw
    $fw = @('run', '--rm', '-e', 'FLYWAY_PASSWORD', '--network', $Network, '-v', "${Migrations}:/flyway/sql:ro", 'flyway/flyway:10',
            "-url=jdbc:postgresql://${Container}:5432/$Db", "-user=$Owner", '-connectRetries=10', '-target=044', 'migrate')
    $flywayOut = & docker @fw 2>&1 | ForEach-Object { "$_" } | Out-String
    $env:FLYWAY_PASSWORD = $null
    Check 'Flyway chain applied without error' ($flywayOut -notmatch '(?m)^ERROR')
    $head = OwnerSql 'SELECT max(version) FROM flyway_schema_history WHERE success'
    Check "disposable head is V044 (found $head)" ($head -eq '044')
    Check 'V044 created pg_trgm in schema public' ((OwnerSql "SELECT count(*) FROM pg_extension WHERE extname = 'pg_trgm' AND extnamespace = 'public'::regnamespace") -eq '1')
    $b = RunScript $Bootstrap
    Check 'committed orqentra_resolve_bootstrap.sql applied unmodified' ($b.ExitCode -eq 0) ($b.Output)
    $g = RunScript $Grants
    Check 'committed orqentra_resolve_grants.sql applied unmodified' ($g.ExitCode -eq 0 -and $g.Output -notmatch 'Refusing') ($g.Output)
    $pw = OwnerStdin "ALTER ROLE $Role PASSWORD '$RolePw';"
    Check 'per-run password set inside the disposable cluster only' ($pw.ExitCode -eq 0)
    $posture = OwnerSql "SELECT rolcanlogin::text || rolsuper::text || rolbypassrls::text || rolinherit::text FROM pg_roles WHERE rolname = '$Role'"
    Check "orqentra_resolve posture LOGIN NOSUPERUSER NOBYPASSRLS NOINHERIT (found $posture)" ($posture -eq 'truefalsefalsefalse')
    $colCount = OwnerSql "SELECT count(*) FROM information_schema.column_privileges WHERE grantee = '$Role'"
    Check "the role holds exactly the 50-entry S13-2 column matrix (found $colCount)" ($colCount -eq '50')

    Write-Host ''
    Write-Host '=== 3. S13-3 integration spec, as a DIRECT LOGIN of orqentra_resolve ===' -ForegroundColor Cyan
    $env:RESOLVE_REGISTRY_DB_HOST     = '127.0.0.1'
    $env:RESOLVE_REGISTRY_DB_PORT     = "$HostPort"
    $env:RESOLVE_REGISTRY_DB_DATABASE = $Db
    $env:RESOLVE_REGISTRY_DB_USER     = $Role
    $env:RESOLVE_REGISTRY_DB_PASSWORD = $RolePw
    $env:RESOLVE_REGISTRY_DB_OWNER_PASSWORD = $OwnerPw

    $spec = Jest @($Spec)
    $specExit = $spec.ExitCode
    Write-Host "  $($spec.Summary)"
    Check 'integration spec passed' ($spec.ExitCode -eq 0)
    Check 'integration spec actually RAN (nothing skipped)' (($spec.Summary -match '\d+ passed') -and ($spec.Summary -notmatch 'skipped'))
    if ($spec.ExitCode -ne 0) { Write-Host $spec.Output }
    $who = OwnerSql "SELECT count(*) FROM pg_stat_activity WHERE usename = '$Role'"
    Check "no orqentra_resolve session is left open after the spec (found $who)" ($who -eq '0')

    Write-Host ''
    Write-Host '=== 4. Whole orqentra-resolve suite (regression, integration live) ===' -ForegroundColor Cyan
    $all = Jest @()
    Write-Host "  $($all.Summary)"
    Check 'orqentra-resolve suite passed' ($all.ExitCode -eq 0)
    if ($all.ExitCode -ne 0) { Write-Host $all.Output }

    if ($MutationMatrix) {
        Write-Host ''
        Write-Host '=== 5. Mutation matrix (each restored byte-identically) ===' -ForegroundColor Cyan
        foreach ($m in $Mutations) {
            $name = $m[0]; $file = Join-Path $RepoRoot ($m[1] -replace '/', '\')
            $original = [IO.File]::ReadAllBytes($file)
            $originalSha = Sha $file
            $text = [Text.Encoding]::UTF8.GetString($original)
            $applied = $true
            for ($k = 2; $k -lt $m.Count; $k++) {
                $find = $m[$k][0]; $replace = $m[$k][1]
                if (-not $text.Contains($find)) { $applied = $false; break }
                $text = $text.Replace($find, $replace)
            }
            if (-not $applied) { Check "mutation applies: $name" $false 'find text not present'; continue }
            try {
                [IO.File]::WriteAllText($file, $text, (New-Object Text.UTF8Encoding($false)))
                $r = Jest @('src/entity-registry', 'src/entity-mount') -Mutant
                Check "caught: $name" (($r.ExitCode -ne 0) -and ($r.ExitCode -ne -999)) $r.Summary
            } finally {
                [IO.File]::WriteAllBytes($file, $original)
            }
            Check "  ... restored byte-identically" ((Sha $file) -eq $originalSha)
        }
        $control = Jest @('src/entity-registry', 'src/entity-mount')
        Check 'control: the unmutated entity-registry suites pass after the matrix' ($control.ExitCode -eq 0) $control.Summary
    }
}
finally {
    Write-Host ''
    Write-Host '=== Cleanup ===' -ForegroundColor Cyan
    Remove-Disposable
    $left = & docker ps -aq --filter "label=$Label" 2>$null
    Check 'disposable container removed' (-not $left)
    foreach ($k in $coreShaBefore.Keys) {
        if (Test-Path -LiteralPath $k) { Check "bytes unchanged by the run: $(Split-Path -Leaf $k)" ((Sha $k) -eq $coreShaBefore[$k]) }
    }
    foreach ($v in 'RESOLVE_REGISTRY_DB_HOST', 'RESOLVE_REGISTRY_DB_PORT', 'RESOLVE_REGISTRY_DB_DATABASE', 'RESOLVE_REGISTRY_DB_USER',
                   'RESOLVE_REGISTRY_DB_PASSWORD', 'RESOLVE_REGISTRY_DB_OWNER_PASSWORD', 'PGPASSWORD', 'FLYWAY_PASSWORD', 'POSTGRES_PASSWORD') {
        Remove-Item "Env:$v" -ErrorAction SilentlyContinue
    }
    $OwnerPw = $null; $RolePw = $null
    Write-Host ''
    if ($script:Failures -eq 0) { Write-Host "ALL $($script:Checks) CHECKS PASSED" -ForegroundColor Green }
    else { Write-Host "$($script:Failures) of $($script:Checks) CHECKS FAILED" -ForegroundColor Red }
}

exit ([int]($script:Failures -gt 0))
