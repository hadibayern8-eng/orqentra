<#
.SYNOPSIS
    Build Order Step 12, S12-G2 - DISPOSABLE proof of scripts/graph-db-credential.ps1 (the AGE graph runtime credential
    tool). Called by scripts/test-graph-age-harness.ps1; never targets real development.

.DESCRIPTION
    Requires a disposable container and a database (name ending in graph_age_test) that already carry AGE 1.6.0, the graph
    roles, the orq_graph wrapper schema and the exact grants; the database owner password arrives in PGPASSWORD (this
    process only). Every credential store lives in a TEMPORARY directory that is removed at the end; the operator's
    profile is never written. Each check prints `CREDCHECK <ID> PASS|FAIL` so the mutation matrix can require the
    intended one. Exit 0 only when every check passed.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Container,
    [Parameter(Mandatory)][string]$Database
)

$ErrorActionPreference = 'Continue'
$Tool = Join-Path $PSScriptRoot 'graph-db-credential.ps1'
if ($Database -notmatch 'graph_age_test$' -or $Container -notmatch 'disposable$') { throw 'Refusing: the target is not unmistakably disposable.' }
if ([string]::IsNullOrEmpty($env:PGPASSWORD)) { throw 'PGPASSWORD (disposable owner) is required in this process.' }

$Temp = Join-Path ([IO.Path]::GetTempPath()) ('orq-s12g2-cred-' + [guid]::NewGuid().ToString('N').Substring(0, 10))
$Store = Join-Path $Temp 'store'
$Wrong = Join-Path $Temp 'wrong'
New-Item -ItemType Directory -Path $Store, $Wrong -Force | Out-Null
$script:Failures = 0
$EnvNames = 'ORQENTRA_PG_GRAPH_WRITER_PASSWORD', 'ORQENTRA_PG_GRAPH_READER_PASSWORD'
$persistentBefore = @{}
foreach ($n in $EnvNames) { foreach ($scope in 'User', 'Machine') { $persistentBefore["$scope/$n"] = [Environment]::GetEnvironmentVariable($n, $scope) } }

function CredCheck {
    param([string]$Id, [bool]$Ok, [string]$Detail)
    if ($Ok) { Write-Host "CREDCHECK $Id PASS" -ForegroundColor Green }
    else { Write-Host "CREDCHECK $Id FAIL $Detail" -ForegroundColor Red; $script:Failures++ }
}
function Tool {
    param([string[]]$Arguments, [string]$StoreDir = $Store)
    $a = @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', $Tool) + $Arguments + @('-StoreDir', $StoreDir)
    $out = (& powershell.exe @a 2>&1 | ForEach-Object { "$_" }) -join "`n"
    return [pscustomobject]@{ Output = $out; ExitCode = $LASTEXITCODE }
}
function Db { param([string]$Identity, [string]$Action) Tool @('-Identity', $Identity, '-Action', $Action, '-PostgresContainer', $Container, '-Database', $Database, '-AllowNonDevDatabase') }
function Owner {
    param([string]$Sql)
    $r = $Sql | & docker exec -i -e PGPASSWORD $Container psql -h 127.0.0.1 -U orqentra_dev -d $Database -v ON_ERROR_STOP=1 -qAt -f - 2>&1
    return $LASTEXITCODE
}
function StoredPassword {
    param([string]$Path)
    $s = Import-Clixml -LiteralPath $Path
    $b = [Runtime.InteropServices.Marshal]::SecureStringToBSTR($s.Password)
    try { return [Runtime.InteropServices.Marshal]::PtrToStringBSTR($b) } finally { [Runtime.InteropServices.Marshal]::ZeroFreeBSTR($b) }
}

$outputs = New-Object System.Collections.Generic.List[string]
try {
    $w = Db writer provision-password; $outputs.Add($w.Output)
    CredCheck 'CRED-PROVISION-WRITER' ($w.ExitCode -eq 0) ($w.Output -split "`n" | Where-Object { $_ -match 'ERROR' } | Select-Object -First 1)
    $r = Db reader provision-password; $outputs.Add($r.Output)
    CredCheck 'CRED-PROVISION-READER' ($r.ExitCode -eq 0) ($r.Output -split "`n" | Where-Object { $_ -match 'ERROR' } | Select-Object -First 1)
    CredCheck 'CRED-PROOF-DENIALS' (($w.Output -match 'denied as expected: direct Cypher') -and ($r.Output -match 'denied as expected: writer wrapper') -and ($w.Output -match 'does not authenticate as orqentra_graph_reader'))

    $wPath = Join-Path $Store '.orqentra-pg-graph-writer.xml'; $rPath = Join-Path $Store '.orqentra-pg-graph-reader.xml'
    $wPw = StoredPassword $wPath; $rPw = StoredPassword $rPath
    CredCheck 'CRED-STRONG' (($wPw.Length -eq 48) -and ($rPw.Length -eq 48))
    CredCheck 'CRED-SEPARATE' ($wPw -cne $rPw)
    $plain = $false
    foreach ($p in $wPath, $rPath) {
        $bytes = [IO.File]::ReadAllBytes($p)
        $ascii = [Text.Encoding]::ASCII.GetString($bytes); $utf16 = [Text.Encoding]::Unicode.GetString($bytes)
        foreach ($pw in $wPw, $rPw) { if ($ascii.Contains($pw) -or $utf16.Contains($pw)) { $plain = $true } }
    }
    CredCheck 'CRED-NO-PLAINTEXT' (-not $plain)
    $aclOk = $true
    foreach ($p in $wPath, $rPath) {
        $acl = Get-Acl -LiteralPath $p
        $me = [Security.Principal.WindowsIdentity]::GetCurrent().User.Value
        $rules = @($acl.Access)
        if (-not $acl.AreAccessRulesProtected -or $rules.Count -ne 1 -or $rules[0].IdentityReference.Translate([Security.Principal.SecurityIdentifier]).Value -ne $me) { $aclOk = $false }
    }
    CredCheck 'CRED-ACL-OPERATOR-ONLY' $aclOk

    $vw = Db writer verify-role; $vr = Db reader verify-role; $outputs.Add($vw.Output); $outputs.Add($vr.Output)
    CredCheck 'CRED-VERIFY' (($vw.ExitCode -eq 0) -and ($vr.ExitCode -eq 0))

    $rot = Db writer rotate-password; $outputs.Add($rot.Output)
    $wPw2 = StoredPassword $wPath
    CredCheck 'CRED-ROTATE' (($rot.ExitCode -eq 0) -and ($rot.Output -match 'previous password: refused') -and ($wPw2 -cne $wPw))

    # load: Process scope of the child only; never User / Machine
    $child = (& powershell.exe -NoProfile -ExecutionPolicy Bypass -Command "& '$Tool' -Identity reader -Action load -StoreDir '$Store' | Out-Null; if (`$env:ORQENTRA_PG_GRAPH_READER_PASSWORD) { 'SET' } else { 'UNSET' }" 2>&1 | ForEach-Object { "$_" }) -join "`n"
    $persistent = $false
    foreach ($n in $EnvNames) { foreach ($scope in 'User', 'Machine') { if ([Environment]::GetEnvironmentVariable($n, $scope) -ne $persistentBefore["$scope/$n"]) { $persistent = $true } } }
    CredCheck 'CRED-LOAD-PROCESS-ONLY' (($child -match '(?m)^SET$') -and -not $persistent) $child
    CredCheck 'CRED-NO-PERSISTENT-ENV' (-not $persistent)

    # a store written for the other role is refused
    Copy-Item -LiteralPath $wPath -Destination (Join-Path $Wrong '.orqentra-pg-graph-reader.xml')
    $wr = Tool @('-Identity', 'reader', '-Action', 'load') $Wrong
    CredCheck 'CRED-WRONG-ROLE' (($wr.ExitCode -ne 0) -and ($wr.Output -match 'written for another role'))
    Set-Content -LiteralPath (Join-Path $Wrong '.orqentra-pg-graph-writer.xml') -Value 'not a credential' -Encoding ascii
    $co = Tool @('-Identity', 'writer', '-Action', 'load') $Wrong
    CredCheck 'CRED-CORRUPT-STORE' ($co.ExitCode -ne 0)

    # drift is refused, by class
    $null = Owner 'GRANT EXECUTE ON FUNCTION orq_graph.upsert_vertex(text, text, jsonb) TO orqentra_graph_reader;'
    $gd = Db reader verify-role
    $null = Owner 'REVOKE EXECUTE ON FUNCTION orq_graph.upsert_vertex(text, text, jsonb) FROM orqentra_graph_reader;'
    CredCheck 'CRED-GRANT-DRIFT' (($gd.ExitCode -ne 0) -and ($gd.Output -match 'refusal: GRANT_DRIFT'))
    $null = Owner 'ALTER ROLE orqentra_graph_writer CREATEDB;'
    $rd = Db writer verify-role
    $null = Owner 'ALTER ROLE orqentra_graph_writer NOCREATEDB;'
    CredCheck 'CRED-ROLE-DRIFT' (($rd.ExitCode -ne 0) -and ($rd.Output -match 'refusal: ROLE_DRIFT'))
    $nt = Tool @('-Identity', 'writer', '-Action', 'verify-role')
    CredCheck 'CRED-NO-DEFAULT-TARGET' (($nt.ExitCode -ne 0) -and ($nt.Output -match 'There is no default target'))
    $again = Db writer provision-password
    CredCheck 'CRED-NEVER-OVERWRITES' (($again.ExitCode -ne 0) -and ((StoredPassword $wPath) -ceq $wPw2))

    $leak = $false
    foreach ($o in @($outputs) + @($gd.Output, $rd.Output, $wr.Output, $co.Output, $child)) { foreach ($pw in $wPw, $rPw, $wPw2) { if ($o -and $o.Contains($pw)) { $leak = $true } } }
    CredCheck 'CRED-NO-SECRET-IN-OUTPUT' (-not $leak)
}
finally {
    foreach ($n in $EnvNames) {
        foreach ($scope in 'User', 'Machine') {
            if ([Environment]::GetEnvironmentVariable($n, $scope) -ne $persistentBefore["$scope/$n"]) {
                try { [Environment]::SetEnvironmentVariable($n, $persistentBefore["$scope/$n"], $scope) } catch { }
            }
        }
    }
    $wPw = $null; $rPw = $null; $wPw2 = $null
    Remove-Item -LiteralPath $Temp -Recurse -Force -ErrorAction SilentlyContinue
    CredCheck 'CRED-TEMP-STORES-REMOVED' (-not (Test-Path -LiteralPath $Temp))
}
Write-Host "CREDSUMMARY failures=$($script:Failures)"
exit ([int]($script:Failures -gt 0))
