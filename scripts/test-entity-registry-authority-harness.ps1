<#
.SYNOPSIS
    Build Order Step 13, S13-2 - DISPOSABLE real-PostgreSQL proof of the entity registry database authority:
    migrations/postgresql/V044__entity_registry_authority.sql, infra/docker/postgres/operator/orqentra_resolve_bootstrap.sql,
    infra/docker/postgres/operator/orqentra_resolve_grants.sql and the V044-conditional entity section of
    infra/docker/postgres/operator/orqentra_api_grants.sql.
.DESCRIPTION
    REAL DEVELOPMENT IS NEVER CONTACTED. A labelled postgres:16-alpine container on its own network (no published port,
    NO init mount - so V044 itself must create pg_trgm), per-run passwords (never printed), every statement through
    `docker exec` into that container, removed afterwards.

    PROVES, in order:
      0-2. pre-flight (V043 frozen, exactly one V044, no V045); a fresh cluster; F2a + scheduler bootstraps; Flyway
           V001 -> V043; the committed runtime grant scripts (the API entity section grants nothing before V044);
      3.   the empty-table refusal: one row in each entity table, and all three together, each REFUSES V044 before any
           change (no column, extension, function or Flyway row appears); a non-migration identity is refused;
      4.   pg_trgm already present (the container-init path) -> V044 applies, the extension is not duplicated;
      5.   Flyway applies exactly V044 (head 044, zero failed rows, validate clean, a second migrate is a no-op);
      6.   the exact post-V044 catalog shape: columns, constraints, indexes, triggers, guard function metadata, RLS;
      7.   the committed resolver bootstrap / grants and the API entity section: exact posture, exact column surface,
           API's pre-existing authority unchanged, idempotent re-runs, grants refused before V044;
      8-13. fixtures; cross-tenant FK refusals; exact source identity uniqueness; U1 / U2 / U3; the transition guard
           role matrix as the literal orqentra_resolve and orqentra_api logins (and as the owner); RLS with no context,
           org A and org B; the resolver's own DML capability and every denial;
      14.  pg_trgm bounded candidate retrieval uses the GIN index (Jaro-Winkler is NOT in PostgreSQL);
      15.  drift: the grant script normalizes extra privileges and refuses dangerous role drift; the bootstrap refuses;
      16.  the mutation matrix: each V044 / operator-script mutation is applied to a fresh template copy and caught.
#>
[CmdletBinding()]
param()
$ErrorActionPreference = 'Continue'
$RepoRoot   = Split-Path -Parent $PSScriptRoot
$Container  = 'orqentra-entity-authority-disposable'
$Network    = 'orqentra-entity-authority-net'
$Label      = 'orqentra.harness=entity-authority'
$Owner      = 'orqentra_dev'
$Db         = 'orqentra_entity_authority_test'
$T043       = 'orqentra_entity_t043_test'
$T044       = 'orqentra_entity_t044_test'
$Resolve    = 'orqentra_resolve'
$Api        = 'orqentra_api'
$DevPg      = 'orqentra-postgres'
$Operator   = Join-Path $RepoRoot 'infra\docker\postgres\operator'
$Migrations = Join-Path $RepoRoot 'migrations\postgresql'
$Bootstrap  = Join-Path $Operator 'orqentra_resolve_bootstrap.sql'
$Grants     = Join-Path $Operator 'orqentra_resolve_grants.sql'
$ApiGrants  = Join-Path $Operator 'orqentra_api_grants.sql'
$FenceBoot  = Join-Path $Operator 'orqentra_event_type_fence_grants.sql'
$SchedBoot  = Join-Path $Operator 'orqentra_scheduler_bootstrap.sql'
$V044       = Join-Path $Migrations 'V044__entity_registry_authority.sql'
$V043Sha    = 'bbd644872fc3b685ddcda3344a7384ce98464ab0bd48f6ab083eede5b2fa266d'
if ($Container -eq $DevPg -or $Db -notmatch '_test$' -or $T043 -notmatch '_test$' -or $T044 -notmatch '_test$' -or $Container -notmatch 'disposable$') {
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
$OwnerPw = NewPw; $ResolvePw = NewPw; $ApiPw = NewPw; $IngestPw = NewPw; $ValidatePw = NewPw

# -- SQL transport -------------------------------------------------------------
function OwnerSql {
    param([string]$Statement, [string]$Database = $Db)
    $env:PGPASSWORD = $OwnerPw
    $a = @('exec', '-e', 'PGPASSWORD', $Container, 'psql', '-h', '127.0.0.1', '-U', $Owner, '-d', $Database, '-v', 'ON_ERROR_STOP=1', '-qAt', '-c', $Statement)
    $out = (& docker @a 2>&1 | ForEach-Object { "$_" } | Out-String).Trim()
    $env:PGPASSWORD = $null
    return $out
}
function OwnerStdin {
    param([string]$Sql, [string]$Database = $Db)
    $env:PGPASSWORD = $OwnerPw
    $a = @('exec', '-e', 'PGPASSWORD', '-i', $Container, 'psql', '-h', '127.0.0.1', '-U', $Owner, '-d', $Database, '-v', 'ON_ERROR_STOP=1', '-f', '-')
    $out = @($Sql | & docker @a 2>&1 | ForEach-Object { "$_" }); $code = $LASTEXITCODE
    $env:PGPASSWORD = $null
    return [pscustomobject]@{ Output = ($out -join "`n"); ExitCode = $code }
}
# A DIRECT login over the container's network address (scram) - never the trusted loopback.
function RoleStdin {
    param([string]$Login, [string]$Password, [string]$Sql, [string]$Database = $Db)
    $env:PGPASSWORD = $Password
    $a = @('exec', '-e', 'PGPASSWORD', '-i', $Container, 'psql', '-h', $Container, '-U', $Login, '-d', $Database, '-v', 'ON_ERROR_STOP=1', '-f', '-')
    $out = @($Sql | & docker @a 2>&1 | ForEach-Object { "$_" }); $code = $LASTEXITCODE
    $env:PGPASSWORD = $null
    return [pscustomobject]@{ Output = ($out -join "`n"); ExitCode = $code }
}
function Flyway {
    param([string]$Command = 'migrate', [string]$Target, [string]$Database = $Db)
    $env:FLYWAY_PASSWORD = $OwnerPw
    $a = @('run', '--rm', '-e', 'FLYWAY_PASSWORD', '--network', $Network, '-v', "${Migrations}:/flyway/sql:ro", 'flyway/flyway:10',
           "-url=jdbc:postgresql://${Container}:5432/$Database", "-user=$Owner", '-connectRetries=10')
    if ($Target) { $a += "-target=$Target" }
    $a += $Command
    $out = @(& docker @a 2>&1 | ForEach-Object { "$_" }); $code = $LASTEXITCODE
    $env:FLYWAY_PASSWORD = $null
    return [pscustomobject]@{ Output = ($out -join "`n"); ExitCode = $code }
}
function Head { param([string]$Database = $Db) OwnerSql 'SELECT max(version) FROM flyway_schema_history WHERE success' $Database }
function FirstError { param([string]$Text) ($Text -split "`n" | Where-Object { $_ -match 'ERROR' } | Select-Object -First 1) }
function Ok { param($R) ($R.ExitCode -eq 0) }
function Refused { param($R, [string]$Pattern) (($R.ExitCode -ne 0) -and ($R.Output -match $Pattern)) }
function V044Text { [IO.File]::ReadAllText($V044) }
function NewDbFrom { param([string]$Name, [string]$Template) $null = OwnerSql "DROP DATABASE IF EXISTS $Name" 'postgres'; OwnerSql "CREATE DATABASE $Name TEMPLATE $Template" 'postgres' }
function DropDb { param([string]$Name) $null = OwnerSql "DROP DATABASE IF EXISTS $Name" 'postgres' }

function Remove-Disposable {
    $ids = & docker ps -aq --filter "label=$Label" 2>$null
    foreach ($id in @($ids)) { if ($id) { & docker rm -f $id 2>&1 | Out-Null } }
    $nets = & docker network ls -q --filter "label=$Label" 2>$null
    foreach ($n in @($nets)) { if ($n) { & docker network rm $n 2>&1 | Out-Null } }
}

# -- Fixed identifiers ---------------------------------------------------------
$OrgA = '5e130000-0000-4000-8000-0000000000a1'; $OrgB = '5e130000-0000-4000-8000-0000000000b2'
$ConnA1 = '5e13c000-0000-4000-8000-0000000000a1'; $ConnA2 = '5e13c000-0000-4000-8000-0000000000a2'; $ConnB1 = '5e13c000-0000-4000-8000-0000000000b1'
$EA1 = 'ent_5e13e000-0000-4000-8000-0000000000a1'; $EA2 = 'ent_5e13e000-0000-4000-8000-0000000000a2'
$EA3 = 'ent_5e13e000-0000-4000-8000-0000000000a3'; $EA4 = 'ent_5e13e000-0000-4000-8000-0000000000a4'
$EB1 = 'ent_5e13e000-0000-4000-8000-0000000000b1'
$AlX = '5e13a000-0000-4000-8000-0000000000a1'; $AlY = '5e13a000-0000-4000-8000-0000000000a2'
$AlZ = '5e13a000-0000-4000-8000-0000000000a3'; $AlB = '5e13a000-0000-4000-8000-0000000000b1'
$UserA = '5e13f000-0000-4000-8000-0000000000a1'
$Dg = 'v1:' + ('a' * 64)
function Fp { param([string]$Hex) 'v1:' + ($Hex * 64) }
$P1 = '5e13b000-0000-4000-8000-000000000001'   # pending  (A1,A2) alias X  F1
$PR = '5e13b000-0000-4000-8000-000000000002'   # rejected (A1,A3) alias Z  F3
$PA = '5e13b000-0000-4000-8000-000000000003'   # approved (A2,A3) alias Y  F4
$PS = '5e13b000-0000-4000-8000-000000000004'   # superseded (A3,A4) alias Z F5

$FixtureSql = @"
INSERT INTO organizations (id, name, slug, region, plan_id)
SELECT '$OrgA', 'Entity Harness Org A', 'entity-harness-a', 'eu-west', id FROM tenant_plans ORDER BY id LIMIT 1;
INSERT INTO organizations (id, name, slug, region, plan_id)
SELECT '$OrgB', 'Entity Harness Org B', 'entity-harness-b', 'eu-west', id FROM tenant_plans ORDER BY id LIMIT 1;
INSERT INTO users (id, organization_id, email, role) VALUES ('$UserA', '$OrgA', 'reviewer@entity-harness.invalid', 'admin');
INSERT INTO connectors (id, organization_id, connector_type, source_system, credential_ref, transport_mode, event_type_definitions) VALUES
  ('$ConnA1', '$OrgA', 'erp', 'odoo', 'vault://entity-harness/a1', 'polling',
    '[{"event_type":"sale_order_created","default_category":"commercial","default_subcategory":"sales","default_severity":"info"},{"event_type":"sale_order_confirmed","default_category":"commercial","default_subcategory":"sales","default_severity":"info"},{"event_type":"sale_order_cancelled","default_category":"commercial","default_subcategory":"sales","default_severity":"info"}]'::jsonb),
  ('$ConnA2', '$OrgA', 'erp', 'odoo', 'vault://entity-harness/a2', 'polling',
    '[{"event_type":"sale_order_created","default_category":"commercial","default_subcategory":"sales","default_severity":"info"},{"event_type":"sale_order_confirmed","default_category":"commercial","default_subcategory":"sales","default_severity":"info"},{"event_type":"sale_order_cancelled","default_category":"commercial","default_subcategory":"sales","default_severity":"info"}]'::jsonb),
  ('$ConnB1', '$OrgB', 'erp', 'odoo', 'vault://entity-harness/b1', 'polling',
    '[{"event_type":"sale_order_created","default_category":"commercial","default_subcategory":"sales","default_severity":"info"},{"event_type":"sale_order_confirmed","default_category":"commercial","default_subcategory":"sales","default_severity":"info"},{"event_type":"sale_order_cancelled","default_category":"commercial","default_subcategory":"sales","default_severity":"info"}]'::jsonb);
INSERT INTO entity_canonical (id, organization_id, name, name_key, type) VALUES
  ('$EA1', '$OrgA', 'Acme Trading', 'acme trading', 'party'),
  ('$EA2', '$OrgA', 'Acme Trading GmbH', 'acme trading gmbh', 'party'),
  ('$EA3', '$OrgA', 'Acme Traders', 'acme traders', 'party'),
  ('$EA4', '$OrgA', 'Steel Bracket', 'steel bracket', 'product'),
  ('$EB1', '$OrgB', 'Acme Trading', 'acme trading', 'party');
INSERT INTO entity_aliases (id, canonical_id, founding_canonical_id, organization_id, connector_id, source_system, source_model, source_id, confidence_score, link_method, subject_evidence_digest) VALUES
  ('$AlX', '$EA1', '$EA1', '$OrgA', '$ConnA1', 'odoo', 'res.partner', '1', 1.0, 'created', '$Dg'),
  ('$AlY', '$EA2', '$EA2', '$OrgA', '$ConnA2', 'odoo', 'res.partner', '7', 1.0, 'created', '$Dg'),
  ('$AlZ', '$EA3', '$EA3', '$OrgA', '$ConnA1', 'odoo', 'res.partner', '9', 1.0, 'created', '$Dg'),
  ('$AlB', '$EB1', '$EB1', '$OrgB', '$ConnB1', 'odoo', 'res.partner', '1', 1.0, 'created', '$Dg');
INSERT INTO entity_merge_proposals (id, organization_id, source_entity_id, target_entity_id, subject_alias_id, confidence_score, status, proposed_by, reviewed_by, reviewed_at, evidence_fingerprint, origin, superseded_at, superseded_reason) VALUES
  ('$P1', '$OrgA', '$EA2', '$EA1', '$AlY', 0.88, 'pending', 'system', NULL, NULL, '$(Fp '1')', 'canonical_birth', NULL, NULL),
  ('$PR', '$OrgA', '$EA3', '$EA1', '$AlZ', 0.81, 'rejected', 'system', '$UserA', now(), '$(Fp '3')', 'canonical_birth', NULL, NULL),
  ('$PA', '$OrgA', '$EA3', '$EA2', '$AlZ', 0.80, 'approved', 'system', '$UserA', now(), '$(Fp '4')', 'evidence_change', NULL, NULL),
  ('$PS', '$OrgA', '$EA4', '$EA3', '$AlZ', 0.77, 'superseded', 'system', NULL, NULL, '$(Fp '5')', 'canonical_birth', now(), 'evidence_changed');
"@

function InsertProposal {
    param([string]$Src, [string]$Tgt, [string]$Alias, [string]$FpHex, [string]$Status = 'pending', [string]$Org = $OrgA)
    $rev = if ($Status -in 'approved', 'rejected') { "'$UserA', now()" } else { 'NULL, NULL' }
    $sup = if ($Status -eq 'superseded') { "now(), 'evidence_changed'" } else { 'NULL, NULL' }
    "INSERT INTO entity_merge_proposals (organization_id, source_entity_id, target_entity_id, subject_alias_id, confidence_score, status, proposed_by, reviewed_by, reviewed_at, evidence_fingerprint, origin, superseded_at, superseded_reason) VALUES ('$Org', '$Src', '$Tgt', '$Alias', 0.8, '$Status', 'system', $rev, '$(Fp $FpHex)', 'canonical_birth', $sup);"
}
function Txn { param([string]$Body) "BEGIN;`n$Body`nROLLBACK;`n" }
function AsOrgA { param([string]$Body) Txn ("SELECT set_config('app.current_organization_id', '$OrgA', true);`n" + $Body) }

# -- Catalog shape (the exact post-V044 pin) -----------------------------------
$ShapeSql = @"
SELECT string_agg(x, E'\n' ORDER BY x) FROM (
  SELECT 'col|' || table_name || '.' || column_name || ':' || data_type || ':' || is_nullable || ':' || coalesce(column_default, '') AS x
    FROM information_schema.columns
   WHERE table_schema = 'public' AND table_name IN ('entity_canonical', 'entity_aliases', 'entity_merge_proposals')
  UNION ALL
  SELECT 'con|' || conrelid::regclass::text || '|' || conname || '|' || pg_get_constraintdef(oid)
    FROM pg_constraint WHERE conrelid IN ('public.entity_canonical'::regclass, 'public.entity_aliases'::regclass, 'public.entity_merge_proposals'::regclass)
  UNION ALL
  SELECT 'idx|' || indexdef FROM pg_indexes
   WHERE schemaname = 'public' AND tablename IN ('entity_canonical', 'entity_aliases', 'entity_merge_proposals')
  UNION ALL
  SELECT 'trg|' || pg_get_triggerdef(oid) FROM pg_trigger
   WHERE NOT tgisinternal AND tgrelid IN ('public.entity_canonical'::regclass, 'public.entity_aliases'::regclass, 'public.entity_merge_proposals'::regclass)
  UNION ALL
  SELECT 'fn|' || proname || '|definer=' || prosecdef::text || '|' || coalesce(array_to_string(proconfig, ','), '') || '|public_exec='
         || has_function_privilege('public', oid, 'EXECUTE')::text
    FROM pg_proc WHERE proname = 'entity_merge_proposal_guard_transition'
  UNION ALL
  SELECT 'rls|' || relname || '|' || relrowsecurity::text || '|' || relforcerowsecurity::text
    FROM pg_class WHERE oid IN ('public.entity_canonical'::regclass, 'public.entity_aliases'::regclass, 'public.entity_merge_proposals'::regclass)
  UNION ALL
  SELECT 'pol|' || polrelid::regclass::text || '|' || polname || '|' || polcmd::text || '|' || polpermissive::text || '|' || polroles::text
         || '|' || pg_get_expr(polqual, polrelid) || '|' || pg_get_expr(polwithcheck, polrelid)
    FROM pg_policy WHERE polrelid IN ('public.entity_canonical'::regclass, 'public.entity_aliases'::regclass, 'public.entity_merge_proposals'::regclass)
  UNION ALL
  SELECT 'ext|' || extname || '|' || extnamespace::regnamespace::text FROM pg_extension WHERE extname = 'pg_trgm'
) s
"@
$TenantExpr = "(organization_id = (NULLIF(current_setting('app.current_organization_id'::text, true), ''::text))::uuid)"
$ExpectedShape = (@(
'col|entity_aliases.canonical_id:text:NO:'
'col|entity_aliases.confidence_score:double precision:NO:'
'col|entity_aliases.connector_id:uuid:NO:'
'col|entity_aliases.created_at:timestamp with time zone:NO:now()'
'col|entity_aliases.founding_canonical_id:text:NO:'
'col|entity_aliases.id:uuid:NO:gen_random_uuid()'
'col|entity_aliases.link_method:text:NO:'
'col|entity_aliases.organization_id:uuid:NO:'
'col|entity_aliases.source_id:text:NO:'
'col|entity_aliases.source_model:text:NO:'
'col|entity_aliases.source_system:text:NO:'
'col|entity_aliases.subject_evidence_digest:text:NO:'
'col|entity_canonical.created_at:timestamp with time zone:NO:now()'
"col|entity_canonical.criticality:text:NO:'medium'::text"
'col|entity_canonical.department:text:YES:'
'col|entity_canonical.id:text:NO:'
'col|entity_canonical.merged_at:timestamp with time zone:YES:'
'col|entity_canonical.merged_into_id:text:YES:'
'col|entity_canonical.name:text:NO:'
'col|entity_canonical.name_key:text:NO:'
'col|entity_canonical.organization_id:uuid:NO:'
"col|entity_canonical.status:text:NO:'active'::text"
'col|entity_canonical.type:text:NO:'
'col|entity_canonical.updated_at:timestamp with time zone:NO:now()'
'col|entity_merge_proposals.confidence_score:double precision:NO:'
'col|entity_merge_proposals.created_at:timestamp with time zone:NO:now()'
'col|entity_merge_proposals.evidence_fingerprint:text:NO:'
"col|entity_merge_proposals.evidence_type:text:NO:'name_similarity'::text"
'col|entity_merge_proposals.id:uuid:NO:gen_random_uuid()'
'col|entity_merge_proposals.organization_id:uuid:NO:'
'col|entity_merge_proposals.origin:text:NO:'
'col|entity_merge_proposals.proposed_by:text:NO:'
'col|entity_merge_proposals.reviewed_at:timestamp with time zone:YES:'
'col|entity_merge_proposals.reviewed_by:uuid:YES:'
"col|entity_merge_proposals.status:text:NO:'pending'::text"
'col|entity_merge_proposals.subject_alias_id:uuid:NO:'
'col|entity_merge_proposals.superseded_at:timestamp with time zone:YES:'
'col|entity_merge_proposals.superseded_reason:text:YES:'
'col|entity_merge_proposals.target_entity_id:text:NO:'
'col|entity_merge_proposals.source_entity_id:text:NO:'
'con|entity_aliases|entity_aliases_canonical_fkey|FOREIGN KEY (organization_id, canonical_id) REFERENCES entity_canonical(organization_id, id)'
'con|entity_aliases|entity_aliases_confidence_score_check|CHECK (((confidence_score >= (0.0)::double precision) AND (confidence_score <= (1.0)::double precision)))'
'con|entity_aliases|entity_aliases_connector_fkey|FOREIGN KEY (organization_id, connector_id) REFERENCES connectors(organization_id, id)'
'con|entity_aliases|entity_aliases_founding_canonical_fkey|FOREIGN KEY (organization_id, founding_canonical_id) REFERENCES entity_canonical(organization_id, id)'
"con|entity_aliases|entity_aliases_link_method_check|CHECK ((link_method = ANY (ARRAY['created'::text, 'auto_linked'::text])))"
'con|entity_aliases|entity_aliases_organization_id_fkey|FOREIGN KEY (organization_id) REFERENCES organizations(id)'
'con|entity_aliases|entity_aliases_organization_id_id_key|UNIQUE (organization_id, id)'
'con|entity_aliases|entity_aliases_pkey|PRIMARY KEY (id)'
'con|entity_aliases|entity_aliases_source_id_check|CHECK (((char_length(source_id) >= 1) AND (char_length(source_id) <= 256)))'
'con|entity_aliases|entity_aliases_source_identity_key|UNIQUE (organization_id, connector_id, source_model, source_id)'
'con|entity_aliases|entity_aliases_source_model_check|CHECK (((char_length(source_model) >= 1) AND (char_length(source_model) <= 128)))'
"con|entity_aliases|entity_aliases_subject_evidence_digest_check|CHECK ((subject_evidence_digest ~ '^v[1-9][0-9]*:[0-9a-f]{64}`$'::text))"
"con|entity_canonical|entity_canonical_criticality_check|CHECK ((criticality = ANY (ARRAY['critical'::text, 'high'::text, 'medium'::text, 'low'::text])))"
"con|entity_canonical|entity_canonical_id_format_check|CHECK ((id ~ '^ent_[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}`$'::text))"
"con|entity_canonical|entity_canonical_lifecycle_check|CHECK ((((status = 'active'::text) AND (merged_into_id IS NULL) AND (merged_at IS NULL)) OR ((status = 'merged'::text) AND (merged_into_id IS NOT NULL) AND (merged_at IS NOT NULL))))"
'con|entity_canonical|entity_canonical_merged_into_fkey|FOREIGN KEY (organization_id, merged_into_id) REFERENCES entity_canonical(organization_id, id)'
'con|entity_canonical|entity_canonical_not_self_merged_check|CHECK (((merged_into_id IS NULL) OR (merged_into_id <> id)))'
'con|entity_canonical|entity_canonical_organization_id_fkey|FOREIGN KEY (organization_id) REFERENCES organizations(id)'
'con|entity_canonical|entity_canonical_organization_id_id_key|UNIQUE (organization_id, id)'
'con|entity_canonical|entity_canonical_pkey|PRIMARY KEY (id)'
"con|entity_canonical|entity_canonical_status_check|CHECK ((status = ANY (ARRAY['active'::text, 'merged'::text])))"
"con|entity_canonical|entity_canonical_type_check|CHECK ((type = ANY (ARRAY['equipment'::text, 'team'::text, 'location'::text, 'system'::text, 'person'::text, 'party'::text, 'product'::text])))"
'con|entity_merge_proposals|chk_different_entities|CHECK ((source_entity_id <> target_entity_id))'
'con|entity_merge_proposals|entity_merge_proposals_confidence_score_check|CHECK (((confidence_score >= (0.0)::double precision) AND (confidence_score <= (1.0)::double precision)))'
"con|entity_merge_proposals|entity_merge_proposals_evidence_fingerprint_check|CHECK ((evidence_fingerprint ~ '^v[1-9][0-9]*:[0-9a-f]{64}`$'::text))"
"con|entity_merge_proposals|entity_merge_proposals_evidence_type_check|CHECK ((evidence_type = 'name_similarity'::text))"
"con|entity_merge_proposals|entity_merge_proposals_lifecycle_check|CHECK ((((status = 'pending'::text) AND (reviewed_by IS NULL) AND (reviewed_at IS NULL) AND (superseded_at IS NULL) AND (superseded_reason IS NULL)) OR ((status = ANY (ARRAY['approved'::text, 'rejected'::text])) AND (reviewed_by IS NOT NULL) AND (reviewed_at IS NOT NULL) AND (superseded_at IS NULL) AND (superseded_reason IS NULL)) OR ((status = 'superseded'::text) AND (reviewed_by IS NULL) AND (reviewed_at IS NULL) AND (superseded_at IS NOT NULL) AND (superseded_reason IS NOT NULL))))"
'con|entity_merge_proposals|entity_merge_proposals_organization_id_fkey|FOREIGN KEY (organization_id) REFERENCES organizations(id)'
"con|entity_merge_proposals|entity_merge_proposals_origin_check|CHECK ((origin = ANY (ARRAY['canonical_birth'::text, 'evidence_change'::text])))"
'con|entity_merge_proposals|entity_merge_proposals_pkey|PRIMARY KEY (id)'
'con|entity_merge_proposals|entity_merge_proposals_reviewed_by_fkey|FOREIGN KEY (reviewed_by) REFERENCES users(id)'
'con|entity_merge_proposals|entity_merge_proposals_source_fkey|FOREIGN KEY (organization_id, source_entity_id) REFERENCES entity_canonical(organization_id, id)'
"con|entity_merge_proposals|entity_merge_proposals_status_check|CHECK ((status = ANY (ARRAY['pending'::text, 'approved'::text, 'rejected'::text, 'superseded'::text])))"
'con|entity_merge_proposals|entity_merge_proposals_subject_alias_fkey|FOREIGN KEY (organization_id, subject_alias_id) REFERENCES entity_aliases(organization_id, id)'
"con|entity_merge_proposals|entity_merge_proposals_superseded_reason_check|CHECK (((superseded_reason IS NULL) OR (superseded_reason = ANY (ARRAY['evidence_changed'::text, 'entity_merged'::text]))))"
'con|entity_merge_proposals|entity_merge_proposals_target_fkey|FOREIGN KEY (organization_id, target_entity_id) REFERENCES entity_canonical(organization_id, id)'
'idx|CREATE INDEX entity_canonical_candidate_idx ON public.entity_canonical USING btree (organization_id, type, status)'
'idx|CREATE INDEX entity_canonical_name_key_trgm_idx ON public.entity_canonical USING gin (name_key gin_trgm_ops)'
'idx|CREATE INDEX idx_entity_aliases_canonical_id ON public.entity_aliases USING btree (canonical_id)'
'idx|CREATE INDEX idx_entity_aliases_organization_id ON public.entity_aliases USING btree (organization_id)'
'idx|CREATE INDEX idx_entity_canonical_criticality ON public.entity_canonical USING btree (organization_id, criticality)'
'idx|CREATE INDEX idx_entity_canonical_organization_id ON public.entity_canonical USING btree (organization_id)'
'idx|CREATE INDEX idx_entity_canonical_type ON public.entity_canonical USING btree (organization_id, type)'
'idx|CREATE INDEX idx_entity_merge_proposals_organization_id ON public.entity_merge_proposals USING btree (organization_id)'
'idx|CREATE INDEX idx_entity_merge_proposals_source ON public.entity_merge_proposals USING btree (source_entity_id)'
'idx|CREATE INDEX idx_entity_merge_proposals_status ON public.entity_merge_proposals USING btree (organization_id, status)'
'idx|CREATE INDEX idx_entity_merge_proposals_target ON public.entity_merge_proposals USING btree (target_entity_id)'
'idx|CREATE UNIQUE INDEX entity_aliases_organization_id_id_key ON public.entity_aliases USING btree (organization_id, id)'
'idx|CREATE UNIQUE INDEX entity_aliases_pkey ON public.entity_aliases USING btree (id)'
'idx|CREATE UNIQUE INDEX entity_aliases_source_identity_key ON public.entity_aliases USING btree (organization_id, connector_id, source_model, source_id)'
'idx|CREATE UNIQUE INDEX entity_canonical_organization_id_id_key ON public.entity_canonical USING btree (organization_id, id)'
'idx|CREATE UNIQUE INDEX entity_canonical_pkey ON public.entity_canonical USING btree (id)'
'idx|CREATE UNIQUE INDEX entity_merge_proposals_evidence_key ON public.entity_merge_proposals USING btree (organization_id, LEAST((source_entity_id COLLATE "C"), (target_entity_id COLLATE "C")), GREATEST((source_entity_id COLLATE "C"), (target_entity_id COLLATE "C")), evidence_fingerprint)'
"idx|CREATE UNIQUE INDEX entity_merge_proposals_pending_alias_key ON public.entity_merge_proposals USING btree (organization_id, subject_alias_id) WHERE (status = 'pending'::text)"
"idx|CREATE UNIQUE INDEX entity_merge_proposals_pending_pair_key ON public.entity_merge_proposals USING btree (organization_id, LEAST((source_entity_id COLLATE `"C`"), (target_entity_id COLLATE `"C`")), GREATEST((source_entity_id COLLATE `"C`"), (target_entity_id COLLATE `"C`"))) WHERE (status = 'pending'::text)"
'idx|CREATE UNIQUE INDEX entity_merge_proposals_pkey ON public.entity_merge_proposals USING btree (id)'
'trg|CREATE TRIGGER entity_merge_proposal_guard_transition BEFORE UPDATE ON public.entity_merge_proposals FOR EACH ROW EXECUTE FUNCTION entity_merge_proposal_guard_transition()'
'trg|CREATE TRIGGER set_updated_at BEFORE UPDATE ON public.entity_canonical FOR EACH ROW EXECUTE FUNCTION trigger_set_updated_at()'
'fn|entity_merge_proposal_guard_transition|definer=false|search_path=pg_catalog|public_exec=false'
'rls|entity_aliases|true|true'
'rls|entity_canonical|true|true'
'rls|entity_merge_proposals|true|true'
"pol|entity_aliases|tenant_isolation|*|true|{0}|$TenantExpr|$TenantExpr"
"pol|entity_canonical|tenant_isolation|*|true|{0}|$TenantExpr|$TenantExpr"
"pol|entity_merge_proposals|tenant_isolation|*|true|{0}|$TenantExpr|$TenantExpr"
'ext|pg_trgm|public'
) | Sort-Object -CaseSensitive) -join "`n"
function Shape { param([string]$Database = $Db) (((OwnerSql $ShapeSql $Database) -replace "`r", '') -split "`n" | Sort-Object -CaseSensitive) -join "`n" }

# -- Role surfaces -------------------------------------------------------------
$PostureSql = "SELECT rolcanlogin || '|' || rolsuper || '|' || rolbypassrls || '|' || rolcreatedb || '|' || rolcreaterole || '|' || rolreplication || '|' || rolinherit || '|' || (SELECT count(*) FROM pg_auth_members m WHERE m.member = r.oid OR m.roleid = r.oid) FROM pg_roles r WHERE rolname = '$Resolve'"
$ExactPosture = 'true|false|false|false|false|false|false|0'
$OwnedSql = "SELECT (SELECT count(*) FROM pg_class WHERE relowner = r.oid) + (SELECT count(*) FROM pg_namespace WHERE nspowner = r.oid) + (SELECT count(*) FROM pg_proc WHERE proowner = r.oid) + (SELECT count(*) FROM pg_type WHERE typowner = r.oid) FROM pg_roles r WHERE rolname = '$Resolve'"
function ColSurface { param([string]$Role, [string]$Database = $Db, [string]$TableLike = '%')
    OwnerSql "SELECT coalesce(string_agg(table_name || '.' || column_name || ':' || privilege_type, ',' ORDER BY table_name, privilege_type, column_name), '') FROM information_schema.column_privileges WHERE grantee = '$Role' AND table_name LIKE '$TableLike'" $Database }
function TableSurface { param([string]$Role, [string]$Database = $Db, [string]$TableLike = '%')
    OwnerSql "SELECT coalesce(string_agg(c.relname || ':' || a.privilege_type, ',' ORDER BY c.relname, a.privilege_type), '') FROM pg_class c, LATERAL aclexplode(c.relacl) a JOIN pg_roles g ON g.oid = a.grantee WHERE g.rolname = '$Role' AND c.relname LIKE '$TableLike'" $Database }
function ResolveSurface { param([string]$Database = $Db) (ColSurface $Resolve $Database) + '#' + (TableSurface $Resolve $Database) }
$ExactResolveCols = (@(
'entity_aliases.canonical_id:INSERT','entity_aliases.confidence_score:INSERT','entity_aliases.connector_id:INSERT','entity_aliases.founding_canonical_id:INSERT',
'entity_aliases.id:INSERT','entity_aliases.link_method:INSERT','entity_aliases.organization_id:INSERT','entity_aliases.source_id:INSERT',
'entity_aliases.source_model:INSERT','entity_aliases.source_system:INSERT','entity_aliases.subject_evidence_digest:INSERT',
'entity_aliases.canonical_id:SELECT','entity_aliases.connector_id:SELECT','entity_aliases.id:SELECT','entity_aliases.organization_id:SELECT',
'entity_aliases.source_id:SELECT','entity_aliases.source_model:SELECT','entity_aliases.subject_evidence_digest:SELECT',
'entity_aliases.subject_evidence_digest:UPDATE',
'entity_canonical.id:INSERT','entity_canonical.name:INSERT','entity_canonical.name_key:INSERT','entity_canonical.organization_id:INSERT','entity_canonical.type:INSERT',
'entity_canonical.id:SELECT','entity_canonical.merged_into_id:SELECT','entity_canonical.name:SELECT','entity_canonical.name_key:SELECT',
'entity_canonical.organization_id:SELECT','entity_canonical.status:SELECT','entity_canonical.type:SELECT',
'entity_merge_proposals.confidence_score:INSERT','entity_merge_proposals.evidence_fingerprint:INSERT','entity_merge_proposals.evidence_type:INSERT',
'entity_merge_proposals.organization_id:INSERT','entity_merge_proposals.origin:INSERT','entity_merge_proposals.proposed_by:INSERT',
'entity_merge_proposals.source_entity_id:INSERT','entity_merge_proposals.subject_alias_id:INSERT','entity_merge_proposals.target_entity_id:INSERT',
'entity_merge_proposals.evidence_fingerprint:SELECT','entity_merge_proposals.id:SELECT','entity_merge_proposals.organization_id:SELECT',
'entity_merge_proposals.source_entity_id:SELECT','entity_merge_proposals.status:SELECT','entity_merge_proposals.subject_alias_id:SELECT',
'entity_merge_proposals.target_entity_id:SELECT',
'entity_merge_proposals.status:UPDATE','entity_merge_proposals.superseded_at:UPDATE','entity_merge_proposals.superseded_reason:UPDATE'
) -join ',')
$ExactResolveSurface = "$ExactResolveCols#"
$ExactApiEntityCols = (@(
'entity_aliases.canonical_id:SELECT','entity_aliases.confidence_score:SELECT','entity_aliases.connector_id:SELECT','entity_aliases.created_at:SELECT',
'entity_aliases.founding_canonical_id:SELECT','entity_aliases.id:SELECT','entity_aliases.link_method:SELECT','entity_aliases.organization_id:SELECT',
'entity_aliases.source_id:SELECT','entity_aliases.source_model:SELECT','entity_aliases.source_system:SELECT',
'entity_aliases.canonical_id:UPDATE',
'entity_canonical.created_at:SELECT','entity_canonical.criticality:SELECT','entity_canonical.department:SELECT','entity_canonical.id:SELECT',
'entity_canonical.merged_at:SELECT','entity_canonical.merged_into_id:SELECT','entity_canonical.name:SELECT','entity_canonical.name_key:SELECT',
'entity_canonical.organization_id:SELECT','entity_canonical.status:SELECT','entity_canonical.type:SELECT','entity_canonical.updated_at:SELECT',
'entity_canonical.merged_at:UPDATE','entity_canonical.merged_into_id:UPDATE','entity_canonical.status:UPDATE',
'entity_merge_proposals.confidence_score:SELECT','entity_merge_proposals.created_at:SELECT','entity_merge_proposals.evidence_type:SELECT',
'entity_merge_proposals.id:SELECT','entity_merge_proposals.organization_id:SELECT','entity_merge_proposals.origin:SELECT',
'entity_merge_proposals.proposed_by:SELECT','entity_merge_proposals.reviewed_at:SELECT','entity_merge_proposals.reviewed_by:SELECT',
'entity_merge_proposals.source_entity_id:SELECT','entity_merge_proposals.status:SELECT','entity_merge_proposals.subject_alias_id:SELECT',
'entity_merge_proposals.superseded_at:SELECT','entity_merge_proposals.superseded_reason:SELECT','entity_merge_proposals.target_entity_id:SELECT',
'entity_merge_proposals.reviewed_at:UPDATE','entity_merge_proposals.reviewed_by:UPDATE','entity_merge_proposals.status:UPDATE',
'entity_merge_proposals.superseded_at:UPDATE','entity_merge_proposals.superseded_reason:UPDATE'
) -join ',')
# Every grant API / ingest / validate / scheduler hold OUTSIDE the entity tables - must not move.
$OthersSql = @"
SELECT coalesce(string_agg(x, ',' ORDER BY x), '') FROM (
  SELECT g.rolname || ':' || c.relname || ':' || a.privilege_type AS x
    FROM pg_class c, LATERAL aclexplode(c.relacl) a JOIN pg_roles g ON g.oid = a.grantee
   WHERE g.rolname IN ('orqentra_api', 'orqentra_ingest', 'orqentra_validate', 'orqentra_scheduler') AND c.relname NOT LIKE 'entity%'
  UNION ALL
  SELECT g.rolname || ':' || c.relname || '.' || t.attname || ':' || a.privilege_type
    FROM pg_attribute t JOIN pg_class c ON c.oid = t.attrelid, LATERAL aclexplode(t.attacl) a JOIN pg_roles g ON g.oid = a.grantee
   WHERE g.rolname IN ('orqentra_api', 'orqentra_ingest', 'orqentra_validate', 'orqentra_scheduler') AND c.relname NOT LIKE 'entity%'
  UNION ALL
  SELECT rolname || ':' || rolcanlogin || rolsuper || rolbypassrls || rolinherit FROM pg_roles
   WHERE rolname IN ('orqentra_api', 'orqentra_ingest', 'orqentra_validate', 'orqentra_scheduler')) s
"@

function RunScript { param([string]$Path, [string]$Database = $Db) OwnerStdin ([IO.File]::ReadAllText($Path)) $Database }
# The cluster-wide role already exists (bootstrapped on the main database). Its bootstrap is NOT re-run in a copy: the
# bootstrap's drift check correctly treats CONNECT on another database of the cluster as drift (one database per
# cluster in real environments, as for the scheduler bootstrap), so only the two grant scripts are applied here.
function ApplyGrantsTo { param([string]$Database)
    $a = RunScript $ApiGrants $Database; $c = RunScript $Grants $Database
    return (($a.ExitCode -eq 0) -and ($c.ExitCode -eq 0)) }

# -- The behaviour suite: every safe property, as named booleans (used on main AND on every mutant) ---------
function TempGrant { param([string]$Sql, [string]$Database) $null = OwnerSql $Sql $Database }
function Behavior {
    param([string]$Database)
    $r = [ordered]@{}
    $asOwner = { param($b) OwnerStdin (Txn $b) $Database }
    $asRes = { param($b) RoleStdin $Resolve $ResolvePw (AsOrgA $b) $Database }
    $asApi = { param($b) RoleStdin $Api $ApiPw (AsOrgA $b) $Database }

    # Vocabulary, id format and canonical lifecycle
    $r['type party/product accepted'] = Ok (& $asOwner "INSERT INTO entity_canonical (id, organization_id, name, name_key, type) VALUES ('ent_5e13e000-0000-4000-8000-00000000aa01', '$OrgA', 'P', 'p', 'party'), ('ent_5e13e000-0000-4000-8000-00000000aa02', '$OrgA', 'Q', 'q', 'product');")
    $r['type customer refused'] = Refused (& $asOwner "INSERT INTO entity_canonical (id, organization_id, name, name_key, type) VALUES ('ent_5e13e000-0000-4000-8000-00000000aa03', '$OrgA', 'C', 'c', 'customer');") 'entity_canonical_type_check'
    $r['ent_proposed id refused'] = Refused (& $asOwner "INSERT INTO entity_canonical (id, organization_id, name, name_key, type) VALUES ('ent_proposed_5e13e000-0000-4000-8000-00000000aa04', '$OrgA', 'X', 'x', 'party');") 'entity_canonical_id_format_check'
    $r['active with merge metadata refused'] = Refused (& $asOwner "UPDATE entity_canonical SET merged_into_id = '$EA2' WHERE id = '$EA1';") 'entity_canonical_lifecycle_check'
    $r['self merge refused'] = Refused (& $asOwner "UPDATE entity_canonical SET status = 'merged', merged_into_id = id, merged_at = now() WHERE id = '$EA1';") 'not_self_merged'
    $r['cross-org merge target refused'] = Refused (& $asOwner "UPDATE entity_canonical SET status = 'merged', merged_into_id = '$EB1', merged_at = now() WHERE id = '$EA1';") 'merged_into_fkey'

    # Tenant-safe FKs
    $alias = { param($id, $canon, $found, $org, $conn) "INSERT INTO entity_aliases (id, canonical_id, founding_canonical_id, organization_id, connector_id, source_system, source_model, source_id, confidence_score, link_method, subject_evidence_digest) VALUES ('$id', '$canon', '$found', '$org', '$conn', 'odoo', 'res.partner', '555', 1.0, 'created', '$Dg');" }
    $r['cross-org alias canonical refused'] = Refused (& $asOwner (& $alias '5e13a000-0000-4000-8000-00000000aa01' $EB1 $EA1 $OrgA $ConnA1)) 'entity_aliases_canonical_fkey'
    $r['cross-org founding canonical refused'] = Refused (& $asOwner (& $alias '5e13a000-0000-4000-8000-00000000aa02' $EA1 $EB1 $OrgA $ConnA1)) 'entity_aliases_founding_canonical_fkey'
    $r['cross-org connector refused'] = Refused (& $asOwner (& $alias '5e13a000-0000-4000-8000-00000000aa03' $EA1 $EA1 $OrgA $ConnB1)) 'entity_aliases_connector_fkey'
    $r['cross-org proposal source refused'] = Refused (& $asOwner (InsertProposal $EB1 $EA1 $AlX '6')) 'entity_merge_proposals_source_fkey'
    $r['cross-org proposal target refused'] = Refused (& $asOwner (InsertProposal $EA1 $EB1 $AlX '6')) 'entity_merge_proposals_target_fkey'
    $r['cross-org subject alias refused'] = Refused (& $asOwner (InsertProposal $EA1 $EA3 $AlB '6')) 'entity_merge_proposals_subject_alias_fkey'

    # Exact source identity
    $ident = { param($id, $org, $conn, $model, $src, $canon) "INSERT INTO entity_aliases (id, canonical_id, founding_canonical_id, organization_id, connector_id, source_system, source_model, source_id, confidence_score, link_method, subject_evidence_digest) VALUES ('$id', '$canon', '$canon', '$org', '$conn', 'odoo', '$model', '$src', 1.0, 'created', '$Dg');" }
    $r['duplicate exact identity refused'] = Refused (& $asOwner (& $ident '5e13a000-0000-4000-8000-00000000ab01' $OrgA $ConnA1 'res.partner' '1' $EA2)) 'entity_aliases_source_identity_key'
    $r['other connector same id accepted'] = Ok (& $asOwner (& $ident '5e13a000-0000-4000-8000-00000000ab02' $OrgA $ConnA2 'res.partner' '1' $EA1))
    $r['other model same id accepted'] = Ok (& $asOwner (& $ident '5e13a000-0000-4000-8000-00000000ab03' $OrgA $ConnA1 'product.template' '1' $EA4))
    $r['other organization same id accepted'] = Ok (& $asOwner (& $ident '5e13a000-0000-4000-8000-00000000ab04' $OrgB $ConnB1 'product.template' '1' $EB1))

    # U1 / U2 / U3
    $r['U1 same evidence reversed after rejection refused'] = Refused (& $asOwner (InsertProposal $EA1 $EA3 $AlX '3')) 'entity_merge_proposals_evidence_key'
    $r['U1 same evidence same direction refused'] = Refused (& $asOwner (InsertProposal $EA3 $EA1 $AlZ '3' 'superseded')) 'entity_merge_proposals_evidence_key'
    $r['U2 second pending same pair refused'] = Refused (& $asOwner (InsertProposal $EA1 $EA2 $AlX '7')) 'entity_merge_proposals_pending_pair_key'
    $r['U3 second pending same alias refused'] = Refused (& $asOwner (InsertProposal $EA2 $EA4 $AlY '8')) 'entity_merge_proposals_pending_alias_key'
    $r['new evidence after rejection accepted'] = Ok (& $asOwner (InsertProposal $EA3 $EA1 $AlZ '9'))
    $r['pending without terminal history accepted'] = Ok (& $asOwner (InsertProposal $EA1 $EA4 $AlX 'b'))

    # Lifecycle consistency
    $r['approved without reviewer refused'] = Refused (& $asOwner "INSERT INTO entity_merge_proposals (organization_id, source_entity_id, target_entity_id, subject_alias_id, confidence_score, status, proposed_by, evidence_fingerprint, origin) VALUES ('$OrgA', '$EA1', '$EA4', '$AlX', 0.8, 'approved', 'system', '$(Fp 'c')', 'canonical_birth');") 'lifecycle_check'
    $r['superseded without reason refused'] = Refused (& $asOwner "INSERT INTO entity_merge_proposals (organization_id, source_entity_id, target_entity_id, subject_alias_id, confidence_score, status, proposed_by, evidence_fingerprint, origin, superseded_at) VALUES ('$OrgA', '$EA1', '$EA4', '$AlX', 0.8, 'superseded', 'system', '$(Fp 'd')', 'canonical_birth', now());") 'lifecycle_check'

    # The transition guard, as the literal runtime logins
    $sup = { param($reason) "UPDATE entity_merge_proposals SET status = 'superseded', superseded_at = now(), superseded_reason = '$reason' WHERE id = '$P1';" }
    $rev = { param($status) "UPDATE entity_merge_proposals SET status = '$status', reviewed_by = '$UserA', reviewed_at = now() WHERE id = '$P1';" }
    $x = & $asRes (& $sup 'evidence_changed');  $r['resolver supersede(evidence_changed) passes'] = (Ok $x) -and ($x.Output -match 'UPDATE 1')
    $r['resolver supersede(entity_merged) refused'] = Refused (& $asRes (& $sup 'entity_merged')) 'orqentra_resolve may only supersede'
    $r['resolver approve refused (privilege)'] = Refused (& $asRes (& $rev 'approved')) 'permission denied'
    TempGrant "GRANT UPDATE (reviewed_by, reviewed_at) ON entity_merge_proposals TO $Resolve" $Database
    $r['resolver approve refused (guard, with column privilege)'] = Refused (& $asRes (& $rev 'approved')) 'orqentra_resolve may only supersede'
    $r['resolver reject refused (guard, with column privilege)'] = Refused (& $asRes (& $rev 'rejected')) 'orqentra_resolve may only supersede'
    TempGrant "REVOKE UPDATE (reviewed_by, reviewed_at) ON entity_merge_proposals FROM $Resolve" $Database
    $x = & $asApi (& $rev 'approved');  $r['api approve passes'] = (Ok $x) -and ($x.Output -match 'UPDATE 1')
    $x = & $asApi (& $rev 'rejected');  $r['api reject passes'] = (Ok $x) -and ($x.Output -match 'UPDATE 1')
    $x = & $asApi (& $sup 'entity_merged'); $r['api supersede(entity_merged) passes'] = (Ok $x) -and ($x.Output -match 'UPDATE 1')
    $r['api supersede(evidence_changed) refused'] = Refused (& $asApi (& $sup 'evidence_changed')) 'orqentra_api may only'
    $r['owner (other role) transition refused'] = Refused (& $asOwner (& $rev 'approved')) 'may not change the status'
    foreach ($t in @(@('rejected', $PR), @('approved', $PA), @('superseded', $PS))) {
        $r["api mutating $($t[0]) refused"] = Refused (& $asApi "UPDATE entity_merge_proposals SET status = 'approved', reviewed_by = '$UserA', reviewed_at = now(), superseded_at = NULL, superseded_reason = NULL WHERE id = '$($t[1])';") 'terminal and immutable'
        $r["resolver mutating $($t[0]) refused"] = Refused (& $asRes "UPDATE entity_merge_proposals SET status = 'superseded', superseded_at = now(), superseded_reason = 'evidence_changed' WHERE id = '$($t[1])';") 'terminal and immutable'
    }
    TempGrant "GRANT UPDATE (confidence_score, evidence_fingerprint, subject_alias_id) ON entity_merge_proposals TO $Api" $Database
    $r['immutable field change refused (guard, with column privilege)'] = Refused (& $asApi "UPDATE entity_merge_proposals SET status = 'approved', reviewed_by = '$UserA', reviewed_at = now(), confidence_score = 0.99 WHERE id = '$P1';") 'cannot change'
    $r['attribution change refused (guard, with column privilege)'] = Refused (& $asApi "UPDATE entity_merge_proposals SET status = 'rejected', reviewed_by = '$UserA', reviewed_at = now(), subject_alias_id = '$AlZ' WHERE id = '$P1';") 'cannot change'
    TempGrant "REVOKE UPDATE (confidence_score, evidence_fingerprint, subject_alias_id) ON entity_merge_proposals FROM $Api" $Database

    # RLS
    $none = RoleStdin $Resolve $ResolvePw "SELECT 'n=' || (SELECT count(*) FROM entity_canonical) || '/' || (SELECT count(*) FROM entity_aliases) || '/' || (SELECT count(*) FROM entity_merge_proposals);" $Database
    $r['resolver sees nothing without context'] = (Ok $none) -and ($none.Output -match 'n=0/0/0')
    $a = RoleStdin $Resolve $ResolvePw (AsOrgA "SELECT 'a=' || string_agg(DISTINCT organization_id::text, ',') FROM entity_canonical;") $Database
    $r['resolver sees only org A under A'] = (Ok $a) -and ($a.Output -match "a=$OrgA") -and ($a.Output -notmatch $OrgB)
    $b = RoleStdin $Api $ApiPw (Txn "SELECT set_config('app.current_organization_id', '$OrgB', true); SELECT 'b=' || count(*) FROM entity_canonical WHERE organization_id = '$OrgA';") $Database
    $r['api under B sees no org A row'] = (Ok $b) -and ($b.Output -match 'b=0')
    $r['resolver cannot insert org B row under A'] = Refused (& $asRes "INSERT INTO entity_canonical (id, organization_id, name, name_key, type) VALUES ('ent_5e13e000-0000-4000-8000-00000000aa05', '$OrgB', 'B', 'b', 'party');") 'row-level security'

    # Schema facts a mutation could remove
    $r['pg_trgm in public'] = ((OwnerSql "SELECT count(*) FROM pg_extension WHERE extname = 'pg_trgm' AND extnamespace = 'public'::regnamespace" $Database) -eq '1')
    $r['trigram GIN index present'] = ((OwnerSql "SELECT count(*) FROM pg_indexes WHERE indexname = 'entity_canonical_name_key_trgm_idx' AND indexdef LIKE '%gin (name_key gin_trgm_ops)%'" $Database) -eq '1')
    $r['candidate support index present'] = ((OwnerSql "SELECT count(*) FROM pg_indexes WHERE indexname = 'entity_canonical_candidate_idx' AND indexdef LIKE '%(organization_id, type, status)%'" $Database) -eq '1')
    $r['FORCE RLS on all three'] = ((OwnerSql "SELECT count(*) FROM pg_class WHERE relname IN ('entity_canonical', 'entity_aliases', 'entity_merge_proposals') AND relrowsecurity AND relforcerowsecurity" $Database) -eq '3')
    $r['guard is SECURITY INVOKER with fixed search_path'] = ((OwnerSql "SELECT count(*) FROM pg_proc WHERE proname = 'entity_merge_proposal_guard_transition' AND NOT prosecdef AND proconfig = ARRAY['search_path=pg_catalog']" $Database) -eq '1')
    return $r
}
function Failed { param($Map) @($Map.Keys | Where-Object { -not $Map[$_] }) }

try {
    Write-Host ''
    Write-Host '=== 0. Pre-flight ===' -ForegroundColor Cyan
    foreach ($f in $Bootstrap, $Grants, $ApiGrants, $FenceBoot, $SchedBoot, $V044) { Check "present: $(Split-Path -Leaf $f)" (Test-Path -LiteralPath $f) }
    Check 'V043 is the frozen bytes' ((Get-FileHash -LiteralPath (Join-Path $Migrations 'V043__scheduler_enumeration_policy.sql') -Algorithm SHA256).Hash.ToLowerInvariant() -eq $V043Sha)
    Check 'exactly one V044 file' (@(Get-ChildItem -LiteralPath $Migrations -Filter 'V044__*').Count -eq 1)
    Check 'no V045 exists' (@(Get-ChildItem -LiteralPath $Migrations -Filter 'V045*').Count -eq 0)
    Write-Host "  V044 SHA-256: $((Get-FileHash -LiteralPath $V044 -Algorithm SHA256).Hash.ToLowerInvariant())"
    if ($script:Failures -gt 0) { throw 'Pre-flight failed.' }
    Remove-Disposable

    Write-Host ''
    Write-Host '=== 1. Disposable cluster (no published port, no init mount) ===' -ForegroundColor Cyan
    & docker network create --label $Label $Network 2>&1 | Out-Null
    $env:POSTGRES_PASSWORD = $OwnerPw
    $startedId = (& docker run -d --name $Container --label $Label --network $Network `
        -e "POSTGRES_USER=$Owner" -e 'POSTGRES_PASSWORD' -e "POSTGRES_DB=$Db" postgres:16-alpine 2>&1 | ForEach-Object { "$_" } | Out-String).Trim()
    $env:POSTGRES_PASSWORD = $null
    $ready = $false
    for ($i = 0; $i -lt 90 -and -not $ready; $i++) { Start-Sleep -Milliseconds 1000; $ready = ((OwnerSql 'SELECT 1') -eq '1') }
    Check 'disposable cluster accepts connections' $ready
    $ports = (& docker inspect -f '{{json .HostConfig.PortBindings}}' $Container 2>&1 | ForEach-Object { "$_" } | Out-String).Trim()
    Check 'the container spoken to is the one this run started' ($startedId -and ((& docker inspect -f '{{.Id}}' $Container 2>$null) -eq $startedId))
    Check "the container publishes no host port (found $ports)" ($ports -in '{}', 'null')
    Check 'the cluster is fresh: no orqentra database, no resolver role, no pg_trgm' (((OwnerSql "SELECT count(*) FROM pg_database WHERE datname = 'orqentra'") -eq '0') -and ((OwnerSql "SELECT count(*) FROM pg_roles WHERE rolname = '$Resolve'") -eq '0') -and ((OwnerSql "SELECT count(*) FROM pg_extension WHERE extname = 'pg_trgm'") -eq '0'))
    Check 'the migration identity is the SUPERUSER cluster owner (repository convention)' ((OwnerSql "SELECT rolsuper FROM pg_roles WHERE rolname = current_user") -eq 't')
    if ($script:Failures -gt 0) { throw 'Refusing to continue: the cluster is not provably disposable.' }

    Write-Host ''
    Write-Host '=== 2. F2a + scheduler bootstraps, Flyway V001 -> V043, runtime roles, committed grants ===' -ForegroundColor Cyan
    Check 'committed F2a fence-owner bootstrap' (Ok (RunScript $FenceBoot))
    Check 'committed scheduler bootstrap' (Ok (RunScript $SchedBoot))
    $fw = Flyway -Target '043'
    Check 'Flyway V001 -> V043' (($fw.ExitCode -eq 0) -and ((Head) -eq '043')) (FirstError $fw.Output)
    $null = OwnerStdin @"
CREATE ROLE orqentra_api      LOGIN NOSUPERUSER NOBYPASSRLS NOCREATEDB NOCREATEROLE NOREPLICATION NOINHERIT PASSWORD '$ApiPw';
CREATE ROLE orqentra_ingest   LOGIN NOSUPERUSER NOBYPASSRLS NOCREATEDB NOCREATEROLE NOREPLICATION NOINHERIT PASSWORD '$IngestPw';
CREATE ROLE orqentra_validate LOGIN NOSUPERUSER NOBYPASSRLS NOCREATEDB NOCREATEROLE NOREPLICATION NOINHERIT PASSWORD '$ValidatePw';
"@
    foreach ($s in 'orqentra_ingest_grants.sql', 'orqentra_validate_grants.sql', 'orqentra_scheduler_grants.sql') {
        Check "committed $s applied unmodified" (Ok (RunScript (Join-Path $Operator $s)))
    }
    $ag = RunScript $ApiGrants
    Check 'committed orqentra_api_grants.sql applies at V043' (Ok $ag) (FirstError $ag.Output)
    Check '  ... its entity section grants nothing before V044 (NOTICE)' (($ag.Output -match 'V044 is not applied') -and ((ColSurface $Api $Db 'entity%') -eq '') -and ((TableSurface $Api $Db 'entity%') -eq ''))
    $othersBefore = OwnerSql $OthersSql
    $null = OwnerSql "CREATE DATABASE $T043 TEMPLATE $Db" 'postgres'
    Check "template copy at V043 created ($T043)" ((Head $T043) -eq '043')

    Write-Host ''
    Write-Host '=== 3. The empty-table refusal (before any change) and the migration identity ===' -ForegroundColor Cyan
    $preShape = OwnerSql "SELECT count(*) FROM information_schema.columns WHERE table_name IN ('entity_canonical', 'entity_aliases', 'entity_merge_proposals')"
    $seedRows = @{
        'entity_canonical'       = "INSERT INTO entity_canonical (id, organization_id, name, type) SELECT 'ent_legacy_1', id, 'Legacy', 'equipment' FROM organizations LIMIT 1;"
        'entity_aliases'         = "INSERT INTO entity_aliases (canonical_id, organization_id, source_system, source_id, confidence_score) SELECT 'ent_legacy_1', id, 'odoo', '1', 1.0 FROM organizations LIMIT 1;"
        'entity_merge_proposals' = "INSERT INTO entity_merge_proposals (organization_id, source_entity_id, target_entity_id, confidence_score, proposed_by) SELECT id, 'ent_legacy_1', 'ent_legacy_2', 0.8, 'system' FROM organizations LIMIT 1;"
    }
    $null = OwnerSql "INSERT INTO organizations (id, name, slug, region, plan_id) SELECT '$OrgA', 'Guard Org', 'guard-org', 'eu-west', id FROM tenant_plans ORDER BY id LIMIT 1"
    foreach ($case in @(@('entity_canonical'), @('entity_aliases'), @('entity_merge_proposals'), @('entity_canonical', 'entity_aliases', 'entity_merge_proposals'))) {
        $caseLabel = $case -join ' + '
        # session_replication_role = replica disables the FK triggers, so each table can hold a row on its own.
        $null = OwnerStdin ("SET session_replication_role = replica;`n" + (($case | ForEach-Object { $seedRows[$_] }) -join "`n"))
        $tryIt = OwnerStdin ("BEGIN;`n" + (V044Text) + "`nCOMMIT;`n")
        Check "V044 REFUSES with rows in: $caseLabel" (Refused $tryIt 'is not empty') (FirstError $tryIt.Output)
        Check "  ... nothing changed ($caseLabel): columns, extension, function, constraint" (((OwnerSql "SELECT count(*) FROM information_schema.columns WHERE table_name IN ('entity_canonical', 'entity_aliases', 'entity_merge_proposals')") -eq $preShape) -and ((OwnerSql "SELECT count(*) FROM pg_extension WHERE extname = 'pg_trgm'") -eq '0') -and ((OwnerSql "SELECT count(*) FROM pg_proc WHERE proname = 'entity_merge_proposal_guard_transition'") -eq '0') -and ((OwnerSql "SELECT count(*) FROM pg_constraint WHERE conname = 'uq_entity_alias_source'") -eq '1'))
        if ($caseLabel -eq 'entity_canonical') {
            $fwBad = Flyway
            Check 'Flyway with a non-empty table fails and records no V044 row' (($fwBad.ExitCode -ne 0) -and ((OwnerSql "SELECT count(*) FROM flyway_schema_history WHERE version = '044'") -eq '0') -and ((Head) -eq '043')) (FirstError $fwBad.Output)
        }
        $null = OwnerStdin "SET session_replication_role = replica; DELETE FROM entity_merge_proposals; DELETE FROM entity_aliases; DELETE FROM entity_canonical;"
    }
    $null = OwnerSql "DELETE FROM organizations WHERE id = '$OrgA'"
    $asApi = RoleStdin $Api $ApiPw ("BEGIN;`n" + (V044Text) + "`nROLLBACK;`n")
    Check 'V044 run by a non-migration identity (orqentra_api) is refused' (Refused $asApi 'must run as the migration identity') (FirstError $asApi.Output)

    Write-Host ''
    Write-Host '=== 4. pg_trgm already present (the container-init path) ===' -ForegroundColor Cyan
    $pre = 'orqentra_entity_pretrgm_test'
    $null = NewDbFrom $pre $T043
    $null = OwnerSql 'CREATE EXTENSION pg_trgm' $pre
    $applied = OwnerStdin ("BEGIN;`n" + (V044Text) + "`nCOMMIT;`n") $pre
    Check 'V044 applies when pg_trgm already exists' (Ok $applied) (FirstError $applied.Output)
    Check '  ... exactly one pg_trgm extension, in public' ((OwnerSql "SELECT count(*) || '|' || string_agg(extnamespace::regnamespace::text, ',') FROM pg_extension WHERE extname = 'pg_trgm'" $pre) -eq '1|public')
    DropDb $pre

    Write-Host ''
    Write-Host '=== 5. Flyway applies exactly V044 ===' -ForegroundColor Cyan
    $fw = Flyway
    Check 'Flyway migrate -> head 044' (($fw.ExitCode -eq 0) -and ((Head) -eq '044')) (FirstError $fw.Output)
    Check 'V044 recorded exactly once, successfully' ((OwnerSql "SELECT count(*) || '|' || bool_and(success) FROM flyway_schema_history WHERE version = '044'") -eq '1|true')
    Check 'zero failed migration rows' ((OwnerSql 'SELECT count(*) FROM flyway_schema_history WHERE NOT success') -eq '0')
    $val = Flyway 'validate'
    Check 'flyway validate is clean' ($val.ExitCode -eq 0) (FirstError $val.Output)
    $rows = OwnerSql 'SELECT count(*) FROM flyway_schema_history'
    $again = Flyway
    Check 'a second migrate applies nothing' (($again.ExitCode -eq 0) -and ((OwnerSql 'SELECT count(*) FROM flyway_schema_history') -eq $rows) -and ((Head) -eq '044'))
    Check 'pg_trgm was created by V044 itself (no init mount)' ((OwnerSql "SELECT count(*) FROM pg_extension WHERE extname = 'pg_trgm' AND extnamespace = 'public'::regnamespace") -eq '1')
    $null = OwnerSql "CREATE DATABASE $T044 TEMPLATE $Db" 'postgres'
    Check "template copy at V044 created ($T044)" ((Head $T044) -eq '044')

    Write-Host ''
    Write-Host '=== 6. The exact post-V044 catalog shape ===' -ForegroundColor Cyan
    $shape = Shape
    Check 'columns, constraints, indexes, triggers, guard metadata, RLS, policies and pg_trgm are exactly the pin' ($shape -ceq $ExpectedShape) ((Compare-Object ($ExpectedShape -split "`n") ($shape -split "`n") | ForEach-Object { "$($_.SideIndicator) $($_.InputObject)" }) -join ' || ')
    Check 'the retired V009 key is gone' ((OwnerSql "SELECT count(*) FROM pg_constraint WHERE conname = 'uq_entity_alias_source'") -eq '0')

    Write-Host ''
    Write-Host '=== 7. Resolver bootstrap / grants and the API entity section ===' -ForegroundColor Cyan
    $gEarly = RunScript $Grants $T043
    Check 'the resolver grant script REFUSES before V044 (no role yet)' (Refused $gEarly 'does not exist')
    $b1 = RunScript $Bootstrap
    Check 'committed bootstrap creates the role' (Ok $b1) (FirstError $b1.Output)
    Check '  ... exact posture LOGIN NOSUPERUSER NOBYPASSRLS NOCREATEDB NOCREATEROLE NOREPLICATION NOINHERIT, no membership' ((OwnerSql $PostureSql) -eq $ExactPosture)
    Check '  ... owns nothing, holds nothing yet, no password set by the bootstrap' (((OwnerSql $OwnedSql) -eq '0') -and ((ResolveSurface) -eq '#') -and ((OwnerSql "SELECT rolpassword IS NULL FROM pg_authid WHERE rolname = '$Resolve'") -eq 't'))
    $gPre = RunScript $Grants $T043
    Check 'the resolver grant script REFUSES before V044 (role present)' (Refused $gPre 'V044 is not applied')
    $g1 = RunScript $Grants
    Check 'committed resolver grants apply' (Ok $g1) (FirstError $g1.Output)
    Check '  ... the exact column matrix, no table-level privilege' ((ResolveSurface) -eq $ExactResolveSurface) (ResolveSurface)
    Check '  ... CONNECT + USAGE, no schema CREATE' (((OwnerSql "SELECT has_database_privilege('$Resolve', current_database(), 'CONNECT') AND has_schema_privilege('$Resolve', 'public', 'USAGE') AND NOT has_schema_privilege('$Resolve', 'public', 'CREATE')") -eq 't'))
    Check '  ... no DELETE / TRUNCATE / REFERENCES / TRIGGER anywhere' ((OwnerSql "SELECT count(*) FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace WHERE n.nspname = 'public' AND c.relkind = 'r' AND (has_table_privilege('$Resolve', c.oid, 'DELETE') OR has_table_privilege('$Resolve', c.oid, 'TRUNCATE') OR has_any_column_privilege('$Resolve', c.oid, 'REFERENCES') OR has_table_privilege('$Resolve', c.oid, 'TRIGGER'))") -eq '0')
    Check 'bootstrap + grants re-run idempotently' ((Ok (RunScript $Bootstrap)) -and (Ok (RunScript $Grants)) -and ((ResolveSurface) -eq $ExactResolveSurface) -and ((OwnerSql $PostureSql) -eq $ExactPosture))
    $ag2 = RunScript $ApiGrants
    Check 'committed orqentra_api_grants.sql applies at V044' (Ok $ag2) (FirstError $ag2.Output)
    Check '  ... API entity authority is exactly the S13-6 column matrix' (((ColSurface $Api $Db 'entity%') -eq $ExactApiEntityCols) -and ((TableSurface $Api $Db 'entity%') -eq '')) (ColSurface $Api $Db 'entity%')
    Check '  ... API never reads subject_evidence_digest or evidence_fingerprint' ((OwnerSql "SELECT has_column_privilege('$Api', 'entity_aliases', 'subject_evidence_digest', 'SELECT') OR has_column_privilege('$Api', 'entity_merge_proposals', 'evidence_fingerprint', 'SELECT')") -eq 'f')
    Check '  ... every non-entity grant of api / ingest / validate / scheduler is unchanged' ((OwnerSql $OthersSql) -eq $othersBefore)
    Check '  ... the API grant script re-runs idempotently' ((Ok (RunScript $ApiGrants)) -and ((ColSurface $Api $Db 'entity%') -eq $ExactApiEntityCols) -and ((OwnerSql $OthersSql) -eq $othersBefore))
    Check 'the resolver grant script left the API untouched, and vice versa' (((ResolveSurface) -eq $ExactResolveSurface) -and ((ColSurface $Api $Db 'entity%') -eq $ExactApiEntityCols))
    $null = OwnerSql "ALTER ROLE $Resolve PASSWORD '$ResolvePw'"
    Check 'the bootstrap tolerates a password it never reads' (Ok (RunScript $Bootstrap))

    Write-Host ''
    Write-Host '=== 8-13. Fixtures, tenant FKs, identity, U1/U2/U3, transition matrix, RLS ===' -ForegroundColor Cyan
    $fx = OwnerStdin $FixtureSql
    Check 'fixtures (two organizations, three connectors, canonicals, aliases, four proposals)' (Ok $fx) (FirstError $fx.Output)
    $beh = Behavior $Db
    foreach ($k in $beh.Keys) { Check $k ([bool]$beh[$k]) }
    Check 'temporary guard-probe grants were removed again' (((ResolveSurface) -eq $ExactResolveSurface) -and ((ColSurface $Api $Db 'entity%') -eq $ExactApiEntityCols))

    Write-Host ''
    Write-Host '=== 13b. The resolver''s own DML path, and every denial ===' -ForegroundColor Cyan
    $flow = RoleStdin $Resolve $ResolvePw (AsOrgA @"
INSERT INTO entity_canonical (id, organization_id, name, name_key, type) VALUES ('ent_5e13e000-0000-4000-8000-0000000000c1', '$OrgA', 'Acme Trade', 'acme trade', 'party');
INSERT INTO entity_aliases (id, canonical_id, founding_canonical_id, organization_id, connector_id, source_system, source_model, source_id, confidence_score, link_method, subject_evidence_digest)
  VALUES ('5e13a000-0000-4000-8000-0000000000c1', 'ent_5e13e000-0000-4000-8000-0000000000c1', 'ent_5e13e000-0000-4000-8000-0000000000c1', '$OrgA', '$ConnA2', 'odoo', 'res.partner', '42', 1.0, 'created', '$Dg');
INSERT INTO entity_merge_proposals (organization_id, source_entity_id, target_entity_id, subject_alias_id, confidence_score, proposed_by, evidence_fingerprint, origin)
  VALUES ('$OrgA', 'ent_5e13e000-0000-4000-8000-0000000000c1', '$EA3', '5e13a000-0000-4000-8000-0000000000c1', 0.9, 'system', '$(Fp 'e')', 'canonical_birth') ON CONFLICT DO NOTHING;
SELECT id FROM entity_aliases WHERE organization_id = '$OrgA' AND connector_id = '$ConnA1' AND source_model = 'res.partner' AND source_id = '1' FOR UPDATE;
UPDATE entity_aliases SET subject_evidence_digest = 'v1:$('b' * 64)' WHERE id = '$AlX' AND subject_evidence_digest = '$Dg';
SELECT id FROM entity_merge_proposals WHERE organization_id = '$OrgA' AND subject_alias_id = '$AlY' AND status = 'pending' FOR UPDATE;
"@)
    Check 'resolver: canonical + alias + proposal (ON CONFLICT DO NOTHING) + alias / proposal row locks + digest update' ((Ok $flow) -and ($flow.Output -match 'UPDATE 1')) (FirstError $flow.Output)
    foreach ($d in @(
        @('DELETE a canonical', "DELETE FROM entity_canonical WHERE id = '$EA1';"),
        @('TRUNCATE proposals', 'TRUNCATE entity_merge_proposals;'),
        @('read department (not in its matrix)', 'SELECT department FROM entity_canonical;'),
        @('SELECT * on aliases', 'SELECT * FROM entity_aliases;'),
        @('rename a canonical', "UPDATE entity_canonical SET name = 'x' WHERE id = '$EA1';"),
        @('move an alias', "UPDATE entity_aliases SET canonical_id = '$EA2' WHERE id = '$AlX';"),
        @('set reviewed_by', "UPDATE entity_merge_proposals SET reviewed_by = '$UserA' WHERE id = '$P1';"),
        @('write connectors', "UPDATE connectors SET enabled = false WHERE id = '$ConnA1';"),
        @('read audit_log', 'SELECT count(*) FROM audit_log;'),
        @('create a table', 'CREATE TABLE public.resolver_owned (x int);'),
        @('SET ROLE orqentra_api', 'SET ROLE orqentra_api;'))) {
        Check "resolver DENIED: $($d[0])" (Refused (RoleStdin $Resolve $ResolvePw (AsOrgA $d[1])) 'permission denied|must be member|must be able')
    }

    Write-Host ''
    Write-Host '=== 14. pg_trgm bounded candidate retrieval (Jaro-Winkler is NOT in PostgreSQL) ===' -ForegroundColor Cyan
    $cand = RoleStdin $Resolve $ResolvePw (AsOrgA @"
SET LOCAL pg_trgm.similarity_threshold = 0.3;
SET LOCAL enable_seqscan = off;
EXPLAIN (COSTS OFF) SELECT id, name_key FROM entity_canonical WHERE organization_id = '$OrgA' AND type = 'party' AND status = 'active' AND name_key % 'acme trading' ORDER BY similarity(name_key, 'acme trading') DESC, id ASC LIMIT 50;
SELECT 'cand=' || string_agg(id, ',' ORDER BY s DESC, id) FROM (SELECT id, similarity(name_key, 'acme trading') AS s FROM entity_canonical WHERE organization_id = '$OrgA' AND type = 'party' AND status = 'active' AND name_key % 'acme trading' ORDER BY s DESC, id ASC LIMIT 50) q;
"@)
    Check 'the bounded candidate query runs as the resolver, index-backed, with LIMIT 50' ((Ok $cand) -and ($cand.Output -match 'Limit') -and ($cand.Output -match 'Index Scan|Bitmap Index Scan')) (FirstError $cand.Output)
    $gin = OwnerStdin (Txn "SET LOCAL enable_seqscan = off;`nEXPLAIN (COSTS OFF) SELECT id FROM entity_canonical WHERE name_key % 'acme trading';")
    Check '  ... the trigram predicate is served by the GIN index entity_canonical_name_key_trgm_idx' ((Ok $gin) -and ($gin.Output -match 'Bitmap Index Scan on entity_canonical_name_key_trgm_idx')) (($gin.Output -split "`n" | Select-Object -First 6) -join ' / ')
    Check '  ... it is tenant- and type-bounded (org A parties only, never org B or the product)' (($cand.Output -match "cand=$EA1") -and ($cand.Output -notmatch $EB1) -and ($cand.Output -notmatch $EA4))
    Check 'no Jaro-Winkler / fuzzystrmatch function exists in the database' ((OwnerSql "SELECT count(*) FROM pg_proc WHERE proname ILIKE '%jaro%' OR proname ILIKE '%winkler%'") -eq '0')

    Write-Host ''
    Write-Host '=== 15. Drift: normalized by the grant script, refused by the bootstrap ===' -ForegroundColor Cyan
    foreach ($drift in @(
        @('table-level UPDATE on entity_canonical', "GRANT UPDATE ON entity_canonical TO $Resolve"),
        @('DELETE on entity_aliases', "GRANT DELETE ON entity_aliases TO $Resolve"),
        @('SELECT department', "GRANT SELECT (department) ON entity_canonical TO $Resolve"),
        @('UPDATE reviewed_by', "GRANT UPDATE (reviewed_by) ON entity_merge_proposals TO $Resolve"),
        @('SELECT on connectors', "GRANT SELECT ON connectors TO $Resolve"),
        @('schema CREATE', "GRANT CREATE ON SCHEMA public TO $Resolve"))) {
        $null = OwnerSql $drift[1]
        $bd = RunScript $Bootstrap
        Check "bootstrap REFUSES drift: $($drift[0])" (Refused $bd 'outside the approved resolver surface') (FirstError $bd.Output)
        $gd = RunScript $Grants
        Check "grant script NORMALIZES drift: $($drift[0])" ((Ok $gd) -and ((ResolveSurface) -eq $ExactResolveSurface) -and ((OwnerSql "SELECT has_schema_privilege('$Resolve', 'public', 'CREATE')") -eq 'f'))
    }
    foreach ($drift in @(
        @('BYPASSRLS', "ALTER ROLE $Resolve BYPASSRLS", "ALTER ROLE $Resolve NOBYPASSRLS", 'NOBYPASSRLS|BYPASSRLS'),
        @('SUPERUSER', "ALTER ROLE $Resolve SUPERUSER", "ALTER ROLE $Resolve NOSUPERUSER", 'SUPERUSER'),
        @('CREATEROLE', "ALTER ROLE $Resolve CREATEROLE", "ALTER ROLE $Resolve NOCREATEROLE", 'CREATEROLE'),
        @('membership (member of orqentra_api)', "GRANT orqentra_api TO $Resolve", "REVOKE orqentra_api FROM $Resolve", 'membership'),
        @('table ownership', "CREATE TABLE public.resolver_harness_owned (x int); ALTER TABLE public.resolver_harness_owned OWNER TO $Resolve", 'DROP TABLE public.resolver_harness_owned', 'owns an object'))) {
        $null = OwnerStdin $drift[1]
        $before = ResolveSurface
        $gd = RunScript $Grants
        Check "grant script REFUSES role drift: $($drift[0])" ((Refused $gd $drift[3]) -and ((ResolveSurface) -eq $before)) (FirstError $gd.Output)
        $bd = RunScript $Bootstrap
        Check "bootstrap REFUSES role drift: $($drift[0])" (Refused $bd $drift[3]) (FirstError $bd.Output)
        $null = OwnerStdin $drift[2]
    }
    $null = OwnerStdin "ALTER ROLE $Resolve INHERIT"
    Check 'bootstrap normalizes INHERIT -> NOINHERIT' ((Ok (RunScript $Bootstrap)) -and ((OwnerSql $PostureSql) -eq $ExactPosture))
    Check 'restored: exact posture and surface' (((OwnerSql $PostureSql) -eq $ExactPosture) -and (Ok (RunScript $Grants)) -and ((ResolveSurface) -eq $ExactResolveSurface))

    Write-Host ''
    Write-Host '=== 16. Mutation matrix (each on a fresh template copy, original files untouched) ===' -ForegroundColor Cyan
    $v044Body = (V044Text) -replace "`r", ''
    function MutantV044 { param([string]$Old, [string]$New)
        if ($Old -eq '') { return $v044Body }   # the CONTROL: the committed bytes
        $n = ([regex]::Matches($v044Body, [regex]::Escape($Old))).Count
        if ($n -ne 1) { throw "mutation anchor found $n times: $Old" }
        return $v044Body.Replace($Old, $New) }
    $v044Mutations = @(
        @('CONTROL (unmutated V044)', '', ''),
        @('empty-table guard removed', "IF EXISTS (SELECT 1 FROM public.entity_canonical) THEN", "IF false THEN"),
        @('party/product omitted from vocabulary', "'equipment', 'team', 'location', 'system', 'person', 'party', 'product')),", "'equipment', 'team', 'location', 'system', 'person')),"),
        @('unapproved entity type accepted', "'person', 'party', 'product')),", "'person', 'party', 'product', 'customer')),"),
        @('exact alias key falls back to source_system', "UNIQUE (organization_id, connector_id, source_model, source_id);", "UNIQUE (organization_id, source_system, source_id);"),
        @('connector_id removed from exact identity', "UNIQUE (organization_id, connector_id, source_model, source_id);", "UNIQUE (organization_id, source_model, source_id);"),
        @('cross-tenant alias canonical FK weakened', "FOREIGN KEY (organization_id, canonical_id)`n        REFERENCES public.entity_canonical (organization_id, id)", "FOREIGN KEY (canonical_id)`n        REFERENCES public.entity_canonical (id)"),
        @('subject_alias_id FK removed', "    ADD CONSTRAINT entity_merge_proposals_subject_alias_fkey`n        FOREIGN KEY (organization_id, subject_alias_id)`n        REFERENCES public.entity_aliases (organization_id, id)`n        ON DELETE NO ACTION ON UPDATE NO ACTION;", "    ADD CONSTRAINT entity_merge_proposals_noop_check CHECK (true);"),
        @('U1 removed', "CREATE UNIQUE INDEX entity_merge_proposals_evidence_key", "CREATE INDEX entity_merge_proposals_evidence_key"),
        @('pair normalization removed', "        LEAST(source_entity_id COLLATE `"C`", target_entity_id COLLATE `"C`"),`n        GREATEST(source_entity_id COLLATE `"C`", target_entity_id COLLATE `"C`"))`n    WHERE status = 'pending';", "        source_entity_id, target_entity_id)`n    WHERE status = 'pending';"),
        @('U2 removed', "CREATE UNIQUE INDEX entity_merge_proposals_pending_pair_key", "CREATE INDEX entity_merge_proposals_pending_pair_key"),
        @('U3 removed', "CREATE UNIQUE INDEX entity_merge_proposals_pending_alias_key", "CREATE INDEX entity_merge_proposals_pending_alias_key"),
        @('pg_trgm index removed', "CREATE INDEX entity_canonical_name_key_trgm_idx`n    ON public.entity_canonical USING gin (name_key gin_trgm_ops);", ""),
        @('candidate support index removed', "CREATE INDEX entity_canonical_candidate_idx`n    ON public.entity_canonical (organization_id, type, status);", ""),
        @('terminal rows become mutable', "    IF OLD.status <> 'pending' THEN", "    IF false THEN"),
        @('resolver can approve', "IF NOT (NEW.status = 'superseded' AND NEW.superseded_reason = 'evidence_changed'`n                AND NEW.reviewed_by IS NULL AND NEW.reviewed_at IS NULL) THEN", "IF NOT (NEW.status IN ('superseded', 'approved')) THEN"),
        @('resolver can reject', "IF NOT (NEW.status = 'superseded' AND NEW.superseded_reason = 'evidence_changed'`n                AND NEW.reviewed_by IS NULL AND NEW.reviewed_at IS NULL) THEN", "IF NOT (NEW.status IN ('superseded', 'rejected')) THEN"),
        @('resolver can use entity_merged', "AND NEW.superseded_reason = 'evidence_changed'`n                AND NEW.reviewed_by IS NULL", "AND NEW.superseded_reason IN ('evidence_changed', 'entity_merged')`n                AND NEW.reviewed_by IS NULL"),
        @('API can use evidence_changed', "OR (NEW.status = 'superseded' AND NEW.superseded_reason = 'entity_merged'", "OR (NEW.status = 'superseded' AND NEW.superseded_reason IN ('entity_merged', 'evidence_changed')"),
        @('SECURITY INVOKER changed to DEFINER', "SECURITY INVOKER`nSET search_path = pg_catalog", "SECURITY DEFINER`nSET search_path = pg_catalog"),
        @('FORCE RLS removed', "REVOKE ALL ON FUNCTION public.entity_merge_proposal_guard_transition() FROM PUBLIC;", "REVOKE ALL ON FUNCTION public.entity_merge_proposal_guard_transition() FROM PUBLIC;`nALTER TABLE public.entity_canonical NO FORCE ROW LEVEL SECURITY;")
    )
    $script:MutTotal = 0; $script:MutCaught = 0
    foreach ($m in $v044Mutations) {
        $text = MutantV044 $m[1] ($m[2] -replace "`r", '')
        $why = @()
        # (a) the empty guard, on a copy holding one canonical row
        $gdb = 'orqentra_entity_mutguard_test'; $null = NewDbFrom $gdb $T043
        $null = OwnerStdin ("SET session_replication_role = replica;`nINSERT INTO organizations (id, name, slug, region, plan_id) SELECT '$OrgA', 'G', 'g', 'eu-west', id FROM tenant_plans ORDER BY id LIMIT 1;`n" + "INSERT INTO entity_canonical (id, organization_id, name, type) VALUES ('ent_legacy_1', '$OrgA', 'L', 'equipment');") $gdb
        $ga = OwnerStdin ("BEGIN;`n" + $text + "`nCOMMIT;`n") $gdb
        if (-not (Refused $ga 'is not empty')) { $why += 'empty-table guard: a non-empty table was not refused by the guard itself' }
        DropDb $gdb
        # (b) the mutant on a clean copy, then the committed grants, fixtures, shape and the whole behaviour suite
        $mdb = 'orqentra_entity_mutant_test'; $null = NewDbFrom $mdb $T043
        $ap = OwnerStdin ("BEGIN;`n" + $text + "`nCOMMIT;`n") $mdb
        if (-not (Ok $ap)) { $why += "mutant V044 did not apply: $(FirstError $ap.Output)" }
        else {
            if (-not (ApplyGrantsTo $mdb)) { $why += 'committed grant scripts refused the mutant schema' }
            $null = OwnerStdin $FixtureSql $mdb
            if ((Shape $mdb) -cne $ExpectedShape) { $why += 'catalog shape pin' }
            $bad = Failed (Behavior $mdb)
            if ($bad.Count -gt 0) { $why += ('behaviour: ' + ($bad -join '; ')) }
        }
        DropDb $mdb
        $isCaught = $why.Count -gt 0
        if ($m[1] -eq '') {
            Check 'CONTROL: the committed V044 passes the whole mutant pipeline with no finding' (-not $isCaught) ($why -join ' | ')
            continue
        }
        $script:MutTotal++
        if ($isCaught) { $script:MutCaught++ }
        Check "MUTATION CAUGHT: $($m[0])" $isCaught ('caught by: ' + ($why -join ' | '))
        if ($isCaught) { Write-Host "        caught by: $(($why | Select-Object -First 3) -join ' | ')" -ForegroundColor DarkGray }
    }

    # Operator-script mutations: the mutated script runs against a fresh V044 copy; its own verification, or the
    # harness's independent surface check, must catch it. The committed files are never modified.
    # The first lines of the grant script's post-grant verification block (ASCII, unique in that file).
    $PostVerifyAnchor = [string]::Join("`n", @('DO $$', 'DECLARE', '    r           pg_roles%ROWTYPE;', '    unexpected  text;'))
    $scriptMutations = @(
        @('CONTROL (committed grant scripts)', $Grants, '', ''),
        @('CONTROL (committed bootstrap, fresh role)', $Bootstrap, '', ''),
        @('resolver receives table-level UPDATE', $Grants, "GRANT UPDATE (subject_evidence_digest)`n    ON TABLE public.entity_aliases TO orqentra_resolve;", "GRANT UPDATE`n    ON TABLE public.entity_aliases TO orqentra_resolve;"),
        @('resolver gets DELETE', $Grants, "GRANT UPDATE (status, superseded_at, superseded_reason)`n    ON TABLE public.entity_merge_proposals TO orqentra_resolve;", "GRANT UPDATE (status, superseded_at, superseded_reason)`n    ON TABLE public.entity_merge_proposals TO orqentra_resolve;`nGRANT DELETE ON TABLE public.entity_merge_proposals TO orqentra_resolve;"),
        @('resolver gets BYPASSRLS (bootstrap creates it so)', $Bootstrap, "LOGIN NOSUPERUSER NOBYPASSRLS NOCREATEDB NOCREATEROLE NOREPLICATION NOINHERIT;", "LOGIN NOSUPERUSER BYPASSRLS NOCREATEDB NOCREATEROLE NOREPLICATION NOINHERIT;"),
        @('role gains membership (bootstrap grants one)', $Bootstrap, "            LOGIN NOSUPERUSER NOBYPASSRLS NOCREATEDB NOCREATEROLE NOREPLICATION NOINHERIT;`n        RETURN;", "            LOGIN NOSUPERUSER NOBYPASSRLS NOCREATEDB NOCREATEROLE NOREPLICATION NOINHERIT;`n        GRANT orqentra_api TO orqentra_resolve;`n        RETURN;"),
        @('role owns a table (grants script transfers one)', $Grants, $PostVerifyAnchor, ("CREATE TABLE public.resolver_mutant_owned (x int); ALTER TABLE public.resolver_mutant_owned OWNER TO orqentra_resolve;`n" + $PostVerifyAnchor)),
        @('API receives evidence_fingerprint', $ApiGrants, "status, proposed_by, reviewed_by, reviewed_at, created_at, evidence_type, origin, superseded_at,", "status, proposed_by, reviewed_by, reviewed_at, created_at, evidence_type, origin, evidence_fingerprint, superseded_at,")
    )
    foreach ($m in $scriptMutations) {
        $isControl = ($m[2] -eq '')
        $orig = [IO.File]::ReadAllText($m[1]) -replace "`r", ''
        if ($isControl) { $mut = $orig }
        else {
            $n = ([regex]::Matches($orig, [regex]::Escape($m[2]))).Count
            if ($n -ne 1) { Check "MUTATION ANCHOR: $($m[0])" $false "found $n times"; continue }
            $mut = $orig.Replace($m[2], $m[3])
        }
        $sdb = 'orqentra_entity_mutscript_test'; $null = NewDbFrom $sdb $T044
        # A clean slate for the resolver role inside this copy's ACLs, then the (possibly mutated) scripts.
        $null = OwnerStdin "REVOKE orqentra_api FROM $Resolve; DROP TABLE IF EXISTS public.resolver_mutant_owned;" $sdb
        $files = @{ $Bootstrap = [IO.File]::ReadAllText($Bootstrap); $Grants = [IO.File]::ReadAllText($Grants); $ApiGrants = [IO.File]::ReadAllText($ApiGrants) }
        $files[$m[1]] = $mut
        $why = @()
        if ($m[1] -eq $Bootstrap) {
            # The bootstrap mutation needs a fresh role: drop the cluster role (other DBs carry no grants to it except main, restored after).
            $null = OwnerStdin "REVOKE ALL ON ALL TABLES IN SCHEMA public FROM $Resolve; REVOKE ALL ON SCHEMA public FROM $Resolve; REVOKE CONNECT ON DATABASE $Db FROM $Resolve;" $Db
            $null = OwnerStdin "REVOKE ALL ON ALL TABLES IN SCHEMA public FROM $Resolve; REVOKE ALL ON SCHEMA public FROM $Resolve;" $T044
            $null = OwnerStdin "REVOKE ALL ON ALL TABLES IN SCHEMA public FROM $Resolve; REVOKE ALL ON SCHEMA public FROM $Resolve; REVOKE CONNECT ON DATABASE $sdb FROM $Resolve; REVOKE CONNECT ON DATABASE $T044 FROM $Resolve;" $sdb
            $dropped = OwnerStdin "DROP ROLE $Resolve" $sdb
            if (-not (Ok $dropped)) { $why += "setup: $(FirstError $dropped.Output)" }
        }
        # The bootstrap runs only when it is the file under test (see ApplyGrantsTo for why it is not re-run in a copy).
        if ($m[1] -eq $Bootstrap) {
            $rb = OwnerStdin $files[$Bootstrap] $sdb
            if (-not (Ok $rb)) { $why += "bootstrap refused: $(FirstError $rb.Output)" }
        }
        $rg = OwnerStdin $files[$Grants] $sdb
        $ra = OwnerStdin $files[$ApiGrants] $sdb
        if (-not (Ok $rg)) { $why += "grant script refused: $(FirstError $rg.Output)" }
        if (-not (Ok $ra)) { $why += "API grant script refused: $(FirstError $ra.Output)" }
        if ((OwnerSql $PostureSql) -ne $ExactPosture) { $why += 'posture check' }
        if ((ResolveSurface $sdb) -ne $ExactResolveSurface) { $why += 'resolver surface check' }
        if ((ColSurface $Api $sdb 'entity%') -ne $ExactApiEntityCols) { $why += 'API entity surface check' }
        # Restore the real role + grants exactly (cluster role, main DB)
        $null = OwnerStdin "DROP TABLE IF EXISTS public.resolver_mutant_owned;" $sdb
        DropDb $sdb
        if ((OwnerSql "SELECT count(*) FROM pg_roles WHERE rolname = '$Resolve'") -eq '1') {
            $null = OwnerStdin "REVOKE orqentra_api FROM $Resolve;"
            $null = OwnerStdin "ALTER ROLE $Resolve NOBYPASSRLS NOSUPERUSER NOINHERIT;"
        }
        $null = RunScript $Bootstrap; $null = RunScript $Grants
        $null = OwnerSql "ALTER ROLE $Resolve PASSWORD '$ResolvePw'"
        $restored = ((OwnerSql $PostureSql) -eq $ExactPosture) -and ((ResolveSurface) -eq $ExactResolveSurface)
        $isCaught = $why.Count -gt 0
        if ($isControl) {
            Check "CONTROL: $($m[0]) produce no finding" (-not $isCaught) ($why -join ' | ')
            Check "  ... real role and grants restored after: $($m[0])" $restored
            continue
        }
        $script:MutTotal++
        if ($isCaught) { $script:MutCaught++ }
        Check "MUTATION CAUGHT: $($m[0])" $isCaught ('caught by: ' + ($why -join ' | '))
        if ($isCaught) { Write-Host "        caught by: $(($why | Select-Object -First 3) -join ' | ')" -ForegroundColor DarkGray }
        Check "  ... real role and grants restored after: $($m[0])" $restored
    }
    Write-Host "  mutations: $($script:MutCaught) / $($script:MutTotal) caught" -ForegroundColor Cyan
    Check 'every mutation was caught' ($script:MutCaught -eq $script:MutTotal)
    Check 'V044 file is untouched by the mutation matrix' (((V044Text) -replace "`r", '') -ceq $v044Body)
    Check 'final head is still exactly V044, recorded once' (((Head) -eq '044') -and ((OwnerSql "SELECT count(*) FROM flyway_schema_history WHERE version = '044'") -eq '1'))
}
finally {
    Write-Host ''
    Write-Host '=== Cleanup ===' -ForegroundColor Cyan
    Remove-Disposable
    Check 'disposable cluster removed' (-not (& docker ps -aq --filter "label=$Label" 2>$null))
    $OwnerPw = $null; $ResolvePw = $null; $ApiPw = $null; $IngestPw = $null; $ValidatePw = $null
    Remove-Item Env:PGPASSWORD, Env:FLYWAY_PASSWORD, Env:POSTGRES_PASSWORD -ErrorAction SilentlyContinue
    Write-Host ''
    if ($script:Failures -eq 0) { Write-Host "ALL $($script:Checks) CHECKS PASSED" -ForegroundColor Green }
    else { Write-Host "$($script:Failures) of $($script:Checks) CHECKS FAILED" -ForegroundColor Red }
}
exit ([int]($script:Failures -gt 0))
