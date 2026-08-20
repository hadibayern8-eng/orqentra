namespace OrqentraApi.Connectors.Framework.Configuration;

/// <summary>
/// What a caller intends to do with one secret field.
///
/// These three cases were previously expressed by overloading null/empty/missing, which is exactly
/// how "the caller sent no password" and "the caller wants to clear the password" become the same
/// request. Naming them removes the ambiguity.
/// </summary>
public enum ConnectorSecretAction
{
    /// <summary>
    /// Keep whatever is already stored. The default, and what an omitted secret means on update —
    /// so editing a URL never requires re-sending a credential.
    /// </summary>
    Retain,

    /// <summary>Replace the stored value with <see cref="ConnectorSecretFieldInput.Value"/>.</summary>
    Set,

    /// <summary>
    /// Remove the stored value. Honoured only where the field and provider permit it: clearing a
    /// required credential would leave a connector that looks configured and cannot authenticate.
    /// </summary>
    Clear,
}

/// <summary>
/// A caller's intent for ONE secret field.
///
/// WRITE-ONLY BY CONSTRUCTION. <see cref="Value"/> is populated only for
/// <see cref="ConnectorSecretAction.Set"/> and exists solely to carry a new credential inward. It
/// has no counterpart on any read contract — see <see cref="ConnectorSecretFieldState"/>.
///
/// D1 defines this contract and nothing more: no Vault call, no persistence, no routing. Wiring it
/// to ISecretStore is D3.
/// </summary>
public sealed record ConnectorSecretFieldInput
{
    private ConnectorSecretFieldInput(string key, ConnectorSecretAction action, string? value)
    {
        Key = key;
        Action = action;
        Value = value;
    }

    /// <summary>The field this applies to — must match a declared secret field key exactly.</summary>
    public string Key { get; }

    public ConnectorSecretAction Action { get; }

    /// <summary>
    /// The new credential, present ONLY when <see cref="Action"/> is Set. Never logged, never
    /// echoed, never persisted to PostgreSQL.
    /// </summary>
    public string? Value { get; }

    public static ConnectorSecretFieldInput Retain(string key)
        => new(RequireKey(key), ConnectorSecretAction.Retain, null);

    public static ConnectorSecretFieldInput Clear(string key)
        => new(RequireKey(key), ConnectorSecretAction.Clear, null);

    /// <summary>
    /// A new value. An empty or whitespace string is REJECTED rather than treated as a clear:
    /// silently reinterpreting it would let a blanked form field delete a working credential.
    /// Clearing must be asked for explicitly via <see cref="Clear"/>.
    /// </summary>
    public static ConnectorSecretFieldInput Set(string key, string value)
    {
        RequireKey(key);
        if (string.IsNullOrWhiteSpace(value))
            throw new ConnectorConfigurationValidationException(
                $"Secret field '{key}' was given an empty value. To remove a stored secret, request " +
                "an explicit clear; an empty value is never interpreted as one.");
        return new ConnectorSecretFieldInput(key, ConnectorSecretAction.Set, value);
    }

    private static string RequireKey(string key)
        => string.IsNullOrWhiteSpace(key)
            ? throw new ConnectorConfigurationValidationException("A secret field input needs a key.")
            : key;

    /// <summary>Never renders the value — so an accidental interpolation cannot leak a credential.</summary>
    public override string ToString() => $"{Key}: {Action}";
}

/// <summary>
/// What a READ may say about a secret field.
///
/// STRUCTURALLY INCAPABLE OF CARRYING A SECRET. There is no value property here and there must
/// never be one — a caller can learn THAT a credential is configured, never what it is. This is the
/// generic form of the `credentials_configured` boolean the dashboard already relies on, which is
/// why the frontend needs no access to secret values today and will need none later.
///
/// ConnectorConfigurationContractTests asserts by reflection that no value-shaped property appears
/// on this type, so adding one is a test failure rather than a quiet regression.
/// </summary>
public sealed record ConnectorSecretFieldState
{
    public required string Key { get; init; }

    /// <summary>Whether a credential is currently stored for this field.</summary>
    public required bool Configured { get; init; }
}
