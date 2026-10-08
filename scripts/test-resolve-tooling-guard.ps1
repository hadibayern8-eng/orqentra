<#
.SYNOPSIS
    PERMANENT static guard for the S13-5 resolver credential + runtime tooling. Hermetic: reads tracked files only and
    runs the bounded-process self-test. No database, no docker, no credential store.

.DESCRIPTION
    Pins the invariants that must never drift:
      - V044 frozen bytes, no V045, no tool ever runs Flyway;
      - the overlay is the reviewed one (digest pinned in the runtime tool), its role is the LITERAL orqentra_resolve, its
        gate is the exact S13-4 enabling value, and every target / secret value is a ${...:?} interpolation;
      - the tracked base configuration never enables the persistent registry or names the resolver role / password;
      - the credential tool: role is a literal (never a parameter), the store is CurrentUser DPAPI CLIXML under the
        user profile (never the repository), writes are atomic, it never creates a role, grants, composes, starts the
        resolver or references the runtime tool (a stored credential never activates anything), and status writes
        nothing;
      - the runtime tool: the password and target reach docker ONLY through the child -Environment of activate / render
        (never an argument, never a file), deactivate injects nothing, status starts nothing;
      - the disposable harness passes an isolated -StoreDir to EVERY tool invocation and touches the operator profile
        only to fingerprint it read-only;
      - process handling: the bounded-process self-test passes (real exit codes, unknown never success, timeout kills
        the whole tree).
#>
$ErrorActionPreference = 'Continue'
$RepoRoot = Split-Path -Parent $PSScriptRoot
$script:Pass = 0; $script:Fail = 0
function Check {
    param([string]$Name, [bool]$Ok, [string]$Detail)
    if ($Ok) { Write-Host "  [PASS] $Name" -ForegroundColor Green; $script:Pass++ }
    else { Write-Host "  [FAIL] $Name" -ForegroundColor Red; if ($Detail) { Write-Host "         $Detail" -ForegroundColor DarkGray }; $script:Fail++ }
}
function Read-Text { param([string]$Rel) [IO.File]::ReadAllText((Join-Path $RepoRoot ($Rel -replace '/', '\'))) -replace "`r`n", "`n" }
function Sha256Hex { param([string]$Text) $s = [Security.Cryptography.SHA256]::Create(); try { ([BitConverter]::ToString($s.ComputeHash([Text.Encoding]::UTF8.GetBytes($Text))) -replace '-', '').ToLower() } finally { $s.Dispose() } }
# Executable PowerShell only: comment blocks and line comments removed.
function Code { param([string]$Text) ($Text -replace '(?s)<#.*?#>', '') -replace '(?m)^\s*#.*$', '' }
# The body of one `'name' { ... }` switch branch (brace-balanced).
function Get-Branch {
    param([string]$Text, [string]$Name)
    $i = $Text.IndexOf("    '$Name' {")
    if ($i -lt 0) { return $null }
    $start = $Text.IndexOf('{', $i); $depth = 0
    for ($j = $start; $j -lt $Text.Length; $j++) {
        if ($Text[$j] -eq '{') { $depth++ } elseif ($Text[$j] -eq '}') { $depth--; if ($depth -eq 0) { return $Text.Substring($start, $j - $start + 1) } }
    }
    return $null
}

$cred = Read-Text 'scripts/resolve-db-credential.ps1'; $credCode = Code $cred
$rt = Read-Text 'scripts/resolve-runtime.ps1'; $rtCode = Code $rt
$overlay = Read-Text 'infra/docker/docker-compose.resolve-db.yml'
$compose = Read-Text 'infra/docker/docker-compose.yml'
$harnessPath = Join-Path $RepoRoot 'scripts\test-resolve-credential-runtime-harness.ps1'
$harness = if (Test-Path -LiteralPath $harnessPath) { [IO.File]::ReadAllText($harnessPath) -replace "`r`n", "`n" } else { '' }

Write-Host '=== frozen migrations ===' -ForegroundColor Cyan
$v044 = Join-Path $RepoRoot 'migrations\postgresql\V044__entity_registry_authority.sql'
Check 'V044 is its frozen bytes' ((Get-FileHash -LiteralPath $v044 -Algorithm SHA256).Hash.ToLower() -eq 'e85b76e630b0e25f7d98ddca61faaf5c8c3f75085a2ba92e33cc9c0865ec167c')
Check 'no V045 or later exists' (-not (Get-ChildItem -LiteralPath (Join-Path $RepoRoot 'migrations\postgresql') -Filter 'V*.sql' | Where-Object { $_.Name -match '^V(\d+)__' -and [int]$Matches[1] -gt 44 }))
Check 'no resolver tool runs Flyway' ($credCode -notmatch 'flyway/flyway|''migrate''|docker run' -and $rtCode -notmatch 'flyway/flyway|''migrate''')

Write-Host '=== the overlay ===' -ForegroundColor Cyan
$pinned = [regex]::Match($rt, "\`$OverlaySha256\s*=\s*'([0-9a-f]{64})'").Groups[1].Value
Check 'the runtime tool pins the reviewed overlay digest, and it matches the tracked overlay' ($pinned -and $pinned -eq (Sha256Hex $overlay)) "pinned=$pinned"
Check 'overlay role is the LITERAL orqentra_resolve' ($overlay -match '(?m)^\s+POSTGRES_USER: orqentra_resolve\s*$')
Check 'overlay sets the exact S13-4 enabling value' ($overlay -match '(?m)^\s+ENTITY_REGISTRY_PERSISTENT_ENABLED: "true"\s*$')
foreach ($n in 'POSTGRES_HOST', 'POSTGRES_PORT', 'POSTGRES_DB', 'POSTGRES_PASSWORD') {
    Check "overlay $n is a mandatory interpolation with no default" ($overlay -match "(?m)^\s+${n}: \`$\{[A-Z_]+:\?[^}]*\}\s*$")
}
$valueLines = @(($overlay -split "`n") | Where-Object { $_ -cmatch '^\s+[A-Z_]+:\s*\S' })
Check 'overlay carries no other value (no secret, host or database literal)' ($valueLines.Count -eq 6) "$($valueLines.Count) value lines"
Check 'overlay affects only orqentra-resolve' (@([regex]::Matches($overlay, '(?m)^  [a-z][a-z0-9-]*:\s*$')).Count -eq 1 -and $overlay -match '(?m)^  orqentra-resolve:\s*$')
Check 'overlay never names the owner role' ($overlay -notmatch 'orqentra_dev')

Write-Host '=== tracked base configuration stays disabled ===' -ForegroundColor Cyan
$resolveBlock = [regex]::Match($compose, '(?ms)^  orqentra-resolve:\n.*?(?=^  [a-z])').Value
Check 'base compose orqentra-resolve block exists' ($resolveBlock.Length -gt 0)
Check 'base compose never sets the activation gate' ($compose -notmatch 'ENTITY_REGISTRY_PERSISTENT_ENABLED')
Check 'base compose resolve block carries no registry database setting' ($resolveBlock -notmatch 'POSTGRES_(HOST|PORT|DB|USER|PASSWORD)')
Check 'base compose never names the resolver role or its password variable' ($compose -notmatch 'orqentra_resolve' -and $compose -notmatch 'ORQENTRA_PG_RESOLVE_PASSWORD')
Check 'base compose never auto-merges the overlay' ($compose -notmatch 'docker-compose\.resolve-db\.yml')
$envExample = Read-Text 'infra/docker/.env.example'
Check 'tracked .env.example defines no gate, resolver password or resolver target' ($envExample -notmatch '(?m)^(ENTITY_REGISTRY_PERSISTENT_ENABLED|ORQENTRA_PG_RESOLVE_PASSWORD|ORQENTRA_RESOLVE_PG_[A-Z]+)=')

Write-Host '=== credential tool ===' -ForegroundColor Cyan
$paramBlock = [regex]::Match($cred, '(?s)\[CmdletBinding\(\)\]\s*param\((.*?)\n\)').Groups[1].Value
Check 'the role is not a parameter' ($paramBlock -and $paramBlock -notmatch '(?i)\$(Role|RoleName|User|UserName|Login)\b')
Check 'the role is the literal orqentra_resolve' ($credCode -match "(?m)^\`$Role\s+=\s+'orqentra_resolve'\s*$")
Check 'the store lives under the user profile, named .orqentra-pg-resolve.xml' ($credCode -match "if \(-not \`$StoreDir\) \{ \`$StoreDir = \`$env:USERPROFILE \}" -and $credCode -match "Join-Path \`$StoreDir '\.orqentra-pg-resolve\.xml'")
Check 'the store is never derived from the repository' ($credCode -notmatch '\$StoreDir\s*=\s*\$RepoRoot' -and $credCode -notmatch "StorePath\s*=\s*Join-Path \`$RepoRoot")
Check 'the password is stored as a DPAPI SecureString (CLIXML), never plaintext' ($credCode -match 'Password = \(ConvertTo-SecureString -String \$Password -AsPlainText -Force\)' -and $credCode -match 'Export-Clixml -LiteralPath \$tmp' -and $credCode -notmatch 'Set-Content|Out-File|WriteAllText')
Check 'store writes are atomic (temp file, then move)' ($credCode -match 'Move-Item -LiteralPath \$tmp -Destination \$Path')
Check 'never creates a role, grants or alters posture' ($credCode -cnotmatch 'CREATE\s+ROLE|\bGRANT\b|\bREVOKE\b|ALTER\s+ROLE\s+\$Role\s+(NO)?(SUPERUSER|BYPASSRLS|INHERIT|LOGIN)')
Check 'the only ALTER ROLE sets the password' (@([regex]::Matches($credCode, 'ALTER ROLE \$Role ([A-Z]+)') | Where-Object { $_.Groups[1].Value -ne 'PASSWORD' }).Count -eq 0)
Check 'never composes, starts the resolver or calls the runtime tool (a stored credential never activates)' ($credCode -notmatch '''compose''|resolve-runtime\.ps1''|ENTITY_REGISTRY_PERSISTENT_ENABLED|Invoke-WebRequest')
Check 'the password never travels in an argument (only -Environment / STDIN)' ($credCode -notmatch 'PGPASSWORD=' -and $credCode -notmatch '-e\s+"[A-Z_]+=\$')
Check 'the password is never written to output' (@([regex]::Matches($credCode, '(?m)Write-(Host|Output|Error|Warning|Verbose)[^\n]*\$(pw|old|Password)\b')).Count -eq 0)
$status = Get-Branch $credCode 'status'
Check 'status is read-only (no password generation, store write, ALTER, rotation)' ($status -and $status -notmatch 'New-RolePassword|Write-Credential|ALTER|Move-Item|Remove-Item|Set-Item')
Check 'verification compares against the COMMITTED bootstrap / grant scripts' ($credCode -match 'Assert-AuthorityScriptsCommitted' -and $credCode -match 'rev-parse "HEAD:\$rel"' -and $credCode -match 'Get-ExpectedMatrix')
# Refusal classification (S13-5 closeout). Deliberately does NOT pin the individual gate comparisons: removing a gate
# must be caught by the disposable suite's targeted assertion, not here.
$classes = @([regex]::Matches($credCode, "Add-Failure ([A-Z0-9_]+) '") | ForEach-Object { $_.Groups[1].Value } | Sort-Object -Unique)
Check 'verification failures carry only the closed refusal classes' (($classes -join ',') -eq 'GRANT_DRIFT,ROLE_ABSENT,ROLE_DRIFT,V044_CONTRACT') ($classes -join ',')
Check 'a failed verification is reported with its [refusal: CLASS] token (Assert-Verified and status)' (@([regex]::Matches($credCode, 'Format-Refusal \$f')).Count -eq 2 -and $credCode -match '\[refusal: \$\(\$classes -join')
$okLine = [regex]::Match($credCode, '(?m)^\s*Write-Host "  verified \$When :[^\n]*').Value
Check 'the verification SUCCESS line carries no refusal token' ($okLine -and $okLine -notmatch 'refusal')
Check 'the only producer of a refusal token is Format-Refusal' (@([regex]::Matches($credCode, '\[refusal: ')).Count -eq 1)

Write-Host '=== runtime tool ===' -ForegroundColor Cyan
Check 'never creates a role, grants or runs Flyway' ($rtCode -cnotmatch 'CREATE\s+ROLE|\bGRANT\b|flyway/flyway|''migrate''')
Check 'the role and the gate are literals' ($rtCode -match "\`$RuntimeRole\s+=\s+'orqentra_resolve'" -and $rtCode -match "\`$GateValue\s+=\s+'true'")
$upCalls = @([regex]::Matches($rtCode, "Invoke-Docker -Arguments \(\(Get-ComposeFileArgs( -WithDbOverlay)?\) \+ @\('up'[^\n]*"))
Check 'exactly two compose up calls exist (activate, deactivate)' ($upCalls.Count -eq 2)
Check 'activate passes the overlay and the injected values ONLY as the child environment' (@($upCalls | Where-Object { $_.Value -match '-WithDbOverlay' -and $_.Value -match '-Environment \$inj' }).Count -eq 1)
Check 'deactivate injects nothing and omits the overlay' (@($upCalls | Where-Object { $_.Value -notmatch '-WithDbOverlay' -and $_.Value -notmatch '-Environment' }).Count -eq 1)
Check 'no secret in a docker argument' ($rtCode -notmatch '''-e'',\s*"' -and $rtCode -notmatch '''--env(?![-\w])' -and $rtCode -notmatch 'PGPASSWORD=')
Check 'never writes a file (no tracked env, no snapshot of the child environment)' ($rtCode -notmatch 'Set-Content|Add-Content|Out-File|WriteAll|Export-Clixml')
$rtStatus = Get-Branch $rtCode 'status'
Check 'status starts nothing and loads no secret' ($rtStatus -and $rtStatus -notmatch "'up'|Invoke-Preflight|Resolve-InjectedEnvironment|Invoke-VerifyRole|-Action load")
$pre = Get-Branch $rtCode 'preflight'
Check 'preflight builds / starts nothing' ($pre -and $pre -notmatch "'up'|'build'")
Check 'activation is fail closed on readiness (persistent + database healthy) and container identity' ($rtCode -match 'Wait-Ready -Persistent' -and $rtCode -match '\$state\.Role -ne \$RuntimeRole -or \$state\.Gate -ne \$GateValue')
Check 'the clean-environment check refuses the gate, POSTGRES_USER and the password in the caller' ($rtCode -match "\`$IdentityOverrides = @\('POSTGRES_USER'" -and $rtCode -match '\$GateName, \$PasswordName\)')

Write-Host '=== disposable harness isolation ===' -ForegroundColor Cyan
if ($harness) {
    $credCalls = @([regex]::Matches($harness, '(?m)^function Cred \{[\s\S]*?\n\}')).Value
    $rtCalls = @([regex]::Matches($harness, '(?m)^function Rt \{[\s\S]*?\n\}')).Value
    Check 'every credential-tool call passes the isolated -StoreDir' ($credCalls -and $credCalls -match "'-StoreDir', \`$Store")
    Check 'every runtime-tool call passes the isolated -StoreDir' ($rtCalls -and $rtCalls -match "'-StoreDir', \`$Store")
    Check 'the tools are invoked only through Cred / Rt' (@([regex]::Matches($harness, '''-File'',\s*\$(CredTool|RtTool)')).Count -eq 2)
    $profileLines = @(($harness -split "`n") | Where-Object { $_ -match 'USERPROFILE' })
    Check 'the operator profile is only fingerprinted, never passed to a tool' (@($profileLines | Where-Object { $_ -notmatch 'Get-OperatorStoreFingerprint|RealResolveStore|GetFolderPath|^\s*#|^\s*@\(''' }).Count -eq 0) ($profileLines -join ' / ')
    Check 'the harness waits for children through the bounded-process helper' ($harness -match "lib\\bounded-process\.ps1" -and $harness -notmatch 'Start-Process')
    Check 'gate refusals are matched by class token, never by verification prose that success output also contains' ($harness -notmatch "Expect-Refused[^\n]*'(column matrix|posture|Flyway V044[^']*|did not verify)'" -and $harness -match 'Test-Refusal \$Result \$Class')
    Check 'a gate refusal requires a KNOWN non-zero exit AND the class token' ($harness -match '\$Result\.Known -and \$Result\.Exit -ne 0 -and \$classes -contains \$Class')
    Check 'the grant-drift assertions require exactly GRANT_DRIFT' (@([regex]::Matches($harness, '-Class GRANT_DRIFT -OnlyClass')).Count -ge 5)
    Check 'the grant-gate mutant is attributed DIRECTLY to its targeted assertion; unknown exits never count' ($harness -match "'grant verification removed'\s+=\s+'GRANT GATE: verify-role refuses resolver grant drift'" -and $harness -match "\(\`$obs -eq 'not-refused'\) -and \`$unknownSeen -eq 0")
}
else { Check 'disposable harness present' $false }

Write-Host '=== bounded-process self-test ===' -ForegroundColor Cyan
. (Join-Path $PSScriptRoot 'lib\bounded-process.ps1')
$self = Invoke-BoundedProcess -FilePath 'powershell.exe' -ArgumentList @('-NoProfile', '-NonInteractive', '-ExecutionPolicy', 'Bypass', '-File', (Join-Path $PSScriptRoot 'test-bounded-process.ps1')) -TimeoutSeconds 300
Check 'bounded-process self-test passes (real exit code observed)' (Test-BoundedSuccess $self) (($self.StdOut -split "`n") | Where-Object { $_ -match 'FAIL' } | Select-Object -First 2)

Write-Host ''
if ($script:Fail -eq 0) { Write-Host "ALL $($script:Pass) TOOLING GUARD CHECKS PASSED" -ForegroundColor Green } else { Write-Host "$($script:Fail) of $($script:Pass + $script:Fail) TOOLING GUARD CHECKS FAILED" -ForegroundColor Red }
exit ([int]($script:Fail -gt 0))
