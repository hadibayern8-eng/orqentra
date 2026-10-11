<#
    Build Order Step 13, S13-8 - THE INTEGRATION MUTATION MATRIX, dot-sourced by scripts/test-entity-registry-e2e-harness.ps1
    and run against the live disposable stack after a green CONTROL.

    A mutation is CAUGHT only when its evaluation has a KNOWN outcome AND its NAMED target fails:
      e2e     the S13-8 Playwright group (-g) ran with a known non-zero exit and the target test is among the failures
      csharp  the S13-1 fixture parity test ran with a known non-zero exit and the target test failed
      guard   the static guard ran with a known non-zero exit and the target check failed
      check   the named harness check failed (the harness counters are restored afterwards)
    A rebuild that does not apply (a resolver activation or API build that fails) is NOT a catch. Every file is restored
    byte-identically (SHA-256) or, when created, removed; rebuilt components are rebuilt from the restored source and their
    identity re-proved. Controls (the full S13-8 E2E) run before and after the matrix.
#>

function Resolve-MutationPath {
    param([string]$File)
    if ($File.StartsWith('@proj/')) { return Join-Path $script:Proj ($File.Substring(6) -replace '/', '\') }
    return Join-Path $RepoRoot ($File -replace '/', '\')
}

function Invoke-Rebuild {
    param([string]$What, [int]$Attempts = 3)
    switch ($What) {
        'resolver' {
            for ($i = 1; $i -le $Attempts; $i++) {
                $a = Invoke-ResolverActivation
                if ($a.Ok) { return $true }
                # Why it did not apply: the tool's own lines (it never prints a secret) and the container's last log lines.
                Write-Host "        rebuild attempt $i of $Attempts failed:" -ForegroundColor DarkGray
                ($a.Out -split "`r?`n" | Where-Object { $_ -match '(?i)error|refus|fail|stop|not ready|TS\d{4}' } | Select-Object -Last 4) | ForEach-Object { Write-Host "          $_" -ForegroundColor DarkGray }
                (& docker logs --tail 4 $script:ResolveC 2>&1 | ForEach-Object { "$_" }) | ForEach-Object { Write-Host "          [container] $($_.Substring(0, [Math]::Min(200, $_.Length)))" -ForegroundColor DarkGray }
                $pg = (OwnerSql "SELECT count(*) || ' sessions, ' || (SELECT setting FROM pg_settings WHERE name = 'max_connections') || ' max' FROM pg_stat_activity;").Out
                Write-Host "          [postgres] $pg" -ForegroundColor DarkGray
                Start-Sleep -Seconds 15
            }
            return $false
        }
        'api' {
            for ($i = 1; $i -le $Attempts; $i++) {
                Stop-Api
                if ((Build-Api) -and (Start-Api)) { return $true }
                Write-Host "        API rebuild attempt $i of $Attempts failed" -ForegroundColor DarkGray
                Start-Sleep -Seconds 10
            }
            return $false
        }
        default { return $true }
    }
}

# The baseline every mutant is judged against: the UNMUTATED resolver and API, activated and identified. Evaluated
# silently (the harness counters are untouched); a failing baseline is never used to judge a mutant.
function Test-StackBaseline {
    # A component rebuilt from MUTATED source stays dirty until a rebuild from the restored source succeeds: a container
    # that still answers as the right identity may still be running mutant code (identity checks cannot see that).
    if ($script:DirtyComponents.Count -gt 0) { return $false }
    $f = $script:Failures; $c = $script:Checks; $n = $script:FailedNames.Count
    Test-ResolverIdentity
    Test-ApiIdentity
    $ok = ($script:Failures -eq $f)
    $script:Failures = $f; $script:Checks = $c
    while ($script:FailedNames.Count -gt $n) { $script:FailedNames.RemoveAt($script:FailedNames.Count - 1) }
    return $ok
}

# Restores the baseline (rebuild both from the unmutated source) when it is not healthy; false when it cannot be.
# The Docker engine answers promptly (a starved or crashed engine returns 500s or hangs; nothing judged on it is valid).
function Test-DockerResponsive {
    $r = Invoke-BoundedProcess -FilePath 'docker' -ArgumentList @('info', '--format', '{{.ServerVersion}}') -TimeoutSeconds 30
    return ((Test-BoundedSuccess $r) -and $r.StdOut.Trim().Length -gt 0)
}

function Restore-StackBaseline {
    if (-not (Test-DockerResponsive)) { Write-Host '        the Docker engine is not responding' -ForegroundColor DarkYellow; return $false }
    if (Test-StackBaseline) { return $true }
    Write-Host "        baseline not proven (dirty: $(@($script:DirtyComponents) -join ', ')): rebuilding the resolver and the API from the unmutated source" -ForegroundColor DarkYellow
    if (Invoke-Rebuild 'resolver') { [void]$script:DirtyComponents.Remove('resolver') }
    if (Invoke-Rebuild 'api') { [void]$script:DirtyComponents.Remove('api') }
    return (Test-StackBaseline)
}

# A harness check evaluated as a mutation target: the named check must FAIL; the counters are restored afterwards.
function Invoke-CheckTarget {
    param([scriptblock]$Run, [string]$Target)
    $failuresBefore = $script:Failures; $checksBefore = $script:Checks; $namesBefore = $script:FailedNames.Count
    try { & $Run } catch { Write-Host "        (evaluation threw: $($_.Exception.Message))" -ForegroundColor DarkGray }
    $new = @($script:FailedNames | Select-Object -Skip $namesBefore)
    $script:Failures = $failuresBefore; $script:Checks = $checksBefore
    while ($script:FailedNames.Count -gt $namesBefore) { $script:FailedNames.RemoveAt($script:FailedNames.Count - 1) }
    return [pscustomobject]@{ Known = $true; Caught = (@($new | Where-Object { $_.Contains($Target) }).Count -gt 0); Detail = ($new -join ' | ') }
}

$BP = 'scripts/lib/bounded-process.ps1'
$SL = 'scripts/test-support/entity-e2e-stack.ps1'
$R = 'services/orqentra-resolve/src'
$Repo = 'services/orqentra-api/src/OrqentraApi/Entities/PostgresEntityRegistryRepository.cs'
$Ctrl = 'services/orqentra-api/src/OrqentraApi/Controllers/EntitiesController.cs'
$Fixture = 'apps/web-dashboard/e2e/fixtures/odoo-entity-subjects.json'
$Gate = 'apps/web-dashboard/e2e/support/network.ts'
$Dlg = 'apps/web-dashboard/src/components/entities/ProposalDecisionDialog.tsx'
$Queue = 'apps/web-dashboard/src/components/entities/MergeReviewQueue.tsx'
$ParityTest = 'EntityRegistryE2eFixtureTests.TheCommittedE2eFixture_IsExactlyTheRealS13_1MapperOutput'
# Non-narrowing condition: a plain `hint !== null` early return would narrow `hint` to never below and not compile.
$StaleHint = "    if (hint !== null && Date.now() > 0) return { canonicalId: hint.canonicalId, canonicalType: hint.canonicalType, canonicalName: hint.canonicalName, status: 'resolved', method: 'exact', decision: 'exact_cache', proposal: 'none', reevaluation: null, supersededPendingProposal: false, entityTypeDrift: false };`n    // PostgreSQL decides"

$script:S138Mutations = @(
    # -- resolver (rebuilt through the real S13-5 activation) --------------------------------------------------------------
    @{ Name = 'replay creates a second canonical'; Kind = 'e2e'; Rebuild = 'resolver'; Grep = 'G1 '; Target = 'G1.3'; File = "$R/entity-registry/pg-entity-registry.ts"
       Edits = @(,@('return hit !== null ? this.onExactHit(client, subject, nameKey, hit) : this.birth(client, subject, nameKey);', 'return this.birth(client, subject, nameKey);')) }
    @{ Name = 'multi-connector identity collapses to source_system'; Kind = 'e2e'; Rebuild = 'resolver'; Grep = 'G2 '; Target = 'G2.1'; File = "$R/entity-registry/pg-entity-registry.ts"
       # The connector predicate dropped (identity = organization + model + id across connectors). Reading
       # entity_aliases.source_system instead is not possible: orqentra_resolve has no SELECT on it (S13-2 column grants),
       # so such a mutant fails closed at startup and could never be a catch.
       Edits = @(,@('a.organization_id = $1 AND a.connector_id = $2 AND a.source_model', 'a.organization_id = $1 AND $2::uuid IS NOT NULL AND a.source_model')) }
    @{ Name = 'auto-link produces a proposal'; Kind = 'e2e'; Rebuild = 'resolver'; Grep = 'G2 '; Target = 'G2.2'; File = "$R/entity-registry/matching-policy.ts"
       Edits = @(,@('  if (unique !== null && !uniqueCandidateHasSameConnectorAlias) {', '  if (Date.now() < 0 && unique !== null && !uniqueCandidateHasSameConnectorAlias) {')) }
    @{ Name = 'proposal band emits the target candidate instead of the subject canonical'; Kind = 'e2e'; Rebuild = 'resolver'; Grep = 'G3 '; Target = 'G3.1'; File = "$R/entity-registry/pg-entity-registry.ts"
       Edits = @(,@("        canonicalId,`n        canonicalType: subject.entityType,", "        canonicalId: decision.band === 'proposal' ? decision.candidate.id : canonicalId,`n        canonicalType: subject.entityType,")) }
    # EXCLUDED as EQUIVALENT in the real flow (applied in the 2026-10-10 run: exit 0, nothing failed): the S13-6 approval
    # moves every source alias and re-points predecessors onto the survivor, and the resolver's cache confirmation re-reads
    # by source identity, so the merged-canonical -> survivor hop (activeCanonical) is never reached after a real merge.
    # "The resolver emits the retired source" is reachable only through the stale cache (G3.7) or an API merge that
    # leaves aliases behind (G3.4); both are in this matrix. The hop itself stays proved by S13-4's seeded-state E2E.
    @{ Name = 'stale cache emits the retired source (no PostgreSQL survivor validation)'; Kind = 'e2e'; Rebuild = 'resolver'; Grep = 'G3 '; Target = 'G3.7'; File = "$R/entity-mount/persistent-entity-resolver.ts"
       Edits = @(,@('    // PostgreSQL decides', $StaleHint)) }
    # -- API (rebuilt and restarted as the literal orqentra_api) -----------------------------------------------------------
    @{ Name = 'analyst can POST approve (EntityManage removed)'; Kind = 'e2e'; Rebuild = 'api'; Grep = 'G3 '; Target = 'G3.2'; File = $Ctrl
       Edits = @(,@("    [HttpPost(`"proposals/{proposalId}/approve`")]`n    [Authorize(Policy = EntityAuthorization.ManagePolicyName)]`n", "    [HttpPost(`"proposals/{proposalId}/approve`")]`n")) }
    @{ Name = 'approval does not move aliases'; Kind = 'e2e'; Rebuild = 'api'; Grep = 'G3 '; Target = 'G3.4'; File = $Repo
       Edits = @(,@('WHERE organization_id = @org AND canonical_id = @source"))', 'WHERE organization_id = @org AND canonical_id = @source AND false"))')) }
    @{ Name = 'approval changes founding_canonical_id'; Kind = 'e2e'; Rebuild = 'api'; Grep = 'G3 '; Target = 'G3.4'; File = $Repo
       Edits = @(,@('UPDATE entity_aliases SET canonical_id = @target', 'UPDATE entity_aliases SET canonical_id = @target, founding_canonical_id = @target')) }
    @{ Name = 'rejection changes entity state (reject runs the merge)'; Kind = 'e2e'; Rebuild = 'api'; Grep = 'G4 '; Target = 'G4.2'; File = $Ctrl
       Edits = @(,@('var decision = await repository.RejectAsync(organizationId, id, actor, HttpContext.RequestAborted);', 'var decision = await repository.ApproveAsync(organizationId, id, actor, HttpContext.RequestAborted);')) }
    @{ Name = 'tenant A sees tenant B (orqentra_api BYPASSRLS + list predicate removed)'; Kind = 'e2e'; Rebuild = 'api'; Grep = 'G6 '; Target = 'G6.2'; File = $Repo
       Env = @{ Pre = 'ALTER ROLE orqentra_api BYPASSRLS;'; Post = 'ALTER ROLE orqentra_api NOBYPASSRLS;' }
       Edits = @(,@("             WHERE c.organization_id = @org`n               AND c.status = @status", "             WHERE c.status = @status")) }
    # -- frontend (the isolated Vite server serves the mutated source) -----------------------------------------------------
    @{ Name = 'browser proposal direction swapped'; Kind = 'e2e'; Grep = 'G3 '; Target = 'G3.4'; File = $Queue
       Edits = @(,@('function ProposalCard({ proposal: p, canManage, onDecide }: ProposalCardProps) {', "function ProposalCard({ proposal: p, canManage, onDecide }: ProposalCardProps) {`n  if (p.target.name < p.source.name) p = { ...p, source: p.target, target: p.source };")) }
    @{ Name = '409 treated as success in the real-browser E2E'; Kind = 'e2e'; Grep = 'G5 '; Target = 'G5.2'; File = $Dlg
       Edits = @(,@("        onResolved('conflict');", "        onResolved('success');")) }
    # -- the E2E driver ----------------------------------------------------------------------------------------------------
    @{ Name = 'real browser entity routes mocked instead of hitting the disposable API'; Kind = 'e2e'; Grep = 'G1 '; Target = 'G1.2'; File = $Gate
       Edits = @(,@("        try {`n          const response = await route.fetch({ maxRedirects: 0 });", "        if (method === 'GET' && url.pathname === '/v1/entities') { await route.fulfill({ status: 200, headers: { 'content-type': 'application/json', ...this.cors(request.headers().origin) }, body: JSON.stringify({ data: { items: [], next_cursor: null } }) }); return; }`n        try {`n          const response = await route.fetch({ maxRedirects: 0 });")) }
    @{ Name = 'unexpected external network permitted by the gate'; Kind = 'e2e'; Grep = 'G0 '; Target = 'G0.1'; File = $Gate
       Edits = @(,@("    this.unexpected.push(``$`{method} $`{url.origin}$`{url.pathname}``);`n    await route.abort('blockedbyclient');", "    await route.fulfill({ status: 200, body: '' });")) }
    # -- S13-1 subject contract (the parity test the harness runs first) ---------------------------------------------------
    @{ Name = 'validated fixture hand-authored with the wrong carrier name'; Kind = 'csharp'; Target = $ParityTest; File = $Fixture
       Edits = @(,@("          `"_source_entity_type`": `"party`",`n          `"_source_entity_name`": `"Northwind Traders`"", "          `"_source_entity_kind`": `"party`",`n          `"_source_entity_name`": `"Northwind Traders`"")) }
    @{ Name = 'S13-1 party carrier drifts (C# carrier name)'; Kind = 'csharp'; Target = $ParityTest; File = 'services/orqentra-api/src/OrqentraApi/Connectors/Odoo/Adapters/OdooEntitySubject.cs'
       Edits = @(,@('public const string EntityTypeCarrier = "_source_entity_type";', 'public const string EntityTypeCarrier = "_source_entity_kind";')) }
    @{ Name = 'S13-1 product carrier drifts (product.template no longer product)'; Kind = 'csharp'; Target = $ParityTest; File = 'services/orqentra-api/src/OrqentraApi/Connectors/Odoo/Adapters/OdooModelAdapters.cs'
       Edits = @(,@('EntitySubject { get; } = new(EntitySubjectTypes.Product, "name");', 'EntitySubject { get; } = new(EntitySubjectTypes.Party, "name");')) }
    # -- static cross-slice guard ------------------------------------------------------------------------------------------
    @{ Name = 'V044 modified'; Kind = 'guard'; Target = 'V044 frozen bytes'; File = 'migrations/postgresql/V044__entity_registry_authority.sql'
       Edits = @(,@("SET LOCAL lock_timeout = '5s';", "SET LOCAL lock_timeout = '6s';")) }
    @{ Name = 'V045 created'; Kind = 'guard'; Target = 'V044 is the highest migration; no V045'; File = 'migrations/postgresql/V045__mutation_probe.sql'; Create = "-- mutation probe`n" }
    @{ Name = 'production source modified by S13-8'; Kind = 'guard'; Target = 'production source unchanged against HEAD'; File = "$R/app.module.ts"
       Edits = @(,@("import { DynamicModule, Module } from '@nestjs/common';", "// s138 mutation probe`nimport { DynamicModule, Module } from '@nestjs/common';")) }
    @{ Name = 'graph UI added'; Kind = 'guard'; Target = 'S13-7: no DependencyGraph'; File = 'apps/web-dashboard/src/components/entities/DependencyGraph.tsx'; Create = "import cytoscape from 'cytoscape';`nexport const DependencyGraph = () => cytoscape;`n" }
    # -- harness / stack operations (re-loaded in-process) -----------------------------------------------------------------
    @{ Name = 'resolver persistent activation omitted'; Kind = 'check'; Target = 'RESOLVER IDENTITY'; File = $SL; Reload = 'stack'; Restore = 'resolver'
       Edits = @(,@("    return Rt @('-Action', 'activate')", "    return Rt @('-Action', 'deactivate')"))
       Run = { $null = Invoke-ResolverActivation; Test-ResolverIdentity } }
    @{ Name = 'resolver application runs as the owner instead of orqentra_resolve'; Kind = 'check'; Target = 'RESOLVER IDENTITY'; File = '@proj/docker-compose.resolve-db.yml'; Restore = 'resolver'
       Edits = @(,@('POSTGRES_USER: orqentra_resolve', 'POSTGRES_USER: orqentra_dev'))
       Run = { $null = Rt @('-Action', 'deactivate'); $null = Invoke-ResolverActivation; Test-ResolverIdentity } }
    @{ Name = 'API application runs as the owner instead of orqentra_api'; Kind = 'check'; Target = 'API IDENTITY'; File = $SL; Reload = 'stack'; Restore = 'api'
       Edits = @(,@('Username=orqentra_api;Password=$($script:ApiPw)', 'Username=$($script:Owner);Password=$($script:OwnerPw)'))
       Run = { $null = Start-Api; Test-ApiIdentity } }
    @{ Name = 'V043 accepted as registry-ready (the S13-5 V044 gate removed)'; Kind = 'check'; Target = 'V043 REFUSAL'; File = 'scripts/resolve-db-credential.ps1'
       Edits = @(,@("    if (-not `$S.FlywayV044 -or `$S.FlywayHead -lt '044')", "    return `$f`n    if (-not `$S.FlywayV044 -or `$S.FlywayHead -lt '044')"))
       Run = { Test-V043Refusal } }
    @{ Name = 'unknown / null process exit counted as success'; Kind = 'check'; Target = 'RUNNER CONTRACT: an unknown'; File = $BP; Reload = 'bounded'
       Edits = @(,@('    return ($Result.Known -and -not $Result.TimedOut -and $Result.ExitCode -eq 0)', '    return ($Result.ExitCode -eq 0 -or -not $Result.Known)'))
       Run = { Test-RunnerContract } }
    @{ Name = 'cleanup leaves a labelled network'; Kind = 'check'; Target = 'CLEANUP SELF-TEST'; File = $SL; Reload = 'stack'
       Edits = @(,@('    foreach ($n in @(& docker network ls -q --filter "label=$Label" 2>$null)) { if ($n) { & docker network rm $n 2>&1 | Out-Null } }', ''))
       Run = { Test-CleanupSelfTest } }
    @{ Name = 'real operator credential path used (static only: never executed)'; Kind = 'check'; Target = 'CREDENTIAL ISOLATION (static): every'; File = $SL
       Edits = @(,@("'-StoreDir', `$script:Store, '-PostgresContainer', `$script:PgC, '-OwnerUser'", "'-PostgresContainer', `$script:PgC, '-OwnerUser'"))
       Run = { Test-CredentialIsolationStatic } }
)

function Invoke-MutationMatrix {
    Write-Host ''
    Write-Host '=== M. S13-8 mutation matrix (a catch = known outcome AND the named target failed) ===' -ForegroundColor Cyan
    $script:MutationResults = @()
    $script:MatrixAborted = $null
    $script:DirtyComponents = New-Object 'System.Collections.Generic.HashSet[string]'
    foreach ($m in $script:S138Mutations) {
        if ($MutationFilter -and $m.Name -notmatch $MutationFilter) { continue }   # a regular expression
        $path = Resolve-MutationPath $m.File
        $created = $m.ContainsKey('Create')
        $original = $null; $originalSha = $null; $applied = $true; $result = $null
        Write-Host "  -- $($m.Name)" -ForegroundColor DarkCyan
        if (-not (Restore-StackBaseline)) {
            $script:MatrixAborted = $m.Name
            Check "MATRIX ABORTED before '$($m.Name)': the unmutated stack could not be restored; no further mutant is judged on it" $false
            break
        }
        try {
            if ($created) {
                if (Test-Path -LiteralPath $path) { throw "refusing: $($m.File) already exists" }
                [IO.File]::WriteAllText($path, $m.Create, (New-Object Text.UTF8Encoding($false)))
            }
            else {
                $original = [IO.File]::ReadAllBytes($path)
                $originalSha = (Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash
                $text = [Text.Encoding]::UTF8.GetString($original)
                # ORDINAL: String.StartsWith is culture-sensitive, and U+FEFF is ignorable there (it would match every string).
                $bom = ($text.Length -gt 0 -and [int][char]$text[0] -eq 0xFEFF)
                $body = if ($bom) { $text.Substring(1) } else { $text }
                $lf = $body.Replace("`r`n", "`n")
                foreach ($e in $m.Edits) {
                    $n = ([regex]::Matches($lf, [regex]::Escape($e[0]))).Count
                    if ($n -ne 1) { throw "find text occurs $n times in $($m.File)" }
                    $lf = $lf.Replace($e[0], $e[1])
                }
                if ($body.Contains("`r`n")) { $lf = $lf.Replace("`n", "`r`n") }
                [IO.File]::WriteAllText($path, $lf, (New-Object Text.UTF8Encoding($bom)))
            }
            if ($m.ContainsKey('Env')) { $null = OwnerSql $m.Env.Pre }
            if ($m.Reload -eq 'stack') { . $StackLib }
            if ($m.Reload -eq 'bounded') { . (Join-Path $RepoRoot 'scripts\lib\bounded-process.ps1') }
            if ($m.Rebuild) { [void]$script:DirtyComponents.Add($m.Rebuild); $applied = Invoke-Rebuild $m.Rebuild }

            if (-not $applied) { $result = [pscustomobject]@{ Known = $false; Caught = $false; Detail = "the mutated $($m.Rebuild) did not build / start: NOT a catch" } }
            elseif ($m.Kind -eq 'e2e') {
                $r = Invoke-E2E -Grep $m.Grep -Projects @('s138-desktop')
                $hit = @($r.Failed | Where-Object { ([string]$_).Contains($m.Target) }).Count -gt 0
                $result = [pscustomobject]@{ Known = $r.Known; Caught = ($r.Known -and $r.ExitCode -ne 0 -and $hit); Detail = "exit=$($r.ExitCode) failed=[" + (($r.Failed | Select-Object -First 3) -join ' | ') + ']' }
            }
            elseif ($m.Kind -eq 'csharp') {
                $r = Invoke-FixtureParity
                $hit = @($r.Failed | Where-Object { ([string]$_).Contains($m.Target) }).Count -gt 0
                $result = [pscustomobject]@{ Known = $r.Known; Caught = ($r.Known -and $r.ExitCode -ne 0 -and $hit); Detail = "exit=$($r.ExitCode) failed=[$($r.Failed -join ' | ')]" }
            }
            elseif ($m.Kind -eq 'guard') {
                $r = Invoke-Guard
                $hit = @($r.Failed | Where-Object { ([string]$_).Contains($m.Target) }).Count -gt 0
                $result = [pscustomobject]@{ Known = $r.Known; Caught = ($r.Known -and $r.ExitCode -ne 0 -and $hit); Detail = "exit=$($r.ExitCode) failed=[" + (($r.Failed | Select-Object -First 3) -join ' | ') + ']' }
            }
            else {
                $result = Invoke-CheckTarget -Run $m.Run -Target $m.Target
            }
        }
        catch {
            $result = [pscustomobject]@{ Known = $false; Caught = $false; Detail = "not applied: $($_.Exception.Message)" }
        }
        finally {
            if ($m.ContainsKey('Env')) { $null = OwnerSql $m.Env.Post }
            if ($created) {
                if (Test-Path -LiteralPath $path) { Remove-Item -LiteralPath $path -Force }
            }
            elseif ($null -ne $original) {
                [IO.File]::WriteAllBytes($path, $original)
            }
            if ($m.Reload -eq 'stack') { . $StackLib }
            if ($m.Reload -eq 'bounded') { . (Join-Path $RepoRoot 'scripts\lib\bounded-process.ps1') }
        }
        $restoredOk = if ($created) { -not (Test-Path -LiteralPath $path) } else { (Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash -eq $originalSha }
        Check "CAUGHT: $($m.Name) (by $($m.Target))" ($result.Known -and $result.Caught) $result.Detail
        Check "  ... restored byte-identically: $($m.File)" $restoredOk
        $rebuildAfter = if ($m.Rebuild) { $m.Rebuild } elseif ($m.Restore) { $m.Restore } else { $null }
        if ($rebuildAfter) {
            $rebuilt = Invoke-Rebuild $rebuildAfter
            if ($rebuilt) { [void]$script:DirtyComponents.Remove($rebuildAfter) } else { [void]$script:DirtyComponents.Add($rebuildAfter) }
            Check "  ... $rebuildAfter rebuilt from the restored source" $rebuilt
            if ($rebuildAfter -eq 'resolver') { Test-ResolverIdentity } else { Test-ApiIdentity }
        }
        # A mutant's verdict is valid only if the stack it was judged on is restorable afterwards.
        $script:MutationResults += [pscustomobject]@{ Mutation = $m.Name; Target = $m.Target; Caught = [bool]($result.Known -and $result.Caught) }
    }

    Write-Host ''
    Write-Host '=== M+. CONTROL after the matrix: the full S13-8 E2E ===' -ForegroundColor Cyan
    Check 'the unmutated stack (resolver + API) is restored before the after-matrix CONTROL' (Restore-StackBaseline)
    $post = Invoke-E2E -Full
    Check 'CONTROL AFTER THE MATRIX: the S13-8 E2E passed with nothing unexpected' ($post.Ok -and $post.Failed.Count -eq 0 -and [int]$post.Stats.unexpected -eq 0 -and [int]$post.Stats.skipped -eq 0) ($post.Failed -join ' | ')
    Write-Host ("  playwright after: expected={0} unexpected={1} flaky={2} skipped={3}" -f $post.Stats.expected, $post.Stats.unexpected, $post.Stats.flaky, $post.Stats.skipped)
    $caught = @($script:MutationResults | Where-Object Caught).Count
    if ($script:MatrixAborted) { Write-Host "MATRIX ABORTED at '$($script:MatrixAborted)': the remaining mutants were NOT run" -ForegroundColor Red }
    Write-Host ''
    $script:MutationResults | Format-Table -AutoSize Mutation, Target, Caught | Out-String -Width 260 | Write-Host
    Write-Host "S13-8 MUTATIONS: $caught / $($script:MutationResults.Count) caught directly"
}
