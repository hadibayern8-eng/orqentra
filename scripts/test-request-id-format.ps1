<#
.SYNOPSIS
    Hermetic structural test: orqentra-api (C#) and orqentra-ingest (TypeScript) enforce the SAME canonical
    request-id rule, character for character — ^[A-Za-z0-9._:-]{1,128}$ — with no case-insensitive or
    multi-line flag on either side. No runtime dependency exists between the two services, so this is the
    only thing that keeps them from drifting apart.

.DESCRIPTION
    Section 1 reads the two sources and requires:
      * RequestIdFormat.Pattern (C#) and REQUEST_ID_PATTERN (TS) both equal the contract pattern exactly;
      * the C# regex is built without RegexOptions.IgnoreCase / Multiline;
      * the TS literal carries no flags;
      * each boundary actually USES the rule: the API middleware and dispatcher call RequestIdFormat.IsValid,
        and the ingest controller calls canonicalRequestId instead of `?? randomUUID()`.
    The per-language behaviour (boundaries, no trimming, no case folding) is proved by RequestIdFormatTests
    and request-id.spec.ts.

    Section 2 feeds the SAME checker mutated text and requires it to refuse, so it is proven non-vacuous.
#>
$ErrorActionPreference = 'Continue'
$RepoRoot = Split-Path -Parent $PSScriptRoot
$Contract = '^[A-Za-z0-9._:-]{1,128}$'

$Paths = [ordered]@{
    CSharp     = 'services/orqentra-api/src/OrqentraApi/Common/RequestIdFormat.cs'
    Middleware = 'services/orqentra-api/src/OrqentraApi/Middleware/RequestIdMiddleware.cs'
    Dispatcher = 'services/orqentra-api/src/OrqentraApi/Connectors/Framework/Dispatch/ConnectorRawEventDispatcher.cs'
    TypeScript = 'services/orqentra-ingest/src/events/request-id.ts'
    Controller = 'services/orqentra-ingest/src/events/events.controller.ts'
}

$script:Pass = 0; $script:Fail = 0
function Check {
    param([string]$Name, [bool]$Ok, [string]$Detail)
    if ($Ok) { Write-Host "  [PASS] $Name" -ForegroundColor Green; $script:Pass++ }
    else { Write-Host "  [FAIL] $Name" -ForegroundColor Red; if ($Detail) { Write-Host "         $Detail" -ForegroundColor DarkGray }; $script:Fail++ }
}

<# PURE: the C# pattern constant, or $null. #>
function Get-CSharpPattern {
    param([string]$Source)
    $m = [regex]::Match($Source, 'public\s+const\s+string\s+Pattern\s*=\s*"([^"]*)"\s*;')
    if ($m.Success) { return $m.Groups[1].Value } else { return $null }
}

<# PURE: @{ Body; Flags } of the TS REQUEST_ID_PATTERN regex literal, or $null. #>
function Get-TypeScriptPattern {
    param([string]$Source)
    $m = [regex]::Match($Source, 'export\s+const\s+REQUEST_ID_PATTERN\s*=\s*/(.+)/([a-z]*)\s*;')
    if ($m.Success) { return @{ Body = $m.Groups[1].Value; Flags = $m.Groups[2].Value } } else { return $null }
}

<# PURE: every reason the two sources disagree with the contract; empty = aligned. #>
function Get-FormatRefusals {
    param([string]$CSharp, [string]$TypeScript)
    $r = [System.Collections.Generic.List[string]]::new()
    $cs = Get-CSharpPattern $CSharp
    if ($cs -cne $Contract) { $r.Add("C# Pattern is '$cs', not the contract pattern") }
    if ($CSharp -match 'RegexOptions\.(IgnoreCase|Multiline)') { $r.Add('C# regex uses IgnoreCase or Multiline') }
    $ts = Get-TypeScriptPattern $TypeScript
    if ($null -eq $ts) { $r.Add('TS REQUEST_ID_PATTERN literal not found') }
    else {
        if ($ts.Body -cne $Contract) { $r.Add("TS pattern is '$($ts.Body)', not the contract pattern") }
        if ($ts.Flags -ne '') { $r.Add("TS pattern carries flags '$($ts.Flags)'") }
    }
    return , $r
}

$src = @{}
foreach ($k in $Paths.Keys) { $src[$k] = [IO.File]::ReadAllText((Join-Path $RepoRoot $Paths[$k])) }

Write-Host '=== 1: one canonical request-id rule in C# and TypeScript ===' -ForegroundColor Cyan
$refusals = Get-FormatRefusals $src.CSharp $src.TypeScript
Check '1a. C# and TS patterns both equal the contract pattern, with no case/multiline flags' ($refusals.Count -eq 0) ($refusals -join '; ')
Check '1b. the API middleware decides through RequestIdFormat.IsValid' ($src.Middleware -match 'RequestIdFormat\.IsValid\(')
Check '1c. the API middleware never picks one of several values (no FirstOrDefault)' ($src.Middleware -notmatch 'FirstOrDefault')
Check '1d. the dispatcher forwards only a RequestIdFormat-valid id' ($src.Dispatcher -match 'RequestIdFormat\.IsValid\(provenance\.RequestId\)')
Check '1e. the dispatcher never reads the provenance address' ($src.Dispatcher -notmatch 'IpAddress')
Check '1f. the ingest controller canonicalizes, never `?? randomUUID()`' (($src.Controller -match 'canonicalRequestId\(req\.headers\[') -and ($src.Controller -notmatch '\?\?\s*crypto\.randomUUID'))

Write-Host '=== 2: the checker refuses each drift (non-vacuity) ===' -ForegroundColor Cyan
$cs = $src.CSharp; $ts = $src.TypeScript
Check '2a. aligned sources are accepted' ((Get-FormatRefusals $cs $ts).Count -eq 0)
Check '2b. a C# bound of 256 is refused' ((Get-FormatRefusals $cs.Replace('{1,128}$";', '{1,256}$";') $ts).Count -gt 0)
Check '2c. a TS bound drift is refused' ((Get-FormatRefusals $cs $ts.Replace('{1,128}$/;', '{1,129}$/;')).Count -gt 0)
Check '2d. a TS comma in the class is refused' ((Get-FormatRefusals $cs $ts.Replace('/^[A-Za-z0-9._:-]', '/^[A-Za-z0-9._:,-]')).Count -gt 0)
Check '2e. a TS case-insensitive flag is refused' ((Get-FormatRefusals $cs $ts.Replace('{1,128}$/;', '{1,128}$/i;')).Count -gt 0)
Check '2f. a C# IgnoreCase option is refused' ((Get-FormatRefusals $cs.Replace('RegexOptions.CultureInvariant)', 'RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)') $ts).Count -gt 0)
Check '2g. a C# class without "." is refused' ((Get-FormatRefusals $cs.Replace('"^[A-Za-z0-9._:-]', '"^[A-Za-z0-9_:-]') $ts).Count -gt 0)

Write-Host ''
Write-Host "request-id-format: $script:Pass passed, $script:Fail failed" -ForegroundColor $(if ($script:Fail -eq 0) { 'Green' } else { 'Red' })
if ($script:Fail -gt 0) { exit 1 }
exit 0
