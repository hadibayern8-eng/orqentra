<#
.SYNOPSIS
    Tests for scripts/ingest-service-principal.ps1 (Item 12, S5b). Every store is a TEMP directory;
    the real DPAPI store under the user profile is never read or written.

.DESCRIPTION
    Covered:
      1.  create writes both halves; status reports configured
      2.  create refuses to overwrite existing material (either half) and leaves it byte-identical
      3.  rotate produces a different secret AND verifier; the client id is unchanged; the old secret
          no longer verifies and the new one does - checked with IAM's OWN compiled verifySecret
      4.  the verifier comes from IAM's hashSecret: IAM's exact Argon2id parameters, round-trips
      5.  status and every action print no secret and no verifier
      6.  a corrupt half fails closed (status and both loads)
      7.  a missing half fails closed (both loads refuse; status says partial)
      8.  halves from different generations are refused as partial
      9.  load-iam sets ONLY the IAM names; load-api sets ONLY the API names
      10. disable requires -ConfirmDisable and then removes both halves
      11. rotate with nothing to rotate is refused
      12. no generated value is written to any tracked file or to infra/docker/.env
      13. the secret never reaches a command line (source check) and is never persisted to the
          User/Machine environment
#>
$ErrorActionPreference = 'Continue'
$Tool     = Join-Path $PSScriptRoot 'ingest-service-principal.ps1'
$RepoRoot = Split-Path -Parent $PSScriptRoot
$IamCrypto = Join-Path $RepoRoot 'services\orqentra-iam\dist\services\orqentra-iam\src\common\crypto\argon2-parameters.js'
$IamParamsSrc = Join-Path $RepoRoot 'services\orqentra-iam\src\common\crypto\argon2-parameters.ts'
$Fixture  = Join-Path ([IO.Path]::GetTempPath()) "orq-sp-tests-$([guid]::NewGuid().ToString('N'))"
New-Item -ItemType Directory -Path $Fixture -Force | Out-Null

$script:Pass = 0; $script:Fail = 0
function Check {
    param([string]$Name, [bool]$Ok, [string]$Detail)
    if ($Ok) { Write-Host "  [PASS] $Name" -ForegroundColor Green; $script:Pass++ }
    else { Write-Host "  [FAIL] $Name" -ForegroundColor Red; if ($Detail) { Write-Host "         $Detail" -ForegroundColor DarkGray }; $script:Fail++ }
}
function Invoke-Sp {
    param([string]$Store, [string[]]$ToolArgs)
    $raw = & powershell -NoProfile -ExecutionPolicy Bypass -File $Tool @ToolArgs -StoreDir $Store 2>&1 | Out-String
    return [pscustomobject]@{ Out = ($raw -replace '\s+', ' '); Exit = $LASTEXITCODE }
}
# Loads in a CHILD process and reports which of the four names ended up set (lengths only, never values).
function Invoke-Load {
    param([string]$Store, [string]$Action)
    $cmd = "& '$Tool' -Action $Action -StoreDir '$Store' | Out-Null; " +
           "foreach (`$n in 'SERVICE_PRINCIPAL_CLIENT_ID','SERVICE_PRINCIPAL_SECRET_HASH','IamServiceToken__ClientId','IamServiceToken__ClientSecret') { " +
           "  `$v = [Environment]::GetEnvironmentVariable(`$n, 'Process'); 'SET:' + `$n + '=' + [bool]`$v }"
    $raw = & powershell -NoProfile -ExecutionPolicy Bypass -Command $cmd 2>&1 | Out-String
    return [pscustomobject]@{ Out = $raw; Exit = $LASTEXITCODE }
}
function Get-Plain { param($s) $b = [Runtime.InteropServices.Marshal]::SecureStringToBSTR($s); try { [Runtime.InteropServices.Marshal]::PtrToStringBSTR($b) } finally { [Runtime.InteropServices.Marshal]::ZeroFreeBSTR($b) } }
function Read-Pair {
    param([string]$Store)
    $api = Import-Clixml -LiteralPath (Join-Path $Store '.orqentra-sp-api.xml')
    $iam = Import-Clixml -LiteralPath (Join-Path $Store '.orqentra-sp-iam.xml')
    return [pscustomobject]@{ ClientId = $api.ClientId; IamClientId = $iam.ClientId; Generation = $api.Generation; IamGeneration = $iam.Generation
                              Secret = (Get-Plain $api.ClientSecret); Verifier = (Get-Plain $iam.SecretHash) }
}
# IAM's OWN compiled verifySecret. Values travel through the child's environment, never argv.
function Test-IamVerify {
    param([string]$Verifier, [string]$Secret)
    $env:ORQ_T_H = $Verifier; $env:ORQ_T_S = $Secret
    try {
        $js = "require(process.argv[1]).verifySecret(process.env.ORQ_T_H, process.env.ORQ_T_S).then(r => process.stdout.write(String(r)), () => process.stdout.write('error'))"
        return ((& node -e $js $IamCrypto) -eq 'true')
    }
    finally { Remove-Item Env:ORQ_T_H, Env:ORQ_T_S -ErrorAction SilentlyContinue }
}

try {
    $store = Join-Path $Fixture 'main'

    Write-Host '=== 1, 4, 5: create ===' -ForegroundColor Cyan
    $c = Invoke-Sp $store @('-Action', 'create')
    Check '1a. create succeeds' ($c.Exit -eq 0) $c.Out
    Check '1b. both halves written' ((Test-Path (Join-Path $store '.orqentra-sp-api.xml')) -and (Test-Path (Join-Path $store '.orqentra-sp-iam.xml')))
    $p1 = Read-Pair $store
    $st = Invoke-Sp $store @('-Action', 'status')
    Check '1c. status reports configured' ($st.Out -match 'state : configured')
    Check '1d. one platform client id, identical in both halves' ($p1.ClientId -ceq 'orqentra-api-connector-dispatch' -and $p1.IamClientId -ceq $p1.ClientId)
    Check '4a. secret is at least 48 characters from the URL-safe alphabet' ($p1.Secret.Length -ge 48 -and $p1.Secret -match '^[A-Za-z0-9_-]+$')
    $iamParams = Get-Content -LiteralPath $IamParamsSrc -Raw
    $m = [regex]::Match($iamParams, 'memoryCost:\s*(\d+),\s*timeCost:\s*(\d+),\s*parallelism:\s*(\d+)')
    Check '4b. verifier carries IAM''s EXACT Argon2id parameters' ($m.Success -and $p1.Verifier -match "^\`$argon2id\`$v=19\`$m=$($m.Groups[1].Value),t=$($m.Groups[2].Value),p=$($m.Groups[3].Value)\`$") $p1.Verifier.Substring(0, 30)
    Check '4c. IAM''s verifySecret accepts the stored secret against the stored verifier' (Test-IamVerify $p1.Verifier $p1.Secret)
    Check '4d. IAM''s verifySecret rejects a different secret' (-not (Test-IamVerify $p1.Verifier ($p1.Secret + 'x')))
    foreach ($o in @($c, $st)) {
        Check '5a. no secret in output' ($o.Out -notmatch [regex]::Escape($p1.Secret))
        Check '5b. no verifier in output' ($o.Out -notmatch [regex]::Escape($p1.Verifier) -and $o.Out -notmatch '\$argon2id\$')
    }

    Write-Host '=== 2: create refuses to overwrite ===' -ForegroundColor Cyan
    $hashesBefore = @((Get-FileHash (Join-Path $store '.orqentra-sp-api.xml')).Hash, (Get-FileHash (Join-Path $store '.orqentra-sp-iam.xml')).Hash)
    $c2 = Invoke-Sp $store @('-Action', 'create')
    $hashesAfter = @((Get-FileHash (Join-Path $store '.orqentra-sp-api.xml')).Hash, (Get-FileHash (Join-Path $store '.orqentra-sp-iam.xml')).Hash)
    Check '2a. second create exits non-zero' ($c2.Exit -ne 0 -and $c2.Out -match 'Refusing to overwrite')
    Check '2b. existing material byte-identical' (($hashesBefore -join '') -eq ($hashesAfter -join ''))
    $half = Join-Path $Fixture 'half'; New-Item -ItemType Directory $half | Out-Null
    Copy-Item (Join-Path $store '.orqentra-sp-iam.xml') $half
    $c2b = Invoke-Sp $half @('-Action', 'create')
    Check '2c. create refuses even when only ONE half exists' ($c2b.Exit -ne 0)

    Write-Host '=== 3: rotate ===' -ForegroundColor Cyan
    $rot = Invoke-Sp $store @('-Action', 'rotate')
    $p2 = Read-Pair $store
    Check '3a. rotate succeeds' ($rot.Exit -eq 0) $rot.Out
    Check '3b. new secret differs from the old' ($p2.Secret -cne $p1.Secret)
    Check '3c. new verifier differs from the old' ($p2.Verifier -cne $p1.Verifier)
    Check '3d. client id unchanged by rotation' ($p2.ClientId -ceq $p1.ClientId -and $p2.IamClientId -ceq $p1.ClientId)
    Check '3e. generation changed and matches across halves' ($p2.Generation -ne $p1.Generation -and $p2.Generation -eq $p2.IamGeneration)
    Check '3f. the OLD secret no longer verifies (IAM verifySecret)' (-not (Test-IamVerify $p2.Verifier $p1.Secret))
    Check '3g. the NEW secret verifies (IAM verifySecret)' (Test-IamVerify $p2.Verifier $p2.Secret)
    Check '3h. rotation output carries neither secret' ($rot.Out -notmatch [regex]::Escape($p1.Secret) -and $rot.Out -notmatch [regex]::Escape($p2.Secret))
    Check '3i. rotation states the issued-token limitation' ($rot.Out -match 'stay valid until their own expiry')

    Write-Host '=== 9: each load sets only its own half ===' -ForegroundColor Cyan
    $li = Invoke-Load $store 'load-iam'
    Check '9a. load-iam sets SERVICE_PRINCIPAL_CLIENT_ID'   ($li.Out -match 'SET:SERVICE_PRINCIPAL_CLIENT_ID=True')
    Check '9b. load-iam sets SERVICE_PRINCIPAL_SECRET_HASH' ($li.Out -match 'SET:SERVICE_PRINCIPAL_SECRET_HASH=True')
    Check '9c. load-iam does NOT set the raw secret'         ($li.Out -match 'SET:IamServiceToken__ClientSecret=False')
    Check '9d. load-iam does NOT set the API client id'      ($li.Out -match 'SET:IamServiceToken__ClientId=False')
    $la = Invoke-Load $store 'load-api'
    Check '9e. load-api sets IamServiceToken__ClientId'      ($la.Out -match 'SET:IamServiceToken__ClientId=True')
    Check '9f. load-api sets IamServiceToken__ClientSecret'  ($la.Out -match 'SET:IamServiceToken__ClientSecret=True')
    Check '9g. load-api does NOT set the verifier'           ($la.Out -match 'SET:SERVICE_PRINCIPAL_SECRET_HASH=False')
    Check '9h. load-api does NOT set the IAM client id'      ($la.Out -match 'SET:SERVICE_PRINCIPAL_CLIENT_ID=False')
    Check '9i. neither load printed a value' ($li.Out -notmatch [regex]::Escape($p2.Verifier) -and $la.Out -notmatch [regex]::Escape($p2.Secret))

    Write-Host '=== 6-8: corrupt, missing and mismatched halves fail closed ===' -ForegroundColor Cyan
    $corrupt = Join-Path $Fixture 'corrupt'; New-Item -ItemType Directory $corrupt | Out-Null
    Copy-Item (Join-Path $store '.orqentra-sp-iam.xml') $corrupt
    Set-Content -Path (Join-Path $corrupt '.orqentra-sp-api.xml') -Value '<Objs Version="1.1.0.1"><Obj><garbage' -Encoding utf8
    foreach ($a in 'status', 'load-api', 'load-iam') {
        $o = Invoke-Sp $corrupt @('-Action', $a)
        Check "6. corrupt half: $a fails closed" ($o.Exit -ne 0 -and $o.Out -match 'Could not decrypt|malformed')
    }
    $tampered = Join-Path $Fixture 'tampered'; New-Item -ItemType Directory $tampered | Out-Null
    Copy-Item (Join-Path $store '.orqentra-sp-iam.xml') $tampered
    $x = Get-Content (Join-Path $store '.orqentra-sp-api.xml') -Raw
    ($x -replace 'orqentra-api-connector-dispatch', 'some-other-client') | Set-Content (Join-Path $tampered '.orqentra-sp-api.xml') -Encoding unicode
    $o = Invoke-Sp $tampered @('-Action', 'load-api')
    Check '6b. a half carrying another client id is refused as partial' ($o.Exit -ne 0 -and $o.Out -match 'PARTIALLY')

    $missing = Join-Path $Fixture 'missing'; New-Item -ItemType Directory $missing | Out-Null
    Copy-Item (Join-Path $store '.orqentra-sp-iam.xml') $missing
    foreach ($a in 'load-api', 'load-iam') {
        $o = Invoke-Sp $missing @('-Action', $a)
        Check "7. missing API half: $a fails closed" ($o.Exit -ne 0 -and $o.Out -match 'PARTIALLY')
    }
    $ms = Invoke-Sp $missing @('-Action', 'status')
    Check '7c. status reports partial' ($ms.Out -match 'state : partial')

    $mixed = Join-Path $Fixture 'mixed'; New-Item -ItemType Directory $mixed | Out-Null
    $other = Join-Path $Fixture 'other'
    $null = Invoke-Sp $other @('-Action', 'create')
    Copy-Item (Join-Path $store '.orqentra-sp-api.xml') $mixed
    Copy-Item (Join-Path $other '.orqentra-sp-iam.xml') $mixed
    $o = Invoke-Sp $mixed @('-Action', 'load-iam')
    Check '8. halves from different generations are refused' ($o.Exit -ne 0 -and $o.Out -match 'PARTIALLY')

    Write-Host '=== 10-11: disable and rotate-with-nothing ===' -ForegroundColor Cyan
    $d0 = Invoke-Sp $other @('-Action', 'disable')
    Check '10a. disable without -ConfirmDisable is refused' ($d0.Exit -ne 0 -and (Test-Path (Join-Path $other '.orqentra-sp-api.xml')))
    $d1 = Invoke-Sp $other @('-Action', 'disable', '-ConfirmDisable')
    Check '10b. disable -ConfirmDisable removes both halves' ($d1.Exit -eq 0 -and -not (Test-Path (Join-Path $other '.orqentra-sp-api.xml')) -and -not (Test-Path (Join-Path $other '.orqentra-sp-iam.xml')))
    Check '10c. disable states the issued-token limitation' ($d1.Out -match 'stay valid until their own expiry')
    $r0 = Invoke-Sp (Join-Path $Fixture 'empty') @('-Action', 'rotate')
    Check '11. rotate with nothing to rotate is refused' ($r0.Exit -ne 0 -and $r0.Out -match 'Nothing to rotate')
    $l0 = Invoke-Sp (Join-Path $Fixture 'empty') @('-Action', 'load-api')
    Check '11b. load with no store fails closed and names the create action' ($l0.Exit -ne 0 -and $l0.Out -match '-Action create')

    Write-Host '=== 12-13: nothing leaves the store ===' -ForegroundColor Cyan
    $leakTracked = @()
    foreach ($v in @($p1.Secret, $p2.Secret, $p1.Verifier, $p2.Verifier)) {
        $hit = & git -C $RepoRoot grep -F -l -e $v -- . 2>$null
        if ($hit) { $leakTracked += $hit }
    }
    Check '12a. no generated secret or verifier in any tracked file' ($leakTracked.Count -eq 0)
    $dotEnv = Join-Path $RepoRoot 'infra\docker\.env'
    $envText = if (Test-Path $dotEnv) { Get-Content $dotEnv -Raw } else { '' }
    Check '12b. none in infra/docker/.env' (-not ($envText.Contains($p1.Secret) -or $envText.Contains($p2.Secret) -or $envText.Contains($p1.Verifier) -or $envText.Contains($p2.Verifier)))
    Check '12c. nothing written outside the store directory (only the two halves exist there)' (@(Get-ChildItem $store -Force).Count -eq 2)
    $code = (Get-Content -LiteralPath $Tool | Where-Object { $_ -notmatch '^\s*#' }) -join "`n"
    Check '13a. the verifier helper receives only its script path as arguments' ($code -match "\`$psi\.Arguments = '`"' \+ \`$HashScript \+ '`"'")
    Check '13b. the secret is written to the helper''s STDIN' ($code -match 'GetBytes\(\$Secret\)' -and $code -match '\$stdin\.Write\(')
    Check '13c. never persists to the User/Machine environment' ($code -notmatch "SetEnvironmentVariable\([^)]*'(User|Machine)'")
    Check '13d. stores via DPAPI CurrentUser (Export-Clixml of SecureString)' ($code -match 'Export-Clixml' -and $code -match 'ConvertTo-SecureString')
}
finally {
    Remove-Item -LiteralPath $Fixture -Recurse -Force -ErrorAction SilentlyContinue
}

Write-Host ''
Write-Host "ingest-service-principal: $script:Pass passed, $script:Fail failed" -ForegroundColor $(if ($script:Fail -eq 0) { 'Green' } else { 'Red' })
if ($script:Fail -gt 0) { exit 1 }
exit 0
