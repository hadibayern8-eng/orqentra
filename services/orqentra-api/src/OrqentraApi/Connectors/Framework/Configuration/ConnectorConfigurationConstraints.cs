namespace OrqentraApi.Connectors.Framework.Configuration;

/// <summary>
/// Bounds on a field's value.
///
/// Deliberately a small fixed set, not a validation DSL. Every constraint here is one the framework
/// can check without interpreting adapter semantics; anything richer ("this database exists on that
/// host") is adapter semantic validation, which is a separate layer that owns the domain knowledge.
/// A general-purpose rule language in a configuration schema becomes a second, untested programming
/// surface — and one that has to be re-implemented in the frontend to give live feedback.
///
/// These are ALSO safe UI hints: a form can enforce them client-side, but the server never trusts
/// that it did.
/// </summary>
public sealed record ConnectorConfigurationConstraints
{
    /// <summary>Minimum string length, inclusive.</summary>
    public int? MinLength { get; init; }

    /// <summary>Maximum string length, inclusive.</summary>
    public int? MaxLength { get; init; }

    /// <summary>Minimum numeric/duration value, inclusive.</summary>
    public long? Minimum { get; init; }

    /// <summary>Maximum numeric/duration value, inclusive.</summary>
    public long? Maximum { get; init; }

    /// <summary>
    /// URI schemes a <see cref="ConnectorConfigurationFieldType.Uri"/> field may use, lower-case
    /// (e.g. "https"). Empty means any absolute URI. Exists so a connector can require TLS.
    /// </summary>
    public IReadOnlyList<string> AllowedUriSchemes { get; init; } = [];
}
