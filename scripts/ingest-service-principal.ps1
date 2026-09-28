<#
.SYNOPSIS
    LOCAL DEVELOPMENT operator tool for the orqentra-api -> orqentra-iam service principal
    (Item 12, S5b). Creates, rotates, disables and loads it. Never prints secret material.

.DESCRIPTION
    The service principal is how orqentra-api obtains organization-scoped service tokens from
    orqentra-iam, which orqentra-ingest then verifies (S3a/S4/S5a). It consists of:

      * ONE platform client ID     - not a secret. Fixed below ($PlatformClientId) so IAM and the
                                     API can never disagree about it, and recorded in both halves
                                     so a half written for another ID is refused.
      * ONE client secret          - 64 CSPRNG characters. Only orqentra-api ever receives it.
      * ONE Argon2id verifier      - derived by IAM's OWN compiled hashSecret (see
                                     scripts/lib/iam-hash-service-secret.cjs), never by a parameter
                                     set re-implemented here. Only orqentra-iam ever receives it.

    STORAGE - TWO SEPARATE DPAPI (CurrentUser) FILES, OUTSIDE THE REPOSITORY
      $HOME\.orqentra-sp-api.xml   ClientId, Generation, ClientSecret (SecureString)
      $HOME\.orqentra-sp-iam.xml   ClientId, Generation, SecretHash   (SecureString)

    They are separate on purpose: loading one service's half never decrypts the other's. Both
    carry the same random Generation id; a pair whose generations differ (an interrupted rotation,
    a restored backup of one half) is PARTIAL and every load refuses it.

    THE SECRET, THE VERIFIER AND ANY DECRYPTED VALUE ARE NEVER PRINTED, by any action. -Action
    load-iam / load-api place values in THIS process's environment only - never the User or Machine
    environment, never a command line, never a file.

    ROTATION IS EXPLICIT. Nothing here runs during ordinary startup except the two load actions,
    which only read. There is no automatic rotation.

    ACCEPTED LIMITATION. Rotating or disabling the principal does not revoke service tokens IAM has
    already issued: each stays valid until its own expiry (at most SERVICE_TOKEN_EXPIRES_IN, 120-900
    seconds). The API's cached tokens behave the same way.

.PARAMETER Action
    status    Report configured / missing / partial and safe metadata only.
    create    Generate a new secret + verifier pair. Refuses if ANY half already exists.
    rotate    Replace an existing (or partial) pair with a new one. Refuses if nothing exists.
    disable   Remove both halves (rollback). Requires -ConfirmDisable.
    load-iam  Set SERVICE_PRINCIPAL_CLIENT_ID + SERVICE_PRINCIPAL_SECRET_HASH in THIS process.
    load-api  Set IamServiceToken__ClientId + IamServiceToken__ClientSecret in THIS process.

.PARAMETER StoreDir
    Directory holding both halves. Defaults to the user profile. Tests point it at a temp folder.

.EXAMPLE
    .\scripts\ingest-service-principal.ps1 -Action status
    .\scripts\ingest-service-principal.ps1 -Action create
    .\scripts\ingest-service-principal.ps1 -Action rotate
    .\scripts\ingest-service-principal.ps1 -Action disable -ConfirmDisable
#>
[CmdletBinding()]
param(
    [ValidateSet('status', 'create', 'rotate', 'disable', 'load-iam', 'load-api')]
    [string]$Action = 'status',

    [string]$StoreDir,

    [switch]$ConfirmDisable
)

# The ONE platform client ID. Not a secret, and deliberately not configurable: a flag to choose it
# would be a supported way to make IAM and the API disagree.
$PlatformClientId = 'orqentra-api-connector-dispatch'

if (-not $StoreDir) { $StoreDir = $env:USERPROFILE }
$ApiHalfPath = Join-Path $StoreDir '.orqentra-sp-api.xml'
$IamHalfPath = Join-Path $StoreDir '.orqentra-sp-iam.xml'
$HashScript  = Join-Path $PSScriptRoot 'lib\iam-hash-service-secret.cjs'

$ArgonShape = '^\$argon2id\$v=\d+\$m=\d+,t=\d+,p=\d+\$[A-Za-z0-9+/]+\$[A-Za-z0-9+/]+$'

function Stop-SpTool {
    param([string]$Message)
    Write-Host ''
    Write-Host "ERROR: $Message" -ForegroundColor Red
    Write-Host ''
    exit 1
}

function ConvertFrom-Secure {
    param([Security.SecureString]$Secure)
    $bstr = [Runtime.InteropServices.Marshal]::SecureStringToBSTR($Secure)
    try     { return [Runtime.InteropServices.Marshal]::PtrToStringBSTR($bstr) }
    finally { [Runtime.InteropServices.Marshal]::ZeroFreeBSTR($bstr) }
}

<#
    64 characters from a 64-symbol alphabet: 384 bits, and 256 is a multiple of 64 so the
    byte-to-symbol mapping carries no modulo bias. No character that needs quoting anywhere.
#>
function New-ClientSecret {
    $alphabet = 'ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789-_'
    $bytes = [byte[]]::new(64)
    $rng = [Security.Cryptography.RandomNumberGenerator]::Create()
    try { $rng.GetBytes($bytes) } finally { $rng.Dispose() }
    return -join ($bytes | ForEach-Object { $alphabet[$_ % 64] })
}

<#
    Reads one half. Returns $null when the file is absent; stops (fail closed) when it exists but
    cannot be decrypted or does not have the expected shape - a corrupt half is never "missing".
#>
function Read-Half {
    param([string]$Path, [ValidateSet('api', 'iam')][string]$Half)
    if (-not (Test-Path -LiteralPath $Path)) { return $null }
    try {
        $o = Import-Clixml -LiteralPath $Path
    }
    catch {
        Stop-SpTool "Could not decrypt the service-principal $Half half at $Path with this Windows account. It is corrupt or belongs to another profile. Recreate the pair with -Action rotate."
    }
    $field = if ($Half -eq 'api') { 'ClientSecret' } else { 'SecretHash' }
    if ($o.Half -ne $Half -or -not $o.Generation -or -not $o.ClientId -or -not ($o.$field -is [Security.SecureString])) {
        Stop-SpTool "The service-principal $Half half at $Path is malformed. Recreate the pair with -Action rotate."
    }
    return $o
}

<#
    Returns 'missing' | 'partial' | 'configured'. 'partial' covers one half absent, differing
    generations and a client ID other than the platform one.
#>
function Get-PairState {
    $api = Read-Half -Path $ApiHalfPath -Half 'api'
    $iam = Read-Half -Path $IamHalfPath -Half 'iam'
    if (-not $api -and -not $iam) { return [pscustomobject]@{ State = 'missing'; Api = $null; Iam = $null } }
    $ok = $api -and $iam -and ($api.Generation -eq $iam.Generation) -and
          ($api.ClientId -ceq $PlatformClientId) -and ($iam.ClientId -ceq $PlatformClientId)
    return [pscustomobject]@{ State = $(if ($ok) { 'configured' } else { 'partial' }); Api = $api; Iam = $iam }
}

function Assert-Configured {
    $pair = Get-PairState
    if ($pair.State -eq 'missing') {
        Stop-SpTool "The ingest service principal is not configured (no store in $StoreDir). Create it once with: .\scripts\ingest-service-principal.ps1 -Action create"
    }
    if ($pair.State -eq 'partial') {
        Stop-SpTool "The ingest service principal is PARTIALLY configured in $StoreDir (a half is missing, or the halves do not belong together). Refusing to load either half. Inspect with -Action status; replace with -Action rotate."
    }
    return $pair
}

# Derives the verifier through IAM's compiled hashSecret. The secret travels on STDIN only.
function New-Verifier {
    param([string]$Secret)
    if (-not (Test-Path -LiteralPath $HashScript)) { Stop-SpTool "Verifier helper not found: $HashScript" }
    $node = Get-Command node -ErrorAction SilentlyContinue
    if (-not $node) { Stop-SpTool 'node was not found on PATH; it is needed to run IAM''s own hashSecret.' }

    $psi = New-Object System.Diagnostics.ProcessStartInfo
    $psi.FileName = $node.Source
    $psi.Arguments = '"' + $HashScript + '"'
    $psi.UseShellExecute = $false
    $psi.RedirectStandardInput = $true
    $psi.RedirectStandardOutput = $true
    $psi.RedirectStandardError = $true
    $psi.CreateNoWindow = $true
    $p = [Diagnostics.Process]::Start($psi)
    # Raw bytes on the BASE stream, which is also what gets closed: the StreamWriter wrapping it emits
    # a UTF-8 BOM preamble when it is flushed or closed on a UTF-8 console, and that would become part
    # of the hashed secret. The secret alphabet is ASCII by construction.
    $bytes = [Text.Encoding]::ASCII.GetBytes($Secret)
    $stdin = $p.StandardInput.BaseStream
    $stdin.Write($bytes, 0, $bytes.Length)
    $stdin.Flush()
    $stdin.Close()
    [Array]::Clear($bytes, 0, $bytes.Length)
    $out = $p.StandardOutput.ReadToEnd()
    $err = $p.StandardError.ReadToEnd()
    $p.WaitForExit()
    if ($p.ExitCode -ne 0) {
        # The helper writes fixed, requirement-only messages; it never echoes its input.
        Stop-SpTool ("Could not derive the verifier: " + $err.Trim())
    }
    $verifier = $out.Trim()
    if ($verifier -notmatch $ArgonShape) { Stop-SpTool 'The verifier helper returned something that is not an Argon2id encoded hash. Nothing was stored.' }
    return $verifier
}

function Write-NewPair {
    param([string]$PreviousSecret)

    $secret = New-ClientSecret
    if ($PreviousSecret -and $secret -ceq $PreviousSecret) { Stop-SpTool 'Rotation produced the previous secret. Nothing was stored.' }
    $verifier = New-Verifier -Secret $secret
    $generation = [guid]::NewGuid().ToString('N')
    $created = (Get-Date).ToString('o')

    if (-not (Test-Path -LiteralPath $StoreDir)) { New-Item -ItemType Directory -Path $StoreDir -Force | Out-Null }
    $tmpApi = "$ApiHalfPath.$generation.tmp"
    $tmpIam = "$IamHalfPath.$generation.tmp"
    try {
        # Export-Clixml encrypts SecureString members with DPAPI CurrentUser on write.
        [pscustomobject]@{
            Half = 'api'; ClientId = $PlatformClientId; Generation = $generation; Created = $created
            ClientSecret = (ConvertTo-SecureString -String $secret -AsPlainText -Force)
        } | Export-Clixml -LiteralPath $tmpApi -Force
        [pscustomobject]@{
            Half = 'iam'; ClientId = $PlatformClientId; Generation = $generation; Created = $created
            SecretHash = (ConvertTo-SecureString -String $verifier -AsPlainText -Force)
        } | Export-Clixml -LiteralPath $tmpIam -Force

        # Both halves are fully written before either replaces anything. An interruption between
        # the two moves leaves differing generations, which every load refuses as PARTIAL.
        Move-Item -LiteralPath $tmpApi -Destination $ApiHalfPath -Force
        Move-Item -LiteralPath $tmpIam -Destination $IamHalfPath -Force
    }
    finally {
        Remove-Item -LiteralPath $tmpApi, $tmpIam -Force -ErrorAction SilentlyContinue
        $secret = $null; $verifier = $null
        [GC]::Collect()
    }
    return $generation
}

switch ($Action) {

    'status' {
        $pair = Get-PairState
        Write-Host ''
        Write-Host 'orqentra ingest service principal' -ForegroundColor Cyan
        Write-Host "  state          : $($pair.State)"
        Write-Host "  platform id    : $PlatformClientId"
        Write-Host "  api half       : $(if ($pair.Api) { 'present (decryptable, secret not displayed)' } else { 'absent' })  $ApiHalfPath"
        Write-Host "  iam half       : $(if ($pair.Iam) { 'present (decryptable, verifier not displayed)' } else { 'absent' })  $IamHalfPath"
        if ($pair.Api -and $pair.Iam) {
            Write-Host "  halves match   : $($pair.State -eq 'configured')"
            Write-Host "  created        : $($pair.Api.Created)"
        }
        Write-Host ''
    }

    'create' {
        if ((Test-Path -LiteralPath $ApiHalfPath) -or (Test-Path -LiteralPath $IamHalfPath)) {
            Stop-SpTool "Service-principal material already exists in $StoreDir. Refusing to overwrite it. Use -Action rotate if replacement is intended."
        }
        $null = Write-NewPair
        Write-Host "Created the ingest service principal (client id $PlatformClientId)." -ForegroundColor Green
        Write-Host '  secret and verifier stored DPAPI-encrypted; neither was displayed.'
        Write-Host '  IAM must be restarted to load the verifier, then the API to load the secret.'
    }

    'rotate' {
        if (-not (Test-Path -LiteralPath $ApiHalfPath) -and -not (Test-Path -LiteralPath $IamHalfPath)) {
            Stop-SpTool "Nothing to rotate in $StoreDir. Use -Action create."
        }
        # A decryptable previous secret is compared against, so a rotation can never hand back the
        # value it replaces. A corrupt half stops here rather than being silently discarded.
        $previous = Read-Half -Path $ApiHalfPath -Half 'api'
        $prevSecret = if ($previous) { ConvertFrom-Secure $previous.ClientSecret } else { $null }
        $null = Write-NewPair -PreviousSecret $prevSecret
        $prevSecret = $null
        Write-Host "Rotated the ingest service principal (client id unchanged: $PlatformClientId)." -ForegroundColor Green
        Write-Host '  new secret and verifier stored DPAPI-encrypted; neither was displayed.'
        Write-Host '  Restart IAM first (new verifier), then the API (new secret).'
        Write-Host '  Tokens already issued stay valid until their own expiry (at most 900 seconds).'
    }

    'disable' {
        if (-not $ConfirmDisable) {
            Stop-SpTool 'Disabling removes both halves of the service principal. Re-run with -ConfirmDisable if that is intended.'
        }
        Remove-Item -LiteralPath $ApiHalfPath, $IamHalfPath -Force -ErrorAction SilentlyContinue
        Write-Host 'Removed both service-principal halves.' -ForegroundColor Yellow
        Write-Host '  IAM restarted without it no longer mounts the service-token endpoint.'
        Write-Host '  The S5 API cannot dispatch without it and refuses to start; ingest stays authenticated.'
        Write-Host '  Tokens already issued stay valid until their own expiry (at most 900 seconds).'
    }

    'load-iam' {
        $pair = Assert-Configured
        # ONLY the IAM half is decrypted. The API half was read for its generation and client id,
        # which are not secret; its SecureString is never converted.
        $verifier = ConvertFrom-Secure $pair.Iam.SecretHash
        if ($verifier -notmatch $ArgonShape) { Stop-SpTool 'The stored IAM half does not hold an Argon2id verifier. Recreate the pair with -Action rotate.' }
        Set-Item -Path 'Env:SERVICE_PRINCIPAL_CLIENT_ID' -Value $pair.Iam.ClientId
        Set-Item -Path 'Env:SERVICE_PRINCIPAL_SECRET_HASH' -Value $verifier
        $verifier = $null
        Write-Host "Ingest service principal (IAM half) loaded into THIS process: client id $($pair.Iam.ClientId), verifier not displayed."
    }

    'load-api' {
        $pair = Assert-Configured
        $secret = ConvertFrom-Secure $pair.Api.ClientSecret
        if ($secret.Length -lt 48 -or $secret.Length -gt 512) { Stop-SpTool 'The stored API half does not hold a valid client secret. Recreate the pair with -Action rotate.' }
        Set-Item -Path 'Env:IamServiceToken__ClientId' -Value $pair.Api.ClientId
        Set-Item -Path 'Env:IamServiceToken__ClientSecret' -Value $secret
        $secret = $null
        Write-Host "Ingest service principal (API half) loaded into THIS process: client id $($pair.Api.ClientId), secret not displayed."
    }
}
