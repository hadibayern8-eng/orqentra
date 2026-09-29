<#
.SYNOPSIS
    Hermetic structural test: every pipeline Kafka producer (ingest -> raw, validate -> validated,
    resolve -> resolved, classify -> classified, enrich -> normalized) emits the SAME five-header envelope
    defined by contracts/kafka-message-headers.md. No Kafka, no services: it reads the producer sources.

.DESCRIPTION
    For each producer it extracts every `this.kafka.publish({ ... })` call that is not a DLQ publication,
    requires EXACTLY ONE (so an unaligned second publisher cannot slip in), and requires that its headers:
      * contain schema_version, organization_id, request_id, service_name, produced_at;
      * set schema_version to the Kafka ENVELOPE version '1' - not '1.0', not the UES body version '1.0.0';
      * set service_name to THIS service's exact name (pinned below), as a literal;
      * mint produced_at for this publication: new Date().toISOString();
      * never use an org_id header.
    The per-producer behaviour (exact values, key, body) is proved by each service's own producer spec.

    Section 2 feeds the SAME checker mutated text and requires it to refuse, so the checker itself is
    proven non-vacuous.
#>
$ErrorActionPreference = 'Continue'
$RepoRoot = Split-Path -Parent $PSScriptRoot

$Producers = [ordered]@{
    'orqentra-ingest'   = 'services/orqentra-ingest/src/events/events.service.ts'
    'orqentra-validate' = 'services/orqentra-validate/src/validation/validation.service.ts'
    'orqentra-resolve'  = 'services/orqentra-resolve/src/resolution/resolution.service.ts'
    'orqentra-classify' = 'services/orqentra-classify/src/classification/classification.service.ts'
    'orqentra-enrich'   = 'services/orqentra-enrich/src/enrich/enrich.service.ts'
}
$Mandatory = @('schema_version', 'organization_id', 'request_id', 'service_name', 'produced_at')

$script:Pass = 0; $script:Fail = 0
function Check {
    param([string]$Name, [bool]$Ok, [string]$Detail)
    if ($Ok) { Write-Host "  [PASS] $Name" -ForegroundColor Green; $script:Pass++ }
    else { Write-Host "  [FAIL] $Name" -ForegroundColor Red; if ($Detail) { Write-Host "         $Detail" -ForegroundColor DarkGray }; $script:Fail++ }
}

# Every `this.kafka.publish({ ... });` block, balanced on braces from the opening '{'.
function Get-PublishBlocks {
    param([string]$Source)
    $blocks = @()
    $idx = 0
    while (($idx = $Source.IndexOf('this.kafka.publish({', $idx)) -ge 0) {
        $start = $Source.IndexOf('{', $idx)
        $depth = 0
        for ($i = $start; $i -lt $Source.Length; $i++) {
            if ($Source[$i] -eq '{') { $depth++ }
            elseif ($Source[$i] -eq '}') { $depth--; if ($depth -eq 0) { break } }
        }
        $blocks += $Source.Substring($start, $i - $start + 1)
        $idx = $i
    }
    return $blocks # unrolled: each block is its own pipeline item, so the DLQ filter sees blocks, not the array
}

function Get-HeadersBlock {
    param([string]$Publish)
    $m = [regex]::Match($Publish, '(?s)headers:\s*\{(.*?)\}')
    if ($m.Success) { return $m.Groups[1].Value } else { return $null }
}

<# PURE: the reasons a producer source violates the envelope contract; empty = compliant. #>
function Get-EnvelopeRefusals {
    param([string]$Source, [string]$Service)
    $r = [System.Collections.Generic.List[string]]::new()
    $pipeline = @(Get-PublishBlocks $Source | Where-Object { $_ -notmatch 'failure_reason' -and $_ -notmatch 'dlqTopic' })
    if ($pipeline.Count -ne 1) { $r.Add("expected exactly one pipeline publication, found $($pipeline.Count)"); return , $r }
    $h = Get-HeadersBlock $pipeline[0]
    if ($null -eq $h) { $r.Add('pipeline publication has no headers block'); return , $r }
    $names = @([regex]::Matches($h, '(?m)^\s*([A-Za-z_]+)\s*:') | ForEach-Object { $_.Groups[1].Value })
    foreach ($m in $Mandatory) { if ($names -notcontains $m) { $r.Add("missing mandatory header $m") } }
    if ($names -contains 'org_id') { $r.Add('uses an org_id header') }
    if ($h -notmatch "(?m)^\s*schema_version:\s*'1',") { $r.Add("schema_version is not the envelope version '1'") }
    if ($h -notmatch "(?m)^\s*service_name:\s*'$([regex]::Escape($Service))',") { $r.Add("service_name is not '$Service'") }
    if ($h -notmatch '(?m)^\s*produced_at:\s*new Date\(\)\.toISOString\(\),') { $r.Add('produced_at is not minted at publication (new Date().toISOString())') }
    return , $r
}

Write-Host '=== 1: the five pipeline producers emit the same five-header envelope ===' -ForegroundColor Cyan
$sources = @{}
foreach ($svc in $Producers.Keys) {
    $path = Join-Path $RepoRoot $Producers[$svc]
    $sources[$svc] = [IO.File]::ReadAllText($path)
    $refusals = Get-EnvelopeRefusals $sources[$svc] $svc
    Check "1. $svc ($($Producers[$svc]))" ($refusals.Count -eq 0) ($refusals -join '; ')
}
$vocab = foreach ($svc in $Producers.Keys) {
    $p = @(Get-PublishBlocks $sources[$svc] | Where-Object { $_ -notmatch 'failure_reason' -and $_ -notmatch 'dlqTopic' })
    $n = @([regex]::Matches((Get-HeadersBlock $p[0]), '(?m)^\s*([A-Za-z_]+)\s*:') | ForEach-Object { $_.Groups[1].Value } | Where-Object { $_ -in $Mandatory } | Sort-Object)
    $n -join ','
}
Check '1f. the mandatory header vocabulary is IDENTICAL across all five producers' (@($vocab | Select-Object -Unique).Count -eq 1) ($vocab -join ' | ')
Check '1g. the five pinned service names are distinct and exact' (($Producers.Keys -join ',') -ceq 'orqentra-ingest,orqentra-validate,orqentra-resolve,orqentra-classify,orqentra-enrich')

Write-Host '=== 2: the checker refuses each envelope defect (non-vacuity) ===' -ForegroundColor Cyan
$base = $sources['orqentra-validate']
$mut = {
    param([string]$Old, [string]$New)
    if (-not $base.Contains($Old)) { throw "self-test anchor missing: $Old" }
    $base.Replace($Old, $New)
}
Check '2a. a compliant producer is accepted' ((Get-EnvelopeRefusals $base 'orqentra-validate').Count -eq 0)
Check '2b. a missing service_name is refused' ((Get-EnvelopeRefusals (& $mut "        service_name: 'orqentra-validate',`n" '') 'orqentra-validate').Count -gt 0)
Check '2c. a missing produced_at is refused' ((Get-EnvelopeRefusals (& $mut "        produced_at: new Date().toISOString(),`n" '') 'orqentra-validate').Count -gt 0)
Check "2d. schema_version '1.0' is refused" ((Get-EnvelopeRefusals (& $mut "        schema_version: '1',`n        organization_id: event.organization_id,`n        request_id: requestId,`n        service_name" "        schema_version: '1.0',`n        organization_id: event.organization_id,`n        request_id: requestId,`n        service_name") 'orqentra-validate').Count -gt 0)
Check "2e. schema_version '1.0.0' is refused" ((Get-EnvelopeRefusals (& $mut "        schema_version: '1',`n        organization_id: event.organization_id,`n        request_id: requestId,`n        service_name" "        schema_version: '1.0.0',`n        organization_id: event.organization_id,`n        request_id: requestId,`n        service_name") 'orqentra-validate').Count -gt 0)
Check '2f. another service''s name is refused' ((Get-EnvelopeRefusals $base 'orqentra-classify').Count -gt 0)
Check '2g. a copied produced_at is refused' ((Get-EnvelopeRefusals (& $mut 'produced_at: new Date().toISOString(),' 'produced_at: event.processing_time,') 'orqentra-validate').Count -gt 0)
Check '2h. an org_id header in place of organization_id is refused' ((Get-EnvelopeRefusals (& $mut "        organization_id: event.organization_id,`n        request_id: requestId,`n        service_name" "        org_id: event.organization_id,`n        request_id: requestId,`n        service_name") 'orqentra-validate').Count -gt 0)
Check '2i. a missing request_id is refused' ((Get-EnvelopeRefusals (& $mut "        request_id: requestId,`n        service_name" "        service_name") 'orqentra-validate').Count -gt 0)
Check '2j. a SECOND pipeline publication is refused' ((Get-EnvelopeRefusals ($base + "`nthis.kafka.publish({ topic: this.validatedTopic, headers: { schema_version: '1' } });") 'orqentra-validate').Count -gt 0)

Write-Host ''
Write-Host "pipeline-producer-headers: $script:Pass passed, $script:Fail failed" -ForegroundColor $(if ($script:Fail -eq 0) { 'Green' } else { 'Red' })
if ($script:Fail -gt 0) { exit 1 }
exit 0
