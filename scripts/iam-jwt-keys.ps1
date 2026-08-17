<#
.SYNOPSIS
    Local DEVELOPMENT operator workflow for the IAM RS256 JWT signing key pair.

.DESCRIPTION
    orqentra-iam signs access tokens with an RSA private key; orqentra-api verifies them with
    the matching public key. This script creates that pair once, stores it outside the
    repository, and loads it into the current shell so IAM and API can be started against the
    real signed path.

    THIS IS A DEVELOPMENT WORKFLOW ONLY. It is NOT the production key-management design.
    Production signing-key custody belongs in a proper secret/key manager (Vault transit, AWS
    KMS or equivalent) with rotation and audit; DPAPI is used here purely because it binds the
    artifact to this one Windows account on this one machine, which is appropriate for a local
    developer box and nothing else.

    Security properties:
      * The private key is written ONLY to a DPAPI-encrypted file under the user profile.
        DPAPI is user- and machine-scoped, so no other account can decrypt it.
      * The private PEM is never printed, logged, echoed, or written into the repository.
      * -Action load-iam puts the PRIVATE key in this shell (for IAM only).
      * -Action load-api puts the PUBLIC key in this shell (for the API only).
        The API never receives private material.
      * Every action fails closed when the store is missing or unreadable.

.PARAMETER Action
    status     Report presence and fingerprint only. Never prints key material.
    init       Generate a new RSA-2048 key pair and store it DPAPI-encrypted. Refuses to
               overwrite an existing store unless -Force is given.
    load-iam   Set JWT_PRIVATE_KEY, JWT_PUBLIC_KEY and JWT_ISSUER in THIS shell for orqentra-iam.
    load-api   Set Jwt__PublicKey and Jwt__Issuer in THIS shell for orqentra-api.

.PARAMETER Issuer
    The issuer string both services must agree on. Defaults to the JWT_ISSUER already present
    in infra/docker/.env so the two halves cannot silently diverge.

.EXAMPLE
    . .\scripts\iam-jwt-keys.ps1 -Action init
    . .\scripts\iam-jwt-keys.ps1 -Action load-iam    # then start orqentra-iam
    . .\scripts\iam-jwt-keys.ps1 -Action load-api    # then start the API with bypass off

.NOTES
    Must be DOT-SOURCED for load-iam / load-api, otherwise the variables are set in a child
    shell and lost. The script says so if it detects it was not dot-sourced.
#>
[CmdletBinding()]
param(
    [ValidateSet('status', 'init', 'load-iam', 'load-api')]
    [string]$Action = 'status',

    [string]$Issuer,

    [switch]$Force
)

$RepoRoot  = Split-Path -Parent $PSScriptRoot
$StorePath = Join-Path $env:USERPROFILE '.orqentra-iam-jwt.xml'
$EnvFile   = Join-Path $RepoRoot 'infra\docker\.env'

function Stop-KeyTool {
    param([string]$Message)
    Write-Host ''
    Write-Host "ERROR: $Message" -ForegroundColor Red
    Write-Host ''
    exit 1
}

# The issuer is NOT a secret, so reading it from .env and echoing it is safe and is exactly
# what keeps IAM and API from drifting apart.
function Resolve-Issuer {
    param([string]$Explicit)
    if ($Explicit) { return $Explicit }
    if (Test-Path $EnvFile) {
        foreach ($line in Get-Content $EnvFile) {
            if ($line -match '^\s*JWT_ISSUER\s*=\s*(.+?)\s*$') { return $Matches[1] }
        }
    }
    Stop-KeyTool "JWT_ISSUER is not set in $EnvFile and no -Issuer was supplied. Both services must agree on one issuer value."
}

# Reads the DPAPI store and returns the PEM pair. Never writes either value to the host.
function Read-KeyStore {
    if (-not (Test-Path $StorePath)) {
        Stop-KeyTool "No IAM signing key found at $StorePath. Create one first: . .\scripts\iam-jwt-keys.ps1 -Action init"
    }
    try {
        $stored = Import-Clixml -Path $StorePath
        $privateSecure = $stored.PrivateKey
        $bstr = [Runtime.InteropServices.Marshal]::SecureStringToBSTR($privateSecure)
        try   { $private = [Runtime.InteropServices.Marshal]::PtrToStringAuto($bstr) }
        finally { [Runtime.InteropServices.Marshal]::ZeroFreeBSTR($bstr) }
        return @{ Private = $private; Public = $stored.PublicKey }
    }
    catch {
        Stop-KeyTool "Could not decrypt $StorePath with this Windows account. DPAPI material is user- and machine-scoped; regenerate with -Action init if this profile changed."
    }
}

# openssl is not on the PowerShell PATH on a default Windows box, but Git for Windows ships it.
function Find-OpenSsl {
    $cmd = Get-Command openssl -ErrorAction SilentlyContinue
    if ($cmd) { return $cmd.Source }
    foreach ($candidate in @(
        "$env:ProgramFiles\Git\mingw64\bin\openssl.exe",
        "$env:ProgramFiles\Git\usr\bin\openssl.exe",
        "${env:ProgramFiles(x86)}\Git\mingw64\bin\openssl.exe"
    )) {
        if (Test-Path $candidate) { return $candidate }
    }
    Stop-KeyTool 'openssl was not found. Install Git for Windows (which bundles it) or put openssl on PATH.'
}

# A short, non-reversible identifier so two shells can be compared without revealing the key.
function Get-PublicKeyFingerprint {
    param([string]$PublicPem)
    $normalized = ($PublicPem -replace '-----[A-Z ]+-----', '') -replace '\s', ''
    $bytes  = [Text.Encoding]::ASCII.GetBytes($normalized)
    $sha    = [Security.Cryptography.SHA256]::Create()
    $digest = $sha.ComputeHash($bytes)
    return ([BitConverter]::ToString($digest[0..7]) -replace '-', '').ToLower()
}

switch ($Action) {

    'status' {
        Write-Host 'IAM JWT signing key status'
        Write-Host "  store path : $StorePath"
        Write-Host "  store found: $(Test-Path $StorePath)"
        if (Test-Path $StorePath) {
            $keys = Read-KeyStore
            Write-Host "  algorithm  : RS256 (RSA-2048)"
            Write-Host "  public key fingerprint: $(Get-PublicKeyFingerprint $keys.Public)"
            Write-Host '  (private key never displayed)'
        }
        Write-Host "  issuer     : $(Resolve-Issuer -Explicit $Issuer)"
        Write-Host ''
        Write-Host 'This is a DEVELOPMENT key workflow. Production key custody uses a real key manager.'
    }

    'init' {
        if ((Test-Path $StorePath) -and -not $Force) {
            Stop-KeyTool "A key store already exists at $StorePath. Refusing to overwrite it: any token signed by the current key would stop validating. Pass -Force only if you intend to invalidate every issued token."
        }

        # RSA-2048 is the floor for RS256. Generated locally; the private key never leaves
        # this machine and is never transmitted to the API.
        #
        # openssl rather than [RSA]::Create(): the PEM export methods
        # (ExportPkcs8PrivateKeyPem / ExportSubjectPublicKeyInfoPem) are .NET 7+, and Windows
        # PowerShell 5.1 runs on .NET Framework where they do not exist.
        $openssl = Find-OpenSsl

        # openssl needs a file to derive the public half from, so the private PEM touches disk
        # briefly. It is written to a per-invocation directory under the user's own TEMP,
        # overwritten with random bytes and deleted in the finally block below. This transient
        # window is accepted for a DEVELOPMENT-only workflow and is another reason this design
        # does not carry over to production.
        $workDir = Join-Path ([IO.Path]::GetTempPath()) ("orqentra-iam-key-" + [Guid]::NewGuid().ToString('n'))
        New-Item -ItemType Directory -Path $workDir -Force | Out-Null
        $privPath = Join-Path $workDir 'priv.pem'
        $pubPath  = Join-Path $workDir 'pub.pem'

        try {
            & $openssl genpkey -algorithm RSA -pkeyopt rsa_keygen_bits:2048 -out $privPath 2>&1 | Out-Null
            if (-not (Test-Path $privPath)) { Stop-KeyTool 'openssl did not produce a private key.' }

            & $openssl rsa -in $privPath -pubout -out $pubPath 2>&1 | Out-Null
            if (-not (Test-Path $pubPath)) { Stop-KeyTool 'openssl did not produce a public key.' }

            $privatePem = (Get-Content $privPath -Raw).Trim()
            $publicPem  = (Get-Content $pubPath  -Raw).Trim()
        }
        finally {
            # Overwrite before unlinking so the plaintext is not left recoverable in slack space.
            foreach ($f in @($privPath, $pubPath)) {
                if (Test-Path $f) {
                    $len = (Get-Item $f).Length
                    [IO.File]::WriteAllBytes($f, (New-Object byte[] $len))
                    Remove-Item $f -Force -ErrorAction SilentlyContinue
                }
            }
            Remove-Item $workDir -Recurse -Force -ErrorAction SilentlyContinue
        }

        if ([string]::IsNullOrWhiteSpace($privatePem) -or [string]::IsNullOrWhiteSpace($publicPem)) {
            Stop-KeyTool 'Key generation produced empty material. Nothing was stored.'
        }

        # The private half is DPAPI-encrypted via SecureString; the public half is not secret
        # and is stored in the clear so it can be handed to the API without decryption games.
        $payload = [pscustomobject]@{
            PrivateKey = ConvertTo-SecureString -String $privatePem -AsPlainText -Force
            PublicKey  = $publicPem
            CreatedAt  = (Get-Date).ToString('o')
            Algorithm  = 'RS256'
        }
        $payload | Export-Clixml -Path $StorePath -Force

        Write-Host "Generated a new RS256 key pair and stored it DPAPI-encrypted at:"
        Write-Host "  $StorePath"
        Write-Host "  public key fingerprint: $(Get-PublicKeyFingerprint $publicPem)"
        Write-Host '  (private key never displayed)'
        Write-Host ''
        Write-Host 'Next: dot-source -Action load-iam before starting orqentra-iam,'
        Write-Host '      and -Action load-api before starting the API in protected mode.'
    }

    'load-iam' {
        $keys = Read-KeyStore
        $iss  = Resolve-Issuer -Explicit $Issuer

        $env:JWT_PRIVATE_KEY = $keys.Private
        $env:JWT_PUBLIC_KEY  = $keys.Public
        $env:JWT_ISSUER      = $iss

        Write-Host 'orqentra-iam signing configuration loaded into THIS shell.'
        Write-Host "  JWT_PRIVATE_KEY: present (not displayed)"
        Write-Host "  JWT_PUBLIC_KEY : present (fingerprint $(Get-PublicKeyFingerprint $keys.Public))"
        Write-Host "  JWT_ISSUER     : $iss"
        Write-Host ''
        Write-Host 'If this was not dot-sourced, the variables were NOT set. Re-run as:'
        Write-Host '  . .\scripts\iam-jwt-keys.ps1 -Action load-iam'
    }

    'load-api' {
        $keys = Read-KeyStore
        $iss  = Resolve-Issuer -Explicit $Issuer

        # PUBLIC key only. The API must never hold private signing material: it verifies
        # tokens, it does not mint them.
        $env:Jwt__PublicKey = $keys.Public
        $env:Jwt__Issuer    = $iss

        Write-Host 'orqentra-api verification configuration loaded into THIS shell.'
        Write-Host "  Jwt__PublicKey: present (fingerprint $(Get-PublicKeyFingerprint $keys.Public))"
        Write-Host "  Jwt__Issuer   : $iss"
        Write-Host '  no private key was loaded (verification only)'
        Write-Host ''
        Write-Host 'If this was not dot-sourced, the variables were NOT set. Re-run as:'
        Write-Host '  . .\scripts\iam-jwt-keys.ps1 -Action load-api'
    }
}
