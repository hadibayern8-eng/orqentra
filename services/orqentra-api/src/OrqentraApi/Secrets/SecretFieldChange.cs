namespace OrqentraApi.Secrets;

/// <summary>What a batch does to one secret field.</summary>
public enum SecretFieldChangeKind
{
    /// <summary>Write this field's value, creating or replacing it.</summary>
    Set,

    /// <summary>Remove this field, leaving every other field at the path untouched.</summary>
    Clear,
}

/// <summary>
/// One field's change within a batch secret mutation.
///
/// DELIBERATELY HAS NO "RETAIN". The configuration layer's Retain/Set/Clear model describes a
/// CALLER'S INTENT; this describes WORK TO DO AT VAULT, and retaining a field is the absence of
/// work. Translating at the boundary — dropping Retain rather than carrying it down — makes
/// "a retained field never reaches Vault" structural instead of a rule the store has to remember.
///
/// This type lives in the Secrets namespace on purpose: <c>ISecretStore</c> must not depend on the
/// connector-configuration contracts, so the routing service maps between them.
/// </summary>
public sealed record SecretFieldChange
{
    private SecretFieldChange(string key, SecretFieldChangeKind kind, string? value)
    {
        Key = key;
        Kind = kind;
        Value = value;
    }

    public string Key { get; }

    public SecretFieldChangeKind Kind { get; }

    /// <summary>The new value, present ONLY for <see cref="SecretFieldChangeKind.Set"/>.</summary>
    public string? Value { get; }

    public static SecretFieldChange Set(string key, string value)
    {
        RequireKey(key);
        if (string.IsNullOrWhiteSpace(value))
            throw new ArgumentException(
                $"Secret field '{key}' was given an empty value. Removing a field is an explicit " +
                "Clear; an empty value is never interpreted as one.", nameof(value));
        return new SecretFieldChange(key, SecretFieldChangeKind.Set, value);
    }

    public static SecretFieldChange Clear(string key)
        => new(RequireKey(key), SecretFieldChangeKind.Clear, null);

    private static string RequireKey(string key)
        => string.IsNullOrWhiteSpace(key)
            ? throw new ArgumentException("A secret field change needs a key.", nameof(key))
            : key;

    /// <summary>Never renders the value — so an accidental interpolation cannot leak a credential.</summary>
    public override string ToString() => $"{Key}: {Kind}";
}
