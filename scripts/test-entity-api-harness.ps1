<#
.SYNOPSIS
    Build Order Step 13, S13-6 - DISPOSABLE real-PostgreSQL proof of the entity / proposal API as the literal
    orqentra_api role, at the frozen V044, with the literal orqentra_resolve login for the approve-vs-supersede race.

.DESCRIPTION
    REAL DEVELOPMENT IS NEVER CONTACTED - not even read. Roles are cluster-wide, so this harness starts its own labelled
    postgres:16-alpine container (loopback-only port, own network, per-run random passwords) and proves it is fresh from
    inside: no `orqentra` database, no orqentra_api / orqentra_resolve role.

    WHAT IS REAL:
      * the committed F2a fence bootstrap and scheduler bootstrap, then Flyway V001 -> V044 (V044 unmodified);
      * `CREATE ROLE orqentra_api ...` exactly as the operator step, then the committed orqentra_api_grants.sql UNMODIFIED
        (its V044-conditional entity section applies; no new grant);
      * the committed orqentra_resolve bootstrap + grants, and a per-run password (the race proof only);
      * the API suites: OrqentraApi.Tests.Entities (no database) + Tenancy.EntityRegistryApiRlsTests (the real host,
        routing, policies, controller and repository over TCP as orqentra_api) + the S13-2 authority guard.

    Every child runs through scripts/lib/bounded-process.ps1: a real exit code, a wall-clock bound, whole-tree kill; an
    unknown exit is never success and never a mutation catch. Connection strings reach the test child ONLY through its
    environment.

    -MutationMatrix: each mutation is applied, the same suites run, and it counts as CAUGHT only when the run exits with a
    KNOWN non-zero code AND its named target test is among the failed tests (a compile failure or an unrelated failure is
    not a catch). Every file is restored byte-identically and verified; environment mutations are reverted and the role
    surfaces re-verified. -MutationFilter narrows the matrix. -FullTenancy also runs every real-PostgreSQL Tenancy suite
    against the same V044 database.
#>
[CmdletBinding()]
param([switch]$MutationMatrix, [string]$MutationFilter, [switch]$FullTenancy, [switch]$DryRun)

$ErrorActionPreference = 'Continue'
$RepoRoot = Split-Path -Parent $PSScriptRoot
. (Join-Path $PSScriptRoot 'lib/bounded-process.ps1')
. (Join-Path $PSScriptRoot 'lib/native-stdin.ps1')

$Container = 'orqentra-entity-api-disposable'
$Network   = 'orqentra-entity-api-net'
$Label     = 'orqentra.harness=entity-api'
$HostPort  = 55438
$Owner     = 'orqentra_dev'
$Db        = 'orqentra_entity_api_rls_test'   # the RLS test attributes refuse any name without 'rls_test'
$Api       = 'orqentra_api'
$Resolve   = 'orqentra_resolve'
$DevPg     = 'orqentra-postgres'
$OperatorDir = Join-Path $RepoRoot 'infra/docker/postgres/operator'
$InitDir   = Join-Path $RepoRoot 'infra/docker/postgres/init'
$Migrations = Join-Path $RepoRoot 'migrations/postgresql'
$TestProj  = Join-Path $RepoRoot 'services/orqentra-api/tests/OrqentraApi.Tests/OrqentraApi.Tests.csproj'
$V043Sha   = 'bbd644872fc3b685ddcda3344a7384ce98464ab0bd48f6ab083eede5b2fa266d'
$V044Sha   = 'e85b76e630b0e25f7d98ddca61faaf5c8c3f75085a2ba92e33cc9c0865ec167c'
$SuiteFilter = 'FullyQualifiedName~OrqentraApi.Tests.Entities|FullyQualifiedName~OrqentraApi.Tests.Tenancy.EntityRegistryApiRlsTests|FullyQualifiedName~EntityRegistryDatabaseAuthorityGuardTests'
if ($Container -eq $DevPg -or $HostPort -in 5432, 5433 -or $Db -notmatch 'rls_test$' -or $Container -notmatch 'disposable$') {
    throw 'Refusing to run: the target is not unmistakably disposable.'
}

$script:Failures = 0; $script:Checks = 0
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
function New-Pw { 'p' + [guid]::NewGuid().ToString('N') + [guid]::NewGuid().ToString('N').Substring(0, 8) }
$OwnerPw = New-Pw; $ApiPw = New-Pw; $ResolvePw = New-Pw

# SQL travels byte-exact on STDIN (psql -f -), as the owner; the password only in the child's environment.
function RunBytes {
    param([byte[]]$Bytes)
    $r = Invoke-NativeWithStdin -FilePath 'docker' -Environment @{ PGPASSWORD = $OwnerPw } -StdinBytes $Bytes -ArgumentList @(
        'exec', '-e', 'PGPASSWORD', '-i', $Container, 'psql', '-h', '127.0.0.1', '-U', $Owner, '-d', $Db, '-v', 'ON_ERROR_STOP=1', '-qAt', '-f', '-')
    return [pscustomobject]@{ Output = ($r.StdOut + $r.StdErr).Trim(); Ok = ($r.ExitCode -is [int] -and $r.ExitCode -eq 0) }
}
function Run { param([string]$Sql) return RunBytes ([Text.Encoding]::UTF8.GetBytes($Sql + "`n")) }
function RunFile { param([string]$Path) return RunBytes ([IO.File]::ReadAllBytes($Path)) }
function Q { param([string]$Sql) return (Run $Sql).Output }

function Remove-Disposable {
    $ids = & docker ps -aq --filter "label=$Label" 2>$null
    foreach ($id in @($ids)) { if ($id) { & docker rm -f $id 2>&1 | Out-Null } }
    & docker network rm $Network 2>&1 | Out-Null
}

$ConnEnv = @{
    ORQENTRA_RLS_TEST_API_CONNSTRING     = "Host=127.0.0.1;Port=$HostPort;Database=$Db;Username=$Api;Password=$ApiPw;Pooling=false"
    ORQENTRA_RLS_TEST_ADMIN_CONNSTRING   = "Host=127.0.0.1;Port=$HostPort;Database=$Db;Username=$Owner;Password=$OwnerPw;Pooling=false"
    ORQENTRA_RLS_TEST_RESOLVE_CONNSTRING = "Host=127.0.0.1;Port=$HostPort;Database=$Db;Username=$Resolve;Password=$ResolvePw;Pooling=false"
}

# One bounded `dotnet test`: the summary, the failed test names, and whether the exit is trustworthy.
function Invoke-Tests {
    param([string]$Filter)
    $r = Invoke-BoundedProcess -FilePath 'dotnet' -TimeoutSeconds 1500 -Environment $ConnEnv -ArgumentList @(
        'test', $TestProj, '--filter', $Filter, '-nologo')
    $lines = ($r.StdOut + "`n" + $r.StdErr) -split "`r?`n"
    $failed = @($lines | Where-Object { $_ -match '^\s+Failed\s+(OrqentraApi\.Tests\.\S+)' } | ForEach-Object { $Matches[1] } | Select-Object -Unique)
    return [pscustomobject]@{
        Known    = ($r.Known -and -not $r.TimedOut)
        ExitCode = $r.ExitCode
        Ok       = (Test-BoundedSuccess $r)
        Summary  = ($lines | Where-Object { $_ -match '(Passed|Failed)!\s+-' } | Select-Object -Last 1)
        Failed   = $failed
        Compile  = @($lines | Where-Object { $_ -match 'error CS\d+' } | Select-Object -First 2)
        # The first lines of each failure's message (never a connection string: the tests do not print them).
        Messages = @(for ($i = 0; $i -lt $lines.Count; $i++) {
            if ($lines[$i] -match '^\s+Failed\s+OrqentraApi\.') { $lines[$i..([Math]::Min($i + 6, $lines.Count - 1))] -join ' | ' }
        })
    }
}

$SurfaceSql = @"
SELECT string_agg(x, ' || ' ORDER BY x) FROM (
  SELECT r.rolname || ':' || r.rolcanlogin || r.rolsuper::text || r.rolbypassrls || r.rolinherit || r.rolcreatedb || r.rolcreaterole || r.rolreplication
      || '#' || coalesce((SELECT string_agg(c.relname || ':' || a.privilege_type, ',' ORDER BY c.relname, a.privilege_type)
                            FROM pg_class c, LATERAL aclexplode(c.relacl) a WHERE a.grantee = r.oid), '')
      || '#' || coalesce((SELECT string_agg(c.relname || '.' || t.attname || ':' || a.privilege_type, ',' ORDER BY 1)
                            FROM pg_attribute t JOIN pg_class c ON c.oid = t.attrelid, LATERAL aclexplode(t.attacl) a
                           WHERE a.grantee = r.oid), '')
      || '#' || (SELECT count(*) FROM pg_auth_members m WHERE m.member = r.oid OR m.roleid = r.oid) AS x
    FROM pg_roles r WHERE r.rolname IN ('$Api', '$Resolve')) s
"@

# ── the mutation matrix ────────────────────────────────────────────────────────────────────────────────────
$Ctrl = 'services/orqentra-api/src/OrqentraApi/Controllers/EntitiesController.cs'
$Repo = 'services/orqentra-api/src/OrqentraApi/Entities/PostgresEntityRegistryRepository.cs'
$Cur  = 'services/orqentra-api/src/OrqentraApi/Entities/EntityRegistryCursor.cs'
$Aud  = 'services/orqentra-api/src/OrqentraApi/Entities/EntityMergeAuditWriter.cs'
$ApproveCheck = "            var (status, sourceId, targetId, confidence) = locked.Value;`n            if (status != `"pending`") return new ProposalDecision(ProposalDecisionStatus.Conflict, proposalId);`n`n            // 4."
$FinalizePending = "             WHERE organization_id = @org AND id = @id AND status = 'pending'`");"
$ProposalLock = "             WHERE organization_id = @org AND id = @id`n               FOR UPDATE`");"
$Bypass = @{ Pre = "ALTER ROLE $Api BYPASSRLS;"; Post = "ALTER ROLE $Api NOBYPASSRLS;" }
$T = @{
    Approve = 'EntityRegistryApiRlsTests.Approve_RunsTheWholeMergeTransaction_TargetSurvives_AndTouchesNothingElse'
    Terminal = 'EntityRegistryApiRlsTests.ATerminalProposal_IsImmutable_Every409LeavesItByteIdentical'
    Race = 'EntityRegistryApiRlsTests.TwoConcurrentDecisions_ExactlyOneWins_TheOtherIs409'
    DbFail = 'EntityEndpointTests.TheRealRepository_WithAnUnreachableDatabase_IsASafe500_NeverEmptyOr404'
}
$Mutations = @(
    @{ Name = 'EntityRead authorization removed'; File = $Ctrl; Edits = @(,@("[Authorize(Policy = EntityAuthorization.ReadPolicyName)]`npublic sealed class", "[Authorize]`npublic sealed class")); Target = 'EntityEndpointTests.ARoleOutsideEntityRead_Is403' }
    @{ Name = 'EntityManage authorization removed'; File = $Ctrl; Edits = @(,@("    [HttpPost(`"proposals/{proposalId}/approve`")]`n    [Authorize(Policy = EntityAuthorization.ManagePolicyName)]`n", "    [HttpPost(`"proposals/{proposalId}/approve`")]`n")); Target = 'EntityEndpointTests.Analyst_ReadsEverything_ButCannotDecide' }
    @{ Name = 'cross-tenant entity detail becomes visible (BYPASSRLS + tenant predicate removed)'; File = $Repo; Env = $Bypass; Edits = @(,@("                 WHERE organization_id = @org AND id = @id`";", "                 WHERE id = @id`";")); Target = 'EntityRegistryApiRlsTests.EntityDetail_UnknownAndForeign_AreTheSameFixed404' }
    @{ Name = 'cross-tenant proposal becomes visible (BYPASSRLS + tenant predicate removed)'; File = $Repo; Env = $Bypass; Edits = @(,@("             WHERE p.organization_id = @org`n               AND p.status = @status", "             WHERE p.status = @status")); Target = 'EntityRegistryApiRlsTests.ProposalList_StatusFilter_ShowsHistory_AndForeignProposalsAreInvisible' }
    @{ Name = 'tenant context not established'; File = $Repo; Edits = @(,@("SELECT set_config('app.current_organization_id', @org, true)`");", "SELECT set_config('app.current_organization_id', '', true)`");")); Target = 'EntityRegistryApiRlsTests.EntityList_IsTenantScoped_AndNoQueryParameterWidensIt' }
    @{ Name = 'unknown vs malformed entity 404 differs'; File = $Ctrl; Edits = @(,@('if (!EntityIdentifiers.IsCanonicalEntityId(entityId)) return EntityNotFound();', 'if (!EntityIdentifiers.IsCanonicalEntityId(entityId)) return NotFound();')); Target = 'EntityEndpointTests.AnImpossibleEntityId_IsTheUnknown404_WithoutALookup' }
    @{ Name = 'unknown vs malformed proposal 404 differs'; File = $Ctrl; Edits = @(,@("            refusal = ProposalNotFound();`n            return false;", "            refusal = NotFound();`n            return false;")); Target = 'EntityEndpointTests.AnImpossibleProposalId_IsTheUnknown404_WithoutALookup' }
    @{ Name = 'subject_alias_id leaked (proposal list)'; File = $Repo; Edits = @(,@('SELECT p.id, p.status, p.origin,', 'SELECT p.id, p.status, p.subject_alias_id::text,')); Target = 'EntityRegistryApiRlsTests.ProposalList_CarriesSummariesAndTheStaleFlag_AndNeverTheFingerprintOrAttribution' }
    @{ Name = 'evidence_fingerprint leaked (proposal list)'; File = $Repo; Edits = @(,@('SELECT p.id, p.status, p.origin,', 'SELECT p.id, p.status, p.evidence_fingerprint,')); Target = 'EntityRegistryApiRlsTests.ProposalList_CarriesSummariesAndTheStaleFlag_AndNeverTheFingerprintOrAttribution' }
    @{ Name = 'subject_evidence_digest leaked (entity detail)'; File = $Repo; Edits = @(,@('a.source_model, a.source_id, a.link_method,', 'a.source_model, a.source_id, a.subject_evidence_digest,')); Target = 'EntityRegistryApiRlsTests.EntityDetail_ReturnsOnlyTheContractFields_AndNoEvidenceDigestOrFoundingIdentity' }
    @{ Name = 'entity route accepts arbitrary text id'; File = $Ctrl; Edits = @(,@("        if (!EntityIdentifiers.IsCanonicalEntityId(entityId)) return EntityNotFound();`n", '')); Target = 'EntityEndpointTests.AnImpossibleEntityId_IsTheUnknown404_WithoutALookup' }
    @{ Name = 'proposals route captured by the dynamic entity route'; File = $Ctrl; Edits = @(,@('[HttpGet("proposals")]', '[HttpGet("proposal-queue")]')); Target = 'EntityEndpointTests.Proposals_IsTheProposalList_NeverAnEntityId' }
    @{ Name = 'cursor page bound removed'; File = $Ctrl; Edits = @(,@('if (take < 1 || take > EntityPaging.MaxLimit)', 'if (take < 1)')); Target = 'EntityEndpointTests.InvalidQueries_AreRefusedWithTheContractCodes_WithoutALookup' }
    @{ Name = 'cursor tenant value trusted (smuggled fields accepted)'; File = $Cur; Edits = @(,@("        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,`n", '')); Target = 'EntityEndpointTests.ACursorFromTheOtherList_OrCarryingAnyExtraField_IsRefused' }
    @{ Name = 'proposal terminal check removed (approve)'; File = $Repo; Edits = @(,@($ApproveCheck, "            var (status, sourceId, targetId, confidence) = locked.Value;`n`n            // 4.")); Target = $T.Terminal }
    @{ Name = 'FOR UPDATE proposal lock removed'; File = $Repo; Edits = @(,@($ProposalLock, "             WHERE organization_id = @org AND id = @id`");")); Target = $T.Race }
    @{ Name = 'target-survives rule reversed'; File = $Repo; Edits = @(,@($ApproveCheck, $ApproveCheck.Replace('(status, sourceId, targetId, confidence)', '(status, targetId, sourceId, confidence)'))); Target = $T.Approve }
    @{ Name = 'source aliases not moved'; File = $Repo; Edits = @(,@('AND canonical_id = @source"', 'AND canonical_id = @source AND false"')); Target = $T.Approve }
    @{ Name = 'founding_canonical_id changed during merge'; File = $Repo; Edits = @(,@('UPDATE entity_aliases SET canonical_id = @target', 'UPDATE entity_aliases SET canonical_id = @target, founding_canonical_id = @target')); Target = $T.Approve }
    @{ Name = 'source canonical not retired'; File = $Repo; Edits = @(,@("SET status = 'merged', merged_into_id = @target, merged_at = @decided", 'SET status = status, merged_at = merged_at')); Target = $T.Approve }
    @{ Name = 'merged_into_id wrong'; File = $Repo; Edits = @(,@("SET status = 'merged', merged_into_id = @target, merged_at = @decided", "SET status = 'merged', merged_into_id = @retired, merged_at = @decided")); Target = $T.Approve }
    @{ Name = 'one-hop predecessor not re-pointed'; File = $Repo; Edits = @(,@("AND status = 'merged' AND merged_into_id = @retired`"", "AND status = 'merged' AND merged_into_id = @retired AND false`"")); Target = $T.Approve }
    @{ Name = 'sibling obsolete proposal remains pending'; File = $Repo; Edits = @(,@('AND (source_entity_id = @retired OR target_entity_id = @retired)', 'AND false')); Target = $T.Approve }
    @{ Name = 'API uses evidence_changed'; File = $Repo; Edits = @(,@("superseded_reason = 'entity_merged'`n", "superseded_reason = 'evidence_changed'`n")); Target = $T.Approve }
    @{ Name = 'rejected row later mutated (reject terminal check removed)'; File = $Repo; Edits = @(,@("            if (status != `"pending`") return new ProposalDecision(ProposalDecisionStatus.Conflict, proposalId);`n`n            var decidedAt", "`n            var decidedAt")); Target = $T.Terminal }
    @{ Name = 'superseded row approved (both API checks removed; the V044 guard is final)'; File = $Repo; Edits = @(@($ApproveCheck, "            var (status, sourceId, targetId, confidence) = locked.Value;`n`n            // 4."), @($FinalizePending, "             WHERE organization_id = @org AND id = @id`");")); Target = $T.Terminal }
    @{ Name = 'reviewed_by accepted from the request (body accepted)'; File = $Ctrl; Edits = @(,@("    private bool HasBody()`n        => Request.ContentLength is > 0", "    private bool HasBody()`n        => false && Request.ContentLength is > 0")); Target = 'EntityEndpointTests.ADecisionBody_Is400_AndNeverReachesTheRepository' }
    @{ Name = 'audit removed'; File = $Repo; Edits = @(,@('            await EntityMergeAuditWriter.WriteApprovedAsync(conn, tx,', '            if (DateTime.UtcNow.Year < 2000) await EntityMergeAuditWriter.WriteApprovedAsync(conn, tx,')); Target = $T.Approve }
    @{ Name = 'audit failure still commits'; File = $Aud; Edits = @(,@('            throw new AuditLogWriteException("Failed to write the mandatory entity merge decision audit log entry.", ex);', '            _ = ex;')); Target = 'EntityRegistryApiRlsTests.AnAuditFailure_RollsTheWholeDecisionBack_AndIsASafe500' }
    @{ Name = 'approve / reject race permits two successes (row lock + pending re-check removed)'; File = $Repo; Edits = @(@($ProposalLock, "             WHERE organization_id = @org AND id = @id`");"), @($FinalizePending, "             WHERE organization_id = @org AND id = @id`");")); Target = $T.Race }
    @{ Name = 'DB failure becomes 404'; File = $Ctrl; Edits = @(,@('        var entity = await repository.GetEntityAsync(organizationId, entityId, HttpContext.RequestAborted);', "        EntityDetail? entity = null;`n        try { entity = await repository.GetEntityAsync(organizationId, entityId, HttpContext.RequestAborted); } catch (Exception) { }")); Target = $T.DbFail }
    @{ Name = 'DB failure becomes an empty list'; File = $Ctrl; Edits = @(,@("        var page = await repository.ListEntitiesAsync(OrganizationId(),`n            new EntityListQuery(type, status ?? EntityVocabulary.DefaultEntityStatus, searchKey, take, after),`n            HttpContext.RequestAborted);", "        EntityPage page;`n        try { page = await repository.ListEntitiesAsync(OrganizationId(), new EntityListQuery(type, status ?? EntityVocabulary.DefaultEntityStatus, searchKey, take, after), HttpContext.RequestAborted); }`n        catch (Exception) { page = new EntityPage([], null); }")); Target = $T.DbFail }
    @{ Name = 'raw PostgreSQL error returned'; File = $Ctrl; Edits = @(,@('        var entity = await repository.GetEntityAsync(organizationId, entityId, HttpContext.RequestAborted);', "        EntityDetail? entity;`n        try { entity = await repository.GetEntityAsync(organizationId, entityId, HttpContext.RequestAborted); }`n        catch (Exception ex) { return StatusCode(500, ResponseHelper.Error(HttpContext, new ApiError(`"INTERNAL_ERROR`", ex.Message))); }")); Target = $T.DbFail }
    @{ Name = 'V044 modified'; File = 'migrations/postgresql/V044__entity_registry_authority.sql'; Edits = @(,@("SET LOCAL lock_timeout = '5s';", "SET LOCAL lock_timeout = '6s';")); Target = 'EntityRegistryDatabaseAuthorityGuardTests.V044_IsFrozen_AndIsTheHighestMigration' }
    @{ Name = 'V045 created'; File = 'migrations/postgresql/V045__mutation_probe.sql'; Create = '-- mutation probe'; Target = 'EntityRegistryDatabaseAuthorityGuardTests.V044_IsFrozen_AndIsTheHighestMigration' }
    @{ Name = 'live connection / config added'; File = $Repo; Edits = @(,@('        => new(config.GetConnectionString("Postgres")', '        => new("Host=orqentra-postgres;Port=5432;Database=orqentra;Username=orqentra_api;Password=dev" ?? config.GetConnectionString("Postgres")')); Target = 'EntityApiGuardTests.TheEntityModule_CarriesNoConnectionStringOrCredential_AndConnectsOnlyThroughConfiguration' }
)

$v044Path = Join-Path $Migrations 'V044__entity_registry_authority.sql'

# -DryRun: every mutation's find text must occur EXACTLY once in its file. No container, no test run.
if ($DryRun) {
    foreach ($m in $Mutations) {
        if ($m.ContainsKey('Create')) { Check "creatable: $($m.Name)" (-not (Test-Path -LiteralPath (Join-Path $RepoRoot $m.File))); continue }
        $text = [IO.File]::ReadAllText((Join-Path $RepoRoot $m.File)) -replace "`r`n", "`n"
        foreach ($e in $m.Edits) {
            $n = ([regex]::Matches($text, [regex]::Escape($e[0]))).Count
            Check "applies once: $($m.Name)" ($n -eq 1) "occurs $n times"
            $text = $text.Replace($e[0], $e[1])
        }
    }
    Write-Host "$($Mutations.Count) mutations; $($script:Failures) of $($script:Checks) dry-run checks failed"
    exit ([int]($script:Failures -gt 0))
}

try {
    Write-Host ''
    Write-Host '=== 0. Pre-flight (real development is never contacted) ===' -ForegroundColor Cyan
    foreach ($f in 'orqentra_api_grants.sql', 'orqentra_resolve_bootstrap.sql', 'orqentra_resolve_grants.sql', 'orqentra_event_type_fence_grants.sql', 'orqentra_scheduler_bootstrap.sql') {
        Check "present: $f" (Test-Path -LiteralPath (Join-Path $OperatorDir $f))
    }
    Check 'V043 is its frozen bytes' ((Get-FileHash -LiteralPath (Join-Path $Migrations 'V043__scheduler_enumeration_policy.sql') -Algorithm SHA256).Hash.ToLowerInvariant() -eq $V043Sha)
    Check 'V044 is its frozen bytes' ((Get-FileHash -LiteralPath $v044Path -Algorithm SHA256).Hash.ToLowerInvariant() -eq $V044Sha)
    Check 'no V045 exists' (-not (Get-ChildItem -LiteralPath $Migrations -Filter 'V045*'))
    Check "host port $HostPort is free" (-not (Get-NetTCPConnection -LocalPort $HostPort -State Listen -ErrorAction SilentlyContinue))
    if ($script:Failures -gt 0) { throw 'Pre-flight failed.' }
    Remove-Disposable

    Write-Host ''
    Write-Host '=== 1. Disposable cluster (loopback-only port) ===' -ForegroundColor Cyan
    & docker network create --label $Label $Network 2>&1 | Out-Null
    $started = Invoke-BoundedProcess -FilePath 'docker' -TimeoutSeconds 300 -Environment @{ POSTGRES_PASSWORD = $OwnerPw } -ArgumentList @(
        'run', '-d', '--name', $Container, '--label', $Label, '--network', $Network, '-e', "POSTGRES_USER=$Owner", '-e', 'POSTGRES_PASSWORD',
        '-e', "POSTGRES_DB=$Db", '-p', "127.0.0.1:${HostPort}:5432", '-v', "${InitDir}:/docker-entrypoint-initdb.d:ro", 'postgres:16-alpine')
    $startedId = $started.StdOut.Trim()
    $ready = $false
    for ($i = 0; $i -lt 90 -and -not $ready; $i++) { Start-Sleep -Milliseconds 1000; $ready = ((Q 'SELECT 1') -eq '1') }
    Check 'disposable cluster accepts connections' $ready
    Check 'the container spoken to is the one this run started' ($startedId -and ((& docker inspect -f '{{.Id}}' $Container 2>$null) | Out-String).Trim() -eq $startedId)
    Check 'the cluster is fresh: no real-development `orqentra` database' ((Q "SELECT count(*) FROM pg_database WHERE datname = 'orqentra'") -eq '0')
    Check 'the cluster is fresh: no orqentra_api / orqentra_resolve role' ((Q "SELECT count(*) FROM pg_roles WHERE rolname IN ('$Api', '$Resolve')") -eq '0')
    if ($script:Failures -gt 0) { throw 'Refusing to continue: the cluster is not provably disposable.' }

    Write-Host ''
    Write-Host '=== 2. Committed bootstraps, then Flyway V001 -> V044 ===' -ForegroundColor Cyan
    foreach ($s in 'orqentra_event_type_fence_grants.sql', 'orqentra_scheduler_bootstrap.sql') {
        $b = RunFile (Join-Path $OperatorDir $s)
        Check "committed $s" $b.Ok $b.Output
    }
    $fw = Invoke-BoundedProcess -FilePath 'docker' -TimeoutSeconds 900 -Environment @{ FLYWAY_PASSWORD = $OwnerPw } -ArgumentList @(
        'run', '--rm', '-e', 'FLYWAY_PASSWORD', '--network', $Network, '-v', "${Migrations}:/flyway/sql:ro", 'flyway/flyway:10',
        "-url=jdbc:postgresql://${Container}:5432/$Db", "-user=$Owner", '-connectRetries=10', '-target=044', 'migrate')
    Check 'Flyway applied without error' ((Test-BoundedSuccess $fw) -and ($fw.StdOut -notmatch '(?m)^ERROR')) (($fw.StdErr -split "`n") | Select-Object -Last 2)
    Check 'disposable head is V044' ((Q 'SELECT max(version) FROM flyway_schema_history WHERE success') -eq '044')

    Write-Host ''
    Write-Host '=== 3. Operator steps: orqentra_api + the committed grant script; orqentra_resolve bootstrap + grants ===' -ForegroundColor Cyan
    Check "$Api created out-of-band" (Run "CREATE ROLE $Api LOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE NOREPLICATION NOBYPASSRLS NOINHERIT PASSWORD '$ApiPw';").Ok
    $g = RunFile (Join-Path $OperatorDir 'orqentra_api_grants.sql')
    Check 'committed API grant script accepted (entity section applied at V044)' ($g.Ok -and $g.Output -notmatch 'V044 is not applied') $g.Output
    Check 'API entity authority: UPDATE alias canonical_id, no digest / fingerprint read, no entity INSERT / DELETE' ((Q @"
SELECT has_column_privilege('$Api', 'entity_aliases', 'canonical_id', 'UPDATE')
   AND NOT has_column_privilege('$Api', 'entity_aliases', 'subject_evidence_digest', 'SELECT')
   AND NOT has_column_privilege('$Api', 'entity_merge_proposals', 'evidence_fingerprint', 'SELECT')
   AND NOT has_table_privilege('$Api', 'entity_canonical', 'INSERT, DELETE')
   AND has_table_privilege('$Api', 'audit_log', 'INSERT') AND NOT has_table_privilege('$Api', 'audit_log', 'SELECT, UPDATE, DELETE')
"@) -eq 't')
    foreach ($s in 'orqentra_resolve_bootstrap.sql', 'orqentra_resolve_grants.sql') {
        $b = RunFile (Join-Path $OperatorDir $s)
        Check "committed $s" $b.Ok $b.Output
    }
    Check "$Resolve password set for the race proof (per-run, disposable)" (Run "SET log_statement = 'none'; ALTER ROLE $Resolve PASSWORD '$ResolvePw';").Ok
    $surfaceBefore = Q $SurfaceSql

    Write-Host ''
    Write-Host '=== 4. The S13-6 suites (no-database surface + real PostgreSQL as orqentra_api + the S13-2 guard) ===' -ForegroundColor Cyan
    $control = Invoke-Tests $SuiteFilter
    Check "CONTROL: entity API suites green ($($control.Summary))" ($control.Ok -and $control.Summary -match 'Failed:\s+0,' -and $control.Summary -match 'Skipped:\s+0,') (($control.Messages + $control.Compile) -join "`n        ")

    if ($FullTenancy) {
        Write-Host ''
        Write-Host '=== 5. Every real-PostgreSQL Tenancy suite on the same V044 database ===' -ForegroundColor Cyan
        $all = Invoke-Tests 'FullyQualifiedName~OrqentraApi.Tests.Tenancy'
        Check "Tenancy regression gate ($($all.Summary))" ($all.Ok -and $all.Summary -match 'Failed:\s+0,') ($all.Failed -join ' / ')
    }

    if ($MutationMatrix -and $control.Ok) {
        Write-Host ''
        Write-Host '=== M. Mutation matrix (a catch = known non-zero exit AND the named target test failed) ===' -ForegroundColor Cyan
        foreach ($m in $Mutations) {
            if ($MutationFilter -and $m.Name -notlike "*$MutationFilter*") { continue }
            $path = Join-Path $RepoRoot $m.File
            $create = $m.ContainsKey('Create')
            $original = if ($create) { $null } else { [IO.File]::ReadAllBytes($path) }
            $originalSha = if ($create) { $null } else { (Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash }
            $text = if ($create) { $m.Create } else { [Text.Encoding]::UTF8.GetString($original) -replace "`r`n", "`n" }
            $crlf = (-not $create) -and ([Text.Encoding]::UTF8.GetString($original).Contains("`r`n"))
            $applied = $true
            if (-not $create) {
                foreach ($e in $m.Edits) {
                    $count = ([regex]::Matches($text, [regex]::Escape($e[0]))).Count
                    if ($count -ne 1) { $applied = $false; Write-Host "    find text occurs $count times: $($e[0])" -ForegroundColor DarkGray; break }
                    $text = $text.Replace($e[0], $e[1])
                }
            }
            if (-not $applied) { Check "mutation applies exactly once: $($m.Name)" $false; continue }
            $caught = $false; $evidence = ''
            try {
                if ($m.Env) { Check "  env mutation applied: $($m.Env.Pre)" (Run $m.Env.Pre).Ok }
                $out = if ($crlf) { $text -replace "`n", "`r`n" } else { $text }
                [IO.File]::WriteAllText($path, $out, (New-Object Text.UTF8Encoding($false)))
                $r = Invoke-Tests $SuiteFilter
                $hit = @($r.Failed | Where-Object { $_ -like "*$($m.Target)*" })
                $caught = $r.Known -and $r.ExitCode -ne 0 -and $hit.Count -gt 0
                $evidence = if (-not $r.Known) { 'UNKNOWN EXIT (never a catch)' }
                            elseif ($r.Compile.Count) { 'COMPILE FAILURE (not a catch): ' + ($r.Compile -join ' / ') }
                            else { "exit=$($r.ExitCode); target failed=$($hit.Count -gt 0); failed: " + (($r.Failed | ForEach-Object { ($_ -split '\.')[-1] }) -join ', ') }
                Write-Host "    evidence: $evidence" -ForegroundColor DarkGray
            }
            finally {
                if ($create) { Remove-Item -LiteralPath $path -ErrorAction SilentlyContinue } else { [IO.File]::WriteAllBytes($path, $original) }
                if ($m.Env) { Check "  env mutation reverted: $($m.Env.Post)" (Run $m.Env.Post).Ok }
            }
            Check "caught DIRECTLY by $($m.Target.Split('.')[-1]): $($m.Name)" $caught $evidence
            if ($create) { Check '  ... removed' (-not (Test-Path -LiteralPath $path)) }
            else { Check '  ... restored byte-identically' ((Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash -eq $originalSha) }
            if ($m.Env) { Check '  ... role surfaces byte-identical after the environment mutation' ((Q $SurfaceSql) -eq $surfaceBefore) }
        }
        $after = Invoke-Tests $SuiteFilter
        Check "CONTROL AFTER: entity API suites green ($($after.Summary))" ($after.Ok -and $after.Summary -match 'Failed:\s+0,' -and $after.Summary -match 'Skipped:\s+0,') ($after.Failed -join ' / ')
    }

    Write-Host ''
    Write-Host '=== 6. Nothing about the runtime roles or the frozen schema changed ===' -ForegroundColor Cyan
    Check 'API and resolver role posture and privileges are byte-identical after the run' ((Q $SurfaceSql) -eq $surfaceBefore) (Q $SurfaceSql)
    Check 'V044 is still the frozen bytes' ((Get-FileHash -LiteralPath $v044Path -Algorithm SHA256).Hash.ToLowerInvariant() -eq $V044Sha)
    Check 'still no V045' (-not (Get-ChildItem -LiteralPath $Migrations -Filter 'V045*'))
}
finally {
    Write-Host ''
    Write-Host '=== Cleanup ===' -ForegroundColor Cyan
    Remove-Disposable
    Check 'disposable cluster removed' (-not (& docker ps -aq --filter "label=$Label" 2>$null))
    $OwnerPw = $null; $ApiPw = $null; $ResolvePw = $null; $ConnEnv = $null
    Write-Host ''
    if ($script:Failures -eq 0) { Write-Host "ALL $($script:Checks) CHECKS PASSED" -ForegroundColor Green }
    else { Write-Host "$($script:Failures) of $($script:Checks) CHECKS FAILED" -ForegroundColor Red }
}
exit ([int]($script:Failures -gt 0))
