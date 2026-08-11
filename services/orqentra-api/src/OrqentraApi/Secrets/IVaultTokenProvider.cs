namespace OrqentraApi.Secrets;

/// <summary>
/// Supplies the current Vault token for an outbound call. Implementations must re-evaluate the
/// token source on every call (or re-validate a short-lived cache) so that a long-lived,
/// effectively-singleton <see cref="IVaultClient"/> can never permanently capture a stale token —
/// there is no construction-time token capture anywhere in this design.
/// </summary>
public interface IVaultTokenProvider
{
    Task<string> GetTokenAsync(CancellationToken ct);
}
