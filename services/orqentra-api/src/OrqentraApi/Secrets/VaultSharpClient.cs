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

    /// <summary>
    /// The concurrency baseline, from KV v2 METADATA.
    ///
    /// Metadata is authoritative for the version lineage and data is not. Measured against Vault
    /// 1.17: after a soft-delete of the latest version, a DATA read returns 404 while metadata
    /// still reports current_version = V, and only cas = V is accepted. A data-derived baseline
    /// would bind the mutation to cas = 0 and Vault would reject every attempt.
    /// </summary>
    public async Task<ConnectorSecretMutationBaseline> ReadBaselineAsync(string path, CancellationToken ct)
    {
        try
        {
            var client = await BuildClientAsync(ct);
            var meta = await client.V1.Secrets.KeyValue.V2.ReadSecretMetadataAsync(
                path: path, mountPoint: _options.KvMountPoint);

            var current = meta.Data.CurrentVersion;

            // A path whose metadata exists but reports version 0 has no lineage to bind to. Vault
            // is not expected to produce this; refusing beats inventing a baseline for it.
            if (current <= 0)
                throw new VaultSecretStoreException(
                    "Vault metadata reports no current version for this path; the concurrency " +
                    "baseline cannot be established.");

            var state = ConnectorSecretPathState.Active;
            if (meta.Data.Versions is not null
                && meta.Data.Versions.TryGetValue(current.ToString(), out var version))
            {
                if (version.Destroyed) state = ConnectorSecretPathState.Destroyed;
                else if (!string.IsNullOrEmpty(version.DeletionTime)) state = ConnectorSecretPathState.SoftDeleted;
            }

            return new ConnectorSecretMutationBaseline { State = state, Version = current };
        }
        catch (VaultApiException ex) when (ex.HttpStatusCode == HttpStatusCode.NotFound)
        {
            // No metadata at all: the path has genuinely never held a version.
            return ConnectorSecretMutationBaseline.NeverExisted();
        }
        catch (VaultApiException ex)
        {
            throw new VaultSecretStoreException(
                $"Vault metadata read failed (HTTP {(int)ex.HttpStatusCode}).", ex);
        }
        catch (Exception ex) when (ex is not VaultSecretStoreException)
        {
            throw new VaultSecretStoreException($"Vault metadata read failed: {ex.GetType().Name}", ex);
        }
    }

    /// <summary>
    /// ONE compare-and-set-bound operation, chosen from the baseline before anything is sent.
    ///
    /// The operation is decided up front precisely so there is no unconditional fallback. The old
    /// "PATCH, and on 404 create" shape looked harmless and was not: the PATCH carried no version,
    /// so a copy of it delayed in the network could still apply at any later time, and no fence
    /// could ever exclude it.
    /// </summary>
    public async Task ApplyConditionalAsync(
        string path,
        ConnectorSecretMutationBaseline baseline,
        IDictionary<string, object?> data,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(baseline);
        ArgumentNullException.ThrowIfNull(data);

        try
        {
            var client = await BuildClientAsync(ct);

            if (baseline.State == ConnectorSecretPathState.Active)
            {
                // Merge-patch: a null value REMOVES that key and every other field is untouched.
                var patch = new Dictionary<string, object>();
                foreach (var (key, value) in data) patch[key] = value!;

                await client.V1.Secrets.KeyValue.V2.PatchSecretAsync(
                    path: path,
                    patchSecretDataRequest: new PatchSecretDataRequest
                    {
                        Data = patch,
                        Options = new Dictionary<string, object> { ["cas"] = baseline.Version },
                    },
                    mountPoint: _options.KvMountPoint);
                return;
            }

            // NeverExisted (cas 0), SoftDeleted and Destroyed (cas V) all take a conditional WRITE.
            //
            // PATCH is not usable on a deleted or destroyed latest version — measured to return 404
            // — and a write there does NOT resurrect the removed values, which is exactly right: a
            // cleared secret stays cleared. Nulls carry no meaning in a write, so only the values
            // being SET are materialised.
            var sets = data.Where(kv => kv.Value is not null)
                           .ToDictionary(kv => kv.Key, kv => kv.Value!);

            await client.V1.Secrets.KeyValue.V2.WriteSecretAsync(
                path: path, data: sets, checkAndSet: (int)baseline.Version,
                mountPoint: _options.KvMountPoint);
        }
        catch (VaultApiException ex)
        {
            var text = ex.ApiErrors is null ? ex.Message : string.Join(" ", ex.ApiErrors);
            throw new SecretMutationException(
                SecretMutationException.ClassifyVaultFailure((int)ex.HttpStatusCode, text),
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
