using System.Collections.Concurrent;

namespace OrqentraApi.Connectors.Framework.Dispatch.IngestAuthentication;

/// <summary>A service token for orqentra-ingest, for ONE canonical organization.</summary>
public interface IIngestServiceTokenProvider
{
    /// <summary>
    /// A token for <paramref name="organizationId"/>, or a closed failure. Throws only
    /// <see cref="OperationCanceledException"/>, and only for the caller's own token. Never returns a
    /// token for any other organization.
    /// </summary>
    Task<IngestServiceTokenResult> GetAsync(string organizationId, CancellationToken ct = default);
}

/// <summary>
/// ITEM 12, S4 — THE PER-ORGANIZATION SERVICE-TOKEN CACHE (frozen D1) WITH THE CREDENTIAL BACK-OFF (D2).
///
/// <h3>Why a cache at all — a DELIBERATE exception</h3>
/// IAM allows 60 issuances per 15 minutes per client and organization, and every issuance costs a 64 MiB
/// Argon2id verification, so a token per dispatch is not viable: one sync of more than 60 records would be
/// rate-limited mid-run. The rule that a VENDOR token derived from a connector credential is never cached is
/// unchanged; this exception covers ONLY Orqentra's own short-lived, organization-scoped, ingest-audience
/// service tokens. They live in this process's memory and nowhere else — never PostgreSQL, never a
/// distributed cache, never a log. A restart simply loses them.
///
/// <h3>Cache</h3>
/// Keyed by the EXACT canonical organization string, so one organization can never receive another's token.
/// A token is returned only while MORE than <see cref="RefreshFloor"/> (30 s) of its conservative lifetime
/// remains; at or below the floor it is dropped and a new one acquired. Expired entries are removed on
/// access and swept whenever a new acquisition starts. A failure is never stored.
///
/// <h3>Single flight</h3>
/// At most one acquisition per organization is in flight. Concurrent callers for that organization share it;
/// each waits with its OWN cancellation, and the shared acquisition is bound to none of them — so one caller
/// giving up never cancels the others. The shared exchange is still bounded by the client's own 5-second
/// deadline, so an abandoned acquisition cannot outlive it.
///
/// <h3>Credential back-off (D2)</h3>
/// IAM 401 or 403 means the SHARED service-principal credential was refused — every organization would get
/// the same answer, and IAM's failure budget is keyed per client and source address, i.e. shared by every
/// tenant. So a 401/403 starts a PROCESS-WIDE <see cref="CredentialBackoff"/> (60 s) during which no
/// credential request is sent at all; a still-valid cached token keeps being served until it reaches the
/// refresh floor, and an organization without one fails closed with
/// <see cref="IngestServiceTokenFailure.CredentialBackoff"/>. When the window ends, ONE re-probe at a time is
/// allowed across the process; other organizations missing a token fail closed meanwhile instead of
/// stampeding IAM. A re-probe that fails with 401/403 starts a new window; one that succeeds releases the
/// gate. Transport, 429 and 5xx failures never start the back-off.
/// </summary>
public sealed class CachingIngestServiceTokenProvider : IIngestServiceTokenProvider
{
    /// <summary>The approved refresh floor: a token with this much life or less is never returned.</summary>
    public static readonly TimeSpan RefreshFloor = TimeSpan.FromSeconds(30);

    /// <summary>The approved process-wide back-off after IAM 401/403.</summary>
    public static readonly TimeSpan CredentialBackoff = TimeSpan.FromSeconds(60);

    private readonly IIamServiceTokenExchange _exchange;
    private readonly TimeProvider _time;

    private readonly ConcurrentDictionary<string, IngestServiceToken> _tokens = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, Task<IngestServiceTokenResult>> _inFlight = new(StringComparer.Ordinal);

    private readonly object _gate = new();
    private DateTimeOffset _backoffUntil = DateTimeOffset.MinValue;
    private bool _credentialSuspect;
    private readonly SemaphoreSlim _credentialProbe = new(1, 1);

    public CachingIngestServiceTokenProvider(IIamServiceTokenExchange exchange, TimeProvider? time = null)
    {
        _exchange = exchange;
        _time = time ?? TimeProvider.System;
    }

    public async Task<IngestServiceTokenResult> GetAsync(string organizationId, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();

        if (!CanonicalOrganizationId.IsCanonical(organizationId))
            return IngestServiceTokenResult.Failed(IngestServiceTokenFailure.NonCanonicalOrganization);

        if (TryGetUsable(organizationId, out var cached))
            return IngestServiceTokenResult.Acquired(cached);

        if (InBackoff())
            return IngestServiceTokenResult.Failed(IngestServiceTokenFailure.CredentialBackoff);

        var candidate = new TaskCompletionSource<IngestServiceTokenResult>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var shared = _inFlight.GetOrAdd(organizationId, candidate.Task);
        if (ReferenceEquals(shared, candidate.Task))
            _ = RunAcquisitionAsync(organizationId, candidate);

        return await shared.WaitAsync(ct).ConfigureAwait(false);
    }

    private bool TryGetUsable(string organizationId, out IngestServiceToken token)
    {
        if (_tokens.TryGetValue(organizationId, out token!))
        {
            if (token.ExpiresAt - _time.GetUtcNow() > RefreshFloor)
                return true;

            // At or below the floor: never returned, and not retained.
            _tokens.TryRemove(new KeyValuePair<string, IngestServiceToken>(organizationId, token));
        }

        token = null!;
        return false;
    }

    private bool InBackoff()
    {
        lock (_gate)
            return _time.GetUtcNow() < _backoffUntil;
    }

    private async Task RunAcquisitionAsync(string organizationId, TaskCompletionSource<IngestServiceTokenResult> completion)
    {
        IngestServiceTokenResult result;
        try
        {
            SweepExpired();
            result = await AcquireAsync(organizationId).ConfigureAwait(false);

            // A token is only ever filed under, and returned for, the organization it was issued for.
            if (result.Token is { } issued
                && !string.Equals(issued.OrganizationId, organizationId, StringComparison.Ordinal))
                result = IngestServiceTokenResult.Failed(IngestServiceTokenFailure.MalformedResponse);
        }
        catch (Exception)
        {
            // The exchange throws only for cancellation, and the shared acquisition is bound to no caller's
            // token; anything else is still a failure, never a token.
            result = IngestServiceTokenResult.Failed(IngestServiceTokenFailure.Transport);
        }

        if (result.Token is { } token)
            _tokens[organizationId] = token;

        _inFlight.TryRemove(new KeyValuePair<string, Task<IngestServiceTokenResult>>(organizationId, completion.Task));
        completion.TrySetResult(result);
    }

    private async Task<IngestServiceTokenResult> AcquireAsync(string organizationId)
    {
        bool probing;
        lock (_gate)
        {
            if (_time.GetUtcNow() < _backoffUntil)
                return IngestServiceTokenResult.Failed(IngestServiceTokenFailure.CredentialBackoff);
            probing = _credentialSuspect;
        }

        // After a credential failure, only ONE request may test the credential at a time, process-wide.
        if (probing && !await _credentialProbe.WaitAsync(0).ConfigureAwait(false))
            return IngestServiceTokenResult.Failed(IngestServiceTokenFailure.CredentialBackoff);

        try
        {
            var result = await _exchange.ExchangeAsync(organizationId, CancellationToken.None).ConfigureAwait(false);

            lock (_gate)
            {
                if (result.Succeeded)
                {
                    _credentialSuspect = false;
                }
                else if (result.Failure is { } failure && IngestServiceTokenFailures.IsCredentialClass(failure))
                {
                    _credentialSuspect = true;
                    _backoffUntil = _time.GetUtcNow() + CredentialBackoff;
                }
            }

            return result;
        }
        finally
        {
            if (probing)
                _credentialProbe.Release();
        }
    }

    private void SweepExpired()
    {
        var now = _time.GetUtcNow();
        foreach (var entry in _tokens)
        {
            if (entry.Value.ExpiresAt - now <= RefreshFloor)
                _tokens.TryRemove(entry);
        }
    }
}
