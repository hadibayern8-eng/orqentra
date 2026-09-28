<#
.SYNOPSIS
    Stub `docker exec ... psql` for scripts/test-ingest-db-credential.ps1 (Item 12, S5b).

.DESCRIPTION
    Models just enough PostgreSQL for the orqentra_ingest role wrapper to be tested hermetically: role
    existence, CREATE/ALTER ROLE, the committed grant script, the posture query and the direct-login
    proof. It connects to nothing.

    RECORDS, per call, one JSON line in $env:ORQ_STUB_PSQL_LOG:
      Args          - the full argument list (so a test can prove no secret is on a command line)
      User          - the -U value
      Kind          - which statement class the stdin carried
      StdinSha256   - SHA-256 of the EXACT stdin bytes (the grant script must arrive unmodified)
      PgPasswordSet - whether PGPASSWORD reached this process through its ENVIRONMENT
      Sql           - the stdin text with any PASSWORD '...' literal REDACTED, never the value

    STATE ($env:ORQ_STUB_PSQL_STATE, JSON): { roleExists, posture, passwordSha256 }. The role's password
    is kept only as a SHA-256, so the direct-login model can tell right from wrong without this stub
    ever writing a password to disk.
#>

$stdin = [Console]::OpenStandardInput()
$ms = New-Object IO.MemoryStream
$stdin.CopyTo($ms)
$bytes = $ms.ToArray()
$sql = [Text.Encoding]::UTF8.GetString($bytes)

function Sha([byte[]]$b) { $s = [Security.Cryptography.SHA256]::Create(); try { ([BitConverter]::ToString($s.ComputeHash($b)) -replace '-', '').ToLower() } finally { $s.Dispose() } }
function ShaText([string]$t) { Sha ([Text.Encoding]::UTF8.GetBytes($t)) }

$statePath = $env:ORQ_STUB_PSQL_STATE
$state = if ($statePath -and (Test-Path $statePath)) { Get-Content $statePath -Raw | ConvertFrom-Json } else { [pscustomobject]@{ roleExists = $false; posture = 't|f|f|f|f|f|f|0|0|t|f|0'; passwordSha256 = '' } }
function Save-State { if ($statePath) { $state | ConvertTo-Json | Set-Content -Path $statePath -Encoding utf8 } }

$user = $null
for ($i = 0; $i -lt $args.Count; $i++) { if ($args[$i] -eq '-U' -and $i + 1 -lt $args.Count) { $user = $args[$i + 1] } }

# Case-sensitive, grant script first: its comments mention roles and passwords in prose.
$kind = switch -Regex -CaseSensitive ($sql) {
    '\\set ON_ERROR_STOP on'            { 'grant-script'; break }
    'CREATE ROLE'                       { 'create-role'; break }
    'ALTER ROLE .* PASSWORD'            { 'alter-password'; break }
    'rolcanlogin, r\.rolsuper'          { 'posture'; break }
    'FROM pg_roles WHERE rolname'       { 'role-count'; break }
    'session_user'                      { 'login-proof'; break }
    'DELETE FROM|organizations|SET ROLE' { 'denial-probe'; break }
    default                             { 'other' }
}

if ($env:ORQ_STUB_PSQL_LOG) {
    $entry = [ordered]@{
        Args = @($args); User = $user; Kind = $kind; StdinSha256 = (Sha $bytes)
        PgPasswordSet = -not [string]::IsNullOrEmpty($env:PGPASSWORD)
        Sql = ($sql -replace "PASSWORD\s+'[^']*'", "PASSWORD '<redacted>'")
    }
    [IO.File]::AppendAllText($env:ORQ_STUB_PSQL_LOG, (($entry | ConvertTo-Json -Compress -Depth 4) + "`n"))
}

# -- The runtime role's own sessions -------------------------------------------------------------
if ($user -eq 'orqentra_ingest') {
    if (-not $state.roleExists -or (ShaText $env:PGPASSWORD) -ne $state.passwordSha256) {
        [Console]::Error.WriteLine('psql: error: FATAL:  password authentication failed for user "orqentra_ingest"')
        exit 2
    }
    switch ($kind) {
        'login-proof'  { Write-Output 'orqentra_ingest|orqentra_ingest|0'; exit 0 }
        'denial-probe' { [Console]::Error.WriteLine('ERROR:  permission denied for table connectors'); exit 3 }
        default        { Write-Output '1'; exit 0 }
    }
}

# -- The owner's sessions ------------------------------------------------------------------------
switch ($kind) {
    'role-count' { Write-Output $(if ($state.roleExists) { '1' } else { '0' }); exit 0 }
    'posture'    { Write-Output $state.posture; exit 0 }
    'create-role' {
        if ($state.roleExists) { [Console]::Error.WriteLine('ERROR:  role "orqentra_ingest" already exists'); exit 3 }
        if ($sql -match "PASSWORD\s+'([^']+)'") { $state.passwordSha256 = ShaText $Matches[1] }
        $state.roleExists = $true
        Save-State
        exit 0
    }
    'alter-password' {
        if ($sql -match "PASSWORD\s+'([^']+)'") { $state.passwordSha256 = ShaText $Matches[1] }
        Save-State
        exit 0
    }
    'grant-script' { exit 0 }
    default { exit 0 }
}
