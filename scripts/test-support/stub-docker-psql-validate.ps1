<#
.SYNOPSIS
    Stub `docker exec ... psql` for scripts/test-validate-db-credential.ps1 (E5). Connects to nothing.

.DESCRIPTION
    Models just enough PostgreSQL for the orqentra_validate role tool to be tested hermetically: role
    existence, CREATE/ALTER ROLE, the committed grant script, the F5 posture query and the direct-login
    proofs (including the trusted-loopback trap: a login over 127.0.0.1 is ACCEPTED WITH ANY PASSWORD, as the
    real postgres image does, so a tool that proved passwords over loopback would pass wrongly here too - the
    tests check the tool never does).

    RECORDS, per call, one JSON line in $env:ORQ_STUB_PSQL_LOG:
      Args          - the full argument list (a test proves no secret is on a command line)
      User, Kind, OverNetwork
      StdinSha256   - SHA-256 of the EXACT stdin bytes (the grant script must arrive unmodified)
      PgPasswordSet - whether PGPASSWORD reached this process through its ENVIRONMENT
      ValidatePasswordEnvSet - whether ORQENTRA_PG_VALIDATE_PASSWORD leaked into this process's environment
      Sql           - stdin with any PASSWORD '...' literal REDACTED

    STATE ($env:ORQ_STUB_PSQL_STATE, JSON): { roleExists, posture, passwordSha256, failCreate, failAlter, keepOld }.
    keepOld models a server on which ALTER ROLE ... PASSWORD leaves the PREVIOUS password working too.
    The role password is kept only as a SHA-256.
#>

$stdin = [Console]::OpenStandardInput()
$ms = New-Object IO.MemoryStream
$stdin.CopyTo($ms)
$bytes = $ms.ToArray()
$sql = [Text.Encoding]::UTF8.GetString($bytes)

function Sha([byte[]]$b) { $s = [Security.Cryptography.SHA256]::Create(); try { ([BitConverter]::ToString($s.ComputeHash($b)) -replace '-', '').ToLower() } finally { $s.Dispose() } }
function ShaText([string]$t) { Sha ([Text.Encoding]::UTF8.GetBytes($t)) }

$Exact = 't|f|f|f|f|f|f|0|0|t|t|f|f|id,organization_id,source_system|0|t|f|connector_id,event_type_definitions,fence_generation,organization_id|0|0|0|t|t'
$statePath = $env:ORQ_STUB_PSQL_STATE
$state = if ($statePath -and (Test-Path $statePath)) { Get-Content $statePath -Raw | ConvertFrom-Json } else { [pscustomobject]@{ roleExists = $false; posture = $Exact; passwordSha256 = ''; failCreate = $false; failAlter = $false } }
function Save-State { if ($statePath) { $state | ConvertTo-Json | Set-Content -Path $statePath -Encoding utf8 } }

$user = $null
for ($i = 0; $i -lt $args.Count; $i++) { if ($args[$i] -eq '-U' -and $i + 1 -lt $args.Count) { $user = $args[$i + 1] } }
$joined = $args -join ' '
$overNetwork = $joined -match 'hostname -i'

$kind = switch -Regex -CaseSensitive ($sql) {
    '\\set ON_ERROR_STOP on'                       { 'grant-script'; break }
    'CREATE ROLE'                                  { 'create-role'; break }
    'ALTER ROLE .* PASSWORD'                       { 'alter-password'; break }
    'rolcanlogin, r\.rolsuper'                     { 'posture'; break }
    'FROM pg_roles WHERE rolname'                  { 'role-count'; break }
    'session_user'                                 { 'login-proof'; break }
    'credential_ref|event_type_definitions FROM|event_type_fence_generation FROM|declaration_sha256|SELECT \*|DELETE FROM|organizations|SET ROLE' { 'denial-probe'; break }
    default                                        { 'other' }
}

if ($env:ORQ_STUB_PSQL_LOG) {
    $entry = [ordered]@{
        Args = @($args); User = $user; Kind = $kind; OverNetwork = $overNetwork; StdinSha256 = (Sha $bytes)
        PgPasswordSet = -not [string]::IsNullOrEmpty($env:PGPASSWORD)
        ValidatePasswordEnvSet = -not [string]::IsNullOrEmpty($env:ORQENTRA_PG_VALIDATE_PASSWORD)
        Sql = ($sql -replace "PASSWORD\s+'[^']*'", "PASSWORD '<redacted>'")
    }
    [IO.File]::AppendAllText($env:ORQ_STUB_PSQL_LOG, (($entry | ConvertTo-Json -Compress -Depth 4) + "`n"))
}

# -- The runtime role's own sessions -------------------------------------------------------------
if ($user -eq 'orqentra_validate') {
    # Loopback is TRUSTED by the real image: any password is accepted there. Over the network: scram.
    $given = ShaText $env:PGPASSWORD
    $authOk = $state.roleExists -and ((-not $overNetwork) -or $given -eq $state.passwordSha256 -or ($state.oldPasswordSha256 -and $given -eq $state.oldPasswordSha256))
    if (-not $authOk) {
        [Console]::Error.WriteLine('psql: error: FATAL:  password authentication failed for user "orqentra_validate"')
        exit 2
    }
    switch ($kind) {
        'login-proof'  { Write-Output 'orqentra_validate|orqentra_validate|0|0'; exit 0 }
        'denial-probe' { [Console]::Error.WriteLine('ERROR:  permission denied for table connectors'); exit 3 }
        default        { Write-Output '1'; exit 0 }
    }
}

# -- The owner's sessions ------------------------------------------------------------------------
switch ($kind) {
    'role-count' { Write-Output $(if ($state.roleExists) { '1' } else { '0' }); exit 0 }
    'posture'    { Write-Output $state.posture; exit 0 }
    'create-role' {
        if ($state.failCreate) { [Console]::Error.WriteLine("ERROR:  simulated failure: CREATE ROLE orqentra_validate ... PASSWORD '<echoed>'"); exit 3 }
        if ($state.roleExists) { [Console]::Error.WriteLine('ERROR:  role "orqentra_validate" already exists'); exit 3 }
        if ($sql -match "PASSWORD\s+'([^']+)'") { $state.passwordSha256 = ShaText $Matches[1] }
        $state.roleExists = $true
        Save-State
        exit 0
    }
    'alter-password' {
        if ($state.failAlter) { [Console]::Error.WriteLine('ERROR:  simulated failure'); exit 3 }
        if ($state.keepOld) { $state | Add-Member -NotePropertyName oldPasswordSha256 -NotePropertyValue $state.passwordSha256 -Force }
        if ($sql -match "PASSWORD\s+'([^']+)'") { $state.passwordSha256 = ShaText $Matches[1] }
        Save-State
        exit 0
    }
    'grant-script' { exit 0 }
    default { exit 0 }
}
