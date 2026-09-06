<#
.SYNOPSIS
    Shared helpers for the DURABLE local-development Vault (service
    orqentra-vault-persistent). Contains NO secrets and prints none.

.DESCRIPTION
    Dot-sourced by:
      - bootstrap-local.ps1     (operator init / unseal / policy workflow)
      - verify-persistence.ps1  (fake-data persistence acceptance test)

    The two connector-secret policies written here are intentionally identical to the
    ones in infra/docker/vault/bootstrap-dev.ps1 (the disposable dev-mode Vault):
    create/read/update/patch on this environment's connector-secret data path, read on
    its metadata path, and NOTHING else - no delete, no list, no sys/*, no root, no
    other mount. If you change one set, change the other.
#>

# Runs the vault CLI inside the persistent container. VAULT_ADDR is already set in the
# container's environment. An optional token is passed via env (never as a CLI arg, so
# it never lands in the container's visible process arguments). Returns raw stdout;
# callers inspect $LASTEXITCODE.
function Invoke-VaultLocal {
    param(
        [Parameter(Mandatory)][string]$ContainerName,
        [Parameter(Mandatory)][string[]]$VaultArgs,
        [string]$Token
    )
    if ([string]::IsNullOrWhiteSpace($Token)) {
        return docker exec $ContainerName vault @VaultArgs
    }
    return docker exec -e VAULT_TOKEN=$Token $ContainerName vault @VaultArgs
}

# Returns the parsed `vault status` object (Initialized / Sealed / ...), or $null if the
# server is not responding yet. `vault status` returns exit code 2 when sealed - that is
# expected and not an error here.
function Get-VaultLocalState {
    param([Parameter(Mandatory)][string]$ContainerName)
    $json = Invoke-VaultLocal -ContainerName $ContainerName -VaultArgs @("status", "-format=json")
    if ([string]::IsNullOrWhiteSpace($json)) { return $null }
    try { return ($json | ConvertFrom-Json) } catch { return $null }
}

# Waits until the Vault process inside the container answers a status query.
function Wait-VaultLocalListening {
    param(
        [Parameter(Mandatory)][string]$ContainerName,
        [int]$Retries = 60
    )
    for ($i = 0; $i -lt $Retries; $i++) {
        if ($null -ne (Get-VaultLocalState -ContainerName $ContainerName)) { return $true }
        Start-Sleep -Seconds 1
    }
    return $false
}

# Unseals using a single key. The key is passed as an argument (piping to `docker exec -i`
# stdin from Windows PowerShell mangles it via output encoding). This briefly exposes the
# key in the container's process list - acceptable ONLY because this is a local-development
# Vault. The printed unseal status table does not contain the key.
function Invoke-VaultLocalUnseal {
    param(
        [Parameter(Mandatory)][string]$ContainerName,
        [Parameter(Mandatory)][string]$UnsealKey
    )
    docker exec $ContainerName vault operator unseal $UnsealKey | Out-Null
}

# Verifies that "$MountPoint/" is specifically KV v2, enabling it as v2 if it is absent.
# Never assumes an existing mount is v2. Requires a privileged token.
function Enable-VaultLocalKvV2 {
    param(
        [Parameter(Mandatory)][string]$ContainerName,
        [Parameter(Mandatory)][string]$Token,
        [string]$MountPoint = "secret"
    )
    $mountsJson = Invoke-VaultLocal -ContainerName $ContainerName -Token $Token -VaultArgs @("secrets", "list", "-format=json")
    $mounts     = $mountsJson | ConvertFrom-Json
    $mountKey   = "$MountPoint/"
    $mountProp  = $mounts.PSObject.Properties | Where-Object { $_.Name -eq $mountKey }

    if ($mountProp) {
        $version = $mountProp.Value.options.version
        if ($version -ne "2") {
            throw "Mount '$mountKey' exists but reports KV version '$version', not '2'. Refusing to proceed."
        }
        return "confirmed"
    }

    Invoke-VaultLocal -ContainerName $ContainerName -Token $Token -VaultArgs @("secrets", "enable", "-path=$MountPoint", "-version=2", "kv") | Out-Null
    return "enabled"
}

# The connector-secret policy HCL. Runtime and migration identities use the same scoped
# capabilities but are written as two distinct named policies (and bound to two distinct
# tokens) so the migration never borrows the runtime identity.
function Get-VaultLocalConnectorPolicyHcl {
    param(
        [Parameter(Mandatory)][string]$Environment,
        [string]$MountPoint = "secret"
    )
    return @"
path "$MountPoint/data/orqentra/$Environment/organizations/+/connectors/+" {
  capabilities = ["create", "read", "update", "patch"]
}
path "$MountPoint/metadata/orqentra/$Environment/organizations/+/connectors/+" {
  capabilities = ["read"]
}
"@
}

# Writes the runtime API policy (orqentra-api-<env>) and the separate migration policy
# (orqentra-migration-<env>). Requires a privileged token. Returns the two policy names.
#
# The HCL is staged as a BOM-free file copied into the container rather than piped to
# `vault policy write -` on stdin: Windows PowerShell 5.1 prepends a byte-order mark when
# piping strings to a native process, which Vault's HCL parser rejects ("At 1:1: illegal char").
function Write-VaultLocalPolicies {
    param(
        [Parameter(Mandatory)][string]$ContainerName,
        [Parameter(Mandatory)][string]$Token,
        [Parameter(Mandatory)][string]$Environment,
        [string]$MountPoint = "secret"
    )
    $hcl            = Get-VaultLocalConnectorPolicyHcl -Environment $Environment -MountPoint $MountPoint
    $runtimeName    = "orqentra-api-$Environment"
    $migrationName  = "orqentra-migration-$Environment"
    $containerPath  = "/tmp/orqentra-connector-policy.hcl"

    $tmp = [System.IO.Path]::GetTempFileName()
    try {
        [System.IO.File]::WriteAllText($tmp, $hcl, (New-Object System.Text.UTF8Encoding($false)))
        docker cp $tmp "${ContainerName}:${containerPath}" | Out-Null
        docker exec -e VAULT_TOKEN=$Token $ContainerName vault policy write $runtimeName $containerPath | Out-Null
        docker exec -e VAULT_TOKEN=$Token $ContainerName vault policy write $migrationName $containerPath | Out-Null
        docker exec $ContainerName rm -f $containerPath | Out-Null
    }
    finally {
        Remove-Item $tmp -Force -ErrorAction SilentlyContinue
    }

    return @{ Runtime = $runtimeName; Migration = $migrationName }
}

# =============================================================================
# HTTP API transport (operator workflow)
# =============================================================================
#
# Everything below talks to the local Vault HTTP API instead of the vault CLI.
# Reason: no secret may appear in a process command line.
#
#   * Passing the key/token as a CLI argument puts it in the container's argv.
#   * Passing it as "docker exec -e VAULT_TOKEN=..." puts it in the HOST docker
#     process argv, which any local process can read via Win32_Process.
#   * Piping it to "docker exec -i" stdin is not usable from Windows PowerShell
#     5.1: the pipeline prepends a UTF-8 BOM (EF BB BF) and appends CRLF, which
#     corrupts the value. This was verified empirically, not assumed.
#
# With the HTTP API the secret exists only inside this process, as a SecureString
# that is unwrapped at the last possible moment into an in-memory request body or
# header, and is zeroed immediately afterwards. Nothing touches argv, stdin, the
# filesystem, or the environment.
#
# The functions above (docker/CLI based) are intentionally left unchanged: they
# are still used by verify-persistence.ps1, which mints and destroys its own
# throwaway key against a disposable Vault.

# Unwraps a SecureString into a plain string. The caller is responsible for
# discarding the result promptly. The intermediate BSTR is always zeroed.
function ConvertFrom-VaultLocalSecureString {
    param([Parameter(Mandatory)][System.Security.SecureString]$Secure)
    $bstr = [Runtime.InteropServices.Marshal]::SecureStringToBSTR($Secure)
    try     { return [Runtime.InteropServices.Marshal]::PtrToStringBSTR($bstr) }
    finally { [Runtime.InteropServices.Marshal]::ZeroFreeBSTR($bstr) }
}

# Resolves the loopback HTTP address of the published Vault port. Asking docker
# for the mapping avoids hardcoding a port, and carries no secret in argv.
function Resolve-VaultLocalApiAddress {
    param(
        [Parameter(Mandatory)][string]$ContainerName,
        [string]$Address
    )
    if (-not [string]::IsNullOrWhiteSpace($Address)) { return $Address.TrimEnd('/') }

    $mapping = docker port $ContainerName 8200 2>$null
    if ($LASTEXITCODE -eq 0 -and $mapping) {
        $line = ($mapping | Select-Object -First 1).ToString().Trim()
        if ($line -match ':(\d+)\s*$') { return "http://127.0.0.1:$($Matches[1])" }
    }

    $port = $env:VAULT_PERSISTENT_PORT
    if ([string]::IsNullOrWhiteSpace($port)) { $port = "8210" }
    return "http://127.0.0.1:$port"
}

# Single choke point for every Vault HTTP call. The token is accepted only as a
# SecureString and is unwrapped into the header immediately before the request.
function Invoke-VaultLocalApi {
    param(
        [Parameter(Mandatory)][string]$Address,
        [Parameter(Mandatory)][string]$Path,
        [string]$Method = "Get",
        $BodyObject,
        [System.Security.SecureString]$TokenSecure,
        [int]$TimeoutSec = 15
    )
    $uri     = "$($Address.TrimEnd('/'))/v1/$($Path.TrimStart('/'))"
    $headers = @{}
    $plainToken = $null
    try {
        if ($TokenSecure) {
            $plainToken = ConvertFrom-VaultLocalSecureString -Secure $TokenSecure
            $headers['X-Vault-Token'] = $plainToken
        }

        $params = @{
            Uri         = $uri
            Method      = $Method
            Headers     = $headers
            TimeoutSec  = $TimeoutSec
            ErrorAction = 'Stop'
        }
        if ($null -ne $BodyObject) {
            $params['Body']        = ($BodyObject | ConvertTo-Json -Depth 6 -Compress)
            $params['ContentType'] = 'application/json'
        }

        return Invoke-RestMethod @params
    }
    finally {
        # Drop every in-memory copy of the token as soon as the call completes.
        if ($headers.ContainsKey('X-Vault-Token')) { $headers['X-Vault-Token'] = $null }
        $headers    = $null
        $plainToken = $null
        if ($params -and $params.ContainsKey('Headers')) { $params['Headers'] = $null }
    }
}

# Unauthenticated. Returns the seal-status object, or $null if Vault is unreachable.
function Get-VaultLocalSealStatusApi {
    param([Parameter(Mandatory)][string]$Address)
    try   { return Invoke-VaultLocalApi -Address $Address -Path 'sys/seal-status' -Method Get }
    catch { return $null }
}

# Unseals with a single key supplied as a SecureString. The key travels only in
# the in-memory JSON request body. Returns the resulting seal-status object.
function Invoke-VaultLocalUnsealApi {
    param(
        [Parameter(Mandatory)][string]$Address,
        [Parameter(Mandatory)][System.Security.SecureString]$UnsealKeySecure
    )
    $plain = $null
    $body  = $null
    try {
        $plain = ConvertFrom-VaultLocalSecureString -Secure $UnsealKeySecure
        $body  = @{ key = $plain }
        return Invoke-VaultLocalApi -Address $Address -Path 'sys/unseal' -Method Put -BodyObject $body
    }
    finally {
        if ($body) { $body['key'] = $null }
        $body  = $null
        $plain = $null
    }
}

# First-time initialization over the API. Returns the unseal key and root token as
# SecureStrings so callers never hold plain copies.
function Invoke-VaultLocalInitApi {
    param([Parameter(Mandatory)][string]$Address)
    $result = Invoke-VaultLocalApi -Address $Address -Path 'sys/init' -Method Put -BodyObject @{
        secret_shares    = 1
        secret_threshold = 1
    }
    $keyPlain   = $result.keys_base64[0]
    $tokenPlain = $result.root_token
    $out = @{
        UnsealKey = (ConvertTo-SecureString -String $keyPlain   -AsPlainText -Force)
        RootToken = (ConvertTo-SecureString -String $tokenPlain -AsPlainText -Force)
    }
    $keyPlain = $null; $tokenPlain = $null; $result = $null
    return $out
}

# Verifies that "$MountPoint/" is specifically KV v2, enabling it as v2 if absent.
# Never assumes an existing mount is v2.
function Enable-VaultLocalKvV2Api {
    param(
        [Parameter(Mandatory)][string]$Address,
        [Parameter(Mandatory)][System.Security.SecureString]$TokenSecure,
        [string]$MountPoint = "secret"
    )
    $mounts   = Invoke-VaultLocalApi -Address $Address -Path 'sys/mounts' -Method Get -TokenSecure $TokenSecure
    $mountKey = "$MountPoint/"

    # Vault returns the mount table either at the root or under .data.
    $table = if ($mounts.PSObject.Properties.Name -contains 'data') { $mounts.data } else { $mounts }
    $prop  = $table.PSObject.Properties | Where-Object { $_.Name -eq $mountKey }

    if ($prop) {
        $version = $prop.Value.options.version
        if ($version -ne "2") {
            throw "Mount '$mountKey' exists but reports KV version '$version', not '2'. Refusing to proceed."
        }
        return "confirmed"
    }

    Invoke-VaultLocalApi -Address $Address -Path "sys/mounts/$MountPoint" -Method Post -TokenSecure $TokenSecure -BodyObject @{
        type    = "kv"
        options = @{ version = "2" }
    } | Out-Null
    return "enabled"
}

# Writes the runtime and migration policies over the API. Sending the HCL in a JSON
# body also removes the BOM-free-temp-file plus "docker cp" workaround that the CLI
# path needs under Windows PowerShell 5.1.
function Write-VaultLocalPoliciesApi {
    param(
        [Parameter(Mandatory)][string]$Address,
        [Parameter(Mandatory)][System.Security.SecureString]$TokenSecure,
        [Parameter(Mandatory)][string]$Environment,
        [string]$MountPoint = "secret"
    )
    $hcl           = Get-VaultLocalConnectorPolicyHcl -Environment $Environment -MountPoint $MountPoint
    $runtimeName   = "orqentra-api-$Environment"
    $migrationName = "orqentra-migration-$Environment"

    foreach ($name in @($runtimeName, $migrationName)) {
        Invoke-VaultLocalApi -Address $Address -Path "sys/policies/acl/$name" -Method Put -TokenSecure $TokenSecure -BodyObject @{
            policy = $hcl
        } | Out-Null
    }

    return @{ Runtime = $runtimeName; Migration = $migrationName }
}

# ── Connector secret METADATA (version only) ───────────────────────────────────
#
# KV v2 splits a secret into two paths: secret/data/... holds the VALUE, and
# secret/metadata/... holds only bookkeeping (current_version, timestamps, which
# versions are deleted/destroyed). Vault treats them as separate ACL targets, so a
# token can be granted the second without the first.
#
# That separation is the entire point of these helpers. An operator answering "did
# this connector's credential change?" needs a version number, not a credential —
# and the routine tooling for that question must be incapable of reading the value
# even if it is misused.

# Metadata READ ONLY. Deliberately NOT the data path: granting secret/data read
# "for convenience" would make a version check indistinguishable from a credential
# read in the Vault audit log, and would make this token worth stealing.
#
# No create/update/patch/delete/destroy/undelete anywhere: a metadata reader that
# can destroy a version is not a reader.
function Get-VaultLocalMetadataPolicyHcl {
    param(
        [Parameter(Mandatory)][string]$Environment,
        [string]$MountPoint = "secret"
    )
    return @"
path "$MountPoint/metadata/orqentra/$Environment/organizations/+/connectors/+" {
  capabilities = ["read"]
}
"@
}

function Write-VaultLocalMetadataPolicyApi {
    param(
        [Parameter(Mandatory)][string]$Address,
        [Parameter(Mandatory)][System.Security.SecureString]$TokenSecure,
        [Parameter(Mandatory)][string]$Environment,
        [string]$MountPoint = "secret"
    )
    $name = "orqentra-metadata-$Environment"
    $hcl  = Get-VaultLocalMetadataPolicyHcl -Environment $Environment -MountPoint $MountPoint
    Invoke-VaultLocalApi -Address $Address -Path "sys/policies/acl/$name" -Method Put -TokenSecure $TokenSecure -BodyObject @{
        policy = $hcl
    } | Out-Null
    return $name
}

# Builds the KV v2 metadata path for ONE connector instance from the three identities
# the platform already uses. Operators never hand-type a Vault path: a typo that
# happened to land on another tenant's prefix would be a cross-tenant read, and a
# path assembled from free text cannot be validated.
function Get-VaultLocalConnectorMetadataPath {
    param(
        [Parameter(Mandatory)][string]$Environment,
        [Parameter(Mandatory)][string]$OrganizationId,
        [Parameter(Mandatory)][string]$ConnectorId,
        [string]$MountPoint = "secret"
    )
    $guid = [regex]'^[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}$'
    if ($Environment  -notmatch '^[a-z]+$')   { throw "Environment must be lower-case letters only." }
    if (-not $guid.IsMatch($OrganizationId))  { throw "OrganizationId must be a UUID." }
    if (-not $guid.IsMatch($ConnectorId))     { throw "ConnectorId must be a UUID." }
    return "$MountPoint/metadata/orqentra/$Environment/organizations/$OrganizationId/connectors/$ConnectorId"
}

# Returns SAFE metadata only. The Vault response for a metadata path contains no
# secret material by construction, but this projects an explicit allow-list anyway so
# a future Vault version that adds a field cannot silently widen the output.
function Get-VaultLocalConnectorSecretMetadataApi {
    param(
        [Parameter(Mandatory)][string]$Address,
        [Parameter(Mandatory)][System.Security.SecureString]$TokenSecure,
        [Parameter(Mandatory)][string]$Environment,
        [Parameter(Mandatory)][string]$OrganizationId,
        [Parameter(Mandatory)][string]$ConnectorId,
        [string]$MountPoint = "secret"
    )
    $path = Get-VaultLocalConnectorMetadataPath -Environment $Environment `
                -OrganizationId $OrganizationId -ConnectorId $ConnectorId -MountPoint $MountPoint
    $resp = Invoke-VaultLocalApi -Address $Address -Path $path -Method Get -TokenSecure $TokenSecure
    $d    = $resp.data

    $versions = @()
    if ($d.versions) {
        foreach ($p in $d.versions.PSObject.Properties) {
            $versions += [pscustomobject]@{
                Version   = [int]$p.Name
                Destroyed = [bool]$p.Value.destroyed
                Deleted   = -not [string]::IsNullOrEmpty($p.Value.deletion_time)
            }
        }
    }

    # NOTE: the resolved path is deliberately NOT returned. It embeds the organization
    # and connector ids the caller already supplied, and echoing it invites logging a
    # tenant-identifying Vault location beside a result that needs no such context.
    return [pscustomobject]@{
        CurrentVersion = [int]$d.current_version
        OldestVersion  = [int]$d.oldest_version
        CreatedTime    = $d.created_time
        UpdatedTime    = $d.updated_time
        VersionCount   = $versions.Count
        Versions       = $versions
    }
}

# Issues one least-privilege token bound to a single policy. Returns a SecureString.
function New-VaultLocalTokenApi {
    param(
        [Parameter(Mandatory)][string]$Address,
        [Parameter(Mandatory)][System.Security.SecureString]$TokenSecure,
        [Parameter(Mandatory)][string]$PolicyName,
        # Optional bounds. Defaults preserve the original renewable, server-default-TTL
        # behaviour every existing caller relies on; a short-lived reader passes its own.
        [string]$Ttl,
        [bool]$Renewable = $true
    )
    $body = @{
        policies  = @($PolicyName)
        renewable = $Renewable
    }
    if ($Ttl) { $body['ttl'] = $Ttl }
    $result = Invoke-VaultLocalApi -Address $Address -Path 'auth/token/create' -Method Post -TokenSecure $TokenSecure -BodyObject $body
    $plain = $result.auth.client_token
    $out   = ConvertTo-SecureString -String $plain -AsPlainText -Force
    $script:LastVaultLocalTokenAccessor = $result.auth.accessor
    $plain = $null; $result = $null
    return $out
}

# Accessor of the most recently minted token. Exposed separately so New-VaultLocalTokenApi keeps
# returning just the SecureString for its existing callers.
function Get-VaultLocalLastTokenAccessor {
    return $script:LastVaultLocalTokenAccessor
}

# ── IAM MFA Transit ───────────────────────────────────────────────────────────
#
# TOTP seeds are encrypted with Vault Transit, so the encryption key never leaves
# Vault and PostgreSQL holds only ciphertext. A database dump alone therefore
# yields no usable second factors.
#
# These helpers are deliberately separate from the connector-secret (KV) helpers
# above: the API's connector identity and IAM's MFA identity are different trust
# domains and must not share a policy, a token, or a mount.

<#
    Enables the Transit secrets engine if it is absent. Idempotent.

    Touches only the 'transit/' mount. The connector KV mount, its policies and
    Raft storage are untouched.
#>
function Enable-VaultLocalTransitApi {
    param(
        [Parameter(Mandatory)][string]$Address,
        [Parameter(Mandatory)][System.Security.SecureString]$TokenSecure,
        [string]$MountPoint = "transit"
    )
    $mounts   = Invoke-VaultLocalApi -Address $Address -Path 'sys/mounts' -Method Get -TokenSecure $TokenSecure
    $mountKey = "$MountPoint/"

    $table = if ($mounts.PSObject.Properties.Name -contains 'data') { $mounts.data } else { $mounts }
    $prop  = $table.PSObject.Properties | Where-Object { $_.Name -eq $mountKey }

    if ($prop) {
        if ($prop.Value.type -ne "transit") {
            throw "Mount '$mountKey' exists but is type '$($prop.Value.type)', not 'transit'. Refusing to proceed."
        }
        return "confirmed"
    }

    Invoke-VaultLocalApi -Address $Address -Path "sys/mounts/$MountPoint" -Method Post -TokenSecure $TokenSecure -BodyObject @{
        type = "transit"
    } | Out-Null
    return "enabled"
}

<#
    Creates the MFA Transit key if absent. Idempotent.

    exportable = false and allow_plaintext_backup = false are the point: the key
    material must never be retrievable from Vault, or storing ciphertext in
    PostgreSQL would buy nothing. Vault refuses to weaken these afterwards, so a
    key created correctly stays correct.
#>
function New-VaultLocalTransitKeyApi {
    param(
        [Parameter(Mandatory)][string]$Address,
        [Parameter(Mandatory)][System.Security.SecureString]$TokenSecure,
        [string]$MountPoint = "transit",
        [string]$KeyName    = "orqentra-mfa"
    )
    try {
        $existing = Invoke-VaultLocalApi -Address $Address -Path "$MountPoint/keys/$KeyName" -Method Get -TokenSecure $TokenSecure
        if ($existing) {
            if ($existing.data.exportable -eq $true) {
                throw "Transit key '$KeyName' is EXPORTABLE. Key material must never be retrievable; refusing to proceed."
            }
            return "confirmed"
        }
    }
    catch {
        # A 404 here simply means the key does not exist yet. Anything else is a
        # real failure and is rethrown by the create call below.
        if ($_.Exception.Message -notmatch '404') { throw }
    }

    Invoke-VaultLocalApi -Address $Address -Path "$MountPoint/keys/$KeyName" -Method Post -TokenSecure $TokenSecure -BodyObject @{
        type                   = "aes256-gcm96"
        exportable             = $false
        allow_plaintext_backup = $false
    } | Out-Null
    return "created"
}

<#
    The IAM MFA runtime policy: encrypt and decrypt ONE key, and nothing else.

    Deliberately NOT granted, and each omission is load-bearing:
      * transit/keys/*        - IAM must not create, configure, rotate, export or
                                delete keys. Key lifecycle is an operator action.
      * other transit keys    - a compromised IAM must not become a decryption
                                oracle for unrelated data.
      * secret/orqentra/*     - connector credentials are the API's domain.
      * sys/*, auth, policies - no administrative capability whatsoever.
#>
function Get-VaultLocalIamMfaPolicyHcl {
    param(
        [string]$MountPoint = "transit",
        [string]$KeyName    = "orqentra-mfa"
    )
    return @"
# orqentra-iam MFA runtime policy.
# Encrypt and decrypt the MFA Transit key only. No key management, no other
# keys, no connector secrets, no administrative paths.

path "$MountPoint/encrypt/$KeyName" {
  capabilities = ["update"]
}

path "$MountPoint/decrypt/$KeyName" {
  capabilities = ["update"]
}
"@
}

function Write-VaultLocalIamMfaPolicyApi {
    param(
        [Parameter(Mandatory)][string]$Address,
        [Parameter(Mandatory)][System.Security.SecureString]$TokenSecure,
        [Parameter(Mandatory)][string]$Environment,
        [string]$MountPoint = "transit",
        [string]$KeyName    = "orqentra-mfa"
    )
    $name = "orqentra-iam-mfa-$Environment"
    $hcl  = Get-VaultLocalIamMfaPolicyHcl -MountPoint $MountPoint -KeyName $KeyName

    Invoke-VaultLocalApi -Address $Address -Path "sys/policies/acl/$name" -Method Put -TokenSecure $TokenSecure -BodyObject @{
        policy = $hcl
    } | Out-Null

    return $name
}

# ── Token accessor hygiene ────────────────────────────────────────────────────
#
# An accessor is a handle for looking up and revoking a token. It CANNOT be used
# to authenticate, so unlike a token id it is safe to display in operator output.
# Everything below therefore works in accessors and never returns a token value.

<#
    Non-privileged self-lookup: what is this token, according to Vault?

    Uses only the token being asked about, so it needs no operator material. Returns the accessor
    and metadata; the token id is never part of the response we surface.
#>
function Get-VaultLocalTokenSelfInfoApi {
    param(
        [Parameter(Mandatory)][string]$Address,
        [Parameter(Mandatory)][System.Security.SecureString]$TokenSecure
    )
    $r = Invoke-VaultLocalApi -Address $Address -Path 'auth/token/lookup-self' -Method Get -TokenSecure $TokenSecure
    return $r.data
}

<#
    Privileged: enumerate token ACCESSORS.

    Returns handles only. Vault has no API that lists token values, which is precisely why
    accessor-based cleanup is the safe mechanism.
#>
function Get-VaultLocalTokenAccessorsApi {
    param(
        [Parameter(Mandatory)][string]$Address,
        [Parameter(Mandatory)][System.Security.SecureString]$TokenSecure
    )
    $r = Invoke-VaultLocalApi -Address $Address -Path 'auth/token/accessors?list=true' -Method Get -TokenSecure $TokenSecure
    if (-not $r -or -not $r.data) { return @() }
    return @($r.data.keys)
}

<#
    Privileged: look up one token by accessor. Returns $null when the accessor is unknown or
    already revoked, which is what makes it usable as an after-revocation proof.
#>
function Get-VaultLocalTokenByAccessorApi {
    param(
        [Parameter(Mandatory)][string]$Address,
        [Parameter(Mandatory)][System.Security.SecureString]$TokenSecure,
        [Parameter(Mandatory)][string]$Accessor
    )
    try {
        $r = Invoke-VaultLocalApi -Address $Address -Path 'auth/token/lookup-accessor' -Method Post -TokenSecure $TokenSecure -BodyObject @{
            accessor = $Accessor
        }
        return $r.data
    }
    catch {
        return $null
    }
}

<#
    Privileged: revoke EXACTLY ONE token, identified by accessor.

    Deliberately the only revocation helper in this library. Vault's path-mode revocation
    (`-mode=path auth/token/create`) would revoke every token created through that auth path,
    including unrelated ones, and must never be used for this kind of targeted cleanup.
#>
function Revoke-VaultLocalTokenAccessorApi {
    param(
        [Parameter(Mandatory)][string]$Address,
        [Parameter(Mandatory)][System.Security.SecureString]$TokenSecure,
        [Parameter(Mandatory)][string]$Accessor
    )
    Invoke-VaultLocalApi -Address $Address -Path 'auth/token/revoke-accessor' -Method Post -TokenSecure $TokenSecure -BodyObject @{
        accessor = $Accessor
    } | Out-Null
    return $true
}

<#
    Records the accessor of the IAM MFA runtime token most recently issued by the operator
    bootstrap, so a later run can revoke the one it replaces instead of leaving it valid forever.

    The file holds an ACCESSOR, not a token: it is a revocation handle, not a credential, and it
    lives outside the repository alongside the other local operator state.
#>
function Get-VaultLocalMfaStatePath {
    return (Join-Path $env:USERPROFILE '.orqentra-vault-mfa-state.xml')
}

function Save-VaultLocalMfaTokenAccessor {
    param([Parameter(Mandatory)][string]$Accessor)
    [pscustomobject]@{
        Accessor = $Accessor
        Issued   = (Get-Date).ToString('o')
    } | Export-Clixml -Path (Get-VaultLocalMfaStatePath) -Force
}

function Read-VaultLocalMfaTokenAccessor {
    $path = Get-VaultLocalMfaStatePath
    if (-not (Test-Path $path)) { return $null }
    try { return (Import-Clixml -Path $path).Accessor } catch { return $null }
}

<#
    Same accessor-tracking lifecycle as the IAM MFA state functions above, for the API's
    connector-secret runtime token instead.

    Deliberately a SEPARATE file, not a shared/parameterised one: the IAM MFA identity and the
    API connector identity are different trust domains throughout this codebase (see the ── IAM
    MFA Transit ── banner above), and giving them one shared state store would blur exactly the
    separation the rest of this file goes out of its way to keep. The two functions are near-
    duplicates of their MFA counterparts on purpose - this file already accepts that duplication
    as the cost of not entangling the domains.
#>
# ── Metadata operator credential state ────────────────────────────────────────
#
# DELIBERATELY A SEPARATE FILE FROM THE API RUNTIME TOKEN STATE. Two different trust domains: the
# API's token can read and write connector secret VALUES; this one can read version bookkeeping and
# nothing else. Sharing a state file would mean a tool for the weaker credential could overwrite or
# revoke the stronger one by accident.
#
# The token is persisted as a SecureString via Export-Clixml, which DPAPI-encrypts it to the current
# Windows account - the same protection the operator init file and the API DB credential use.
function Get-VaultLocalMetadataStatePath {
    # Overridable so the disposable harness cannot clobber the real operator credential. Production
    # callers never set this; it exists precisely so a test of this mechanism is not forced to write
    # to the same file the live environment depends on.
    if ($env:ORQENTRA_VAULT_METADATA_STATE_PATH) { return $env:ORQENTRA_VAULT_METADATA_STATE_PATH }
    return (Join-Path $env:USERPROFILE '.orqentra-vault-metadata-state.xml')
}

function Save-VaultLocalMetadataToken {
    param(
        [Parameter(Mandatory)][System.Security.SecureString]$TokenSecure,
        [Parameter(Mandatory)][string]$Accessor,
        [Parameter(Mandatory)][string]$Environment
    )
    [pscustomobject]@{
        Token       = $TokenSecure     # DPAPI-protected by Export-Clixml
        Accessor    = $Accessor
        Environment = $Environment
        Issued      = (Get-Date).ToString('o')
    } | Export-Clixml -Path (Get-VaultLocalMetadataStatePath) -Force
}

# Returns $null when no bootstrap has been performed. Callers MUST fail with an instruction rather
# than silently escalating to root.
function Read-VaultLocalMetadataToken {
    param([string]$Environment)
    $path = Get-VaultLocalMetadataStatePath
    if (-not (Test-Path $path)) { return $null }
    try {
        $st = Import-Clixml -Path $path
        if ($Environment -and $st.Environment -and $st.Environment -ne $Environment) { return $null }
        if ($st.Token -isnot [System.Security.SecureString]) { return $null }
        return $st.Token
    } catch { return $null }
}

function Read-VaultLocalMetadataAccessor {
    $path = Get-VaultLocalMetadataStatePath
    if (-not (Test-Path $path)) { return $null }
    try { return (Import-Clixml -Path $path).Accessor } catch { return $null }
}

# Reports the policies a token actually carries. Used to PROVE the routine credential is not root
# rather than assuming it, and to fail closed if a bootstrap ever mints something too strong.
function Get-VaultLocalTokenPoliciesApi {
    param(
        [Parameter(Mandatory)][string]$Address,
        [Parameter(Mandatory)][System.Security.SecureString]$TokenSecure
    )
    $r = Invoke-VaultLocalApi -Address $Address -Path 'auth/token/lookup-self' -Method Get -TokenSecure $TokenSecure
    return @($r.data.policies)
}

function Get-VaultLocalApiStatePath {
    return (Join-Path $env:USERPROFILE '.orqentra-vault-api-state.xml')
}

function Save-VaultLocalApiTokenAccessor {
    param([Parameter(Mandatory)][string]$Accessor)
    [pscustomobject]@{
        Accessor = $Accessor
        Issued   = (Get-Date).ToString('o')
    } | Export-Clixml -Path (Get-VaultLocalApiStatePath) -Force
}

function Read-VaultLocalApiTokenAccessor {
    $path = Get-VaultLocalApiStatePath
    if (-not (Test-Path $path)) { return $null }
    try { return (Import-Clixml -Path $path).Accessor } catch { return $null }
}
