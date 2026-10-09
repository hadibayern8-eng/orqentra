<#
.SYNOPSIS
    Build Order Step 13, S13-7 - NON-VACUITY proof of the Entities / Merge Review UI tests (frontend only).

.DESCRIPTION
    NOTHING LIVE IS CONTACTED. The Vitest suites run in jsdom with a mocked client; the Playwright suite runs the
    isolated Vite server on 127.0.0.1:5199 against the fail-closed mocked network (apps/web-dashboard/browser/harness.ts).
    No API, IAM, PostgreSQL, resolver, Kafka, Redis or Vault is started or reached.

    Controls: the focused S13-7 Vitest files and the S13-7 Playwright suite (desktop + tablet) must pass BEFORE and AFTER.

    Each mutation edits source (every find text must occur EXACTLY once), runs ONE runner, and counts as CAUGHT only when
    the run exits with a KNOWN non-zero code AND its named target test is among the failed tests. A timeout, an unknown
    exit, a compile failure or an unrelated failure is NOT a catch. Every file is restored byte-identically and verified
    by SHA-256; a created file is deleted and its absence verified.

    -MutationFilter narrows the matrix by name; -DryRun only proves every find text applies exactly once.
#>
[CmdletBinding()]
param([string]$MutationFilter, [switch]$DryRun, [switch]$SkipControls)

$ErrorActionPreference = 'Continue'
$RepoRoot = Split-Path -Parent $PSScriptRoot
. (Join-Path $PSScriptRoot 'lib/bounded-process.ps1')

$App      = Join-Path $RepoRoot 'apps/web-dashboard'
$Vitest   = Join-Path $App 'node_modules/vitest/vitest.mjs'
$PwCli    = Join-Path $App 'node_modules/@playwright/test/cli.js'
$Scratch  = Join-Path ([IO.Path]::GetTempPath()) ('orqentra-s137-mutation-' + [guid]::NewGuid().ToString('N').Substring(0, 8))
New-Item -ItemType Directory -Path $Scratch -Force | Out-Null
$V043Sha  = 'bbd644872fc3b685ddcda3344a7384ce98464ab0bd48f6ab083eede5b2fa266d'
$V044Sha  = 'e85b76e630b0e25f7d98ddca61faaf5c8c3f75085a2ba92e33cc9c0865ec167c'
$VitestFiles = @(
    'src/__tests__/pages/EntitiesPage.test.tsx',
    'src/__tests__/services/entitiesApi.test.ts',
    'src/__tests__/auth/entityPermissions.test.ts',
    'src/__tests__/layouts/EntitiesNavigation.test.tsx',
    'src/__tests__/entities/entityContractGuard.test.ts'
)

$script:Failures = 0; $script:Checks = 0
function Check {
    param([string]$Name, [bool]$Ok, [string]$Detail)
    $script:Checks++
    if ($Ok) { Write-Host "  PASS  $Name" -ForegroundColor Green }
    else { $script:Failures++; Write-Host "  FAIL  $Name  $Detail" -ForegroundColor Red }
}
function Sha256File { param([string]$Path) (Get-FileHash -Algorithm SHA256 -LiteralPath $Path).Hash.ToLowerInvariant() }

# ── runners ────────────────────────────────────────────────────────────────────────────────────────────────────

function Invoke-Vitest {
    $out = Join-Path $Scratch ('vitest-' + [guid]::NewGuid().ToString('N') + '.json')
    $r = Invoke-BoundedProcess -FilePath 'node' -WorkingDirectory $App -TimeoutSeconds 600 -ArgumentList (@(
        $Vitest, 'run') + $VitestFiles + @('--reporter=json', "--outputFile=$out"))
    $failed = @(); $total = 0
    if (Test-Path -LiteralPath $out) {
        $j = Get-Content -LiteralPath $out -Raw -Encoding UTF8 | ConvertFrom-Json
        $total = [int]$j.numTotalTests
        foreach ($f in $j.testResults) {
            foreach ($t in $f.assertionResults) { if ($t.status -ne 'passed') { $failed += $t.fullName } }
            if ($f.status -ne 'passed' -and @($f.assertionResults).Count -eq 0) { $failed += "FILE-ERROR $($f.name)" }
        }
        Remove-Item -LiteralPath $out -Force
    }
    return [pscustomobject]@{
        Known = ($r.Known -and -not $r.TimedOut); ExitCode = $r.ExitCode; Ok = (Test-BoundedSuccess $r); Total = $total; Failed = $failed
    }
}

function Get-PwFailures {
    param($Suite, [string]$Prefix)
    $acc = @()
    $title = if ($Suite.title -and $Suite.title -notlike '*.pw.ts') { "$Prefix$($Suite.title) " } else { $Prefix }
    foreach ($spec in @($Suite.specs)) {
        if (-not $spec) { continue }
        foreach ($t in @($spec.tests)) {
            if ($t.status -ne 'expected') { $acc += "[$($t.projectName)] $title$($spec.title)" }
        }
    }
    foreach ($child in @($Suite.suites)) { if ($child) { $acc += Get-PwFailures -Suite $child -Prefix $title } }
    return $acc
}

function Invoke-Playwright {
    param([string[]]$Projects)
    $out = Join-Path $Scratch ('pw-' + [guid]::NewGuid().ToString('N') + '.json')
    $pwArgs = @($PwCli, 'test', 'browser/entities.pw.ts', '--reporter=json', '--workers=3')
    foreach ($p in $Projects) { $pwArgs += "--project=$p" }
    $r = Invoke-BoundedProcess -FilePath 'node' -WorkingDirectory $App -TimeoutSeconds 900 `
        -Environment @{ PLAYWRIGHT_JSON_OUTPUT_NAME = $out } -ArgumentList $pwArgs
    $failed = @(); $total = 0
    if (Test-Path -LiteralPath $out) {
        $j = Get-Content -LiteralPath $out -Raw -Encoding UTF8 | ConvertFrom-Json
        $total = [int]$j.stats.expected + [int]$j.stats.unexpected + [int]$j.stats.flaky + [int]$j.stats.skipped
        foreach ($s in $j.suites) { $failed += Get-PwFailures -Suite $s -Prefix '' }
        Remove-Item -LiteralPath $out -Force
    }
    return [pscustomobject]@{
        Known = ($r.Known -and -not $r.TimedOut); ExitCode = $r.ExitCode; Ok = (Test-BoundedSuccess $r); Total = $total; Failed = $failed
    }
}

function Invoke-Runner {
    param([hashtable]$M)
    if ($M.Runner -eq 'playwright') {
        $projects = if ($M.ContainsKey('Projects')) { $M.Projects } else { @('chromium-desktop') }
        return Invoke-Playwright -Projects $projects
    }
    return Invoke-Vitest
}

# ── the mutation matrix ────────────────────────────────────────────────────────────────────────────────────────

$Q   = 'apps/web-dashboard/src/components/entities/MergeReviewQueue.tsx'
$Dlg = 'apps/web-dashboard/src/components/entities/ProposalDecisionDialog.tsx'
$Reg = 'apps/web-dashboard/src/components/entities/EntityRegistry.tsx'
$Drw = 'apps/web-dashboard/src/components/entities/EntityDetailDrawer.tsx'
$Hk  = 'apps/web-dashboard/src/hooks/useEntities.ts'
$Cli = 'apps/web-dashboard/src/services/entitiesApi.ts'
$Typ = 'apps/web-dashboard/src/types/entity.ts'
$Pg  = 'apps/web-dashboard/src/pages/EntitiesPage.tsx'
$Sb  = 'apps/web-dashboard/src/layouts/Sidebar.tsx'
$Gs  = 'apps/web-dashboard/src/hooks/useGlobalSearch.ts'
$Hns = 'apps/web-dashboard/browser/harness.ts'
$Actionable = 'const actionable = canManage && p.status === ''pending'';'
$Blur = '(document.activeElement as HTMLElement | null)?.blur();'

$Mutations = @(
    @{ Name = 'Entities nav visible to an unauthorized role'; File = $Sb; Edits = @(,@('(!item.entityRead || entityPermissionsForRole(user?.role).canRead)', '(true)')); Runner = 'vitest'; Target = 'S13-7 Entities navigation manager does not see Entities in the sidebar' }
    @{ Name = 'Entities global-search shortcut offered to an unauthorized role'; File = $Gs; Edits = @(,@('(item.path !== ROUTES.ENTITIES || canReadEntities)', '(true)')); Runner = 'vitest'; Target = 'global search offers the Entities shortcut to manager: false' }
    @{ Name = 'unauthorized role gets the functional page'; File = $Pg; Edits = @(,@('  if (!canRead) {', '  if (false) {')); Runner = 'vitest'; Target = 'S13-7 roles manager gets no functional entity surface and no request' }
    @{ Name = 'analyst receives approve button'; File = $Q; Edits = @(,@($Actionable, 'const actionable = p.status === ''pending'';')); Runner = 'vitest'; Target = 'S13-7 roles analyst reads the list and the queue, with no approve / reject controls' }
    @{ Name = 'admin approve button removed'; File = $Q; Edits = @(,@('{!p.stale && (', '{false && !p.stale && (')); Runner = 'vitest'; Target = 'S13-7 roles admin gets Approve and Reject on every pending proposal' }
    @{ Name = 'stale proposal offers Approve'; File = $Q; Edits = @(,@('{!p.stale && (', '{(')); Runner = 'vitest'; Target = 'S13-7 proposal queue a stale pending proposal offers Reject only' }
    @{ Name = 'terminal proposal receives action controls'; File = $Q; Edits = @(,@($Actionable, 'const actionable = canManage;')); Runner = 'vitest'; Target = 'S13-7 proposal queue approved history is read-only' }
    @{ Name = 'source/target labels swapped (alphabetical UI sort)'; File = $Q; Edits = @(,@('function ProposalCard({ proposal: p, canManage, onDecide }: ProposalCardProps) {', "function ProposalCard({ proposal: p, canManage, onDecide }: ProposalCardProps) {`n  if (p.target.name < p.source.name) p = { ...p, source: p.target, target: p.source };")); Runner = 'vitest'; Target = 'S13-7 proposal queue defaults to pending and shows direction, survivor, score with band, and origin' }
    @{ Name = 'target-survives copy removed'; File = $Dlg; Edits = @(,@('will remain the canonical entity</span> and keep its ID.', 'will be updated</span>.')); Runner = 'vitest'; Target = 'S13-7 approve states the direction and the survivor explicitly' }
    @{ Name = 'approve becomes optimistic before response'; File = $Dlg; Edits = @(,@('      if (action === ''approve'') await approveEntityProposal(proposal.id);', '      if (action === ''approve'') { onResolved(''success''); await approveEntityProposal(proposal.id); }')); Runner = 'vitest'; Target = 'S13-7 approve one request only, nothing final until the server answers, then a re-read' }
    @{ Name = 'reject becomes optimistic before response'; File = $Dlg; Edits = @(,@('      else await rejectEntityProposal(proposal.id);', '      else { onResolved(''success''); await rejectEntityProposal(proposal.id); }')); Runner = 'vitest'; Target = 'S13-7 reject one request, not optimistic, then a re-read; the entity list is not touched' }
    @{ Name = 'double-click sends two POSTs (in-flight guard + busy state removed)'; File = $Dlg; Edits = @(@('    if (!open || !proposal || !action || inFlight.current) return;', '    if (!open || !proposal || !action) return;'), @('onClick={() => { void confirm(); }}', 'onClick={() => { void confirm(); }} {...{ disabledFocusable: false }}')); Runner = 'vitest'; Target = 'S13-7 approve one request only, nothing final until the server answers, then a re-read' }
    @{ Name = 'approve sends a request body'; File = $Cli; Edits = @(,@('/approve`, { method: ''POST'' }),', '/approve`, { method: ''POST'', body: JSON.stringify({ survivor: ''target'' }) }),')); Runner = 'vitest'; Target = 'decisions approve is one bodiless POST to its route' }
    @{ Name = '409 treated as successful merge'; File = $Dlg; Edits = @(,@('        onResolved(''conflict'');', '        onResolved(''success'');')); Runner = 'vitest'; Target = 'S13-7 approve 409 refreshes, says the proposal is no longer pending, and is not a success' }
    @{ Name = '409 leaves stale actions active (no re-read)'; File = $Q; Edits = @(,@('    list.reload();', '    if (outcome !== ''conflict'') list.reload();')); Runner = 'vitest'; Target = 'S13-7 approve 409 with a still-stale client row: the re-read decides, and the stale actions are gone' }
    @{ Name = '5xx removes proposal'; File = $Dlg; Edits = @(,@('      // 5xx or no response at all: the decision is UNCONFIRMED.', "      if (err instanceof EntityApiError) { onResolved('gone'); return; }`n      // 5xx or no response at all: the decision is UNCONFIRMED.")); Runner = 'vitest'; Target = 'S13-7 approve 5xx keeps the dialog and the proposal unchanged, with no automatic retry' }
    @{ Name = 'network failure marks proposal terminal'; File = $Dlg; Edits = @(,@('      // 5xx or no response at all: the decision is UNCONFIRMED.', "      if (!(err instanceof EntityApiError)) { onResolved('success'); return; }`n      // 5xx or no response at all: the decision is UNCONFIRMED.")); Runner = 'vitest'; Target = 'S13-7 approve network keeps the dialog and the proposal unchanged, with no automatic retry' }
    @{ Name = 'proposal history hidden entirely'; File = $Q; Edits = @(@("  { value: 'approved', label: 'Approved' },`n", ''), @("  { value: 'rejected', label: 'Rejected' },`n", ''), @("  { value: 'superseded', label: 'Superseded' },`n", '')); Runner = 'vitest'; Target = 'S13-7 proposal queue approved history is read-only' }
    @{ Name = 'internal fingerprint rendered'; File = $Q; Edits = @(,@('          <span data-testid="proposal-origin">{originLabel(p.origin)}</span>', '          <span data-testid="proposal-origin">{originLabel(p.origin)}</span><span>{(p as unknown as Record<string, string>)[''evidence'' + ''_fingerprint'']}</span>')); Runner = 'vitest'; Target = 'S13-7 proposal queue defaults to pending and shows direction, survivor, score with band, and origin' }
    @{ Name = 'subject_alias_id added to public UI type'; File = $Typ; Edits = @(,@('  stale: boolean;', "  stale: boolean;`n  subject_alias_id: string;")); Runner = 'vitest'; Target = 'S13-7 entity frontend contract guard the public types carry exactly the S13-6 fields' }
    @{ Name = 'subject_evidence_digest rendered'; File = $Drw; Edits = @(,@('<TableCell>{linkMethodLabel(a.link_method)}</TableCell>', '<TableCell>{linkMethodLabel(a.link_method)}{(a as unknown as Record<string, string>)[''subject_evidence'' + ''_digest'']}</TableCell>')); Runner = 'vitest'; Target = 'S13-7 entity detail opens from the row, renders aliases and never an internal field' }
    @{ Name = 'entity cursor decoded / trusted'; File = $Hk; Edits = @(,@('    fetchRef.current(cursor)', '    fetchRef.current(atob(cursor))')); Runner = 'vitest'; Target = 'S13-7 entity list Load more sends the opaque cursor verbatim, appends without duplicates and shows no total' }
    @{ Name = 'page count shown as total'; File = $Reg; Edits = @(,@('${list.items.length} loaded · more entities are available', '${list.items.length} entities')); Runner = 'vitest'; Target = 'S13-7 entity list Load more sends the opaque cursor verbatim, appends without duplicates and shows no total' }
    @{ Name = 'filter change keeps stale cursor pages'; File = $Hk; Edits = @(@('    setItems([]);', ''), @('        setItems(page.items);', '        setItems(prev => [...prev, ...page.items]);')); Runner = 'vitest'; Target = 'S13-7 entity list a filter change discards loaded pages and the old cursor' }
    @{ Name = 'detail drawer close loses focus'; File = $Reg; Edits = @(,@('      if (target && target.isConnected) target.focus();', "      if (target && target.isConnected) $Blur")); Runner = 'playwright'; Target = 'entity list → detail (mouse) → aliases → close returns focus to the row' }
    @{ Name = 'confirmation cancel loses focus'; File = $Q; Edits = @(,@('      if (target && target.isConnected) target.focus();', "      if (target && target.isConnected) $Blur")); Runner = 'playwright'; Target = 'approve dialog: explicit direction, safe initial focus, focus trap, Escape and Cancel return focus, no request' }
    @{ Name = 'tablet hides proposal actions'; File = $Q; Edits = @(,@('  actions: { display: ''flex'', flexWrap: ''wrap'', gap: ''8px'', justifyContent: ''flex-end'' },', '  actions: { display: ''flex'', flexWrap: ''wrap'', gap: ''8px'', justifyContent: ''flex-end'', [`@media (max-width: ${STACK_BELOW})`]: { display: ''none'' } },')); Runner = 'playwright'; Projects = @('chromium-tablet'); Target = '[chromium-tablet] layout: comparison is side-by-side on desktop and stacked on tablet; actions and rows stay reachable' }
    @{ Name = 'browser mock allows unexpected network (silently answered)'; File = $Hns; Edits = @(,@(('    this.unexpected.push(`${request.method()} ${origin}${url.pathname}`);' + "`n" + '    await route.abort(''blockedbyclient'');'), '    await route.fulfill({ status: 200, body: '''' });')); Runner = 'playwright'; Target = 'harness: an unregistered request (an invented graph route, an outside host) is refused and recorded' }
    @{ Name = 'graph UI added'; File = 'apps/web-dashboard/src/components/entities/DependencyGraph.tsx'; Create = "export function DependencyGraph() { return null; }`n"; Runner = 'vitest'; Target = 'S13-7 entity frontend contract guard no graph UI: no DependencyGraph, no graph library, no graph component' }
    @{ Name = 'backend/API production changed'; File = 'services/orqentra-api/src/OrqentraApi/Controllers/EntitiesController.cs'; Edits = @(,@('Re-read it before deciding.";', 'Re-read it before deciding!";')); Runner = 'vitest'; Target = 'S13-7 entity frontend contract guard the S13-6 backend contract the UI consumes is unchanged' }
    @{ Name = 'V044 modified'; File = 'migrations/postgresql/V044__entity_registry_authority.sql'; Edits = @(,@("SET LOCAL lock_timeout = '5s';", "SET LOCAL lock_timeout = '6s';")); Runner = 'vitest'; Target = 'S13-7 entity frontend contract guard V043 and V044 are frozen and V045 does not exist' }
    @{ Name = 'V045 created'; File = 'migrations/postgresql/V045__mutation_probe.sql'; Create = "-- mutation probe`n"; Runner = 'vitest'; Target = 'S13-7 entity frontend contract guard V043 and V044 are frozen and V045 does not exist' }
)

function Apply-Mutation {
    param([hashtable]$M, [string]$Text)
    foreach ($e in $M.Edits) {
        $n = ([regex]::Matches($Text, [regex]::Escape($e[0]))).Count
        if ($n -ne 1) { throw "find text occurs $n times in $($M.File): $($e[0])" }
        $Text = $Text.Replace($e[0], $e[1])
    }
    return $Text
}

# -DryRun: every find text applies exactly once; every created file does not yet exist.
if ($DryRun) {
    foreach ($m in $Mutations) {
        $path = Join-Path $RepoRoot $m.File
        if ($m.ContainsKey('Create')) { Check "creatable: $($m.Name)" (-not (Test-Path -LiteralPath $path)); continue }
        try { [void](Apply-Mutation -M $m -Text ([IO.File]::ReadAllText($path))); Check "applies once: $($m.Name)" $true }
        catch { Check "applies once: $($m.Name)" $false $_.Exception.Message }
    }
    Write-Host "$($Mutations.Count) mutations; $($script:Failures) of $($script:Checks) dry-run checks failed"
    exit ([int]($script:Failures -gt 0))
}

# ── run ────────────────────────────────────────────────────────────────────────────────────────────────────────

Write-Host '=== 0. Pre-flight (frontend only; nothing live) ===' -ForegroundColor Cyan
$mig = Join-Path $RepoRoot 'migrations/postgresql'
Check 'V043 frozen' ((Sha256File (Join-Path $mig 'V043__scheduler_enumeration_policy.sql')) -eq $V043Sha)
Check 'V044 frozen' ((Sha256File (Join-Path $mig 'V044__entity_registry_authority.sql')) -eq $V044Sha)
Check 'V045 absent' (-not (Get-ChildItem -LiteralPath $mig -Filter 'V045*'))

$controlsBefore = $null
if (-not $SkipControls) {
    Write-Host '=== 1. Controls BEFORE ===' -ForegroundColor Cyan
    $cv = Invoke-Vitest
    Check "control vitest ($($cv.Total) tests)" ($cv.Ok -and $cv.Total -gt 0 -and $cv.Failed.Count -eq 0) ($cv.Failed -join '; ')
    $cp = Invoke-Playwright -Projects @('chromium-desktop', 'chromium-tablet')
    Check "control playwright ($($cp.Total) tests)" ($cp.Ok -and $cp.Total -gt 0 -and $cp.Failed.Count -eq 0) ($cp.Failed -join '; ')
    $controlsBefore = "$($cv.Total) vitest + $($cp.Total) playwright"
}

Write-Host '=== 2. Mutation matrix (a catch = known non-zero exit AND the named target test failed) ===' -ForegroundColor Cyan
$results = @()
foreach ($m in $Mutations) {
    if ($MutationFilter -and $m.Name -notlike "*$MutationFilter*") { continue }
    $path = Join-Path $RepoRoot $m.File
    $created = $m.ContainsKey('Create')
    $original = $null; $originalSha = $null
    try {
        if ($created) {
            if (Test-Path -LiteralPath $path) { throw "refusing: $($m.File) already exists" }
            [IO.File]::WriteAllText($path, $m.Create, (New-Object Text.UTF8Encoding($false)))
        }
        else {
            $original = [IO.File]::ReadAllBytes($path)
            $originalSha = Sha256File $path
            $mutated = Apply-Mutation -M $m -Text ([Text.Encoding]::UTF8.GetString($original))
            [IO.File]::WriteAllText($path, $mutated, (New-Object Text.UTF8Encoding($false)))
        }
        $r = Invoke-Runner -M $m
        # Literal containment: -like would read '[chromium-tablet]' as a wildcard character class.
        $targetFailed = @($r.Failed | Where-Object { ([string]$_).Contains($m.Target) }).Count -gt 0
        $caught = $r.Known -and $r.ExitCode -ne 0 -and $targetFailed
        $results += [pscustomobject]@{ Mutation = $m.Name; Target = $m.Target; Caught = $caught; Exit = $r.ExitCode; Known = $r.Known; FailedCount = $r.Failed.Count }
        $shown = if ($caught) { $r.Failed | Select-Object -First 4 } else { $r.Failed }
        Check "CAUGHT: $($m.Name)" $caught ("exit=$($r.ExitCode) known=$($r.Known) failed($($r.Failed.Count))=[" + ($shown -join ' | ') + ']')
    }
    catch {
        Check "APPLIED: $($m.Name)" $false $_.Exception.Message
    }
    finally {
        if ($created) {
            if (Test-Path -LiteralPath $path) { Remove-Item -LiteralPath $path -Force }
            Check "restored (removed): $($m.File)" (-not (Test-Path -LiteralPath $path))
        }
        elseif ($null -ne $original) {
            [IO.File]::WriteAllBytes($path, $original)
            Check "restored byte-identical: $($m.File)" ((Sha256File $path) -eq $originalSha)
        }
    }
}

if (-not $SkipControls) {
    Write-Host '=== 3. Controls AFTER ===' -ForegroundColor Cyan
    $cv = Invoke-Vitest
    Check "control vitest after ($($cv.Total) tests)" ($cv.Ok -and $cv.Total -gt 0 -and $cv.Failed.Count -eq 0) ($cv.Failed -join '; ')
    $cp = Invoke-Playwright -Projects @('chromium-desktop', 'chromium-tablet')
    Check "control playwright after ($($cp.Total) tests)" ($cp.Ok -and $cp.Total -gt 0 -and $cp.Failed.Count -eq 0) ($cp.Failed -join '; ')
    Write-Host "controls before: $controlsBefore; after: $($cv.Total) vitest + $($cp.Total) playwright"
}

Check 'V044 still frozen' ((Sha256File (Join-Path $mig 'V044__entity_registry_authority.sql')) -eq $V044Sha)
Check 'V045 still absent' (-not (Get-ChildItem -LiteralPath $mig -Filter 'V045*'))
Remove-Item -LiteralPath $Scratch -Recurse -Force -ErrorAction SilentlyContinue

$caughtN = @($results | Where-Object Caught).Count
Write-Host ''
$results | Format-Table -AutoSize Mutation, Caught, Exit, Known, FailedCount | Out-String -Width 250 | Write-Host
Write-Host "MUTATIONS: $caughtN / $($results.Count) caught directly; CHECKS: $($script:Checks - $script:Failures) / $($script:Checks) passed"
exit ([int]($script:Failures -gt 0))
