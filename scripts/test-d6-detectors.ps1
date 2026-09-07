<#
.SYNOPSIS
    Adversarial detectors for D6: the adapter-component registry and the legacy-snapshot cleanup.

.DESCRIPTION
    Eight detectors that try to FALSIFY D6's security claims. Each names a specific way the change
    could be quietly undone by a later edit, and fails if it finds it.

    Every detector first asserts the anchor it inspects still exists. A detector that silently
    inspects nothing reports PASS forever while the thing it guards rots, so a missing anchor is a
    FAILURE here, not a skip.

    Read-only. Touches no database, no Vault, no running service, and no credential.

.NOTES
    A  an unknown adapter must not fall back to Odoo
    B  registry selection must not become server-controlled
    C  adapter components must keep exact connector identity
    D  snapshot cleanup must refuse the legacy ownership states
    E  snapshot cleanup must refuse a pending secret mutation
    F  cleanup must remove ONLY the reserved snapshot key
    G  cleanup must never contact Vault
    H  cleanup must not mutate credential_ref, revisions or the verification latch
#>

param([switch]$Quiet)

$ErrorActionPreference = 'Stop'
$RepoRoot = Split-Path -Parent $PSScriptRoot

$script:Failures = 0
$script:Checks   = 0

function Read-RepoFile {
    param([string]$RelativePath)
    $full = Join-Path $RepoRoot $RelativePath
    if (-not (Test-Path -LiteralPath $full)) {
        throw "Detector anchor missing: $RelativePath does not exist."
    }
    return (Get-Content -LiteralPath $full -Raw)
}

function Assert-Anchor {
    param([string]$Content, [string]$Pattern, [string]$Because)
    if ($Content -notmatch $Pattern) {
        throw "Detector anchor missing: expected /$Pattern/ ($Because). Without it this detector would pass vacuously."
    }
}

function Remove-Comments {
    param([string]$Content, [ValidateSet('code','xml')][string]$Kind = 'code')

    # Detectors must inspect CODE, not prose. Every file here DOCUMENTS the very patterns it
    # forbids - "never a dynamic import(", "has no Vault dependency" - so scanning raw text makes
    # a well-commented file fail its own detector.
    if ($Kind -eq 'xml') {
        return [regex]::Replace($Content, '(?s)<!--.*?-->', ' ')
    }
    $noBlock = [regex]::Replace($Content, '(?s)/\*.*?\*/', ' ')
    return [regex]::Replace($noBlock, '(?m)^\s*//.*$', ' ')
}

function Test-Detector {
    param([string]$Id, [string]$Claim, [scriptblock]$Body)
    $script:Checks++
    try {
        & $Body
        if (-not $Quiet) { Write-Host ("  [PASS] {0}  {1}" -f $Id, $Claim) -ForegroundColor Green }
    } catch {
        $script:Failures++
        Write-Host ("  [FAIL] {0}  {1}" -f $Id, $Claim) -ForegroundColor Red
        Write-Host ("         {0}" -f $_.Exception.Message) -ForegroundColor Red
    }
}

Write-Host ''
Write-Host 'D6: adapter registry + legacy snapshot cleanup — adversarial detectors' -ForegroundColor Cyan
Write-Host '======================================================================'

$RegistryPath  = 'apps/web-dashboard/src/connectors/adapterRegistry.ts'
$AdaptersPath  = 'apps/web-dashboard/src/connectors/connectorAdapters.ts'
$PagePath      = 'apps/web-dashboard/src/pages/ConnectorsPage.tsx'
$CleanerPath   = 'tools/OrqentraLegacySnapshotCleanup/LegacySnapshotCleaner.cs'
$ProgramPath   = 'tools/OrqentraLegacySnapshotCleanup/Program.cs'

# ── A ────────────────────────────────────────────────────────────────────────
Test-Detector 'A' 'an unknown adapter does not fall back to Odoo' {
    $reg = Read-RepoFile $RegistryPath
    Assert-Anchor $reg 'function resolveAdapterComponents' 'the lookup must exist'
    $regCode = Remove-Comments $reg

    # A default value, a ?? fallback to a named adapter, or an "odoo" literal anywhere in the
    # resolver CODE would make an unregistered source system render another connector's UI.
    if ($regCode -match "(?i)odoo") {
        throw 'adapterRegistry.ts names a specific adapter; the lookup must be adapter-agnostic.'
    }
    if ($regCode -notmatch 'return EMPTY') {
        throw 'The resolver no longer returns an empty result for a miss.'
    }

    $pageCode = Remove-Comments (Read-RepoFile $PagePath)
    if ($pageCode -match "source_system\s*===\s*'odoo'") {
        throw 'ConnectorsPage still hardwires an Odoo comparison; that is the line the registry replaced.'
    }
}

# ── B ────────────────────────────────────────────────────────────────────────
Test-Detector 'B' 'registry selection cannot become server-controlled' {
    $reg = Read-RepoFile $RegistryPath
    $ada = Read-RepoFile $AdaptersPath
    $regCode = Remove-Comments $reg
    $adaCode = Remove-Comments $ada

    # A dynamic import or a constructed component name would let a source_system value the SERVER
    # controls decide what code runs.
    foreach ($banned in @('import(', 'require(', 'eval(', 'new Function', 'React.lazy')) {
        if ($regCode.Contains($banned) -or $adaCode.Contains($banned)) {
            throw "Dynamic component loading found ($banned); the registry must be compile-time."
        }
    }
    # Runtime registration would let any module add an adapter after review.
    if ($adaCode -match '\bregister\s*\(' -or $regCode -match '\bregister\s*\(') {
        throw 'A runtime register() call exists; registrations must be a frozen literal.'
    }
    # The EXPORT itself must be frozen, not merely some nested entry. Checking for the bare token
    # passed while the outer Object.freeze had been removed, because the per-adapter entry still
    # carried one - so the assertion names the exported symbol.
    Assert-Anchor $adaCode 'CONNECTOR_ADAPTERS\s*:\s*ConnectorAdapterRegistry\s*=\s*Object\.freeze\(' `
        'the exported registry itself must be frozen'
    # Own-property lookup: without it, source_system "constructor" resolves to a function.
    Assert-Anchor $reg 'hasOwnProperty' 'inherited members must not resolve as adapters'
}

# ── C ────────────────────────────────────────────────────────────────────────
Test-Detector 'C' 'adapter components keep exact connector identity' {
    $reg  = Read-RepoFile $RegistryPath
    Assert-Anchor $reg 'interface AdapterActionRowProps' 'the slot contract must exist'
    if ($reg -notmatch 'c:\s*Connector') {
        throw 'The adapter slot no longer receives the connector instance.'
    }

    $page = Read-RepoFile $PagePath
    if ($page -notmatch 'AdapterActionRow\s+c=\{c\}') {
        throw 'The page no longer passes the exact connector into the adapter slot.'
    }
}

# ── D ────────────────────────────────────────────────────────────────────────
Test-Detector 'D' 'snapshot cleanup refuses the legacy ownership states' {
    $c = Read-RepoFile $CleanerPath
    Assert-Anchor $c 'Evaluate' 'the eligibility gate must exist'

    # GenericActive is the ONLY permitted state. LEGACY_MANAGED and LEGACY_ADOPTION_CANDIDATE still
    # EXECUTE from the snapshot; removing theirs takes them offline with no way back.
    if ($c -notmatch 'Ownership\s*!=\s*ConnectorOwnershipState\.GenericActive') {
        throw 'The cleanup no longer restricts itself to GenericActive.'
    }
    # The derivation must be the framework's, not a local copy that can drift.
    Assert-Anchor $c 'ConnectorOwnershipRow' 'ownership must come from the framework record'
}

# ── E ────────────────────────────────────────────────────────────────────────
Test-Detector 'E' 'snapshot cleanup refuses a pending secret mutation' {
    $c = Read-RepoFile $CleanerPath
    Assert-Anchor $c 'IsOperationallyEligible' 'the pending/verified/schema rule must be reused'
    # Repeated as a WRITE predicate so a weakened lock refuses rather than races.
    Assert-Anchor $c 'pending_secret_mutation_id IS NULL' 'the write must re-assert the marker clause'
}

# ── F ────────────────────────────────────────────────────────────────────────
Test-Detector 'F' 'cleanup removes ONLY the reserved snapshot key' {
    $c = Read-RepoFile $CleanerPath

    # jsonb key subtraction. A whole-column assignment would destroy the runtime hint beside it.
    if ($c -notmatch 'ues_mapping\s*=\s*ues_mapping\s*-\s*@key') {
        throw 'The removal is no longer a single jsonb key subtraction.'
    }
    foreach ($banned in @("ues_mapping = '{}'", 'ues_mapping = NULL', 'jsonb_set')) {
        if ($c.Contains($banned)) {
            throw "The cleanup rewrites ues_mapping wholesale ($banned)."
        }
    }
    Assert-Anchor $c 'SnapshotKey = ReservedConnectorMetadataKeys\.OdooConfig' 'the key must come from the shared constant'
}

# ── G ────────────────────────────────────────────────────────────────────────
Test-Detector 'G' 'cleanup never contacts Vault' {
    $c = Read-RepoFile $CleanerPath
    $p = Read-RepoFile $ProgramPath
    $proj = Read-RepoFile 'tools/OrqentraLegacySnapshotCleanup/OrqentraLegacySnapshotCleanup.csproj'

    # Removing a metadata key must never read a secret. The tool has no Vault dependency at all.
    foreach ($banned in @('ISecretStore', 'VaultClient', 'IVault', 'vault://', 'VAULT_ADDR', 'GetSecret')) {
        foreach ($f in @(@{n='LegacySnapshotCleaner.cs';t=(Remove-Comments $c)}, @{n='Program.cs';t=(Remove-Comments $p)})) {
            if ($f.t -match [regex]::Escape($banned)) {
                throw ("{0} references {1}; the cleanup must not reach Vault." -f $f.n, $banned)
            }
        }
    }
    if ((Remove-Comments $proj -Kind xml) -match '(?i)vault') {
        throw 'The cleanup tool project declares a Vault dependency.'
    }
}

# ── H ────────────────────────────────────────────────────────────────────────
Test-Detector 'H' 'cleanup mutates no credential, revision or latch' {
    $c = Read-RepoFile $CleanerPath

    # The UPDATE must set exactly one thing. Anything else in the SET list would make this a
    # reconfiguration wearing a cleanup's name.
    $setLines = [regex]::Matches($c, 'SET\s+([^\r\n]+)')
    if ($setLines.Count -ne 1) {
        throw ("Expected exactly one SET clause in the cleanup, found {0}." -f $setLines.Count)
    }
    $set = $setLines[0].Groups[1].Value
    foreach ($col in @('credential_ref', 'configuration_revision', 'verified_configuration_revision',
                       'configuration_schema_version', 'pending_secret_mutation_id', 'configuration')) {
        if ($set -match [regex]::Escape($col)) {
            throw ("The cleanup UPDATE assigns {0}; it must only subtract the snapshot key." -f $col)
        }
    }
    # And the audit must record safe facts only.
    Assert-Anchor $c 'removed_reserved_key' 'the audit must name the removed key'
    if ($c -match 'LegacySnapshot\s*=\s*.*JsonSerializer|changes.*snapshot_contents') {
        throw 'The audit payload appears to carry snapshot contents.'
    }
}

Write-Host ''
if ($script:Failures -eq 0) {
    Write-Host ("All {0} detectors passed." -f $script:Checks) -ForegroundColor Green
    exit 0
}
Write-Host ("{0} of {1} detectors FAILED." -f $script:Failures, $script:Checks) -ForegroundColor Red
exit 1
