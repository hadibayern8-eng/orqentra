using OrqentraApi.Connectors.Framework.Configuration;
using OrqentraApi.Secrets;

namespace OrqentraApi.Connectors.Odoo;

/// <summary>
/// THE single Odoo configuration-document → <see cref="OdooRuntimeConfiguration"/> projection.
///
/// Extracted from <see cref="OdooExecutionConfigurationResolver"/> so the live resolver and the new
/// <see cref="OdooRuntimeConfigurationBuilder"/> share one copy rather than two that merely agree
/// today — the duplication pattern this programme keeps removing. The extraction is PURE MAPPING
/// ONLY: every eligibility decision (the pending-mutation fence, the latch, revision equality,
/// schema matching, credential resolution, which store owns execution) stayed exactly where it was.
/// Runtime behaviour is unchanged, which is what the existing Odoo eligibility, lifecycle and
/// runtime-hint suites prove.
///
/// PURE BY CONSTRUCTION: static, no state, no database, no Vault, no HTTP, no clock. It receives an
/// already-resolved <see cref="CredentialReference"/> and never resolves one itself.
/// </summary>
internal static class OdooRuntimeConfigurationProjection
{
    /// <summary>
    /// The generic hint, but only if it describes the revision supplied.
    ///
    /// A hint stamped with a superseded revision is not merely old — it may have been observed
    /// against a different endpoint, so trusting it can send traffic somewhere the operator never
    /// configured. Ignoring it costs one detection round trip.
    /// </summary>
    public static IReadOnlyDictionary<string, string>? UsableGenericHint(
        IReadOnlyDictionary<string, string>? hint, long configurationRevision)
    {
        if (hint is null) return null;

        return hint.TryGetValue(OdooRuntimeHintKeys.ConfigurationRevision, out var stamped)
               && long.TryParse(stamped, out var revision)
               && revision == configurationRevision
            ? hint
            : null;
    }

    /// <summary>
    /// Projects the GENERIC configuration document. Returns null when a required connection field is
    /// absent — the D1 schema requires all three, so a document missing one never passed validation,
    /// but a typed refusal is the difference between a diagnosable connector and a 500 thrown deep
    /// inside an execution path.
    /// </summary>
    public static OdooRuntimeConfiguration? FromGeneric(
        ConnectorConfigurationDocument document,
        IReadOnlyDictionary<string, string>? genericRuntimeHint,
        CredentialReference credential,
        long configurationRevision,
        int? configurationSchemaVersion)
    {
        var url = StringOf(document, OdooConfigurationProvider.Keys.Url);
        var database = StringOf(document, OdooConfigurationProvider.Keys.Database);
        var username = StringOf(document, OdooConfigurationProvider.Keys.Username);

        if (url is null || database is null || username is null) return null;

        var hint = UsableGenericHint(genericRuntimeHint, configurationRevision);

        return new OdooRuntimeConfiguration
        {
            Scope = OdooConfigurationScope.Generic,
            Url = url,
            Database = database,
            Username = username,
            ApiMode = StringOf(document, OdooConfigurationProvider.Keys.ApiMode) ?? OdooApiMode.Auto,
            Timezone = StringOf(document, OdooConfigurationProvider.Keys.Timezone),
            DateFormat = StringOf(document, OdooConfigurationProvider.Keys.DateFormat),
            DetectedApiMode = Value(hint, OdooRuntimeHintKeys.DetectedApiMode),
            DetectedOdooVersion = Value(hint, OdooRuntimeHintKeys.DetectedOdooVersion),
            CredentialReference = credential,
            ConfigurationRevision = configurationRevision,
            ConfigurationSchemaVersion = configurationSchemaVersion,
        };
    }

    /// <summary>
    /// Projects the FROZEN LEGACY snapshot. Returns null when a required connection field is absent.
    ///
    /// The detection back-read order is load-bearing: the relocated hint first, then the detection
    /// fields still sitting inside snapshots written before D5, then nothing (re-detect). The first
    /// successful detection after D5 moves the hint out with no migration and no operator action.
    /// </summary>
    public static OdooRuntimeConfiguration? FromLegacy(
        IReadOnlyDictionary<string, string> snapshot,
        IReadOnlyDictionary<string, string>? legacyRuntimeHint,
        CredentialReference credential)
    {
        if (!snapshot.TryGetValue(OdooExecutionConfigurationResolver.LegacyKeys.Url, out var url) ||
            !snapshot.TryGetValue(OdooExecutionConfigurationResolver.LegacyKeys.Database, out var database) ||
            !snapshot.TryGetValue(OdooExecutionConfigurationResolver.LegacyKeys.Username, out var username))
            return null;

        var detectedMode = Value(legacyRuntimeHint, OdooRuntimeHintKeys.DetectedApiMode)
                           ?? Value(snapshot, OdooExecutionConfigurationResolver.LegacyKeys.DetectedApiMode);
        var detectedVersion = Value(legacyRuntimeHint, OdooRuntimeHintKeys.DetectedOdooVersion)
                              ?? Value(snapshot, OdooExecutionConfigurationResolver.LegacyKeys.DetectedOdooVersion);

        return new OdooRuntimeConfiguration
        {
            Scope = OdooConfigurationScope.Legacy,
            Url = url,
            Database = database,
            Username = username,
            ApiMode = Value(snapshot, OdooExecutionConfigurationResolver.LegacyKeys.ApiMode) ?? OdooApiMode.Auto,
            Timezone = Value(snapshot, OdooExecutionConfigurationResolver.LegacyKeys.Timezone),
            DateFormat = Value(snapshot, OdooExecutionConfigurationResolver.LegacyKeys.DateFormat),
            DetectedApiMode = detectedMode,
            DetectedOdooVersion = detectedVersion,
            CredentialReference = credential,
            // Legacy has no epoch.
            ConfigurationRevision = 0,
        };
    }

    private static string? StringOf(ConnectorConfigurationDocument document, string key)
        => document.TryGetValue(key, out var value) ? value?.StringValue : null;

    private static string? Value(IReadOnlyDictionary<string, string>? map, string key)
        => map is not null && map.TryGetValue(key, out var v) && !string.IsNullOrEmpty(v) ? v : null;
}
