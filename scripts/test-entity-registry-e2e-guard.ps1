<#
.SYNOPSIS
    Build Order Step 13, S13-8 - STATIC cross-slice guard: the disposable E2E verified the Step 13 contracts WITHOUT
    changing them.

.DESCRIPTION
    Read-only. Starts nothing, contacts nothing. Fails (exit 1) when any frozen contract S13-8 proves has moved:

      * V043 / V044 frozen bytes, V044 the highest migration, no V045;
      * S13-1: the carrier names and the eligible-model catalog (C# descriptor + the resolver's reader), and the file pins;
      * S13-3: MATCHING_POLICY_VERSION 1, auto-link > 0.92, proposal >= 0.75, the pinned scorer / normalizer files;
      * S13-4: activation is OFF by default (exact `true` only, never in the tracked compose), cache survivor validation;
      * S13-5: the reviewed overlay digest equals the runtime tool's constant, the role is a literal, the tools are pinned;
      * S13-6: exactly the five entity routes and the pinned controller / DTO / repository / policy files;
      * S13-7: the pinned client / types, no DependencyGraph or graph library in the dashboard source;
      * PRODUCTION SOURCE UNCHANGED: no tracked production file differs from HEAD and no untracked production file exists
        (test, harness, fixture and documentation paths are the only places S13-8 may write).

    Pins are SHA-256 over the file with CRLF normalized to LF (the repository stores LF). A deliberate later change to a
    pinned contract updates its pin in the same reviewed change.
#>
[CmdletBinding()]
param()

$ErrorActionPreference = 'Continue'
$RepoRoot = Split-Path -Parent $PSScriptRoot
$script:Failures = 0; $script:Checks = 0
function Check {
    param([string]$Name, [bool]$Ok, [string]$Detail)
    $script:Checks++
    if ($Ok) { Write-Host "  PASS  $Name" -ForegroundColor Green }
    else { $script:Failures++; Write-Host "  FAIL  $Name  $Detail" -ForegroundColor Red }
}
function Path-Of { param([string]$Rel) Join-Path $RepoRoot ($Rel -replace '/', '\') }
function Text-Of { param([string]$Rel) ([IO.File]::ReadAllText((Path-Of $Rel))) -replace "`r`n", "`n" }
function LfSha {
    param([string]$Rel)
    $bytes = [Text.Encoding]::UTF8.GetBytes((Text-Of $Rel))
    $sha = [Security.Cryptography.SHA256]::Create()
    try { return (($sha.ComputeHash($bytes) | ForEach-Object { $_.ToString('x2') }) -join '') } finally { $sha.Dispose() }
}
function RawSha { param([string]$Rel) (Get-FileHash -LiteralPath (Path-Of $Rel) -Algorithm SHA256).Hash.ToLowerInvariant() }

$Pins = [ordered]@{
    # S13-1
    'services/orqentra-api/src/OrqentraApi/Connectors/Odoo/Adapters/OdooEntitySubject.cs'      = '655921fd881d8bca2ecb6dfbe5366a0d4745ab29b164c986b96709fac3f6aa08'
    'services/orqentra-api/src/OrqentraApi/Connectors/Odoo/Adapters/IOdooModelSyncAdapter.cs'  = '7de26ed29670e794c28937c9facfc7b4f22720a5358c778f72db77b012cb72f6'
    'services/orqentra-api/src/OrqentraApi/Connectors/Odoo/Adapters/OdooModelAdapters.cs'      = '0f4e04a8284bf682d03d5819c894a966adb347768c77f877203b368c58323640'
    'services/orqentra-resolve/src/entity-registry/subject-carrier.ts'                          = '4460a54313936a5a4c36d3d98d38d883fcaf8b9816710c99426a41374515e303'
    # S13-3
    'services/orqentra-resolve/src/entity-registry/matching-policy.ts'                          = '4eb571f506dfd38df2edf52a18cc8c3b5fbac66a1438a0ed0a6367d9201f4795'
    'services/orqentra-resolve/src/entity-registry/jaro-winkler.ts'                             = '2ed1b99e649ed27a33415772e7766a5d36245156c9ceb6a2aea7151f84bacbc2'
    'services/orqentra-resolve/src/entity-registry/name-key.ts'                                 = '754c3a45b2fa1ec83b4649bfab4dd3a7d686ea5707d01d5817a6a4a4e04aaee1'
    'services/orqentra-resolve/src/entity-registry/pg-entity-registry.ts'                       = '1d08fc52a1c9705774357d45076fba4b9b7d3a2a11c81828fc087253217e3b5e'
    'services/orqentra-resolve/src/entity-registry/entity-cache.ts'                             = '46daae4a696482f2d4c2e0ca28b32361d70753206ba691d2631bf0bcefe47d4b'
    # S13-4
    'services/orqentra-resolve/src/entity-mount/persistent-entity-resolver.ts'                  = '12509af60eae7ce298589b193b9c5a4359ef48d016bcd908d3ad429ed26bad8a'
    'services/orqentra-resolve/src/config/resolve-env.ts'                                       = '46ab33e19681017b7277647e8149591e2779e38f1fc8aa717d58e7cb0a44f0b6'
    'services/orqentra-resolve/src/resolution/resolution.service.ts'                            = '4f41adfce4b2b42160cb0868aa948ed690b24e47727c692f579ba07ddd3d6e72'
    'services/orqentra-resolve/src/bootstrap.ts'                                                = 'e1aa3ba8d7c8c44be9e30ad9b36dcc55adf2a1358838d5e5d19690c4bee01c27'
    # S13-5
    'scripts/resolve-db-credential.ps1'                                                         = '192aa60b0316845073427cd26cf41ca677d31678ef0674929dadda51e2a6c906'
    'scripts/resolve-runtime.ps1'                                                               = 'b5a77ec145911643540b56c41c5feba1ae11092b8518af1e9d9f0c7fd7f6cd3b'
    'infra/docker/docker-compose.resolve-db.yml'                                                = '649ea56a9441118adf5aba71de6031ce46f415b6e5136698ecf4247120af2389'
    'infra/docker/docker-compose.yml'                                                           = 'bc1af03c4db6d520171d339aaccff141034a7cabcaa4645707c3b2e826789fdb'
    'infra/docker/postgres/operator/orqentra_resolve_bootstrap.sql'                             = '7a6e44a9c9d720f1d9141416dd9d6bf5e7e38895f2b041419ddd8bc9ea51fb72'
    'infra/docker/postgres/operator/orqentra_resolve_grants.sql'                                = 'a766a2241136c65e74e5d3dfef36956b74525884783ac75b7a33fd00fd9fce1e'
    'infra/docker/postgres/operator/orqentra_api_grants.sql'                                    = 'b477a2e514f4844957f6ed604451e1b54779bf3058361739dd703d2a2ae58811'
    # S13-6
    'services/orqentra-api/src/OrqentraApi/Controllers/EntitiesController.cs'                   = 'fc77b6e83534e33e8d18d4834f34f4b228d5ccbdbd39aa765b170d2414fb016b'
    'services/orqentra-api/src/OrqentraApi/Entities/Dto/EntityResponses.cs'                     = '33b72671d3d3c57c37dbe07ab1a989e619909c850f5fc43793c6b7791f0224d9'
    'services/orqentra-api/src/OrqentraApi/Entities/PostgresEntityRegistryRepository.cs'       = 'bbeebfd23d3c8555986c2cd23e01029ce5bf83348cd16b5b62499b7d51fb1d48'
    'services/orqentra-api/src/OrqentraApi/Auth/EntityAuthorizationPolicies.cs'                 = 'a2a14a13d4c6c8a9b926dc7b3118a0c443463e665417310850026cc9b8221f7e'
    # S13-1 cutover rehearsal input (ingest idempotency key)
    'services/orqentra-ingest/src/common/idempotency.util.ts'                                   = '7775b2f645ce3147c1dd977143f7e2e10890788c4db6dda9ffa5e9f385f832bc'
    # S13-7
    'apps/web-dashboard/src/services/entitiesApi.ts'                                            = '3fb2230e63513ffd0eee3d8e48a22804668acdcc02756539996eff1657edd074'
    'apps/web-dashboard/src/types/entity.ts'                                                    = 'c1cae3cbdd5dbed0a50722d4126a278dea3c3387a388ddd57483c0fe1158de5f'
}

Write-Host '=== S13-8 static cross-slice guard ===' -ForegroundColor Cyan

# -- migrations ---------------------------------------------------------------------------------------------------------
$mig = Path-Of 'migrations/postgresql'
Check 'V043 frozen bytes' ((RawSha 'migrations/postgresql/V043__scheduler_enumeration_policy.sql') -eq 'bbd644872fc3b685ddcda3344a7384ce98464ab0bd48f6ab083eede5b2fa266d')
Check 'V044 frozen bytes' ((RawSha 'migrations/postgresql/V044__entity_registry_authority.sql') -eq 'e85b76e630b0e25f7d98ddca61faaf5c8c3f75085a2ba92e33cc9c0865ec167c')
$versions = @(Get-ChildItem -LiteralPath $mig -File | Where-Object { $_.Name -match '^V(\d+)__' } | ForEach-Object { [int]($_.Name -replace '^V(\d+)__.*$', '$1') })
Check 'V044 is the highest migration; no V045' (($versions | Measure-Object -Maximum).Maximum -eq 44 -and -not (Get-ChildItem -LiteralPath $mig -Filter 'V045*'))

# -- file pins ----------------------------------------------------------------------------------------------------------
foreach ($rel in $Pins.Keys) {
    $actual = if (Test-Path -LiteralPath (Path-Of $rel)) { LfSha $rel } else { 'missing' }
    Check "pinned: $rel" ($actual -eq $Pins[$rel]) "sha=$actual"
}

# -- semantic contract checks (clear failures even if a pin is updated carelessly) ---------------------------------------
$subj = Text-Of 'services/orqentra-api/src/OrqentraApi/Connectors/Odoo/Adapters/OdooEntitySubject.cs'
Check 'S13-1: C# carrier names' ($subj.Contains('EntityTypeCarrier = "_source_entity_type"') -and $subj.Contains('EntityNameCarrier = "_source_entity_name"'))
$carrier = Text-Of 'services/orqentra-resolve/src/entity-registry/subject-carrier.ts'
Check 'S13-1: the resolver reads the same carrier names' ($carrier.Contains("'_source_entity_type'") -and $carrier.Contains("'_source_entity_name'") -and $carrier.Contains("'_source_record_model'") -and $carrier.Contains("'_source_record_id'"))
$adapters = Text-Of 'services/orqentra-api/src/OrqentraApi/Connectors/Odoo/Adapters/OdooModelAdapters.cs'
$subjects = @([regex]::Matches($adapters, 'EntitySubject \{ get; \} = new\(EntitySubjectTypes\.(\w+), "name"\)') | ForEach-Object { $_.Groups[1].Value })
Check 'S13-1: exactly the Party and Product subjects in the Odoo catalog' ((($subjects | Sort-Object) -join ',') -eq 'Party,Product') ("found: " + ($subjects -join ','))
$policy = Text-Of 'services/orqentra-resolve/src/entity-registry/matching-policy.ts'
Check 'S13-3: MATCHING_POLICY_VERSION = 1' ($policy.Contains('export const MATCHING_POLICY_VERSION = 1;'))
Check 'S13-3: auto-link strictly above 0.92, proposal at or above 0.75' ($policy.Contains('export const AUTO_LINK_THRESHOLD = 0.92;') -and $policy.Contains('export const PROPOSAL_THRESHOLD = 0.75;') -and $policy.Contains('c.score > AUTO_LINK_THRESHOLD'))
$envTs = Text-Of 'services/orqentra-resolve/src/config/resolve-env.ts'
Check 'S13-4: the activation variable is read without a default' ($envTs.Contains('const gate = env[PERSISTENT_ACTIVATION_VARIABLE];'))
Check 'S13-4: the tracked compose never sets the activation gate' (-not (Text-Of 'infra/docker/docker-compose.yml').Contains('ENTITY_REGISTRY_PERSISTENT_ENABLED'))
Check 'S13-4: cache hits are confirmed by PostgreSQL (survivor validation present)' ((Text-Of 'services/orqentra-resolve/src/entity-mount/persistent-entity-resolver.ts').Contains("entity_cache_stale_corrected"))
$rt = Text-Of 'scripts/resolve-runtime.ps1'
Check 'S13-5: the overlay digest equals the runtime tool''s reviewed constant' ($rt.Contains("`$OverlaySha256  = '$((LfSha 'infra/docker/docker-compose.resolve-db.yml'))'"))
Check 'S13-5: the overlay names the role as a literal and sets the gate' ((Text-Of 'infra/docker/docker-compose.resolve-db.yml') -match '(?m)^\s+POSTGRES_USER: orqentra_resolve$' -and (Text-Of 'infra/docker/docker-compose.resolve-db.yml').Contains('ENTITY_REGISTRY_PERSISTENT_ENABLED: "true"'))
$ctrl = Text-Of 'services/orqentra-api/src/OrqentraApi/Controllers/EntitiesController.cs'
$routes = @([regex]::Matches($ctrl, '\[Http(Get|Post)(?:\("([^"]*)"\))?\]') | ForEach-Object { "$($_.Groups[1].Value) $($_.Groups[2].Value)" })
Check 'S13-6: exactly the five entity routes' ((($routes | Sort-Object) -join ';') -eq 'Get ;Get {entityId};Get proposals;Post proposals/{proposalId}/approve;Post proposals/{proposalId}/reject') ($routes -join ';')
$dash = @(Get-ChildItem -LiteralPath (Path-Of 'apps/web-dashboard/src') -Recurse -File -Include *.ts, *.tsx | Where-Object { $_.FullName -notmatch '__tests__' })
Check 'S13-7: no DependencyGraph / graph library in the dashboard source' (-not ($dash | Where-Object { ([IO.File]::ReadAllText($_.FullName)) -match '<DependencyGraph|from [''"](cytoscape|d3|vis-network|reactflow|@xyflow/react|sigma|graphology)' }))

# -- production source unchanged ------------------------------------------------------------------------------------------
# Production = everything tracked EXCEPT tests, harnesses, fixtures and documentation.
function Test-Production {
    param([string]$Rel)
    $p = $Rel -replace '\\', '/'
    if ($p -match '^docs/') { return $false }
    if ($p -match '/(__tests__|tests|e2e|browser)/' -or $p -match '^(services|apps|connectors)/[^/]+/(tests|e2e|browser)/') { return $false }
    if ($p -match '\.(spec|test|e2e\.spec|integration\.spec)\.(ts|tsx)$' -or $p -match '\.pw\.ts$') { return $false }
    if ($p -match '^scripts/(test-[^/]+\.ps1|test-support/)') { return $false }
    return ($p -match '^(services|apps|connectors|migrations|infra|scripts|contracts|packages)/')
}
Push-Location $RepoRoot
try {
    $changed = @(& git diff --name-only HEAD 2>$null) + @(& git ls-files --others --exclude-standard 2>$null)
} finally { Pop-Location }
$prod = @($changed | Where-Object { $_ -and (Test-Production $_) } | Sort-Object -Unique)
Check 'production source unchanged against HEAD (tracked and untracked)' ($prod.Count -eq 0) ($prod -join ', ')

Write-Host ''
if ($script:Failures -eq 0) { Write-Host "S13-8 GUARD: ALL $($script:Checks) CHECKS PASSED" -ForegroundColor Green }
else { Write-Host "S13-8 GUARD: $($script:Failures) of $($script:Checks) CHECKS FAILED" -ForegroundColor Red }
exit ([int]($script:Failures -gt 0))
