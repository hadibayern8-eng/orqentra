using OrqentraApi.Connectors;
using OrqentraApi.Connectors.Odoo;
using OrqentraApi.Secrets;

namespace OrqentraApi.Tests.Connectors;

/// <summary>
/// Puts a connector into the state the RETIRED legacy configure route used to leave it in.
///
/// Every Odoo suite used to arrange its fixtures by calling <c>ConfigureAsync</c>. That writer is
/// gone in D5-B, but the STATE it produced is not fictional — it is exactly what every pre-D5 Odoo
/// connector in a real database looks like, and it is what LEGACY_MANAGED means. So the arrangement
/// is preserved and only its mechanism changes: instead of exercising a production writer that no
/// longer exists, the test seeds the row directly.
///
/// This is deliberately a TEST helper and not a replacement for the retired path. It writes the
/// same three things the old route wrote — the legacy snapshot, the canonical credential reference,
/// and the Vault secret — so a test that meant "given a working legacy Odoo connector" still means
/// exactly that.
/// </summary>
public static class LegacyOdooSeed
{
    /// <summary>
    /// Seeds the legacy snapshot, the canonical credential reference and the api_key.
    ///
    /// URL normalization is reproduced because the retired route normalized at write time, so a
    /// fixture that passes "https://x/web/" must end up with what execution would actually have
    /// dialled — otherwise the adoption tests would be projecting a value no real row ever held.
    /// </summary>
    public static async Task<OrqentraApi.Connectors.Models.ConnectorRecord> SeedLegacyOdooAsync(
        this InMemoryConnectorRepository repository,
        string organizationId,
        ISecretStore? secretStore,
        OdooConfigureRequest request,
        CancellationToken ct = default)
    {
        var connector = (await repository.ListByOrgAsync(organizationId, ct))
            .FirstOrDefault(c => c.SourceSystem == "odoo")
            ?? throw new InvalidOperationException(
                "Seed an Odoo connector before configuring it.");

        var snapshot = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["url"] = OdooUrlNormalizer.Normalize(request.Url),
            ["database"] = request.Database,
            ["username"] = request.Username,
            ["api_mode"] = string.IsNullOrWhiteSpace(request.ApiMode)
                ? OdooApiMode.Auto : request.ApiMode,
        };
        if (!string.IsNullOrWhiteSpace(request.Timezone))
            snapshot["connector_timezone"] = request.Timezone.Trim();
        if (!string.IsNullOrWhiteSpace(request.DateFormat))
            snapshot["date_format"] = request.DateFormat.Trim().ToUpperInvariant();

        connector.UesMapping[ReservedConnectorMetadataKeys.OdooConfig] = snapshot;

        var reference = CredentialReference.Create(
            "development", Guid.Parse(organizationId), connector.ConnectorId);
        connector.CredentialRef = reference.ToString();

        connector.Enabled = true;
        connector.Health.HealthStatus = "healthy";
        connector.Health.ConsecutiveFailures = 0;
        connector.Health.LastError = null;
        connector.UpdatedAt = DateTimeOffset.UtcNow;

        if (secretStore is not null && !string.IsNullOrWhiteSpace(request.ApiKey))
            await secretStore.StoreSecretAsync(reference, "api_key", request.ApiKey, ct);

        return await repository.UpdateAsync(connector, ct);
    }
}
