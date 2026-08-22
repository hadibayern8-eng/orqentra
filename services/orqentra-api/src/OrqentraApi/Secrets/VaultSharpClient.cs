using System.Net;
using Microsoft.Extensions.Options;
using VaultSharp;
using VaultSharp.Core;
using VaultSharp.V1.AuthMethods.Token;
using VaultSharp.V1.SecretsEngines.KeyValue.V2;

namespace OrqentraApi.Secrets;

/// <summary>
/// VaultSharp-backed implementation of <see cref="IVaultClient"/>. VaultSharp is confined to
/// this single file — no VaultSharp type crosses the <see cref="IVaultClient"/> boundary.
///
/// A new lightweight <c>VaultSharp.VaultClient</c> wrapper is built on every call, using the
/// current token from <see cref="IVaultTokenProvider"/> and a single shared <see cref="HttpClient"/>
/// (via <c>MyHttpClientProviderFunc</c>, so the underlying connection pool is reused even though
/// the thin wrapper itself is not cached). This is what guarantees a long-lived registration of
/// this class can never permanently capture a stale token — every operation re-resolves it.
/// </summary>
public sealed class VaultSharpClient : IVaultClient
{
    private readonly VaultClientOptions _options;
    private readonly IVaultTokenProvider _tokenProvider;
    private readonly IHttpClientFactory _httpClientFactory;

    public VaultSharpClient(
        IOptions<VaultClientOptions> options,
        IVaultTokenProvider tokenProvider,
        IHttpClientFactory httpClientFactory)
    {
        _options           = options.Value;
        _tokenProvider     = tokenProvider;
        _httpClientFactory = httpClientFactory;
    }

    private async Task<VaultClient> BuildClientAsync(CancellationToken ct)
    {
        var token = await _tokenProvider.GetTokenAsync(ct);

        // A fresh HttpClient per built VaultClient: IHttpClientFactory pools the underlying
        // handler (so sockets are reused), while each HttpClient instance is pristine — VaultSharp
        // configures it on first use, which fails if the same instance was already used by a prior
        // VaultClient. Re-resolving the token every call also guarantees no stale-token capture.
        var httpClient = _httpClientFactory.CreateClient("vault");
        var settings   = new VaultClientSettings(_options.Address, new TokenAuthMethodInfo(token))
        {
            MyHttpClientProviderFunc = _ => httpClient,
        };
        return new VaultClient(settings);
    }

    public async Task<IDictionary<string, object>?> ReadAsync(string path, CancellationToken ct)
    {
        try
        {
            var client = await BuildClientAsync(ct);
            var secret = await client.V1.Secrets.KeyValue.V2.ReadSecretAsync(
                path: path, mountPoint: _options.KvMountPoint);
            return secret.Data.Data;
        }
        catch (VaultApiException ex) when (ex.HttpStatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }
        catch (VaultApiException ex)
        {
            throw new VaultSecretStoreException(
                $"Vault read failed (HTTP {(int)ex.HttpStatusCode}): {ex.Message}", ex);
        }
        catch (Exception ex) when (ex is not VaultSecretStoreException)
        {
            throw new VaultSecretStoreException($"Vault read failed: {ex.GetType().Name}", ex);
        }
    }

    public async Task PatchAsync(string path, IDictionary<string, object> data, CancellationToken ct)
    {
        var dataDict = data is Dictionary<string, object> d ? d : new Dictionary<string, object>(data);

        try
        {
            var client = await BuildClientAsync(ct);
            try
            {
                await client.V1.Secrets.KeyValue.V2.PatchSecretAsync(
                    path: path,
                    patchSecretDataRequest: new PatchSecretDataRequest { Data = dataDict },
                    mountPoint: _options.KvMountPoint);
            }
            catch (VaultApiException ex) when (ex.HttpStatusCode == HttpStatusCode.NotFound)
            {
                // No version exists yet at this path — create-only write, CAS=0 ensures this
                // never silently clobbers a concurrent first write.
                await client.V1.Secrets.KeyValue.V2.WriteSecretAsync(
                    path: path, data: dataDict, checkAndSet: 0, mountPoint: _options.KvMountPoint);
            }
        }
        catch (VaultApiException ex)
        {
            throw new VaultSecretStoreException(
                $"Vault write failed (HTTP {(int)ex.HttpStatusCode}): {ex.Message}", ex);
        }
        catch (Exception ex) when (ex is not VaultSecretStoreException)
        {
            throw new VaultSecretStoreException($"Vault write failed: {ex.GetType().Name}", ex);
        }
    }

    /// <summary>
    /// Merge-patch that may REMOVE fields: a null value deletes that key and leaves the rest of the
    /// document untouched (RFC 7386). This is the only way a single secret field is ever removed —
    /// the runtime policy grants no delete capability, and a delete would take the whole version.
    ///
    /// Failures are classified CONSERVATIVELY into "Vault provably applied nothing" versus "we
    /// never found out", because that distinction decides whether the caller may clear a pending
    /// mutation marker. Anything not on the known-refusal list — every 5xx, every timeout, every
    /// transport failure — is treated as unknown.
    /// </summary>
    public async Task PatchWithRemovalsAsync(
        string path, IDictionary<string, object?> data, CancellationToken ct)
    {
        // A create cannot carry removals: there is nothing to remove from, and persisting explicit
        // nulls would store meaningless fields. Only the Sets are materialised on first write.
        var sets = data.Where(kv => kv.Value is not null)
                       .ToDictionary(kv => kv.Key, kv => kv.Value!);
        var patch = new Dictionary<string, object>();
        foreach (var (key, value) in data) patch[key] = value!;

        try
        {
            var client = await BuildClientAsync(ct);
            try
            {
                await client.V1.Secrets.KeyValue.V2.PatchSecretAsync(
                    path: path,
                    patchSecretDataRequest: new PatchSecretDataRequest { Data = patch },
                    mountPoint: _options.KvMountPoint);
            }
            catch (VaultApiException ex) when (ex.HttpStatusCode == HttpStatusCode.NotFound)
            {
                // No version exists yet. Clearing a field that was never stored is already the
                // desired end state, so a batch of only-Clears is a no-op rather than a document of
                // nulls.
                if (sets.Count == 0) return;

                await client.V1.Secrets.KeyValue.V2.WriteSecretAsync(
                    path: path, data: sets, checkAndSet: 0, mountPoint: _options.KvMountPoint);
            }
        }
        catch (VaultApiException ex)
        {
            throw new SecretMutationException(
                SecretMutationException.ClassifyHttpStatus((int)ex.HttpStatusCode),
                $"Vault secret mutation failed (HTTP {(int)ex.HttpStatusCode}).", ex);
        }
        catch (Exception ex)
        {
            // Timeout, cancellation, connection reset, truncated response: the request may well
            // have been applied. Never guess.
            throw new SecretMutationException(
                SecretMutationFailureKind.OutcomeUnknown,
                $"Vault secret mutation outcome is unknown ({ex.GetType().Name}).", ex);
        }
    }
}
