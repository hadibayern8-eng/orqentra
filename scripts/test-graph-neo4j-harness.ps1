<#
.SYNOPSIS
    Build Order Step 12, S12-G4 - DISPOSABLE proof of the dedicated-instance Neo4j adapter in packages/shared-graph.

.DESCRIPTION
    REAL DEVELOPMENT IS NEVER CONTACTED and no Neo4j / AuraDB cloud service is contacted. ONE disposable instance of the
    official, digest-pinned neo4j:5.26.31-enterprise image (Neo4j Evaluation Agreement - NEO4J_ACCEPT_LICENSE_AGREEMENT=eval,
    approved by the operator for this local non-production proof) runs on its own Docker network with:
      - Bolt only, published on 127.0.0.1 only; HTTP and HTTPS connectors disabled (no Browser / admin endpoint);
      - TLS REQUIRED on Bolt with an EPHEMERAL CA + server certificate for the synthetic name tenant-a.graph.orqentra.test,
        generated here into a temporary directory and deleted afterwards (no OS trust store change: the test process
        alone trusts the CA via NODE_EXTRA_CA_CERTS; the synthetic name is mapped to 127.0.0.1 inside that process only);
      - usage-data reporting disabled; a server-wide transaction timeout backstop of 10 s; the transaction monitor checks
        every 50 ms (the default 2 s would let a 100 ms per-transaction timeout run for up to 2 s - a REQUIRED production setting);
      - a per-run random bootstrap admin password passed through the process environment, never printed.
    Container, network and volume are removed afterwards; the pinned image is kept.

    WHAT RUNS
      0. pre-flight: V044 / V045 frozen bytes, docs/02_BUILD_ORDER.md == HEAD, the pinned image present, port free,
         no other graph engine container running, RAM gate (-MinFreeMb, default 5000);
      1. ephemeral TLS material (openssl), verified;
      2. one Neo4j instance; log proves Enterprise 5.26.31, licence eval, telemetry OFF; only Bolt published;
      3. test/neo4j.integration.spec.ts (bootstrap authority, provisioning / tenant binding, reader / writer / provisioner
         authority, TLS, traversal, idempotency, wrong-tenant refusal, engine selection, health / readiness, timeout);
      4. the whole shared-graph suite (unit + static; the AGE integration spec stays skipped - no AGE runs here);
      5. -MutationMatrix: each mutant must make ITS named test fail with a real non-zero exit; a suite that fails to
         compile is a FALSE catch; every file restored byte-identically (SHA-256).
#>
[CmdletBinding()]
param([switch]$MutationMatrix, [string]$MutationFilter, [int]$MinFreeMb = 5000)

$ErrorActionPreference = 'Continue'
$RepoRoot = Split-Path -Parent $PSScriptRoot

$Image     = 'neo4j@sha256:02d30e0a80f0aaed71cfdfaa85c8ea01cf44aacd55510d4a2b4a53f9f1a2e1ad'
$Container = 'orqentra-graph-neo4j-disposable'
$Network   = 'orqentra-graph-neo4j-net'
$Label     = 'orqentra.harness=graph-neo4j'
$HostPort  = 57687
$TlsName   = 'tenant-a.graph.orqentra.test'
$PkgDir    = Join-Path $RepoRoot 'packages/shared-graph'
$IntSpec   = 'test/neo4j.integration.spec.ts'
$UnitSpecs = @('test/neo4j-adapter.spec.ts', 'test/static-boundary.spec.ts', 'test/graph-routing.spec.ts')
$V044      = Join-Path $RepoRoot 'migrations/postgresql/V044__entity_registry_authority.sql'
$V045      = Join-Path $RepoRoot 'migrations/postgresql/V045__organization_graph_routing_authority.sql'
$BuildOrder = 'docs/02_BUILD_ORDER.md'

if ($Container -notmatch 'disposable$' -or $HostPort -in @(7687, 7474, 5433)) { throw 'Refusing to run: the target is not unmistakably disposable.' }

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
function Native {
    param([string]$Exe, [string[]]$Arguments)
    $out = (& $Exe @Arguments 2>&1 | ForEach-Object { "$_" } | Out-String).Replace("`r", '').Trim()
    return [pscustomobject]@{ Output = $out; ExitCode = $LASTEXITCODE }
}
function Sha { param([string]$Path) (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash.ToLowerInvariant() }
function FreeMb { [int]((Get-CimInstance Win32_OperatingSystem).FreePhysicalMemory / 1024) }
function BuildOrderUnchanged {
    $head = (Native 'git' @('-C', $RepoRoot, 'rev-parse', "HEAD:$BuildOrder")).Output
    $work = (Native 'git' @('-C', $RepoRoot, 'hash-object', $BuildOrder)).Output
    return ($head -match '^[0-9a-f]{40}$') -and ($head -eq $work)
}
$script:Volumes = @()
function Remove-Disposable {
    foreach ($id in @(& docker ps -aq --filter "label=$Label" 2>$null)) {
        if (-not $id) { continue }
        $mounts = (& docker inspect -f '{{json .Mounts}}' $id 2>$null | Out-String).Trim()
        try { $parsed = $mounts | ConvertFrom-Json; foreach ($mt in $parsed) { if ($mt.Type -eq 'volume' -and $mt.Name) { $script:Volumes += [string]$mt.Name } } } catch { }
        & docker rm -f -v $id 2>&1 | Out-Null
    }
    foreach ($n in @(& docker network ls -q --filter "label=$Label" 2>$null)) { if ($n) { & docker network rm $n 2>&1 | Out-Null } }
}
function Jest {
    param([string[]]$Paths, [int]$WallMs = 900000)
    $log = [IO.Path]::GetTempFileName(); $json = [IO.Path]::GetTempFileName()
    $cmdLine = '/c npx jest --runInBand --json --outputFile="' + $json + '" ' + ($Paths -join ' ') + ' > "' + $log + '" 2>&1'
    $p = Start-Process -FilePath 'cmd.exe' -ArgumentList $cmdLine -WorkingDirectory $PkgDir -NoNewWindow -PassThru
    $null = $p.Handle
    if ($p.WaitForExit($WallMs)) { $code = $p.ExitCode; if ($code -isnot [int]) { $code = -999 } }
    else { & taskkill /PID $p.Id /T /F 2>&1 | Out-Null; $code = 124 }
    $out = Get-Content -LiteralPath $log -Raw -ErrorAction SilentlyContinue
    $failed = @(); $broken = @(); $passed = 0; $skipped = 0; $parsed = $false; $passedNames = @()
    try {
        $report = Get-Content -LiteralPath $json -Raw -ErrorAction Stop | ConvertFrom-Json
        $parsed = $true
        foreach ($suite in @($report.testResults)) {
            $assertions = @($suite.assertionResults)
            if ($suite.status -eq 'failed' -and $assertions.Count -eq 0) { $broken += $suite.name }
            foreach ($x in $assertions) {
                if ($x.status -eq 'failed') { $failed += [string]$x.fullName }
                elseif ($x.status -eq 'passed') { $passed++; $passedNames += [string]$x.fullName }
                else { $skipped++ }
            }
        }
    } catch { $parsed = $false }
    Remove-Item -LiteralPath $log, $json -ErrorAction SilentlyContinue
    return [pscustomobject]@{ Output = "$out"; ExitCode = $code; Failed = $failed; Broken = $broken; Passed = $passed; Skipped = $skipped; Parsed = $parsed; PassedNames = $passedNames }
}

# -- Mutation matrix: [name, expected test-name fragment, runner (unit | int | static), file, find, replace ...] --------
$S = 'packages/shared-graph/src'
$Mutations = @(
    @('raw Cypher exposed on the traversal client', 'NEO4J-PUBLIC-SURFACE', 'unit', "$S/neo4j/neo4j-traversal-client.ts",
      "  async namespaceStatus(", "  async runCypher(_text: string): Promise<void> {`n    return undefined;`n  }`n`n  async namespaceStatus("),
    @('caller database accepted on the traversal query', 'PORT-SURFACE', 'unit', "$S/graph-client.port.ts",
      "  readonly direction: GraphTraversalDirection;", "  readonly direction: GraphTraversalDirection;`n  readonly database?: string;"),
    @('caller endpoint accepted (endpoint contract skipped)', 'ENDPOINT-REFUSED', 'unit', "$S/neo4j/neo4j-connection.ts",
      "    const url = assertNeo4jEndpoint(endpoint);", "    const url = endpoint;"),
    @('production insecure scheme accepted', 'ENDPOINT-REFUSED', 'unit', "$S/graph-routing.ts",
      "/^neo4j[+]s:[/][/]", "/^neo4j(?:[+]s)?:[/][/]"),
    @('credential in URI accepted', 'ENDPOINT-REFUSED', 'unit', "$S/graph-routing.ts",
      "/^neo4j[+]s:[/][/][a-z0-9]", "/^neo4j[+]s:[/][/](?:[^@/]+@)?[a-z0-9]"),
    @('TLS verification disabled (self-signed scheme)', 'TLS-ADAPTER-HOSTNAME', 'int', "$S/neo4j/neo4j-connection.ts",
      "    const driver = neo4j.driver(url,", "    const driver = neo4j.driver(url.replace('neo4j+s:', 'neo4j+ssc:'),"),
    @('credential-root escape accepted (role not closed)', 'CRED-ROLE-CLOSED', 'unit', "$S/neo4j/neo4j-connection.ts",
      "  if (!(NEO4J_RUNTIME_ROLES as readonly string[]).includes(role)) throw new GraphClientError('invalid_request');`n", ''),
    @('provider may swap principals', 'CRED-PRINCIPAL', 'unit', "$S/neo4j/neo4j-connection.ts",
      "  if (credential?.username !== NEO4J_PRINCIPALS[role]) throw new GraphClientError('graph_misconfigured');`n", ''),
    @('reader receives write authority', 'READER-DENIED', 'int', "$S/neo4j/neo4j-statements.ts",
      "  if (role === 'orqentra_graph_reader') return read.sort();", "  if (role === 'orqentra_graph_reader') return [...read, 'GRANT SET PROPERTY {*} ' + G + ' NODE *'].sort();"),
    @('writer receives provisioning authority', 'WRITER-DENIED', 'int', "$S/neo4j/neo4j-statements.ts",
      "  return [...read, ...write].sort();", "  return [...read, ...write, 'GRANT CREATE CONSTRAINT ' + D].sort();"),
    @('PUBLIC hardening removed', 'AUTHORITY-EXACT', 'int', "$S/neo4j/neo4j-authority.ts",
      "    for (const statement of NEO4J_ADMIN.publicHardening) await this.system(statement);", "    void NEO4J_ADMIN.publicHardening;",
      "    if (publicNow.sort().join('|') !== [...publicExpected].sort().join('|')) throw new GraphClientError('graph_misconfigured');", "    void publicNow; void publicExpected;"),
    @('tenant binding check removed', 'TENANT-MISMATCH', 'int', "$S/neo4j/neo4j-session.ts",
      "    if (options.checkBinding) {", "    if (options.checkBinding && false) {"),
    @('wrong-org route succeeds (binding organization not compared)', 'TENANT-MISMATCH', 'int', "$S/neo4j/neo4j-session.ts",
      "if (rows.length !== 1 || rows[0]?.['organization_id'] !== organizationId)", "if (rows.length !== 1)"),
    @('instance rebind to a second organization allowed', 'PROVISION-REBIND-REFUSED', 'int', "$S/neo4j/neo4j-statements.ts",
      "ON CREATE SET b.organization_id = `$organization_id ", "SET b.organization_id = `$organization_id ",
      "$S/neo4j/neo4j-provisioning-client.ts",
      "    if (before !== null && before !== org) throw new GraphClientError('tenant_binding_mismatch');`n`n    await this.exec(", "`n    await this.exec("),
    @('tenant marker uniqueness removed', 'BINDING-UNIQUE', 'int', "$S/neo4j/neo4j-statements.ts",
      "' IF NOT EXISTS FOR (b:' + B + ') REQUIRE b.singleton IS UNIQUE'", "' IF NOT EXISTS FOR (b:' + B + ') REQUIRE b.singleton IS NOT NULL'"),
    @('idempotent edge upsert removed (MERGE -> CREATE)', 'WRITER-UPSERT-IDEMPOTENT', 'int', "$S/neo4j/neo4j-statements.ts",
      "'MERGE (a)-[r:' + edgeToken(edge)", "'CREATE (a)-[r:' + edgeToken(edge)"),
    @('hop bound removed', 'BOUNDS-BEFORE-ENGINE: hops 6', 'unit', "$S/graph-bounds.ts",
      "return integerInRange(value, 1, GRAPH_MAX_HOPS);", "return integerInRange(value, 1, Number.MAX_SAFE_INTEGER);"),
    @('result cap removed', 'BOUNDS-BEFORE-ENGINE: limit 501', 'unit', "$S/graph-bounds.ts",
      "integerInRange(value, 1, GRAPH_MAX_RESULT_LIMIT)", "integerInRange(value, 1, Number.MAX_SAFE_INTEGER)"),
    @('server-side timeout removed', 'TIMEOUT-SERVER-BOUND', 'int', "$S/neo4j/neo4j-session.ts",
      "    tx = session.beginTransaction({ timeout: options.timeoutMs });", "    tx = session.beginTransaction();"),
    @('failure becomes an empty result', 'UNAVAILABLE', 'unit', "$S/neo4j/neo4j-session.ts",
      "    throw classifyNeo4jFailure(error);", "    void classifyNeo4jFailure(error);`n    return { startFound: false, vertices: [], truncated: false } as unknown as T;"),
    @('parameterization removed (literal LIMIT)', 'STMT-PARAMS', 'unit', "$S/neo4j/neo4j-statements.ts",
      "'ORDER BY key, label LIMIT `$needed'", "'ORDER BY key, label LIMIT 501'"),
    @('query template uses an interpolated, unquoted label', 'NEO4J-STATEMENTS', 'unit', "$S/neo4j/neo4j-statements.ts",
      "    'MATCH (s:' + vertexToken(label) + ' {organization_id:", "    ``MATCH (s:`${label.name}`` + ' {organization_id:"),
    @('health ignores tenant mismatch', 'NOT-READY-TENANT', 'int', "$S/neo4j/neo4j-graph-readiness.ts",
      "      if (rows.length === 1 && rows[0]?.['organization_id'] !== org) throw new GraphClientError('tenant_binding_mismatch');`n", ''),
    @('health ignores excess privilege', 'NOT-READY-EXCESS', 'int', "$S/neo4j/neo4j-graph-readiness.ts",
      "      return reported.join('|') === expected.join('|');", "      return reported.length > 0 || expected.length > 0;"),
    @('secret logged', 'NO-LOGGING-NO-ENV', 'unit', "$S/neo4j/neo4j-connection.ts",
      "  if (credential?.username !== NEO4J_PRINCIPALS[role]) throw", "  console.log(credential?.password);`n  if (credential?.username !== NEO4J_PRINCIPALS[role]) throw"),
    @('browser / admin port published by the harness', 'HARNESS-CONTAINER', 'unit', 'scripts/test-graph-neo4j-harness.ps1',
      "'-p', `"127.0.0.1:`${HostPort}:7687`"", "'-p', `"127.0.0.1:`${HostPort}:7687`", '-p', '127.0.0.1:57474:7474'"),
    @('V045 changed', 'FROZEN-MIGRATIONS', 'unit', 'migrations/postgresql/V045__organization_graph_routing_authority.sql',
      'APPEND', '-- mutation probe'),
    @('docs/02_BUILD_ORDER.md changed', 'BUILD-ORDER-UNCHANGED', 'static', $BuildOrder, 'APPEND', '<!-- S12-G4 mutation probe -->')
)

$tls = $null
$shaBefore = @{}
try {
    Write-Host ''
    Write-Host '=== 0. Pre-flight (real development is never contacted) ===' -ForegroundColor Cyan
    Check 'V044 is its frozen bytes' ((Sha $V044) -eq 'e85b76e630b0e25f7d98ddca61faaf5c8c3f75085a2ba92e33cc9c0865ec167c')
    Check 'V045 is its frozen bytes' ((Sha $V045) -eq 'f7ea0c7ff9731f914f5895697e9ec2002426d1105903b57663f0ec40e58c64f3')
    Check 'BUILD-ORDER-UNCHANGED: docs/02_BUILD_ORDER.md equals HEAD' (BuildOrderUnchanged)
    $img = (Native 'docker' @('image', 'inspect', '-f', '{{.Id}}|{{json .Config.Env}}', $Image)).Output
    Check "pinned official image present (5.26.31 enterprise tarball)" ($img -match 'neo4j-enterprise-5[.]26[.]31-unix[.]tar[.]gz')
    Check "host port $HostPort is free" (-not (Get-NetTCPConnection -LocalPort $HostPort -State Listen -ErrorAction SilentlyContinue))
    $others = @(& docker ps -q --filter 'label=orqentra.harness=graph-age' --filter 'status=running') + @(& docker ps -q --filter 'label=orqentra.harness=graph-routing' --filter 'status=running')
    Check 'no other disposable graph engine is running (one engine at a time)' (@($others | Where-Object { $_ }).Count -eq 0)
    $free = FreeMb
    Check "resource gate: free host RAM $free MB >= $MinFreeMb MB" ($free -ge $MinFreeMb)
    foreach ($m in $Mutations) { for ($k = 3; $k -lt $m.Count; $k++) { $p = $m[$k]; if ($p -is [string] -and ($p -like 'packages/*' -or $p -like 'scripts/*' -or $p -like 'migrations/*' -or $p -like 'docs/*') -and (Test-Path -LiteralPath (Join-Path $RepoRoot $p))) { $shaBefore[(Join-Path $RepoRoot $p)] = Sha (Join-Path $RepoRoot $p) } } }
    if ($script:Failures -gt 0) { throw 'Pre-flight failed: refusing to start the disposable instance.' }
    Remove-Disposable

    Write-Host ''
    Write-Host '=== 1. Ephemeral TLS material (temporary directory, removed afterwards) ===' -ForegroundColor Cyan
    $openssl = (Get-Command openssl -ErrorAction SilentlyContinue).Source
    if (-not $openssl) { $openssl = @((Join-Path $env:ProgramFiles 'Git/mingw64/bin/openssl.exe'), (Join-Path $env:ProgramFiles 'Git/usr/bin/openssl.exe')) | Where-Object { Test-Path -LiteralPath $_ } | Select-Object -First 1 }
    if (-not $openssl) { throw 'openssl is required for the ephemeral TLS material (Git for Windows ships one).' }
    $tls = Join-Path ([IO.Path]::GetTempPath()) ('orq-s12g4-tls-' + [guid]::NewGuid().ToString('N'))
    $bolt = Join-Path $tls 'ssl/bolt'
    New-Item -ItemType Directory -Force -Path (Join-Path $bolt 'trusted') | Out-Null
    $ext = Join-Path $tls 'server.ext'
    [IO.File]::WriteAllText($ext, "subjectAltName=DNS:$TlsName`nbasicConstraints=CA:FALSE`nkeyUsage=critical,digitalSignature,keyEncipherment`nextendedKeyUsage=serverAuth`n")
    $env:MSYS_NO_PATHCONV = '1'
    $r1 = Native $openssl @('req', '-x509', '-newkey', 'rsa:2048', '-nodes', '-days', '1', '-subj', '/CN=Orqentra S12-G4 Disposable CA', '-keyout', (Join-Path $tls 'ca.key'), '-out', (Join-Path $tls 'ca.crt'), '-addext', 'basicConstraints=critical,CA:TRUE', '-addext', 'keyUsage=critical,keyCertSign,cRLSign')
    $r2 = Native $openssl @('req', '-newkey', 'rsa:2048', '-nodes', '-subj', "/CN=$TlsName", '-keyout', (Join-Path $bolt 'private.key'), '-out', (Join-Path $tls 'server.csr'))
    $r3 = Native $openssl @('x509', '-req', '-in', (Join-Path $tls 'server.csr'), '-CA', (Join-Path $tls 'ca.crt'), '-CAkey', (Join-Path $tls 'ca.key'), '-CAcreateserial', '-days', '1', '-extfile', $ext, '-out', (Join-Path $bolt 'public.crt'))
    Copy-Item (Join-Path $tls 'ca.crt') (Join-Path $bolt 'trusted/ca.crt')
    $verify = Native $openssl @('verify', '-CAfile', (Join-Path $tls 'ca.crt'), (Join-Path $bolt 'public.crt'))
    $env:MSYS_NO_PATHCONV = $null
    Check 'ephemeral CA and server certificate generated and verified (SAN = the synthetic DNS name only)' (($r1.ExitCode -eq 0) -and ($r2.ExitCode -eq 0) -and ($r3.ExitCode -eq 0) -and ($verify.Output -match ': OK$'))
    Remove-Item -LiteralPath (Join-Path $tls 'ca.key') -Force
    Check 'the CA private key is destroyed immediately after signing' (-not (Test-Path -LiteralPath (Join-Path $tls 'ca.key')))

    Write-Host ''
    Write-Host '=== 2. One disposable Neo4j 5.26.31 Enterprise instance (Bolt over TLS on 127.0.0.1 only) ===' -ForegroundColor Cyan
    & docker network create --label $Label $Network 2>&1 | Out-Null
    $AdminPw = [Convert]::ToBase64String((1..36 | ForEach-Object { [byte](Get-Random -Maximum 256) })).Replace('+', 'A').Replace('/', 'B').Replace('=', '')
    $env:NEO4J_AUTH = "neo4j/$AdminPw"
    $runArgs = @('run', '-d', '--name', $Container, '--label', $Label, '--network', $Network,
        '-p', "127.0.0.1:${HostPort}:7687",
        '-e', 'NEO4J_AUTH', '-e', 'NEO4J_ACCEPT_LICENSE_AGREEMENT=eval', '-e', 'NEO4J_dbms_usage__report_enabled=false',
        '-e', 'NEO4J_server_http_enabled=false', '-e', 'NEO4J_server_https_enabled=false',
        '-e', 'NEO4J_server_bolt_tls__level=REQUIRED', '-e', 'NEO4J_dbms_ssl_policy_bolt_enabled=true',
        '-e', 'NEO4J_dbms_ssl_policy_bolt_base__directory=/ssl/bolt', '-e', 'NEO4J_dbms_ssl_policy_bolt_client__auth=NONE',
        '-e', "NEO4J_server_default__advertised__address=$TlsName", '-e', "NEO4J_server_bolt_advertised__address=${TlsName}:$HostPort",
        '-e', 'NEO4J_server_memory_heap_initial__size=1g', '-e', 'NEO4J_server_memory_heap_max__size=1g',
        '-e', 'NEO4J_server_memory_pagecache_size=256m', '-e', 'NEO4J_db_transaction_timeout=10s', '-e', 'NEO4J_db_transaction_monitor_check_interval=50ms',
        '-v', "$(Join-Path $tls 'ssl'):/ssl:ro", $Image)
    $startedId = (Native 'docker' $runArgs).Output
    $env:NEO4J_AUTH = $null
    $log = ''
    for ($i = 0; $i -lt 90; $i++) { Start-Sleep -Seconds 1; $log = (Native 'docker' @('logs', $Container)).Output; if ($log -match 'INFO  Started[.]') { break } }
    Check 'the instance started' ($log -match 'INFO  Started[.]') ($log)
    Check 'the container spoken to is the one this run started' ($startedId -and ((Native 'docker' @('inspect', '-f', '{{.Id}}', $Container)).Output -eq $startedId))
    $ports = ((Native 'docker' @('inspect', '-f', '{{json .HostConfig.PortBindings}}', $Container)).Output | ConvertFrom-Json)
    $names = @($ports.PSObject.Properties.Name)
    $bind = @($ports.'7687/tcp')
    Check "only Bolt is published, on 127.0.0.1:$HostPort (no Browser / HTTP / HTTPS)" (($names.Count -eq 1) -and ($names[0] -eq '7687/tcp') -and ($bind.Count -eq 1) -and ($bind[0].HostIp -eq '127.0.0.1') -and ($bind[0].HostPort -eq "$HostPort"))
    Check 'licence acceptance is the explicit Evaluation Agreement (eval)' ($log -match 'NEO4J_ACCEPT_LICENSE_AGREEMENT=eval')
    Check 'usage-data reporting is OFF (no Neo4j telemetry contact)' (($log -notmatch 'Anonymous Usage Data is being sent') -and ($log -notmatch 'usage data'))
    Check 'HTTP / HTTPS connectors are not enabled' ($log -notmatch 'HTTP enabled|HTTPS enabled|Remote interface available at')
    Check 'Bolt is TLS-only (REQUIRED) - plaintext refused (proved in the spec too)' ((Native 'docker' @('exec', $Container, 'sh', '-c', 'grep -c "^server.bolt.tls_level=REQUIRED" /var/lib/neo4j/conf/neo4j.conf || true')).Output -match '^[1-9]')
    if ($script:Failures -gt 0) { throw 'Refusing to continue: the instance is not provably disposable / hardened.' }

    $env:ORQENTRA_NEO4J_TEST_PORT = "$HostPort"
    $env:ORQENTRA_NEO4J_TEST_ADMIN_PASSWORD = $AdminPw
    $env:NODE_EXTRA_CA_CERTS = (Join-Path $tls 'ca.crt')

    Write-Host ''
    Write-Host '=== 3. Integration spec (the adapter against the disposable instance) ===' -ForegroundColor Cyan
    $free = FreeMb
    Check "resource gate with Neo4j running: free host RAM $free MB" ($free -ge 3000)
    $spec = Jest @($IntSpec)
    Check "integration spec exit 0 (found $($spec.ExitCode)); $($spec.Passed) passed, $($spec.Skipped) skipped, $($spec.Failed.Count) failed" (($spec.ExitCode -eq 0) -and $spec.Parsed -and ($spec.Skipped -eq 0) -and ($spec.Failed.Count -eq 0) -and ($spec.Broken.Count -eq 0) -and ($spec.Passed -ge 26))
    if ($spec.ExitCode -ne 0) {
        Write-Host $spec.Output
        $state = (Native 'docker' @('inspect', '-f', '{{.State.Status}} oom={{.State.OOMKilled}} exit={{.State.ExitCode}} restarts={{.RestartCount}}', $Container)).Output
        Write-Host "  container state after the spec: $state"
        $tail = ((Native 'docker' @('logs', '--tail', '200', $Container)).Output -split "`n") | Where-Object { $_ -match 'ERROR|WARN|OutOfMemory|Exception|Stopping|Stopped|panic' } | Select-Object -Last 15
        foreach ($line in $tail) { Write-Host "  neo4j log: $line" }
    }
    foreach ($id in 'N4J-VERSION', 'TLS-HOSTNAME', 'TLS-ADAPTER-HOSTNAME', 'TLS-UNTRUSTED-CA', 'TLS-PLAINTEXT-REFUSED', 'AUTHORITY-EXACT', 'AUTHORITY-NORMALIZES',
                   'PRINCIPAL-SEPARATION', 'PROVISION-BIND', 'PROVISION-REBIND-REFUSED', 'BINDING-UNIQUE', 'WRITER-UPSERT-IDEMPOTENT', 'READER-TRAVERSE',
                   'READER-CYCLES', 'READER-DENIED', 'WRITER-DENIED', 'TENANT-MISMATCH', 'SELECTOR', 'CREDENTIAL-ROOT', 'HEALTH-READY', 'NOT-READY-TENANT',
                   'NOT-READY-EXCESS', 'NOT-READY-WRONG-ROLE', 'NOT-READY-CONSTRAINT', 'FAILURES', 'TIMEOUT-SERVER-BOUND', 'NO-LINGER') {
        Check "proved against Neo4j: $id" (@($spec.PassedNames | Where-Object { $_.Contains("${id}:") }).Count -eq 1)
    }
    $evidence = ($spec.Output -split "`n") | Where-Object { $_ -match '^S12-G4 timeout checked:' } | Select-Object -Last 1
    Write-Host "  $evidence"
    Check 'TIMEOUT evidence: 5 server-cancelled rounds, none lingering' ("$evidence" -match 'rounds=5 .*active_after_grace=0$')

    Write-Host ''
    Write-Host '=== 4. Whole shared-graph suite (unit + static; AGE integration stays skipped) ===' -ForegroundColor Cyan
    $all = Jest @()
    Check "shared-graph suite exit 0 (found $($all.ExitCode)); $($all.Passed) passed, $($all.Failed.Count) failed, broken $($all.Broken.Count)" (($all.ExitCode -eq 0) -and $all.Parsed -and ($all.Failed.Count -eq 0) -and ($all.Broken.Count -eq 0))

    if ($MutationMatrix) {
        Write-Host ''
        Write-Host '=== 5. Mutation matrix (each caught by ITS test; restored byte-identically) ===' -ForegroundColor Cyan
        $script:MutCount = 0; $script:MutCaught = 0; $script:MutFalse = 0
        foreach ($m in $Mutations) {
            $name = $m[0]; $expect = $m[1]; $runner = $m[2]
            if ($MutationFilter -and $name -notmatch $MutationFilter) { continue }
            $script:MutCount++
            $edits = [ordered]@{}; $file = $null; $applied = $true
            $k = 3
            while ($k -lt $m.Count) {
                $tok = $m[$k]
                if ($tok -is [string] -and ($tok -like 'packages/*' -or $tok -like 'scripts/*' -or $tok -like 'migrations/*' -or $tok -like 'docs/*') -and (Test-Path -LiteralPath (Join-Path $RepoRoot $tok))) {
                    $file = Join-Path $RepoRoot $tok
                    if (-not $edits.Contains($file)) { $edits[$file] = [pscustomobject]@{ Original = [IO.File]::ReadAllBytes($file); Sha = (Sha $file); Text = [IO.File]::ReadAllText($file) } }
                    $k++; continue
                }
                $find = $m[$k]; $repl = $m[$k + 1]; $k += 2
                $t = $edits[$file].Text
                if ($find -eq 'APPEND') { $edits[$file].Text = $t + "`n" + $repl + "`n"; continue }
                $at = $t.IndexOf($find)
                if ($at -lt 0 -or $t.IndexOf($find, $at + 1) -ge 0) { $applied = $false; break }
                $edits[$file].Text = $t.Substring(0, $at) + $repl + $t.Substring($at + $find.Length)
            }
            if (-not $applied) { Check "mutation applies exactly once: $name" $false; $script:MutFalse++; continue }
            try {
                foreach ($f in $edits.Keys) { [IO.File]::WriteAllText($f, $edits[$f].Text, (New-Object Text.UTF8Encoding($false))) }
                if ($runner -eq 'static') {
                    $direct = -not (BuildOrderUnchanged); $anyFailure = $direct; $detail = "BUILD-ORDER-UNCHANGED false: $direct"
                } else {
                    $r = if ($runner -eq 'int') { Jest @($IntSpec) } else { Jest $UnitSpecs }
                    $hit = @($r.Failed | Where-Object { $_.Contains($expect) })
                    $direct = ($r.ExitCode -ne 0) -and ($r.ExitCode -ne -999) -and ($r.ExitCode -ne 124) -and $r.Parsed -and ($hit.Count -gt 0) -and ($r.Broken.Count -eq 0)
                    $anyFailure = $r.ExitCode -ne 0
                    $detail = "exit $($r.ExitCode), $($r.Failed.Count) failed, broken $($r.Broken.Count)"
                }
                if ($direct) { $script:MutCaught++ } elseif ($anyFailure) { $script:MutFalse++ }
                Check "caught by $expect : $name ($detail)" $direct
            } finally {
                foreach ($f in $edits.Keys) { [IO.File]::WriteAllBytes($f, $edits[$f].Original) }
            }
            foreach ($f in $edits.Keys) { Check "  ... restored byte-identically: $(Split-Path -Leaf $f)" ((Sha $f) -eq $edits[$f].Sha) }
        }
        Write-Host "  MUTANTS: $($script:MutCount) applied, $($script:MutCaught) caught directly, $($script:MutFalse) false catches"
        Check 'every mutant caught directly, no false catch' (($script:MutCount -gt 0) -and ($script:MutCaught -eq $script:MutCount) -and ($script:MutFalse -eq 0))
        $c1 = Jest @($IntSpec)
        Check "control: the unmutated integration spec passes after the matrix (exit $($c1.ExitCode))" (($c1.ExitCode -eq 0) -and $c1.Parsed -and ($c1.Failed.Count -eq 0) -and ($c1.Skipped -eq 0))
        $c2 = Jest $UnitSpecs
        Check "control: the unmutated unit / static specs pass (exit $($c2.ExitCode))" (($c2.ExitCode -eq 0) -and $c2.Parsed -and ($c2.Failed.Count -eq 0))
        Check 'control: BUILD-ORDER-UNCHANGED' (BuildOrderUnchanged)
    }
}
finally {
    Write-Host ''
    Write-Host '=== Cleanup ===' -ForegroundColor Cyan
    Remove-Disposable
    Check 'disposable Neo4j container removed (principals, data and logs go with it)' (-not (& docker ps -aq --filter "label=$Label" 2>$null))
    Check 'disposable network removed' (-not (& docker network ls -q --filter "label=$Label" 2>$null))
    foreach ($v in @($script:Volumes | Where-Object { $_ })) { Check "disposable volume removed: $($v.Substring(0, [Math]::Min(12, $v.Length)))" (-not (& docker volume ls -q --filter "name=^$v$" 2>$null)) }
    if ($tls) { Remove-Item -LiteralPath $tls -Recurse -Force -ErrorAction SilentlyContinue; Check 'ephemeral TLS material (keys, certificates) deleted' (-not (Test-Path -LiteralPath $tls)) }
    Check 'no ephemeral TLS directory left behind' (@(Get-ChildItem -LiteralPath ([IO.Path]::GetTempPath()) -Directory -Filter 'orq-s12g4-tls-*' -ErrorAction SilentlyContinue).Count -eq 0)
    foreach ($k in $shaBefore.Keys) { if (Test-Path -LiteralPath $k) { Check "bytes unchanged by the run: $(Split-Path -Leaf $k)" ((Sha $k) -eq $shaBefore[$k]) } }
    foreach ($v in 'ORQENTRA_NEO4J_TEST_PORT', 'ORQENTRA_NEO4J_TEST_ADMIN_PASSWORD', 'NODE_EXTRA_CA_CERTS', 'NEO4J_AUTH', 'MSYS_NO_PATHCONV') { Remove-Item "Env:$v" -ErrorAction SilentlyContinue }
    $AdminPw = $null
    Write-Host ''
    if ($script:Failures -eq 0) { Write-Host "ALL $($script:Checks) CHECKS PASSED" -ForegroundColor Green }
    else { Write-Host "$($script:Failures) of $($script:Checks) CHECKS FAILED" -ForegroundColor Red }
}

exit ([int]($script:Failures -gt 0))
