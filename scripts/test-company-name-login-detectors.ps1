<#
.SYNOPSIS
    Adversarial detectors for company-name login (PRE-D6).

.DESCRIPTION
    Six detectors that try to FALSIFY the security claims this phase makes. Each one names a
    specific way the change could be quietly undone by a later edit, and fails if it finds it.

    Every detector first asserts that the file it inspects exists and contains the anchor it
    expects. A detector that silently inspects nothing is worse than no detector at all: it
    reports PASS forever while the thing it guards rots, so a missing anchor is a FAILURE here,
    not a skip.

    Read-only. Touches no database, no Vault, no running service, and no credential.

.NOTES
    Detectors:
      A  the login UX no longer collects a tenant UUID
      B  the client does not normalize the company name
      C  no unauthenticated company-name lookup exists
      D  the login rate-limit bucket is not namespaced by tenant
      E  every production writer of organizations.name is admin-gated
      F  one normalizer per language, and the SQL pre-filter collapses before it trims
#>

param(
    [switch]$Quiet
)

$ErrorActionPreference = 'Stop'
$RepoRoot = Split-Path -Parent $PSScriptRoot

$script:Failures = 0
$script:Checks = 0

function Read-RepoFile {
    param([string]$RelativePath)

    $full = Join-Path $RepoRoot $RelativePath
    if (-not (Test-Path -LiteralPath $full)) {
        throw "Detector anchor missing: $RelativePath does not exist. The detector cannot prove anything about a file that is not there."
    }
    return (Get-Content -LiteralPath $full -Raw)
}

function Assert-Anchor {
    param([string]$Content, [string]$Pattern, [string]$Because)

    if ($Content -notmatch $Pattern) {
        throw "Detector anchor missing: expected to find /$Pattern/ ($Because). Without it this detector would inspect nothing and pass vacuously."
    }
}

function Search-RepoTree {
    param([string]$Root, [string]$Pattern, [switch]$SimpleMatch)

    $full = Join-Path $RepoRoot $Root
    if (-not (Test-Path -LiteralPath $full)) {
        throw "Detector anchor missing: $Root does not exist."
    }

    # Select-String has no -Recurse in Windows PowerShell 5.1; the tree walk is Get-ChildItem's job.
    $files = Get-ChildItem -LiteralPath $full -Recurse -File -ErrorAction SilentlyContinue
    if (-not $files) {
        throw "Detector anchor missing: $Root contains no files to search."
    }

    if ($SimpleMatch) {
        return @($files | Select-String -Pattern $Pattern -SimpleMatch -ErrorAction SilentlyContinue)
    }
    return @($files | Select-String -Pattern $Pattern -ErrorAction SilentlyContinue)
}

function Test-Detector {
    param(
        [string]$Id,
        [string]$Claim,
        [scriptblock]$Body
    )

    $script:Checks++
    try {
        & $Body
        if (-not $Quiet) { Write-Host ("  [PASS] {0}  {1}" -f $Id, $Claim) -ForegroundColor Green }
    }
    catch {
        $script:Failures++
        Write-Host ("  [FAIL] {0}  {1}" -f $Id, $Claim) -ForegroundColor Red
        Write-Host ("         {0}" -f $_.Exception.Message) -ForegroundColor Red
    }
}

Write-Host ''
Write-Host 'Company-name login: adversarial detectors' -ForegroundColor Cyan
Write-Host '========================================='

# ── A ────────────────────────────────────────────────────────────────────────────────────────
Test-Detector 'A' 'the login UX no longer collects a tenant UUID' {
    $login = Read-RepoFile 'apps/web-dashboard/src/pages/LoginPage.tsx'
    Assert-Anchor $login 'companyName' 'the sign-in form must bind a company name'

    if ($login -match 'organizationId') {
        throw 'LoginPage.tsx still references organizationId.'
    }
    # The old field enforced a UUID shape. If that regex survives anywhere on this page it will
    # reject real company names before a request is ever made.
    if ($login -match '\[0-9a-f\]\{8\}-') {
        throw 'LoginPage.tsx still contains a UUID-shaped validation pattern.'
    }

    $api = Read-RepoFile 'apps/web-dashboard/src/auth/authApi.ts'
    Assert-Anchor $api 'LoginCredentials' 'the credential type must exist'
    if ($api -match 'organizationId\s*:') {
        throw 'authApi.ts LoginCredentials still carries organizationId.'
    }
}

# ── B ────────────────────────────────────────────────────────────────────────────────────────
Test-Detector 'B' 'the client does not normalize the company name' {
    $login = Read-RepoFile 'apps/web-dashboard/src/pages/LoginPage.tsx'
    Assert-Anchor $login 'companyName\.trim\(\)' 'the submit path must send the trimmed company name'

    # Trimming the outer whitespace is a typo fix. Case folding, NFKC or inner-run collapsing in
    # the browser would be a FOURTH implementation of a rule that has to agree across TypeScript,
    # C# and SQL, running in the one place nothing can enforce it.
    foreach ($banned in @('companyName.toLowerCase', 'companyName.normalize', 'companyName.replace')) {
        if ($login.Contains($banned)) {
            throw "LoginPage.tsx normalizes the company name client-side: $banned"
        }
    }
}

# ── C ────────────────────────────────────────────────────────────────────────────────────────
Test-Detector 'C' 'no unauthenticated company-name lookup exists' {
    # An endpoint that answers "does this company exist?" to an anonymous caller turns the login
    # form into a customer directory. Nothing may introduce one.
    $patterns = @(
        'organizations/search',
        'organizations/lookup',
        'organizations/by-name',
        'companies/search',
        'company-name/suggest',
        'organization-autocomplete'
    )

    $searchRoots = @('services/orqentra-iam/src', 'services/orqentra-api/src', 'apps/web-dashboard/src')
    foreach ($root in $searchRoots) {

        foreach ($p in $patterns) {
            $hits = Search-RepoTree -Root $root -Pattern $p -SimpleMatch
            if ($hits.Count -gt 0) {
                throw ("Found a company-name lookup surface: {0} in {1}" -f $p, ($hits[0].Path))
            }
        }
    }

    # The frontend must not offer a suggestion list behind the field either.
    $login = Read-RepoFile 'apps/web-dashboard/src/pages/LoginPage.tsx'
    if ($login -match '<datalist') {
        throw 'LoginPage.tsx renders a datalist behind the company-name field.'
    }
}

# ── D ────────────────────────────────────────────────────────────────────────────────────────
Test-Detector 'D' 'the login rate-limit bucket is not namespaced by tenant' {
    $rl = Read-RepoFile 'services/orqentra-iam/src/redis/rate-limit.service.ts'
    Assert-Anchor $rl 'loginAccountIdentity' 'the login bucket identity helper must exist'

    # The bucket is charged BEFORE the company name is resolved, so no tenant is known yet. Keying
    # it by tenant would also hand an attacker a fresh budget for every name they cared to type.
    if ($rl -match 'loginAccountIdentity[\s\S]{0,400}organizationId') {
        throw 'loginAccountIdentity appears to incorporate an organization id.'
    }

    $auth = Read-RepoFile 'services/orqentra-iam/src/auth/auth.service.ts'
    Assert-Anchor $auth 'RateLimitService\.loginAccountIdentity' 'login must charge the account bucket through the login-specific helper'

    # The pre-change helper namespaced the bucket by organization. If login still reaches for it,
    # the budget is per (tenant, account) again and the property above is lost.
    if ($auth -match 'enforceAll[\s\S]{0,600}RateLimitService\.accountIdentity\(') {
        throw 'login still uses the tenant-namespaced accountIdentity for its rate-limit bucket.'
    }
}

# ── E ────────────────────────────────────────────────────────────────────────────────────────
Test-Detector 'E' 'every production writer of organizations.name is admin-gated' {
    $controller = Read-RepoFile 'services/orqentra-api/src/OrqentraApi/Controllers/OrganizationsController.cs'
    Assert-Anchor $controller 'HttpPatch\("me"\)' 'the rename route must exist'

    # The rename is a cross-tenant weapon once login resolves by name: renaming your organization
    # to another company's name makes that name ambiguous, and ambiguity fails login closed for
    # the OTHER tenant. Class-level [Authorize] alone would let an employee do it.
    if ($controller -notmatch 'Authorize\(Policy = OrganizationAuthorization\.AdminPolicyName\)[\s\S]{0,200}HttpPatch\("me"\)') {
        throw 'PATCH /v1/organizations/me is not gated by the organization-admin policy.'
    }

    $repo = Read-RepoFile 'services/orqentra-api/src/OrqentraApi/Organizations/PostgresOrganizationRepository.cs'
    Assert-Anchor $repo 'UPDATE organizations' 'the rename writer must exist'
    Assert-Anchor $repo 'pg_advisory_xact_lock' 'the rename must serialize on the name key'
    Assert-Anchor $repo 'OrganizationAuditWriter\.WriteUpdatedAsync' 'the rename must be audited'

    # A second UPDATE of organizations.name anywhere in production source would bypass all of it.
    $srcRoots = @('services/orqentra-api/src', 'services/orqentra-iam/src')
    foreach ($root in $srcRoots) {
        $hits = Search-RepoTree -Root $root -Pattern 'UPDATE\s+organizations'
        foreach ($hit in $hits) {
            if ($hit.Path -notlike '*PostgresOrganizationRepository.cs') {
                throw ("A second production writer of organizations exists: {0}:{1}" -f $hit.Path, $hit.LineNumber)
            }
        }
    }
}

# ── F ────────────────────────────────────────────────────────────────────────────────────────
Test-Detector 'F' 'one normalizer per language, and the SQL pre-filter collapses before it trims' {
    $ts = Read-RepoFile 'services/orqentra-iam/src/common/company-name.ts'
    Assert-Anchor $ts 'export function normalizeCompanyName' 'the TypeScript normalizer must exist'

    $cs = Read-RepoFile 'services/orqentra-api/src/OrqentraApi/Organizations/CompanyName.cs'
    Assert-Anchor $cs 'public static string Normalize' 'the C# normalizer must exist'

    # btrim() with no character argument strips spaces and nothing else. Trimming BEFORE the
    # collapse leaves a leading tab for the collapse to turn into a leading space, and that space
    # never comes off - so that organization's stored key would differ from the typed one forever.
    if ($ts -notmatch 'btrim\(regexp_replace\(') {
        throw 'companyNameSqlNormalized trims before it collapses whitespace.'
    }

    # Both runtimes must pin the two case-mapping divergences explicitly. Without these the Greek
    # final sigma makes IAM and the API disagree about whether two names are the same company,
    # in the direction that ALLOWS the colliding rename.
    if ($ts -notmatch 'u03c2' -or $ts -notmatch 'u0130') {
        throw 'The TypeScript normalizer no longer folds the final sigma and dotted capital I.'
    }
    if ($cs -notmatch '0x03C2' -or $cs -notmatch '0x0130') {
        throw 'The C# normalizer no longer folds the final sigma and dotted capital I.'
    }

    # A second definition in either language would be a rule that can drift.
    $tsHits = Search-RepoTree -Root 'services/orqentra-iam/src' -Pattern 'export function normalizeCompanyName'
    if ($tsHits.Count -ne 1) {
        throw ("Expected exactly one TypeScript normalizer definition, found {0}." -f $tsHits.Count)
    }
    $csHits = Search-RepoTree -Root 'services/orqentra-api/src' -Pattern 'public static string Normalize\(string value\)'
    if ($csHits.Count -ne 1) {
        throw ("Expected exactly one C# normalizer definition, found {0}." -f $csHits.Count)
    }

    # The audit record must carry field KEYS, never the name itself.
    $audit = Read-RepoFile 'services/orqentra-api/src/OrqentraApi/Organizations/OrganizationAudit.cs'
    Assert-Anchor $audit 'changed_fields' 'the audit payload must record which fields changed'
    if ($audit -match 'previousName|newName|name = name|company_name =') {
        throw 'The organization audit payload appears to carry the company name value.'
    }
}

Write-Host ''
if ($script:Failures -eq 0) {
    Write-Host ("All {0} detectors passed." -f $script:Checks) -ForegroundColor Green
    exit 0
}

Write-Host ("{0} of {1} detectors FAILED." -f $script:Failures, $script:Checks) -ForegroundColor Red
exit 1
