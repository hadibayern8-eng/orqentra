<#
.SYNOPSIS
    Hermetic structural guard for the canonical pipeline DLQ contract (Platform Pipeline Hardening).

.DESCRIPTION
    No Kafka and no services: it reads sources and contracts and pins what the canonical pipeline DLQ record
    promises (contracts/pipeline-dlq-record.schema.json, "The pipeline DLQ" in contracts/kafka-message-headers.md).

    Section 1 requires, for EACH service that publishes the canonical record (orqentra-validate, orqentra-resolve,
    orqentra-classify, orqentra-enrich):
      * the ONE pipeline DLQ topic is orqentra.dlq.pipeline - the service's default, compose and init-topics agree -
        and the stale names orqentra.validate.dlq / orqentra.pipeline.dlq are gone from the ACTIVE contract docs;
      * the service's DLQ builder emits schema_version, request_id, service_name (itself) and produced_at,
        adds organization_id ONLY when verified, never writes "unknown", keys by source coordinates and never
        converts the offset to a number;
      * the schema forbids raw_event and free-form failure_details (additionalProperties false), types the offset
        as a string, and pins EACH service's closed reason and detail-code vocabularies to its TypeScript lists;
      * the service publishes DLQ records only through its builder.
    All four pipeline DLQ producers now publish the canonical record, so the contract doc must no longer name any of
    them as a legacy publisher.

    For classify it ALSO pins that classify is NOT a declaration authority (E4): no contract lookup / placeholder,
    no declaration membership check, no retired CONNECTOR_UNDECLARED_EVENT_TYPE synonym or event_type_contract detail,
    no connector-declaration or validate-role reference, and no PostgreSQL client dependency, import or query.
    Declaration is enforced once, by orqentra-validate (CONNECTOR_UNKNOWN_EVENT_TYPE).

    Section 2 feeds the SAME checks mutated text and requires them to refuse, so the guard is non-vacuous.
#>
$ErrorActionPreference = 'Continue'
$RepoRoot = Split-Path -Parent $PSScriptRoot
$Canonical = 'orqentra.dlq.pipeline'
$Stale = @('orqentra.validate.dlq', 'orqentra.pipeline.dlq')

$Paths = [ordered]@{
    Schema    = 'contracts/pipeline-dlq-record.schema.json'
    Headers   = 'contracts/kafka-message-headers.md'
    Master    = 'docs/Orqentra_Master_Documentation.md'
    Backend   = 'docs/03_BACKEND_RULES.md'
    Builder   = 'services/orqentra-validate/src/validation/dlq-record.ts'
    Types     = 'services/orqentra-validate/src/validation/interfaces/dlq-event.interface.ts'
    Service   = 'services/orqentra-validate/src/validation/validation.service.ts'
    RBuilder  = 'services/orqentra-resolve/src/resolution/dlq-record.ts'
    RTypes    = 'services/orqentra-resolve/src/resolution/interfaces/dlq-event.interface.ts'
    RService  = 'services/orqentra-resolve/src/resolution/resolution.service.ts'
    CBuilder  = 'services/orqentra-classify/src/classification/dlq-record.ts'
    CTypes    = 'services/orqentra-classify/src/classification/interfaces/dlq-event.interface.ts'
    CService  = 'services/orqentra-classify/src/classification/classification.service.ts'
    CPackage  = 'services/orqentra-classify/package.json'
    EBuilder  = 'services/orqentra-enrich/src/enrich/dlq-record.ts'
    ETypes    = 'services/orqentra-enrich/src/enrich/interfaces/dlq-event.interface.ts'
    EService  = 'services/orqentra-enrich/src/enrich/enrich.service.ts'
    Compose   = 'infra/docker/docker-compose.yml'
    Topics    = 'infra/docker/kafka/init-topics.sh'
}
$src = @{}
foreach ($k in $Paths.Keys) { $src[$k] = [IO.File]::ReadAllText((Join-Path $RepoRoot $Paths[$k])) }
# Every classify PRODUCTION source (specs excluded), for the no-PostgreSQL check.
$ClassifyProd = (Get-ChildItem (Join-Path $RepoRoot 'services/orqentra-classify/src') -Recurse -Filter '*.ts' |
    Where-Object { $_.Name -notlike '*.spec.ts' } | Sort-Object FullName |
    ForEach-Object { [IO.File]::ReadAllText($_.FullName) }) -join "`n"

$script:Pass = 0; $script:Fail = 0
function Check {
    param([string]$Name, [bool]$Ok, [string]$Detail)
    if ($Ok) { Write-Host "  [PASS] $Name" -ForegroundColor Green; $script:Pass++ }
    else { Write-Host "  [FAIL] $Name" -ForegroundColor Red; if ($Detail) { Write-Host "         $Detail" -ForegroundColor DarkGray }; $script:Fail++ }
}

<# PURE: the string items of a TypeScript `export const NAME = [ ... ] as const;` array. #>
function Get-TsConstArray {
    param([string]$Source, [string]$Name)
    $m = [regex]::Match($Source, "export const $Name = \[(.*?)\] as const;", 'Singleline')
    if (-not $m.Success) { return $null }
    return , @([regex]::Matches($m.Groups[1].Value, "'([^']*)'") | ForEach-Object { $_.Groups[1].Value })
}

<# PURE: every reason a service's DLQ builder/service violates the contract; empty = conformant. #>
function Get-BuilderRefusals {
    param([string]$Builder, [string]$Service, [string]$Producer = 'orqentra-validate')
    $r = [System.Collections.Generic.List[string]]::new()
    if ($Builder -cnotmatch "DLQ_PRODUCER = '$Producer'") { $r.Add("DLQ service_name is not $Producer") }
    foreach ($h in 'schema_version: ENVELOPE_VERSION', 'request_id: sourceRequestId \?\? mintId\(\)', 'service_name: DLQ_PRODUCER', 'produced_at: refusedAt') {
        if ($Builder -cnotmatch $h) { $r.Add("DLQ header missing or changed: $h") }
    }
    if ($Builder -cnotmatch 'if \(organizationId !== null\) headers\.organization_id = organizationId;') { $r.Add('organization_id header is not conditional on verification') }
    # 'unknown' as an ORGANIZATION, a KEY or a ?? fallback - not unrelated business values (resolve's entity type).
    $magic = '(organization_id|key)[^\r\n]*''unknown''|\?\? ''unknown'''
    if ($Builder -cmatch "'unknown'" -or $Service -cmatch $magic) { $r.Add("the magic 'unknown' organization/key is back") }
    if ($Builder -cnotmatch 'return `\$\{source\.topic\}:\$\{source\.partition\}:\$\{source\.offset\}`;') { $r.Add('the DLQ key is not the source coordinates') }
    if ($Builder -cnotmatch 'key: dlqKey\(refusal\.source\)') { $r.Add('the publication key is not dlqKey(source)') }
    if ($Builder -cmatch 'Number\(|parseInt\(|parseFloat\(|\+refusal\.source\.offset') { $r.Add('the builder converts something to a number') }
    if ($Builder -cnotmatch 'source_offset: refusal\.source\.offset,') { $r.Add('source_offset is not the broker string verbatim') }
    # A copied `raw_event`, as a whole word: the UES field raw_event_id is not a copy of the refused event.
    if ($Builder -cmatch '\braw_event\b' -or $Service -cmatch '\braw_event\b') { $r.Add('raw_event is written') }
    if ($Builder -cmatch 'failure_details' -or $Service -cmatch 'failure_details') { $r.Add('free-form failure_details is written') }
    if ($Service -cnotmatch 'const dlq = buildDlqPublication\(refusal\);') { $r.Add('the service does not build DLQ records through the builder') }
    if ($Service -cnotmatch 'key: dlq\.key, value: dlq\.value, headers: dlq\.headers') { $r.Add('the service does not publish the built record verbatim') }
    return , $r
}

<# PURE: every reason the schema or the topic docs violate the contract; empty = conformant. #>
function Get-SchemaRefusals {
    param([string]$SchemaText, [string]$Types, [string]$Producer = 'orqentra-validate',
          [string]$ReasonsName = 'VALIDATE_FAILURE_REASONS', [string]$CodesName = 'VALIDATE_FAILURE_DETAIL_CODES')
    $r = [System.Collections.Generic.List[string]]::new()
    try { $s = $SchemaText | ConvertFrom-Json } catch { $r.Add('schema is not JSON'); return , $r }
    if ($s.additionalProperties -ne $false) { $r.Add('additionalProperties is not false') }
    $props = @($s.properties.PSObject.Properties.Name)
    if ($props -contains 'raw_event') { $r.Add('schema declares raw_event') }
    if ($props -contains 'failure_details') { $r.Add('schema declares free-form failure_details') }
    if ($s.properties.source_offset.type -ne 'string') { $r.Add('source_offset is not typed string') }
    if ($s.properties.source_partition.type -ne 'integer') { $r.Add('source_partition is not typed integer') }
    if ($s.properties.dlq_schema_version.const -ne 1) { $r.Add('dlq_schema_version is not const 1') }
    foreach ($req in 'source_topic', 'source_partition', 'source_offset', 'organization_verified', 'refused_by') {
        if (@($s.required) -notcontains $req) { $r.Add("$req is not required") }
    }
    $branch = @($s.allOf | Where-Object { $_.if.properties.refused_by.const -eq $Producer })
    if ($branch.Count -ne 1) { $r.Add("no single $Producer vocabulary branch"); return , $r }
    $reasons = Get-TsConstArray $Types $ReasonsName
    $codes = Get-TsConstArray $Types $CodesName
    if ((@($branch[0].then.properties.failure_reason.enum) -join ',') -cne ($reasons -join ',')) { $r.Add("schema reason enum != $ReasonsName") }
    $schemaCodes = @($branch[0].then.properties.failure_detail_code.enum | Where-Object { $null -ne $_ })
    if (($schemaCodes -join ',') -cne ($codes -join ',')) { $r.Add("schema detail-code enum != $CodesName") }
    if (@($branch[0].then.properties.failure_detail_code.enum) -notcontains $null) { $r.Add('detail code cannot be null') }
    return , $r
}

<# PURE: every reason classify holds declaration authority again (E4); empty = classify is NOT a declaration
   authority. $Production is every classify production source; $Types is classify's DLQ vocabulary. #>
function Get-ClassifyAuthorityRefusals {
    param([string]$Package, [string]$Production, [string]$Types)
    $r = [System.Collections.Generic.List[string]]::new()
    $banned = [ordered]@{
        'EventTypeContract'                = 'a classify event-type contract service/type'
        'lookupContract'                   = 'a classify contract lookup'
        'isEventTypeDeclared'              = 'a classify "is declared" check'
        'declared_event_types'             = 'a classify declaration membership list'
        'event_type_definitions'           = 'a reference to connector declarations'
        'orqentra_validate'                = 'a reference to the validate database role'
        'CONNECTOR_UNDECLARED_EVENT_TYPE'  = 'the retired classify synonym'
        'CONNECTOR_UNKNOWN_EVENT_TYPE'     = "validate's declaration code"
        'event_type_contract'              = 'a declaration detail code'
    }
    foreach ($k in $banned.Keys) {
        if ($Production.Contains($k)) { $r.Add("classify production names $k ($($banned[$k]))") }
    }
    foreach ($k in 'CONNECTOR_UNDECLARED_EVENT_TYPE', 'event_type_contract') {
        if ($Types.Contains("'$k'")) { $r.Add("classify's DLQ vocabulary still lists $k") }
    }
    $dbPackages = 'pg', 'postgres', 'pg-promise', 'typeorm', '@nestjs/typeorm', 'prisma', '@prisma/client', 'knex',
                  'sequelize', 'slonik', 'kysely', '@mikro-orm/core'
    try { $pkg = $Package | ConvertFrom-Json } catch { $r.Add('package.json is not JSON'); return , $r }
    foreach ($section in 'dependencies', 'devDependencies', 'optionalDependencies', 'peerDependencies') {
        $deps = $pkg.$section
        if ($null -eq $deps) { continue }
        foreach ($name in @($deps.PSObject.Properties.Name)) {
            if ($dbPackages -contains $name) { $r.Add("a PostgreSQL/ORM client '$name' is a $section entry") }
        }
    }
    $modules = '(pg|postgres|pg-promise|typeorm|@nestjs/typeorm|@prisma/client|knex|sequelize|slonik|kysely|@mikro-orm/[a-z-]+)'
    if ($Production -cmatch "from ['""]$modules['""]" -or $Production -cmatch "require\(['""]$modules['""]\)") {
        $r.Add('a classify production source imports a PostgreSQL/ORM client')
    }
    if ($Production -cmatch '\.query\(') { $r.Add('a classify production source issues a .query( call') }
    return , $r
}

Write-Host '=== 1: the canonical pipeline DLQ contract ===' -ForegroundColor Cyan
Check "1a. validate's DLQ default is $Canonical" ($src.Service -cmatch "process\.env\.KAFKA_DLQ_TOPIC \?\? '$([regex]::Escape($Canonical))'")
Check "1b. compose points validate/classify/enrich at $Canonical (3 services)" (([regex]::Matches($src.Compose, "KAFKA_DLQ_TOPIC: $([regex]::Escape($Canonical))")).Count -eq 3)
Check "1c. init-topics creates $Canonical" ($src.Topics -cmatch "create_topic `"$([regex]::Escape($Canonical))`"")
foreach ($doc in 'Headers', 'Master', 'Backend') {
    $hits = @($Stale | Where-Object { $src[$doc].Contains($_) })
    Check "1d. no stale DLQ name in $($Paths[$doc])" ($hits.Count -eq 0) ($hits -join ', ')
}
$builder = Get-BuilderRefusals $src.Builder $src.Service
Check '1e. validate builds and publishes the canonical record (headers, conditional org, coordinate key, string offset)' ($builder.Count -eq 0) ($builder -join '; ')
$schema = Get-SchemaRefusals $src.Schema $src.Types
Check '1f. the schema forbids raw_event and free-form detail, types the offset as a string, and pins the closed vocabularies' ($schema.Count -eq 0) ($schema -join '; ')
Check '1g. the contract doc no longer names any pipeline DLQ producer as a legacy publisher' (($src.Headers -cnotmatch 'still publishes its legacy DLQ record') -and ($src.Headers -cnotmatch 'still publish their legacy DLQ record'))
Check "1h. resolve's DLQ default is $Canonical" ($src.RService -cmatch "process\.env\.KAFKA_DLQ_TOPIC \?\? '$([regex]::Escape($Canonical))'")
$rbuilder = Get-BuilderRefusals $src.RBuilder $src.RService 'orqentra-resolve'
Check '1i. resolve builds and publishes the canonical record (service_name orqentra-resolve, conditional org, coordinate key, string offset)' ($rbuilder.Count -eq 0) ($rbuilder -join '; ')
$rschema = Get-SchemaRefusals $src.Schema $src.RTypes 'orqentra-resolve' 'RESOLVE_FAILURE_REASONS' 'RESOLVE_FAILURE_DETAIL_CODES'
Check "1j. the schema's resolve branch pins resolve's closed vocabularies" ($rschema.Count -eq 0) ($rschema -join '; ')
Check "1k. classify's DLQ default is $Canonical" ($src.CService -cmatch "process\.env\.KAFKA_DLQ_TOPIC \?\? '$([regex]::Escape($Canonical))'")
$cbuilder = Get-BuilderRefusals $src.CBuilder $src.CService 'orqentra-classify'
Check '1l. classify builds and publishes the canonical record (service_name orqentra-classify, conditional org, coordinate key, string offset, no raw_event/failure_details)' ($cbuilder.Count -eq 0) ($cbuilder -join '; ')
$cschema = Get-SchemaRefusals $src.Schema $src.CTypes 'orqentra-classify' 'CLASSIFY_FAILURE_REASONS' 'CLASSIFY_FAILURE_DETAIL_CODES'
Check "1m. the schema's classify branch pins classify's closed vocabularies" ($cschema.Count -eq 0) ($cschema -join '; ')
$cauthority = Get-ClassifyAuthorityRefusals $src.CPackage $ClassifyProd $src.CTypes
Check '1n. classify is NOT a declaration authority (E4): no contract lookup or membership check, no retired synonym or declaration detail, no declaration/validate-role reference, and no PostgreSQL client, import or query' ($cauthority.Count -eq 0) ($cauthority -join '; ')
Check "1o. enrich's DLQ default is $Canonical" ($src.EService -cmatch "process\.env\.KAFKA_DLQ_TOPIC \?\? '$([regex]::Escape($Canonical))'")
$ebuilder = Get-BuilderRefusals $src.EBuilder $src.EService 'orqentra-enrich'
Check '1p. enrich builds and publishes the canonical record (service_name orqentra-enrich, conditional org, coordinate key, string offset, no raw_event/failure_details)' ($ebuilder.Count -eq 0) ($ebuilder -join '; ')
$eschema = Get-SchemaRefusals $src.Schema $src.ETypes 'orqentra-enrich' 'ENRICH_FAILURE_REASONS' 'ENRICH_FAILURE_DETAIL_CODES'
Check "1q. the schema's enrich branch pins enrich's closed vocabularies" ($eschema.Count -eq 0) ($eschema -join '; ')

Write-Host '=== 2: the guard refuses each drift (non-vacuity) ===' -ForegroundColor Cyan
$b = $src.Builder; $v = $src.Service; $sc = $src.Schema; $ty = $src.Types
Check '2a. aligned sources are accepted' ((Get-BuilderRefusals $b $v).Count -eq 0 -and (Get-SchemaRefusals $sc $ty).Count -eq 0)
Check '2b. service_name copied from the source is refused' ((Get-BuilderRefusals $b.Replace('service_name: DLQ_PRODUCER', 'service_name: refusal.sourceService') $v).Count -gt 0)
Check '2c. a missing produced_at is refused' ((Get-BuilderRefusals $b.Replace('    produced_at: refusedAt,', '') $v).Count -gt 0)
Check '2d. an unconditional organization header is refused' ((Get-BuilderRefusals $b.Replace('if (organizationId !== null) headers.organization_id = organizationId;', "headers.organization_id = organizationId ?? 'unknown';") $v).Count -gt 0)
Check '2e. a key by organization is refused' ((Get-BuilderRefusals $b.Replace('key: dlqKey(refusal.source)', "key: organizationId ?? 'unknown'") $v).Count -gt 0)
Check '2f. a numeric offset is refused' ((Get-BuilderRefusals $b.Replace('source_offset: refusal.source.offset,', 'source_offset: Number(refusal.source.offset),') $v).Count -gt 0)
Check '2g. a raw_event in the service is refused' ((Get-BuilderRefusals $b ($v + "`n// raw_event: raw")).Count -gt 0)
Check '2h. raw_event added to the schema is refused' ((Get-SchemaRefusals $sc.Replace('"properties": {', '"properties": { "raw_event": {},') $ty).Count -gt 0)
Check '2i. a numeric source_offset type is refused' ((Get-SchemaRefusals ($sc -replace '("source_offset": \{[^}]*?"type": )"string"', '$1"integer"') $ty).Count -gt 0)
Check '2j. additionalProperties true is refused' ((Get-SchemaRefusals $sc.Replace('"additionalProperties": false', '"additionalProperties": true') $ty).Count -gt 0)
Check '2k. a reason added to the code but not the schema is refused' ((Get-SchemaRefusals $sc $ty.Replace("'ENVELOPE_ORGANIZATION_MISMATCH',", "'ENVELOPE_ORGANIZATION_MISMATCH',`n  'SOMETHING_NEW',")).Count -gt 0)
Check '2l. the stale topic in a contract doc is refused' (@($Stale | Where-Object { ($src.Headers + ' orqentra.validate.dlq').Contains($_) }).Count -gt 0)
$rb = $src.RBuilder; $rv = $src.RService; $rt = $src.RTypes
Check '2m. resolve aligned sources are accepted' ((Get-BuilderRefusals $rb $rv 'orqentra-resolve').Count -eq 0 -and (Get-SchemaRefusals $sc $rt 'orqentra-resolve' 'RESOLVE_FAILURE_REASONS' 'RESOLVE_FAILURE_DETAIL_CODES').Count -eq 0)
Check "2n. resolve's DLQ builder claiming orqentra-validate is refused" ((Get-BuilderRefusals $rb.Replace("DLQ_PRODUCER = 'orqentra-resolve'", "DLQ_PRODUCER = 'orqentra-validate'") $rv 'orqentra-resolve').Count -gt 0)
Check '2o. a weakened resolve branch (a reason dropped) is refused' ((Get-SchemaRefusals $sc.Replace('"ENVELOPE_ORGANIZATION_MISMATCH",' + [char]10 + '              "SCHEMA_VALIDATION_FAILED"', '"ENVELOPE_ORGANIZATION_MISMATCH"') $rt 'orqentra-resolve' 'RESOLVE_FAILURE_REASONS' 'RESOLVE_FAILURE_DETAIL_CODES').Count -gt 0)
Check "2p. a broken validate branch (connector_contract dropped) is still refused with resolve's branch present" ((Get-SchemaRefusals $sc.Replace(',' + [char]10 + '              "connector_contract"', '') $ty).Count -gt 0)
$cb = $src.CBuilder; $cv = $src.CService; $ct = $src.CTypes; $cp = $src.CPackage
$cargs = @('orqentra-classify', 'CLASSIFY_FAILURE_REASONS', 'CLASSIFY_FAILURE_DETAIL_CODES')
Check '2q. classify aligned sources are accepted' ((Get-BuilderRefusals $cb $cv 'orqentra-classify').Count -eq 0 -and (Get-SchemaRefusals $sc $ct @cargs).Count -eq 0 -and (Get-ClassifyAuthorityRefusals $cp $ClassifyProd $ct).Count -eq 0)
Check "2r. classify's DLQ builder claiming orqentra-resolve is refused" ((Get-BuilderRefusals $cb.Replace("DLQ_PRODUCER = 'orqentra-classify'", "DLQ_PRODUCER = 'orqentra-resolve'") $cv 'orqentra-classify').Count -gt 0)
Check '2s. the retired synonym re-added to the classify SCHEMA branch only is refused' ((Get-SchemaRefusals $sc.Replace('"SCHEMA_VALIDATION_FAILED"' + [char]10 + '            ]', '"SCHEMA_VALIDATION_FAILED",' + [char]10 + '              "CONNECTOR_UNDECLARED_EVENT_TYPE"' + [char]10 + '            ]') $ct @cargs).Count -gt 0)
Check '2t. a copied raw_event in the classify service is refused' ((Get-BuilderRefusals $cb ($cv + "`n// raw_event: event") 'orqentra-classify').Count -gt 0)
Check '2u. free-form failure_details in the classify service is refused' ((Get-BuilderRefusals $cb ($cv + "`nconst failure_details = 'x';") 'orqentra-classify').Count -gt 0)
Check '2v. a restored classify contract lookup / placeholder is refused' ((Get-ClassifyAuthorityRefusals $cp ($ClassifyProd + "`nexport class EventTypeContractService { private async lookupContract() { return null; } }") $ct).Count -gt 0)
Check '2w. a re-added permissive "is declared" check is refused' ((Get-ClassifyAuthorityRefusals $cp ($ClassifyProd + "`nconst ok = await this.c.isEventTypeDeclared(a, b, t);") $ct).Count -gt 0)
Check '2x. a pg dependency in classify package.json is refused' ((Get-ClassifyAuthorityRefusals $cp.Replace('"kafkajs": "^2.2.4",', '"kafkajs": "^2.2.4", "pg": "^8.11.0",') $ClassifyProd $ct).Count -gt 0)
Check '2y. a pg import in a classify production source is refused' ((Get-ClassifyAuthorityRefusals $cp ($ClassifyProd + "`nimport { Pool } from 'pg';") $ct).Count -gt 0)
Check '2z. a .query( call in a classify production source is refused' ((Get-ClassifyAuthorityRefusals $cp ($ClassifyProd + "`nawait this.pool.query('SELECT 1');") $ct).Count -gt 0)
Check '2za. the retired synonym re-added to classify production output is refused' ((Get-ClassifyAuthorityRefusals $cp ($ClassifyProd + "`nreason: 'CONNECTOR_UNDECLARED_EVENT_TYPE',") $ct).Count -gt 0)
Check "2zb. the retired synonym re-added to classify's DLQ vocabulary is refused" ((Get-ClassifyAuthorityRefusals $cp $ClassifyProd ($ct + "`n  'CONNECTOR_UNDECLARED_EVENT_TYPE',")).Count -gt 0)
Check '2zc. a classify read of connector declarations is refused' ((Get-ClassifyAuthorityRefusals $cp ($ClassifyProd + "`nconst sql = 'SELECT event_type_definitions FROM connectors';") $ct).Count -gt 0)
$eb = $src.EBuilder; $ev = $src.EService; $et = $src.ETypes
$eargs = @('orqentra-enrich', 'ENRICH_FAILURE_REASONS', 'ENRICH_FAILURE_DETAIL_CODES')
Check '3a. enrich aligned sources are accepted' ((Get-BuilderRefusals $eb $ev 'orqentra-enrich').Count -eq 0 -and (Get-SchemaRefusals $sc $et @eargs).Count -eq 0)
Check "3b. enrich's DLQ builder claiming orqentra-classify is refused" ((Get-BuilderRefusals $eb.Replace("DLQ_PRODUCER = 'orqentra-enrich'", "DLQ_PRODUCER = 'orqentra-classify'") $ev 'orqentra-enrich').Count -gt 0)
Check '3c. a weakened enrich branch (UES_VALIDATION_FAILURE dropped) is refused' ((Get-SchemaRefusals $sc.Replace('"SCHEMA_VALIDATION_FAILED",' + [char]10 + '              "UES_VALIDATION_FAILURE"', '"SCHEMA_VALIDATION_FAILED"') $et @eargs).Count -gt 0)
Check '3d. a copied raw_event in the enrich service is refused (raw_event_id alone is not)' ((Get-BuilderRefusals $eb ($ev + "`n      raw_event: event,") 'orqentra-enrich').Count -gt 0)
Check '3e. free-form failure_details in the enrich service is refused' ((Get-BuilderRefusals $eb ($ev + "`n      failure_details: errors.join('; '),") 'orqentra-enrich').Count -gt 0)
Check '3f. an enrich detail code added to the code but not the schema is refused' ((Get-SchemaRefusals $sc $et.Replace("'ues.resolution',", "'ues.resolution',`n  'ues.event_type',") @eargs).Count -gt 0)

Write-Host ''
Write-Host "pipeline-dlq-contract: $script:Pass passed, $script:Fail failed" -ForegroundColor $(if ($script:Fail -eq 0) { 'Green' } else { 'Red' })
if ($script:Fail -gt 0) { exit 1 }
exit 0
