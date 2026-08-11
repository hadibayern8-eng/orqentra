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

    public async Task DeleteAsync(string path, CancellationToken ct)
    {
        try
        {
            var client = await BuildClientAsync(ct);
            await client.V1.Secrets.KeyValue.V2.DeleteSecretAsync(
                path: path, mountPoint: _options.KvMountPoint);
        }
        catch (VaultApiException ex)
        {
            throw new VaultSecretStoreException(
                $"Vault delete failed (HTTP {(int)ex.HttpStatusCode}): {ex.Message}", ex);
        }
        catch (Exception ex) when (ex is not VaultSecretStoreException)
        {
            throw new VaultSecretStoreException($"Vault delete failed: {ex.GetType().Name}", ex);
        }
    }
}
